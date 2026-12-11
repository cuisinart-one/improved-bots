using System;
using System.Collections.Generic;
using System.Linq;
using ImprovedBots.AutoBuild;
using ImprovedBots.Core.Loadout;
using ImprovedBots.Core.Settings;
using ImprovedBots.Loot;
using ImprovedBots.LootCorpses;
using ImprovedBots.Scheduling;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Loadout;

/// <summary>
/// Orchestrates loadout item indexing, staggered per-bot scans, reservations, missing-item backoff,
/// chat feedback, and "Gear up" player order activation.
/// </summary>
public static class LoadoutCoordinator
{
    public const string IndexTaskId = "loadout.index";
    public const string ScanTaskId = "loadout.scan";
    public const float ScanIntervalSeconds = 2f;

    public static readonly ItemReservationManager Reservations = new();
    public static readonly MissingItemBackoffTracker Backoff = new();

    private static readonly object DesiredCacheLock = new();
    private static readonly Dictionary<ushort, HashSet<ushort>> DesiredCache = new();

    private static IDisposable? _indexHandle;
    private static IDisposable? _scanHandle;
    private static bool _initialized;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        LoadoutVanillaPatches.Apply();

        _indexHandle = UpdateScheduler.Register(new ScheduledTask
        {
            Id = IndexTaskId,
            Interval = ScanIntervalSeconds,
            Scope = TaskScope.InRound | TaskScope.Authority,
            Run = _ => OnRebuildItemIndex()
        });

        _scanHandle = UpdateScheduler.RegisterPerCharacter(new CharacterTask
        {
            Id = ScanTaskId,
            Interval = ScanIntervalSeconds,
            Scope = TaskScope.InRound | TaskScope.Authority,
            Filter = c => FeatureGateRules.ShouldRunLoadoutBehavior(LoadoutSettings.Enabled) && !c.Removed && c.IsBot && !c.IsDead && LoadoutAssignments.Has(c),
            Run = (character, _) => EvaluateBot(character, isGearUp: false)
        });

        LoadoutNetworking.GearUpRequested += TriggerGearUp;
        LoadoutNetworking.AuthorityStateChanged += OnAuthorityStateChanged;
        Plugin.HookService.RegisterHook<PluginRoundStartedDelegate>(OnRoundStarted);
        Plugin.HookService.RegisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
    }

    public static void Dispose()
    {
        if (!_initialized) { return; }
        _initialized = false;

        _indexHandle?.Dispose();
        _indexHandle = null;
        _scanHandle?.Dispose();
        _scanHandle = null;

        LoadoutNetworking.GearUpRequested -= TriggerGearUp;
        LoadoutNetworking.AuthorityStateChanged -= OnAuthorityStateChanged;

        try
        {
            Plugin.HookService.DeregisterHook<PluginRoundStartedDelegate>(OnRoundStarted);
            Plugin.HookService.DeregisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
        }
        catch
        {
            // Ignore during shutdown.
        }

        LoadoutVanillaPatches.Remove();
        Reservations.Clear();
        Backoff.ResetRound();
        ClearDesiredCache();
        LoadoutHelpers.ClearCaches();
    }

    public static void TriggerGearUp(Character bot)
    {
        if (!FeatureGateRules.ShouldRunLoadoutBehavior(LoadoutSettings.Enabled)) { return; }
        if (!UpdateScheduler.IsScopeActive(TaskScope.InRound | TaskScope.Authority)) { return; }
        if (bot == null || bot.Removed || bot.IsDead || !bot.IsBot) { return; }
        if (!LoadoutAssignments.Has(bot)) { return; }
        if (bot.AIController is not HumanAIController hai) { return; }

        Backoff.ClearBot(bot.ID);
        var objective = EnsureObjective(bot, hai, isGearUp: true);
        objective.IsGearUp = true;
        EvaluateBot(bot, isGearUp: true);
    }

    /// <summary>
    /// True while this bot is actively fulfilling a Gear Up order (high-priority loadout fetch).
    /// Requires <see cref="HumanAIController"/> (authority / singleplayer).
    /// </summary>
    public static bool IsBotGearingUp(Character? bot)
    {
        if (bot == null || bot.Removed || bot.IsDead) { return false; }
        if (bot.AIController is not HumanAIController hai) { return false; }

        var obj = hai.ObjectiveManager.Objectives.OfType<LoadoutObjective>().FirstOrDefault();
        return obj != null && obj.IsGearUp && !obj.Abandon;
    }

    /// <summary>
    /// Cancels an in-progress Gear Up order so the bot returns to normal duties.
    /// </summary>
    public static void CancelGearUp(Character? bot)
    {
        if (bot == null || bot.Removed) { return; }
        if (!UpdateScheduler.IsScopeActive(TaskScope.InRound | TaskScope.Authority)) { return; }
        if (bot.AIController is not HumanAIController hai) { return; }

        var obj = hai.ObjectiveManager.Objectives.OfType<LoadoutObjective>().FirstOrDefault();
        if (obj == null || !obj.IsGearUp) { return; }

        obj.ClearTask();
        obj.IsGearUp = false;
        Reservations.ReleaseAllForBot(bot.ID);
    }

    public static void EvaluateBot(Character bot, bool isGearUp)
    {
        if (!FeatureGateRules.ShouldRunLoadoutBehavior(LoadoutSettings.Enabled)) { return; }
        if (bot == null || bot.Removed || bot.AIController is not HumanAIController hai) { return; }

        var existingObj = hai.ObjectiveManager.Objectives.OfType<LoadoutObjective>().FirstOrDefault();
        bool effectiveGearUp = isGearUp || (existingObj?.IsGearUp == true);

        if (!effectiveGearUp && (LootCorpsesCoordinator.IsBotLooting(bot) || LootCoordinator.IsBotActivelyLooting(bot)))
        {
            return;
        }

        if (LoadoutHelpers.ShouldSkipBot(bot, effectiveGearUp, out var allowedSubs))
        {
            if (existingObj != null && (bot.Submarine == null || !allowedSubs.Contains(bot.Submarine)))
            {
                existingObj.ClearTask();
                existingObj.IsGearUp = false;
            }
            return;
        }

        var effective = LoadoutAssignments.ResolveFor(bot);
        if (effective.IsEmpty)
        {
            if (existingObj != null)
            {
                existingObj.ClearTask();
                existingObj.IsGearUp = false;
                existingObj.Abandon = true;
            }
            return;
        }

        if (ItemIndex.Version == 0)
        {
            ItemIndex.Rebuild();
        }

        double now = Timing.TotalTimeUnpaused;
        Reservations.PruneExpired(now);

        var ownedSnapshots = LoadoutHelpers.BuildInventorySnapshots(bot);

        var plan = LoadoutPlanner.Plan(
            effective,
            ownedSnapshots,
            prefabId => GatherCandidates(bot, prefabId, allowedSubs, now),
            prefabId => !effectiveGearUp && Backoff.IsInBackoff(bot.ID, prefabId, now));

        lock (DesiredCacheLock)
        {
            DesiredCache[bot.ID] = plan.DesiredOwnedItemIds;
        }

        for (int i = 0; i < plan.SatisfiedEntryIds.Count; i++)
        {
            Backoff.MarkSatisfied(bot.ID, plan.SatisfiedEntryIds[i]);
        }

        if (plan.NextTask != null)
        {
            Item? targetItem = ResolveTargetItem(bot, plan.NextTask);
            if (targetItem != null &&
                (plan.NextTask.Kind == LoadoutNeedKind.WearableEquipOwned ||
                 Reservations.TryReserve(targetItem.ID, bot.ID, now)))
            {
                var obj = EnsureObjective(bot, hai, effectiveGearUp);
                obj.SetTask(plan.NextTask, targetItem, effectiveGearUp);
                if (effectiveGearUp || existingObj == null)
                {
                    hai.ObjectiveManager.SortObjectives();
                }
            }
        }
        else
        {
            if (existingObj != null)
            {
                existingObj.ClearTask();
                if (existingObj.IsGearUp)
                {
                    existingObj.IsGearUp = false;
                }
            }
        }

        if (plan.MissingEntries.Count > 0)
        {
            for (int i = 0; i < plan.MissingEntries.Count; i++)
            {
                Backoff.RecordMissing(bot.ID, plan.MissingEntries[i].PrefabId, now);
            }

            var toSpeak = Backoff.FilterAndRecordChatReport(bot.ID, plan.MissingEntries);
            if (toSpeak.Count > 0)
            {
                SendMissingChatSummary(bot, toSpeak);
            }
        }
    }

    public static void RecordTaskFailure(ushort botId, string prefabId, bool backoff)
    {
        Reservations.ReleaseAllForBot(botId);
        if (backoff && !string.IsNullOrWhiteSpace(prefabId))
        {
            Backoff.RecordMissing(botId, prefabId, Timing.TotalTimeUnpaused);
        }
    }

    public static void OnCharacterInfoRemoved(int charInfoKey)
    {
        var chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (c?.Info != null && LoadoutAssignments.GetCharacterKey(c.Info) == charInfoKey)
            {
                OnBotDiedOrRemoved(c);
            }
        }
    }

    public static void OnBotDiedOrRemoved(Character? bot)
    {
        if (bot == null) { return; }

        Reservations.ReleaseAllForBot(bot.ID);
        InvalidateDesiredCache(bot.ID);
        Backoff.ClearBot(bot.ID);

        if (bot.AIController is HumanAIController hai)
        {
            var obj = hai.ObjectiveManager.Objectives.OfType<LoadoutObjective>().FirstOrDefault();
            if (obj != null)
            {
                obj.ClearTask();
                obj.IsGearUp = false;
            }
        }
    }

    public static void InvalidateDesiredCache(ushort botId)
    {
        lock (DesiredCacheLock)
        {
            DesiredCache.Remove(botId);
        }
    }

    public static void ClearDesiredCache()
    {
        lock (DesiredCacheLock)
        {
            DesiredCache.Clear();
        }
    }

    public static bool IsItemProtectedByLoadout(Character bot, Item item)
    {
        if (bot?.Info == null || item == null || item.Removed) { return false; }

        lock (DesiredCacheLock)
        {
            if (DesiredCache.TryGetValue(bot.ID, out var cached))
            {
                return cached.Contains(item.ID);
            }
        }

        var effective = LoadoutAssignments.ResolveFor(bot);
        HashSet<ushort> desiredIds;
        if (effective.IsEmpty)
        {
            desiredIds = new HashSet<ushort>();
        }
        else
        {
            desiredIds = LoadoutPlanner.GetDesiredOwnedItemIds(
                effective,
                LoadoutHelpers.BuildInventorySnapshots(bot));
        }

        lock (DesiredCacheLock)
        {
            DesiredCache[bot.ID] = desiredIds;
        }
        return desiredIds.Contains(item.ID);
    }

    public static bool IsWearingLoadoutDivingGear(Character bot)
    {
        if (bot?.Inventory == null || bot.Info == null) { return false; }
        var effective = LoadoutAssignments.ResolveFor(bot);
        if (effective.IsEmpty) { return false; }

        var suit = bot.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes);
        if (suit != null && effective.Slots.TryGetValue(LoadoutSlot.Outer, out var wantedOuter) &&
            string.Equals(suit.Prefab.Identifier.Value, wantedOuter, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var mask = bot.Inventory.GetItemInLimbSlot(InvSlotType.Head);
        if (mask != null &&
            (mask.HasTag(Tags.LightDivingGear) || mask.HasTag(Tags.DivingGear)) &&
            effective.Slots.TryGetValue(LoadoutSlot.Headgear, out var wantedHead) &&
            string.Equals(mask.Prefab.Identifier.Value, wantedHead, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    public static bool IsHoldingLoadoutItem(Character bot)
    {
        if (bot?.Inventory == null || bot.Info == null) { return false; }
        foreach (var held in bot.HeldItems)
        {
            if (held != null && IsItemProtectedByLoadout(bot, held))
            {
                return true;
            }
        }
        return false;
    }

    private static void OnRebuildItemIndex()
    {
        if (!FeatureGateRules.ShouldRunLoadoutBehavior(LoadoutSettings.Enabled)) { return; }

        ItemIndex.Rebuild();
        if (ItemIndex.NewlyAppearedPrefabs.Count > 0)
        {
            Backoff.ClearBackoffForMatches(ItemIndex.NewlyAppearedPrefabs.Select(id => id.Value));
            UpdateScheduler.Wake(ScanTaskId);
        }
    }

    private static void OnAuthorityStateChanged(int? charInfoId)
    {
        if (!UpdateScheduler.IsScopeActive(TaskScope.Authority)) { return; }

        LoadoutHelpers.ClearCaches();

        if (charInfoId.HasValue)
        {
            var bot = Character.CharacterList.FirstOrDefault(c => c?.Info != null && LoadoutAssignments.GetCharacterKey(c.Info) == charInfoId.Value);
            if (bot != null)
            {
                Backoff.ClearBot(bot.ID);
                InvalidateDesiredCache(bot.ID);
                if (!LoadoutAssignments.Has(bot) && bot.AIController is HumanAIController hai)
                {
                    var obj = hai.ObjectiveManager.Objectives.OfType<LoadoutObjective>().FirstOrDefault();
                    if (obj != null)
                    {
                        obj.ClearTask();
                        obj.IsGearUp = false;
                    }
                }
                UpdateScheduler.Wake(ScanTaskId, bot);
                return;
            }
        }

        Backoff.ClearAllBackoffs();
        ClearDesiredCache();
        UpdateScheduler.Wake(ScanTaskId);
    }

    private static void OnRoundStarted(GameSession _)
    {
        Reservations.Clear();
        Backoff.ResetRound();
        ClearDesiredCache();
        ItemIndex.Rebuild();
        UpdateScheduler.Wake(ScanTaskId);
    }

    private static void OnRoundEnded(GameSession _)
    {
        Reservations.Clear();
        Backoff.ResetRound();
        ClearDesiredCache();
        ItemIndex.Clear();
    }

    private static LoadoutObjective EnsureObjective(Character bot, HumanAIController hai, bool isGearUp)
    {
        var existing = hai.ObjectiveManager.Objectives.OfType<LoadoutObjective>().FirstOrDefault();
        if (existing != null)
        {
            if (isGearUp) { existing.IsGearUp = true; }
            return existing;
        }

        var created = new LoadoutObjective(bot, hai.ObjectiveManager)
        {
            IsGearUp = isGearUp
        };
        hai.ObjectiveManager.AddObjective(created);
        return created;
    }

    private static List<SourceCandidate> GatherCandidates(
        Character bot,
        string prefabId,
        HashSet<Submarine> allowedSubs,
        double now)
    {
        var list = new List<SourceCandidate>();
        var seenItemIds = new HashSet<ushort>();

        var entries = ItemIndex.FindByPrefab(prefabId.ToIdentifier());
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var item = entry.Item;
            if (!seenItemIds.Add(item.ID)) { continue; }
            if (!LoadoutHelpers.IsAllowedSource(item, bot, allowedSubs)) { continue; }
            if (LoadoutHelpers.IsHullHazardous(entry.Hull, bot) || LoadoutHelpers.HullHasEnemy(entry.Hull, bot)) { continue; }

            bool available = !Reservations.IsReservedByOther(item.ID, bot.ID, now) &&
                             !AutoBuildCoordinator.IsItemReservedByOther(item.ID, bot.ID, now);
            float distance = Vector2.Distance(bot.WorldPosition, entry.WorldPosition);

            list.Add(new SourceCandidate(
                ItemId: item.ID,
                PrefabId: item.Prefab.Identifier.Value.ToLowerInvariant(),
                Quality: entry.Quality,
                ConditionPercentage: entry.ConditionPercentage,
                Distance: distance,
                IsAvailable: available));
        }

        return list;
    }

    private static Item? ResolveTargetItem(Character bot, LoadoutTaskPlan plan)
    {
        if (plan.Kind == LoadoutNeedKind.WearableEquipOwned)
        {
            return bot.Inventory?.FindAllItems(recursive: true)
                .FirstOrDefault(i => i.ID == plan.TargetSourceItemId && !i.Removed);
        }

        return Entity.FindEntityByID(plan.TargetSourceItemId) as Item;
    }

    private static void SendMissingChatSummary(Character bot, List<(string PrefabId, int MissingCount)> missing)
    {
        var parts = new List<string>(missing.Count);
        for (int i = 0; i < missing.Count; i++)
        {
            var (prefabId, count) = missing[i];
            string displayName = ItemPrefab.Prefabs.TryGet(prefabId.ToIdentifier(), out var prefab)
                ? prefab.Name.Value
                : prefabId;
            parts.Add(count > 1 ? $"{displayName} x{count}" : displayName);
        }

        string joined = string.Join(", ", parts);
        string message = Localization.GetFormatted("improvedbots.loadout.chat.missing", ("[items]", joined)).Value;
        if (string.IsNullOrWhiteSpace(message))
        {
            message = $"Couldn't find: {joined}";
        }

        bot.Speak(message, identifier: "improvedbots.loadout.missing".ToIdentifier(), minDurationBetweenSimilar: 1f);
    }
}
