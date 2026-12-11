using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ImprovedBots.Core.LootCorpses;
using ImprovedBots.Core.MineResources;
using ImprovedBots.Loadout;
using ImprovedBots.Loot;
using ImprovedBots.LootCorpses;
using ImprovedBots.Scheduling;
using Barotrauma;

namespace ImprovedBots.MineResources;

/// <summary>
/// Coordinates active Mine Resources missions, resource reservations, tracked mined item IDs,
/// command/recall dispatch, and lifecycle cleanup.
/// </summary>
public static class MineResourcesCoordinator
{
    public static readonly ResourceReservationManager Reservations = new();

    private static readonly object StateLock = new();
    private static readonly Dictionary<ushort, MineResourcesObjective> ActiveMissions = new();
    private static readonly HashSet<ushort> ActiveBotIds = new();
    private static readonly HashSet<ushort> TrackedMinedItemIds = new();
    private static bool _initialized;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        MineResourcesVanillaPatches.Apply();
        MineResourcesNetworking.CommandRequested += OnCommandRequested;
        Plugin.HookService.RegisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
    }

    public static void Dispose()
    {
        if (!_initialized) { return; }
        _initialized = false;

        MineResourcesNetworking.CommandRequested -= OnCommandRequested;
        try
        {
            Plugin.HookService.DeregisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
        }
        catch
        {
            // Ignore during shutdown.
        }

        MineResourcesVanillaPatches.Remove();
        ClearAll();
    }

    public static bool IsBotMining(Character? bot)
    {
        if (bot == null || bot.Removed) { return false; }

#if CLIENT
        if (!GameMain.IsSingleplayer)
        {
            return MineResourcesNetworking.IsClientBotMining(bot.ID);
        }
#endif

        lock (StateLock)
        {
            return ActiveBotIds.Contains(bot.ID);
        }
    }

    public static bool IsBotMiningOutside(Character? bot)
    {
        if (bot == null || bot.Removed) { return false; }

        lock (StateLock)
        {
            return ActiveMissions.TryGetValue(bot.ID, out var objective) && objective.IsOutsideMiningPhase;
        }
    }

    public static bool IsTrackedMinedItem(ushort itemId)
    {
        lock (StateLock)
        {
            return TrackedMinedItemIds.Contains(itemId);
        }
    }

    public static void RegisterTrackedMinedItem(ushort itemId)
    {
        lock (StateLock)
        {
            TrackedMinedItemIds.Add(itemId);
        }
    }

    public static IReadOnlyCollection<ushort> GetActiveBotIdsSnapshot()
    {
        lock (StateLock)
        {
            return ActiveBotIds.ToArray();
        }
    }

#if DEBUG
    internal static MineResourcesObjective? GetActiveObjective(Character bot)
    {
        if (bot == null) { return null; }
        lock (StateLock)
        {
            return ActiveMissions.TryGetValue(bot.ID, out var obj) ? obj : null;
        }
    }
#endif

    private static void OnCommandRequested(Character bot, Character? issuer, bool cancel)
    {
        StartOrToggle(bot, issuer, cancel);
    }

    public static void StartOrToggle(Character bot, Character? issuer, bool forceCancel = false)
    {
        if (!UpdateScheduler.IsScopeActive(TaskScope.InRound | TaskScope.Authority)) { return; }
        if (bot == null || bot.Removed || bot.IsDead || !bot.IsBot || bot.IsPlayer) { return; }
        if (bot.AIController is not HumanAIController hai) { return; }

        MineResourcesObjective? existing;
        lock (StateLock)
        {
            ActiveMissions.TryGetValue(bot.ID, out existing);
        }

        if (existing != null)
        {
            existing.Recall();
            BroadcastStateIfServer();
            return;
        }

        if (forceCancel || !MineResourcesSettings.Enabled) { return; }

        // If this bot is currently looting corpses, cancel that excursion cleanly before starting mining.
        if (LootCorpsesCoordinator.IsBotLooting(bot))
        {
            LootCorpsesCoordinator.StartOrToggle(bot, issuer: null, forceCancel: true);
        }

        if (issuer != null && !issuer.Removed && !issuer.IsDead)
        {
            string orderMsg = Localization.GetFormatted(
                "improvedbots.mineresources.chat.order",
                ("[bot]", bot.Name)).Value;
            if (string.IsNullOrEmpty(orderMsg))
            {
                orderMsg = $"{bot.Name}, go mine nearby resources!";
            }
            issuer.Speak(orderMsg, identifier: "improvedbots.mineresources.order".ToIdentifier(), minDurationBetweenSimilar: 5f);
        }

        Submarine? homeSub = LootCorpsesHelpers.ResolveHomeSub(bot, out var allowedSubs);
        float rangeMeters = MineResourcesSettings.RangeMeters;
        float rangeDisplay = MineResourcesSettings.RangeDisplayUnits;
        bool includePlants = MineResourcesSettings.IncludePlants;

        if (homeSub == null)
        {
            SpeakNoResources(bot, rangeMeters);
            return;
        }

        double now = Timing.TotalTimeUnpaused;
        Reservations.PruneExpired(now);
        LoadoutCoordinator.Reservations.PruneExpired(now);

        var bounds = LootCorpsesHelpers.GetSubWorldBounds(homeSub);
        var snapshots = MineResourcesHelpers.GatherResourceSnapshots(bot, includePlants, out var itemById);

        // Check whether any resources exist in range regardless of cutter availability.
        var anyInRange = new List<ResourceCandidateSnapshot>();
        for (int i = 0; i < snapshots.Count; i++)
        {
            var s = snapshots[i];
            if (ResourceTargetSelector.IsEligible(
                    in s,
                    bounds,
                    rangeDisplay,
                    hasUsableCutter: true,
                    includePlants,
                    bot.ID,
                    Reservations,
                    skippedIds: null,
                    now))
            {
                anyInRange.Add(s);
            }
        }

        if (anyInRange.Count == 0)
        {
            SpeakNoResources(bot, rangeMeters);
            return;
        }

        // Pre-flight health check: refuse outside mining while already below the low-health safety cutoff.
        if (bot.HealthPercentage < LootCorpsesConfig.MinHealthAbortPercent)
        {
            bot.Speak(
                Localization.Get("improvedbots.mineresources.chat.toohurtstart", "I'm too hurt to go outside and mine!"),
                delay: 1f,
                identifier: "improvedbots.mineresources.toohurtstart".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
            return;
        }

        bool hasAnyCutterInInv = MineResourcesHelpers.FindPlasmaCutterInInventory(bot, requireFueled: false) != null;
        bool hasSubOxygen = bot.CurrentHull != null &&
                            MineResourcesHelpers.FindBestOxygenTankOnSub(bot, allowedSubs, now) != null;
        bool hasCutterAvailable = MineResourcesHelpers.HasUsablePlasmaCutter(bot) ||
                                  (hasAnyCutterInInv && hasSubOxygen) ||
                                  (bot.CurrentHull != null &&
                                   MineResourcesHelpers.FindBestAvailableCutterOnSub(bot, allowedSubs, now) != null);

        var eligible = new List<ResourceCandidateSnapshot>();
        var eligibleItems = new List<Item>();
        for (int i = 0; i < anyInRange.Count; i++)
        {
            var s = anyInRange[i];
            if (s.RequiresPlasmaCutter && !hasCutterAvailable)
            {
                continue;
            }
            eligible.Add(s);
            if (itemById.TryGetValue(s.ItemId, out var item))
            {
                eligibleItems.Add(item);
            }
        }

        if (eligible.Count == 0)
        {
            bot.Speak(
                Localization.Get("improvedbots.mineresources.chat.nocutter", "I need a fueled plasma cutter to mine those ores."),
                delay: 1f,
                identifier: "improvedbots.mineresources.nocutter".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
            return;
        }

        if (!MineResourcesHelpers.HasAnySpaceForItems(bot, eligibleItems))
        {
            bot.Speak(
                Localization.Get("improvedbots.mineresources.chat.inventoryfullstart", "My inventory is full, can't go mining."),
                delay: 1f,
                identifier: "improvedbots.mineresources.inventoryfullstart".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
            return;
        }

        bool grabbingScooter = MineResourcesHelpers.FindScooterToGrabForMining(bot, homeSub, allowedSubs, now) != null;
        string startMessage = grabbingScooter
            ? Localization.Get("improvedbots.mineresources.chat.startingscooter", "Heading out to mine nearby resources, grabbing a scooter.")
            : Localization.Get("improvedbots.mineresources.chat.starting", "Heading out to mine nearby resources.");
        bot.Speak(
            startMessage,
            delay: 1f,
            identifier: "improvedbots.mineresources.starting".ToIdentifier(),
            minDurationBetweenSimilar: 5f);

        if (LootCoordinator.IsLooter(bot))
        {
            LootCoordinator.SetLooter(bot, null, assign: false, speak: false);
        }

        bool needsCutter = eligible.Any(static e => e.RequiresPlasmaCutter);
        var objective = new MineResourcesObjective(bot, issuer, homeSub, hai.ObjectiveManager, needsCutter);
        lock (StateLock)
        {
            ActiveMissions[bot.ID] = objective;
            ActiveBotIds.Add(bot.ID);
        }

        hai.ObjectiveManager.AddObjective(objective);
        BroadcastStateIfServer();
    }

    public static void OnNewVanillaOrderIssued(Character bot, Order order)
    {
        if (bot == null || order == null) { return; }

        // Away Team silently rewrites Follow/Hold under the miner; do not cancel the mission.
        if (AwayTeam.AwayTeamOrders.IsIssuingInternalOrder)
        {
            return;
        }

        if (order.IsDismissal && order.Option != Identifier.Empty)
        {
            return;
        }

        CancelMission(bot);
    }

    public static void OnBotDiedOrRemoved(Character bot)
    {
        if (bot == null) { return; }
        CancelMission(bot);
    }

    public static void OnCharacterInfoRemoved(int charKey)
    {
        Character? matchingBot = null;
        lock (StateLock)
        {
            foreach (var obj in ActiveMissions.Values)
            {
                if (obj.character?.Info != null &&
                    LoadoutAssignments.GetCharacterKey(obj.character.Info) == charKey)
                {
                    matchingBot = obj.character;
                    break;
                }
            }
        }

        if (matchingBot != null)
        {
            CancelMission(matchingBot);
        }
    }

    public static void OnMissionFinished(Character bot, IReadOnlyCollection<ushort> missionItemIds)
    {
        bool removed = false;
        lock (StateLock)
        {
            if (bot != null)
            {
                removed = ActiveMissions.Remove(bot.ID);
                ActiveBotIds.Remove(bot.ID);
            }

            foreach (ushort id in missionItemIds)
            {
                TrackedMinedItemIds.Remove(id);
            }
        }

        if (removed)
        {
            BroadcastStateIfServer();
        }
    }

    private static void CancelMission(Character bot)
    {
        MineResourcesObjective? existing;
        lock (StateLock)
        {
            ActiveMissions.TryGetValue(bot.ID, out existing);
        }

        if (existing != null)
        {
            existing.CancelImmediately();
        }
        else
        {
            Reservations.ReleaseAllForBot(bot.ID);
        }
    }

    private static void OnRoundEnded(GameSession _)
    {
        ClearAll();
        MineResourcesNetworking.ResetClientSession();
    }

    private static void ClearAll()
    {
        lock (StateLock)
        {
            ActiveMissions.Clear();
            ActiveBotIds.Clear();
            TrackedMinedItemIds.Clear();
        }
        Reservations.Clear();
    }

    private static void SpeakNoResources(Character bot, float rangeMeters)
    {
        string msg = Localization.GetFormatted(
            "improvedbots.mineresources.chat.noresources",
            ("[range]", ((int)MathF.Round(rangeMeters)).ToString(CultureInfo.InvariantCulture))).Value;
        if (string.IsNullOrEmpty(msg))
        {
            msg = $"No resources to mine within {(int)MathF.Round(rangeMeters)} m of the sub.";
        }
        bot.Speak(msg, delay: 1f, identifier: "improvedbots.mineresources.noresources".ToIdentifier(), minDurationBetweenSimilar: 5f);
    }

    private static void BroadcastStateIfServer()
    {
#if SERVER
        MineResourcesNetworking.BroadcastActiveBots(GetActiveBotIdsSnapshot());
#endif
    }
}
