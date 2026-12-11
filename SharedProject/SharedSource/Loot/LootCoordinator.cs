using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ImprovedBots.AutoBuild;
using ImprovedBots.Common;
using ImprovedBots.Core.Common;
using ImprovedBots.Core.Loot;
using ImprovedBots.LootCorpses;
using ImprovedBots.MineResources;
using ImprovedBots.Scheduling;
using Barotrauma;

namespace ImprovedBots.Loot;

/// <summary>
/// Orchestrates Looter crew assignments, tagged-loot pruning/sync, multi-looter reservations,
/// O(1) hot-path queries, and lifecycle/cross-feature cleanup.
/// </summary>
public static class LootCoordinator
{
    public const string TickTaskId = "loot.tick";

    public static readonly EntityReservationManager Reservations = new();

    private static readonly LootRoster Roster = new();
    private static readonly object StateLock = new();
    private static readonly Dictionary<ushort, LootObjective> ObjectivesByBotId = new();
    private static readonly HashSet<ushort> TrackedLootItemIds = new();

    private static IDisposable? _tickHandle;
    private static bool _initialized;

    public static event Action? RosterChanged;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        LootVanillaPatches.Apply();
        LootNetworking.TagRequested += OnTagRequested;
        LootNetworking.LooterToggleRequested += OnLooterToggleRequested;
        LootNetworking.ClientRosterSynced += OnClientRosterSynced;
        TaggedLootRegistry.Changed += OnTaggedItemsChanged;

        _tickHandle = UpdateScheduler.Register(new ScheduledTask
        {
            Id = TickTaskId,
            Interval = LootConfig.CoordinatorTickSeconds,
            Scope = TaskScope.InRound | TaskScope.Authority,
            Run = OnTick
        });

        Plugin.HookService.RegisterHook<PluginRoundStartedDelegate>(OnRoundStarted);
        Plugin.HookService.RegisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
    }

    public static void Dispose()
    {
        if (!_initialized) { return; }
        _initialized = false;

        _tickHandle?.Dispose();
        _tickHandle = null;

        LootNetworking.TagRequested -= OnTagRequested;
        LootNetworking.LooterToggleRequested -= OnLooterToggleRequested;
        LootNetworking.ClientRosterSynced -= OnClientRosterSynced;
        TaggedLootRegistry.Changed -= OnTaggedItemsChanged;

        try
        {
            Plugin.HookService.DeregisterHook<PluginRoundStartedDelegate>(OnRoundStarted);
            Plugin.HookService.DeregisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
        }
        catch
        {
            // Ignore during shutdown.
        }

        ClearAll();
        LootVanillaPatches.Remove();
        RosterChanged = null;
    }

    public static string? GetCrewKey(CharacterInfo? info) =>
        info == null
            ? null
            : info.GetIdentifierUsingOriginalName().ToString(CultureInfo.InvariantCulture);

    public static string? GetCrewKey(Character? character) => GetCrewKey(character?.Info);

    public static bool IsEligibleLooter(Character? bot) =>
        bot != null &&
        !bot.Removed &&
        !bot.IsDead &&
        bot.IsBot &&
        bot.Info != null &&
        bot.TeamID == CharacterTeamType.Team1 &&
        !bot.IsEscorted;

    public static bool IsLooter(Character? bot)
    {
        if (bot == null || bot.Removed || bot.Info == null) { return false; }
        string? key = GetCrewKey(bot);
        if (string.IsNullOrEmpty(key)) { return false; }

#if CLIENT
        if (!GameMain.IsSingleplayer)
        {
            return LootNetworking.IsClientLooter(key);
        }
#endif

        return Roster.Contains(key);
    }

    public static bool IsBotActivelyLooting(Character? bot)
    {
        if (bot == null || bot.Removed) { return false; }
        lock (StateLock)
        {
            return ObjectivesByBotId.TryGetValue(bot.ID, out var obj) && obj.IsActiveWorkPhase;
        }
    }

    public static bool IsBotLootingOutside(Character? bot)
    {
        if (bot == null || bot.Removed) { return false; }
        lock (StateLock)
        {
            return ObjectivesByBotId.TryGetValue(bot.ID, out var obj) && obj.IsOutsideLootingPhase;
        }
    }

    public static bool IsTrackedLootItem(ushort itemId)
    {
        lock (StateLock)
        {
            return TrackedLootItemIds.Contains(itemId);
        }
    }

    public static void RegisterTrackedLootItem(ushort itemId)
    {
        lock (StateLock)
        {
            TrackedLootItemIds.Add(itemId);
        }
    }

    public static void UnregisterTrackedLootItem(ushort itemId)
    {
        lock (StateLock)
        {
            TrackedLootItemIds.Remove(itemId);
        }
    }

    public static string[] GetLooterCrewKeysSnapshot() => Roster.GetSnapshot();

#if DEBUG
    internal static LootObjective? GetActiveObjective(Character? bot)
    {
        if (bot == null) { return null; }
        lock (StateLock)
        {
            return ObjectivesByBotId.TryGetValue(bot.ID, out var obj) ? obj : null;
        }
    }
#endif

    public static bool SetItemTagged(Item item, Character? issuer, bool tag, bool includeStack = true)
    {
        if (!UpdateScheduler.IsScopeActive(TaskScope.InRound | TaskScope.Authority)) { return false; }
        if (item == null || item.Removed) { return false; }

        if (tag && !LootHelpers.CanTagForLooting(item, issuer))
        {
            return false;
        }

        var ids = LootHelpers.GetTagTargetIds(item, includeStack);
        bool changed = TaggedLootRegistry.SetTaggedMany(ids, tag);
        if (changed)
        {
            BroadcastTaggedItemsIfServer();
            if (tag)
            {
                WakeIdleLooters();
            }
        }
        return changed;
    }

    /// <summary>Whole-corpse tagging is disabled; only items inside a corpse inventory can be tagged.</summary>
    public static bool SetCorpseTagged(Character corpse, Character? issuer, bool tag)
    {
        if (!UpdateScheduler.IsScopeActive(TaskScope.InRound | TaskScope.Authority)) { return false; }
        if (corpse == null || corpse.Removed) { return false; }

        // Allow untag of stale whole-corpse IDs; never accept new corpse tags.
        if (tag) { return false; }

        bool changed = TaggedLootRegistry.Untag(corpse.ID);
        if (changed)
        {
            BroadcastTaggedItemsIfServer();
        }
        return changed;
    }

    public static bool SetEntityTagged(Entity entity, Character? issuer, bool tag, bool includeStack = true)
    {
        if (!LootSettings.Enabled) { return false; }

        if (entity is Item item)
        {
            return SetItemTagged(item, issuer, tag, includeStack);
        }

        if (entity is Character corpse)
        {
            return SetCorpseTagged(corpse, issuer, tag);
        }

        return false;
    }

    internal static void UntagPickedUpItems(IReadOnlyList<ushort> itemIds)
    {
        if (itemIds == null || itemIds.Count == 0) { return; }
        if (TaggedLootRegistry.SetTaggedMany(itemIds, tag: false))
        {
            BroadcastTaggedItemsIfServer();
        }
    }

    public static bool SetLooter(Character bot, Character? issuer, bool assign, bool speak = true)
    {
        if (!LootSettings.Enabled) { return false; }
        if (!UpdateScheduler.IsScopeActive(TaskScope.InRound | TaskScope.Authority)) { return false; }
        if (bot == null || bot.Removed || bot.Info == null) { return false; }

        string? crewKey = GetCrewKey(bot);
        if (string.IsNullOrEmpty(crewKey)) { return false; }

        if (assign)
        {
            if (!IsEligibleLooter(bot) || bot.IsPlayer || bot.AIController is not HumanAIController hai)
            {
                return false;
            }

            // Mutually exclusive with Loot Corpses & Mine Resources; detach any active AutoBuild job.
            if (LootCorpsesCoordinator.IsBotLooting(bot))
            {
                LootCorpsesCoordinator.OnBotDiedOrRemoved(bot);
            }
            if (MineResourcesCoordinator.IsBotMining(bot))
            {
                MineResourcesCoordinator.OnBotDiedOrRemoved(bot);
            }
            AutoBuildCoordinator.OnBotDiedOrRemoved(bot);

            bool added = Roster.Assign(crewKey);
            if (!added)
            {
                return false;
            }

            Submarine? homeSub = BotLootAndReturnHelpers.ResolveHomeSub(bot, out var allowedSubs);
            LootObjective objective;
            lock (StateLock)
            {
                if (ObjectivesByBotId.TryGetValue(bot.ID, out var existing))
                {
                    existing.CancelImmediately();
                }

                objective = new LootObjective(bot, issuer, homeSub, hai.ObjectiveManager);
                ObjectivesByBotId[bot.ID] = objective;
            }

            hai.ObjectiveManager.AddObjective(objective);

            if (speak)
            {
                bot.Speak(
                    Localization.Get("improvedbots.loot.chat.assigned", "Assigned to looting duty."),
                    identifier: "improvedbots.loot.assigned".ToIdentifier(),
                    minDurationBetweenSimilar: 2f);
            }

            if (homeSub != null && LootHelpers.HasAnyTaggedLootInRange(bot, allowedSubs, homeSub))
            {
                objective.WakeUpForTaggedLoot();
            }

            BroadcastLootersIfServer();
            RosterChanged?.Invoke();
            return true;
        }
        else
        {
            bool removed = Roster.Unassign(crewKey);
            LootObjective? existing;
            lock (StateLock)
            {
                ObjectivesByBotId.TryGetValue(bot.ID, out existing);
            }

            if (!removed && existing == null)
            {
                return false;
            }

            if (existing != null)
            {
                bool needsReturnOrDrop = existing.IsActiveWorkPhase || existing.TrackedLootCount > 0;
                if (speak && needsReturnOrDrop && !bot.Removed && !bot.IsDead)
                {
                    bot.Speak(
                        Localization.Get("improvedbots.loot.chat.unassigned", "Finishing loot drop-off, then resuming normal duties."),
                        identifier: "improvedbots.loot.unassigned".ToIdentifier(),
                        minDurationBetweenSimilar: 2f);
                }

                existing.BeginDrainOnUnassign();
            }

            BroadcastLootersIfServer();
            RosterChanged?.Invoke();
            return true;
        }
    }

    public static void OnBotDiedOrRemoved(Character? bot)
    {
        if (bot == null) { return; }

        string? crewKey = GetCrewKey(bot);
        bool rosterRemoved = !string.IsNullOrEmpty(crewKey) && Roster.Unassign(crewKey);

        LootObjective? existing;
        lock (StateLock)
        {
            ObjectivesByBotId.TryGetValue(bot.ID, out existing);
        }

        if (existing != null)
        {
            existing.CancelImmediately();
        }
        else
        {
            Reservations.ReleaseAllForBot(bot.ID);
        }

        if (rosterRemoved)
        {
            BroadcastLootersIfServer();
            RosterChanged?.Invoke();
        }
    }

    public static void OnCharacterInfoRemoved(CharacterInfo? info)
    {
        if (info == null) { return; }
        string? crewKey = GetCrewKey(info);
        if (string.IsNullOrEmpty(crewKey)) { return; }

        bool rosterRemoved = Roster.Unassign(crewKey);

        Character? liveBot = null;
        lock (StateLock)
        {
            foreach (var obj in ObjectivesByBotId.Values)
            {
                if (obj.character?.Info != null && GetCrewKey(obj.character.Info) == crewKey)
                {
                    liveBot = obj.character;
                    break;
                }
            }
        }

        if (liveBot != null)
        {
            OnBotDiedOrRemoved(liveBot);
            return;
        }

        if (rosterRemoved)
        {
            BroadcastLootersIfServer();
            RosterChanged?.Invoke();
        }
    }

    internal static void OnObjectiveFinished(Character? bot)
    {
        if (bot == null) { return; }
        lock (StateLock)
        {
            ObjectivesByBotId.Remove(bot.ID);
        }
        Reservations.ReleaseAllForBot(bot.ID);
    }

    private static void OnTagRequested(Entity entity, Character? issuer, bool tag, bool includeStack)
    {
        if (!LootSettings.Enabled) { return; }
        LootCoordinator.SetEntityTagged(entity, issuer, tag, includeStack);
    }

    private static void OnLooterToggleRequested(Character bot, Character? issuer, bool assign)
    {
        if (!LootSettings.Enabled) { return; }
        SetLooter(bot, issuer, assign);
    }

    private static void OnClientRosterSynced()
    {
        RosterChanged?.Invoke();
    }

    private static void OnTaggedItemsChanged()
    {
        if (!UpdateScheduler.IsScopeActive(TaskScope.InRound | TaskScope.Authority)) { return; }
        if (TaggedLootRegistry.Count > 0)
        {
            WakeIdleLooters();
        }
    }

    private static void WakeIdleLooters()
    {
        List<LootObjective> objectives;
        lock (StateLock)
        {
            if (ObjectivesByBotId.Count == 0) { return; }
            objectives = ObjectivesByBotId.Values.ToList();
        }

        for (int i = 0; i < objectives.Count; i++)
        {
            var obj = objectives[i];
            obj.OnTaggedLootChanged();
            if (obj.Phase == LootPhase.Idle && !obj.DrainingOnUnassign)
            {
                obj.WakeUpForTaggedLoot();
            }
        }
    }

    private static void OnTick(float deltaTime)
    {
        if (!LootSettings.Enabled) { return; }

        double now = Timing.TotalTimeUnpaused;
        Reservations.PruneExpired(now);

        if (TaggedLootRegistry.Count > 0)
        {
            var allowedSubs = LootHelpers.GetPlayerAllowedSubmarines(null);
            if (TaggedLootRegistry.PruneInvalid(allowedSubs))
            {
                BroadcastTaggedItemsIfServer();
            }
        }

        if (Roster.Count == 0)
        {
            return;
        }

        // Ensure every living assigned looter has a live objective and wakes up when tagged loot enters range.
        var chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            var bot = chars[i];
            if (!IsEligibleLooter(bot) || bot.IsPlayer || bot.AIController is not HumanAIController hai)
            {
                continue;
            }

            string? crewKey = GetCrewKey(bot);
            if (string.IsNullOrEmpty(crewKey) || !Roster.Contains(crewKey)) { continue; }

            LootObjective? obj;
            lock (StateLock)
            {
                ObjectivesByBotId.TryGetValue(bot.ID, out obj);
            }

            if (obj == null || obj.Phase == LootPhase.Completed || obj.Abandon)
            {
                Submarine? homeSub = BotLootAndReturnHelpers.ResolveHomeSub(bot, out _);
                obj = new LootObjective(bot, null, homeSub, hai.ObjectiveManager);
                lock (StateLock)
                {
                    ObjectivesByBotId[bot.ID] = obj;
                }
                hai.ObjectiveManager.AddObjective(obj);
            }
            else if (!hai.ObjectiveManager.Objectives.Contains(obj))
            {
                hai.ObjectiveManager.AddObjective(obj);
            }

            if (obj.Phase == LootPhase.Idle && !obj.DrainingOnUnassign && obj.CanWakeFromIdle && TaggedLootRegistry.Count > 0)
            {
                Submarine? homeSub = BotLootAndReturnHelpers.ResolveHomeSub(bot, out var allowedSubs);
                if (homeSub != null && LootHelpers.HasAnyTaggedLootInRange(bot, allowedSubs, homeSub))
                {
                    obj.WakeUpForTaggedLoot();
                }
            }
        }
    }

    private static void OnRoundStarted(GameSession _) => ClearAll();

    private static void OnRoundEnded(GameSession _)
    {
        ClearAll();
        LootNetworking.ResetClientSession();
    }

    public static void ClearAll()
    {
        List<LootObjective> toCancel;
        lock (StateLock)
        {
            toCancel = ObjectivesByBotId.Values.ToList();
            ObjectivesByBotId.Clear();
            TrackedLootItemIds.Clear();
        }

        for (int i = 0; i < toCancel.Count; i++)
        {
            toCancel[i].Abandon = true;
        }

        bool hadRoster = Roster.Count > 0;
        Roster.Clear();
        Reservations.Clear();
        TaggedLootRegistry.Clear();

        if (hadRoster)
        {
            RosterChanged?.Invoke();
        }
    }

    private static void BroadcastTaggedItemsIfServer()
    {
#if SERVER
        LootNetworking.BroadcastTaggedItems(TaggedLootRegistry.GetSnapshot());
#endif
    }

    private static void BroadcastLootersIfServer()
    {
#if SERVER
        LootNetworking.BroadcastLooters(Roster.GetSnapshot());
#endif
    }
}
