using System;
using System.Collections.Generic;
using System.Linq;
using ImprovedBots.AwayTeam;
using ImprovedBots.Core.AutoBuild;
using ImprovedBots.Core.Settings;
using ImprovedBots.Loot;
using ImprovedBots.Loadout;
using ImprovedBots.Scheduling;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace ImprovedBots.AutoBuild;

/// <summary>
/// Orchestrates Auto-build scanning (<c>autobuild.scan</c>, 2 s), turret threat caching
/// (<c>autobuild.threat</c>, 0.5 s), machine/item reservations, live cancellation,
/// orphaned fabricator output collection, and cross-feature coordination with Loadout.
/// </summary>
public static class AutoBuildCoordinator
{
    public const string ScanTaskId = "autobuild.scan";
    public const string ThreatTaskId = "autobuild.threat";
    public const float ScanIntervalSeconds = 2f;
    public const float ThreatIntervalSeconds = 0.5f;
    public const double PostFabricationSpawnGraceSeconds = 2.0;
    public const double UnreachableBackoffSeconds = 15.0;

    public static readonly MachineReservationManager Reservations = new();
    public static readonly QualityRetryTracker RetryTracker = new();

    private static readonly object JobsLock = new();
    private static readonly Dictionary<Guid, AutoBuildJob> ActiveJobs = new();
    private static readonly Dictionary<(ushort BotId, ushort EntityId), double> UnreachableUntil = new();

    private static IDisposable? _scanHandle;
    private static ScheduledTask? _scanTask;
    private static IDisposable? _threatHandle;
    private static bool _initialized;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        AutoBuildVanillaPatches.Apply();

        _scanTask = new ScheduledTask
        {
            Id = ScanTaskId,
            Interval = ScanIntervalSeconds,
            Scope = TaskScope.InRound | TaskScope.Authority,
            Run = _ => OnScan()
        };
        _scanHandle = UpdateScheduler.Register(_scanTask);

        _threatHandle = UpdateScheduler.Register(new ScheduledTask
        {
            Id = ThreatTaskId,
            Interval = ThreatIntervalSeconds,
            Scope = TaskScope.InRound | TaskScope.Authority,
            Run = _ => OnThreatScan()
        });

        AutoBuildNetworking.AuthorityConfigChanged += OnAuthorityConfigChanged;
        AutoBuildRegistry.ConfigChanged += OnAuthorityConfigChanged;
        Plugin.HookService.RegisterHook<PluginRoundStartedDelegate>(OnRoundStarted);
        Plugin.HookService.RegisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
    }

    public static void Dispose()
    {
        if (!_initialized) { return; }
        _initialized = false;

        _scanHandle?.Dispose();
        _scanHandle = null;
        _scanTask = null;
        _threatHandle?.Dispose();
        _threatHandle = null;

        AutoBuildNetworking.AuthorityConfigChanged -= OnAuthorityConfigChanged;
        AutoBuildRegistry.ConfigChanged -= OnAuthorityConfigChanged;

        try
        {
            Plugin.HookService.DeregisterHook<PluginRoundStartedDelegate>(OnRoundStarted);
            Plugin.HookService.DeregisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
        }
        catch
        {
            // Ignore during shutdown.
        }

        ClearAllRuntimeState();
        AutoBuildVanillaPatches.Remove();
        AutoBuildHelpers.ClearCaches();
    }

    public static bool IsItemReservedByOther(ushort itemId, ushort requesterBotId, double nowSeconds) =>
        Reservations.IsItemReservedByOther(itemId, requesterBotId, nowSeconds);

    public static bool IsContainerReserved(ushort containerItemId, double nowSeconds) =>
        Reservations.IsMachineReserved(containerItemId, nowSeconds);

    public static void MarkEntityUnreachableForBot(ushort botId, ushort entityId, double nowSeconds)
    {
        lock (JobsLock)
        {
            UnreachableUntil[(botId, entityId)] = nowSeconds + UnreachableBackoffSeconds;
        }
    }

    public static bool IsEntityUnreachableForBot(ushort botId, ushort entityId, double nowSeconds)
    {
        lock (JobsLock)
        {
            var key = (botId, entityId);
            if (!UnreachableUntil.TryGetValue(key, out double until))
            {
                return false;
            }
            if (nowSeconds >= until)
            {
                UnreachableUntil.Remove(key);
                return false;
            }
            return true;
        }
    }

    public static AutoBuildJob? GetJob(Guid jobId)
    {
        lock (JobsLock)
        {
            return ActiveJobs.TryGetValue(jobId, out var job) ? job : null;
        }
    }

    public static AutoBuildJob? GetJobForBot(ushort botId)
    {
        lock (JobsLock)
        {
            foreach (var job in ActiveJobs.Values)
            {
                if (job.AssignedBotId == botId &&
                    job.Phase is not (AutoBuildJobPhase.Completed or AutoBuildJobPhase.Cancelled))
                {
                    return job;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// True while this bot is assigned to an in-flight Auto-build job (authority / singleplayer).
    /// </summary>
    public static bool IsBotBuilding(Character? bot)
    {
        if (bot == null || bot.Removed || bot.IsDead) { return false; }
        return GetJobForBot(bot.ID) != null;
    }

    /// <summary>
    /// Cancels (or detaches) the Auto-build job currently assigned to <paramref name="bot"/>.
    /// Unstarted jobs are cancelled; jobs already fabricating leave the machine running for collection.
    /// </summary>
    public static void CancelJobForBot(Character? bot)
    {
        if (bot == null || bot.Removed) { return; }
        if (!UpdateScheduler.IsScopeActive(TaskScope.InRound | TaskScope.Authority)) { return; }

        var job = GetJobForBot(bot.ID);
        if (job == null) { return; }

        Guid jobId = job.Id;
        DetachBotFromJob(jobId, abortIfUnstarted: true);

        if (bot.AIController is HumanAIController hai)
        {
            var obj = hai.ObjectiveManager.Objectives.OfType<AutoBuildObjective>().FirstOrDefault();
            if (obj != null && (obj.ActiveJobId == null || obj.ActiveJobId == jobId))
            {
                obj.ClearJob();
            }
        }
    }

    public static void HookFabricatorOutput(Fabricator fab, AutoBuildJob job)
    {
        if (fab == null || job == null) { return; }
        UnhookFabricatorOutput(job);

        Action<Item, Character> handler = (spawnedItem, _) =>
        {
            if (spawnedItem == null || spawnedItem.Removed) { return; }
            if (!string.Equals(spawnedItem.Prefab.Identifier.Value, job.PrefabId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            lock (JobsLock)
            {
                if (!job.ProducedItemIds.Contains(spawnedItem.ID))
                {
                    job.ProducedItemIds.Add(spawnedItem.ID);
                }
            }
            Reservations.TryReserveItem(spawnedItem.ID, job.Id, job.AssignedBotId, Timing.TotalTimeUnpaused);
            UpdateScheduler.Wake(ScanTaskId);
        };

        job.HookedFabricator = fab;
        job.OnItemFabricatedHandler = handler;
        fab.OnItemFabricated += handler;
    }

    public static void UnhookFabricatorOutput(AutoBuildJob job)
    {
        if (job == null) { return; }
        if (job.HookedFabricator != null && job.OnItemFabricatedHandler != null)
        {
            job.HookedFabricator.OnItemFabricated -= job.OnItemFabricatedHandler;
        }
        job.HookedFabricator = null;
        job.OnItemFabricatedHandler = null;
    }

    public static void CompleteJob(Guid jobId)
    {
        AutoBuildJob? job;
        lock (JobsLock)
        {
            if (!ActiveJobs.Remove(jobId, out job)) { return; }
        }

        job.Phase = AutoBuildJobPhase.Completed;
        UnhookFabricatorOutput(job);
        Reservations.ReleaseJob(jobId);
        UpdateScheduler.Wake(ScanTaskId);
    }

    public static void CancelJob(Guid jobId, bool cancelFabricatorIfActive)
    {
        AutoBuildJob? job;
        lock (JobsLock)
        {
            if (!ActiveJobs.Remove(jobId, out job)) { return; }
        }

        job.Phase = AutoBuildJobPhase.Cancelled;
        UnhookFabricatorOutput(job);

        if (cancelFabricatorIfActive &&
            Entity.FindEntityByID(job.MachineItemId) is Item machineItem &&
            !machineItem.Removed &&
            machineItem.GetComponent<Fabricator>() is { IsActive: true } fab)
        {
            var fabRecipe = FabricatorAccess.GetFabricatedItem(fab);
            if (fabRecipe == null || fabRecipe.RecipeHash == job.RecipeHash)
            {
                FabricatorAccess.CancelFabricating(fab);
            }
        }

        if (job.AssignedBotId.HasValue &&
            Entity.FindEntityByID(job.AssignedBotId.Value) is Character bot &&
            !bot.Removed &&
            bot.AIController is HumanAIController hai)
        {
            var obj = hai.ObjectiveManager.Objectives.OfType<AutoBuildObjective>().FirstOrDefault();
            if (obj != null && obj.ActiveJobId == jobId)
            {
                obj.ClearJob();
            }
        }

        Reservations.ReleaseJob(jobId);
    }

    public static void DetachBotFromJob(Guid jobId, bool abortIfUnstarted)
    {
        AutoBuildJob? job = GetJob(jobId);
        if (job == null) { return; }

        if (abortIfUnstarted && !job.FabricationStarted)
        {
            CancelJob(jobId, cancelFabricatorIfActive: false);
            return;
        }

        job.AssignedBotId = null;
        Reservations.RefreshJob(jobId, botId: null, Timing.TotalTimeUnpaused);
    }

    public static void OnBotDiedOrRemoved(Character? bot)
    {
        if (bot == null) { return; }

        List<AutoBuildJob> botJobs;
        lock (JobsLock)
        {
            botJobs = ActiveJobs.Values.Where(j => j.AssignedBotId == bot.ID).ToList();
        }

        foreach (var job in botJobs)
        {
            if (job.FabricationStarted &&
                job.Phase is AutoBuildJobPhase.WaitingForFabricator or AutoBuildJobPhase.CollectingOutput or AutoBuildJobPhase.StoringOutput)
            {
                // Leave fabricator running; another on-sub bot will collect when ready.
                job.AssignedBotId = null;
                Reservations.RefreshJob(job.Id, botId: null, Timing.TotalTimeUnpaused);
            }
            else
            {
                CancelJob(job.Id, cancelFabricatorIfActive: false);
            }
        }

        if (bot.AIController is HumanAIController hai)
        {
            var obj = hai.ObjectiveManager.Objectives.OfType<AutoBuildObjective>().FirstOrDefault();
            obj?.ClearJob();
        }
    }

    public static void OnCharacterInfoRemoved(int charInfoKey)
    {
        var chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (c?.Info != null && c.Info.GetIdentifierUsingOriginalName() == charInfoKey)
            {
                OnBotDiedOrRemoved(c);
            }
        }
    }

    private static void OnAuthorityConfigChanged()
    {
        RetryTracker.ClearAll();
        lock (JobsLock)
        {
            UnreachableUntil.Clear();
        }
        UpdateScheduler.Wake(ScanTaskId);
    }

    private static void OnRoundStarted(GameSession _)
    {
        ClearAllRuntimeState();
        ItemIndex.Rebuild();
        UpdateScheduler.Wake(ScanTaskId);
    }

    private static void OnRoundEnded(GameSession _)
    {
        ClearAllRuntimeState();
    }

    private static void ClearAllRuntimeState()
    {
        List<AutoBuildJob> allJobs;
        lock (JobsLock)
        {
            allJobs = ActiveJobs.Values.ToList();
            ActiveJobs.Clear();
            UnreachableUntil.Clear();
        }

        for (int i = 0; i < allJobs.Count; i++)
        {
            UnhookFabricatorOutput(allJobs[i]);
        }

        Reservations.Clear();
        RetryTracker.ClearAll();
        AutoBuildHelpers.ClearCaches();
        AutoBuildNetworking.ResetClientSession();
    }

    private static void OnThreatScan()
    {
        var allowedSubs = AutoBuildHelpers.GetAllowedSubmarines();
        bool changed = AutoBuildHelpers.RefreshTurretThreats(allowedSubs);
        if (!changed) { return; }

        // If any bot is currently preempting a turret that just became threatened, immediately re-sort objectives.
        var chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (c == null || c.Removed || !c.IsBot || c.IsDead) { continue; }
            if (c.AIController is HumanAIController hai &&
                hai.ObjectiveManager.CurrentObjective is AutoBuildObjective)
            {
                hai.ObjectiveManager.SortObjectives();
            }
        }
    }

    public static void OnScan()
    {
        if (!UpdateScheduler.IsScopeActive(TaskScope.InRound | TaskScope.Authority)) { return; }

        double now = Timing.TotalTimeUnpaused;
        double minRebuildAge = _scanTask != null ? Math.Min(1.5, _scanTask.Interval * 0.75) : 1.5;
        if (ItemIndex.Version == 0 || now - ItemIndex.LastRebuildTime > minRebuildAge)
        {
            ItemIndex.Rebuild();
        }

        Reservations.PruneExpired(now);

        var allowedSubs = AutoBuildHelpers.GetAllowedSubmarines();
        var machineSubs = AutoBuildHelpers.GetMachineSubmarines(allowedSubs);
        var config = AutoBuildRegistry.GetConfig();
        bool enemiesAboard = AutoBuildHelpers.AnyEnemiesAboard;
        bool enabled = FeatureGateRules.IsAutoBuildDispatchEnabled(AutoBuildSettings.Enabled, config.Enabled);

        ValidateActiveJobs(allowedSubs, machineSubs, enabled, enemiesAboard, now);

        if (!AutoBuildSettings.Enabled)
        {
            return;
        }

        var fabricators = AutoBuildHelpers.FindOnboardFabricators(allowedSubs, machineSubs);
        var deconstructors = AutoBuildHelpers.FindOnboardNormalDeconstructors(allowedSubs, machineSubs);

        var onSubBots = new List<Character>();
        var chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (AutoBuildHelpers.IsSubmarineBotEligible(c, machineSubs) &&
                !LootCoordinator.IsBotActivelyLooting(c))
            {
                onSubBots.Add(c);
            }
        }

        var machineSnapshots = new List<MachineSnapshot>(fabricators.Count + deconstructors.Count);
        for (int i = 0; i < fabricators.Count; i++)
        {
            var fab = fabricators[i];
            bool free = !fab.IsActive &&
                        !AutoBuildHelpers.IsSelectedByPlayer(fab.Item) &&
                        !Reservations.IsMachineReserved(fab.Item.ID, now);
            machineSnapshots.Add(new MachineSnapshot(fab.Item.ID, free, IsDeconstructor: false));
        }
        for (int i = 0; i < deconstructors.Count; i++)
        {
            var decon = deconstructors[i];
            bool free = !decon.IsActive &&
                        !AutoBuildHelpers.IsSelectedByPlayer(decon.Item) &&
                        !Reservations.IsMachineReserved(decon.Item.ID, now);
            machineSnapshots.Add(new MachineSnapshot(decon.Item.ID, free, IsDeconstructor: true));
        }

        List<AutoBuildJob> liveJobs;
        lock (JobsLock)
        {
            liveJobs = ActiveJobs.Values.ToList();
        }

        var activeJobSnapshots = liveJobs.Select(j => new ActiveJobSnapshot(
            j.Id,
            j.Kind,
            j.PrefabId,
            j.MachineItemId,
            j.AssignedBotId,
            j.TargetOldItemId,
            j.TargetDeconstructItemId,
            j.BatchOutputAmount,
            j.FabricationStarted,
            j.Phase is AutoBuildJobPhase.CollectingOutput or AutoBuildJobPhase.StoringOutput or AutoBuildJobPhase.DeconstructingItem or AutoBuildJobPhase.WaitingForDeconstructor ||
            j.ProducedItemIds.Count > 0,
            j.RecipeHash)).ToList();

        var entryInputs = new List<EntryEvaluationInput>(config.Entries.Count);
        for (int i = 0; i < config.Entries.Count; i++)
        {
            entryInputs.Add(BuildEntryEvaluationInput(
                config.Entries[i],
                allowedSubs,
                fabricators,
                deconstructors,
                onSubBots,
                now));
        }

        var plan = AutoBuildPlanner.Evaluate(new AutoBuildPlanInput
        {
            Config = config,
            EnemiesAboard = enemiesAboard,
            NowSeconds = now,
            Entries = entryInputs,
            Machines = machineSnapshots,
            ActiveJobs = activeJobSnapshots,
            RetryTracker = RetryTracker
        });

        for (int i = 0; i < plan.JobIdsToCancel.Count; i++)
        {
            CancelJob(plan.JobIdsToCancel[i], cancelFabricatorIfActive: true);
        }

        if (config.Enabled && !enemiesAboard)
        {
            for (int i = 0; i < plan.Actions.Count; i++)
            {
                DispatchAction(plan.Actions[i], now);
            }
        }

        AutoBuildNetworking.PublishStatusSnapshots(plan.Statuses);
    }

    private static void ValidateActiveJobs(
        HashSet<Submarine> allowedSubs,
        HashSet<Submarine> machineSubs,
        bool enabled,
        bool enemiesAboard,
        double now)
    {
        List<AutoBuildJob> jobs;
        lock (JobsLock)
        {
            jobs = ActiveJobs.Values.ToList();
        }

        for (int i = 0; i < jobs.Count; i++)
        {
            var job = jobs[i];
            Reservations.RefreshJob(job.Id, job.AssignedBotId, now);

            var machineItem = Entity.FindEntityByID(job.MachineItemId) as Item;
            bool machineInvalid = machineItem == null || machineItem.Removed || machineItem.Condition <= 0f ||
                                  machineItem.Submarine == null || !machineSubs.Contains(machineItem.Submarine) ||
                                  machineItem.IsClaimedByBallastFlora;

            if (!job.FabricationStarted &&
                job.Phase != AutoBuildJobPhase.WaitingForDeconstructor &&
                (!enabled || enemiesAboard || machineInvalid || AutoBuildHelpers.IsSelectedByPlayer(machineItem!)))
            {
                CancelJob(job.Id, cancelFabricatorIfActive: false);
                continue;
            }

            if (job.FabricationStarted && machineInvalid && job.Phase == AutoBuildJobPhase.WaitingForFabricator)
            {
                CancelJob(job.Id, cancelFabricatorIfActive: false);
                continue;
            }

            if (job.Phase == AutoBuildJobPhase.WaitingForDeconstructor && machineInvalid)
            {
                CancelJob(job.Id, cancelFabricatorIfActive: false);
                continue;
            }

            // Reassign if assigned bot died, left sub/safe outpost, or became player-controlled.
            if (job.AssignedBotId.HasValue)
            {
                var assignedBot = Entity.FindEntityByID(job.AssignedBotId.Value) as Character;
                if (!AutoBuildHelpers.IsSubmarineBotEligible(assignedBot, machineSubs))
                {
                    if (job.FabricationStarted || job.Phase == AutoBuildJobPhase.WaitingForDeconstructor)
                    {
                        job.AssignedBotId = null;
                    }
                    else
                    {
                        CancelJob(job.Id, cancelFabricatorIfActive: false);
                        continue;
                    }
                }
            }

            if (job.Phase == AutoBuildJobPhase.WaitingForFabricator && machineItem != null)
            {
                var fab = machineItem.GetComponent<Fabricator>();
                if (fab == null)
                {
                    CancelJob(job.Id, cancelFabricatorIfActive: false);
                    continue;
                }

                bool hasProduced;
                lock (JobsLock)
                {
                    hasProduced = job.ProducedItemIds.Count > 0;
                }

                if (hasProduced)
                {
                    job.Phase = AutoBuildJobPhase.CollectingOutput;
                }
                else if (!fab.IsActive)
                {
                    job.FabricationFinishedAt ??= now;
                    if (now - job.FabricationFinishedAt.Value >= PostFabricationSpawnGraceSeconds)
                    {
                        // Fallback scan of OutputContainer in case item spawned without OnItemFabricated.
                        foreach (var outItem in fab.OutputContainer.Inventory.AllItemsMod)
                        {
                            if (outItem != null && !outItem.Removed &&
                                string.Equals(outItem.Prefab.Identifier.Value, job.PrefabId, StringComparison.OrdinalIgnoreCase))
                            {
                                lock (JobsLock)
                                {
                                    if (!job.ProducedItemIds.Contains(outItem.ID))
                                    {
                                        job.ProducedItemIds.Add(outItem.ID);
                                    }
                                }
                                Reservations.TryReserveItem(outItem.ID, job.Id, job.AssignedBotId, now);
                            }
                        }

                        bool anyFound;
                        lock (JobsLock) { anyFound = job.ProducedItemIds.Count > 0; }
                        if (anyFound)
                        {
                            job.Phase = AutoBuildJobPhase.CollectingOutput;
                        }
                        else
                        {
                            CancelJob(job.Id, cancelFabricatorIfActive: false);
                            continue;
                        }
                    }
                }
            }

            if (job.Phase == AutoBuildJobPhase.CollectingOutput && !job.AssignedBotId.HasValue)
            {
                TryAssignCollectorBot(job, machineSubs, now);
            }
        }
    }

    private static void TryAssignCollectorBot(AutoBuildJob job, HashSet<Submarine> machineSubs, double now)
    {
        Character? collector = null;
        if (job.PreferredCollectorBotId.HasValue &&
            Entity.FindEntityByID(job.PreferredCollectorBotId.Value) is Character preferred &&
            AutoBuildHelpers.IsSubmarineBotEligible(preferred, machineSubs) &&
            !LootCoordinator.IsBotActivelyLooting(preferred) &&
            !IsBotBusyForAutoBuild(preferred, out _))
        {
            collector = preferred;
        }

        if (collector == null)
        {
            var chars = Character.CharacterList;
            for (int i = 0; i < chars.Count; i++)
            {
                var c = chars[i];
                if (AutoBuildHelpers.IsSubmarineBotEligible(c, machineSubs) &&
                    !LootCoordinator.IsBotActivelyLooting(c) &&
                    !IsBotBusyForAutoBuild(c, out _))
                {
                    collector = c;
                    break;
                }
            }
        }

        if (collector?.AIController is HumanAIController hai)
        {
            job.AssignedBotId = collector.ID;
            Reservations.RefreshJob(job.Id, collector.ID, now);
            var obj = EnsureObjective(collector, hai);
            obj.SetJob(job.Id);
            hai.ObjectiveManager.SortObjectives();
        }
    }

    private static EntryEvaluationInput BuildEntryEvaluationInput(
        AutoBuildEntry entry,
        HashSet<Submarine> allowedSubs,
        List<Fabricator> fabricators,
        List<Deconstructor> deconstructors,
        List<Character> onSubBots,
        double now)
    {
        if (!ItemPrefab.Prefabs.TryGet(entry.PrefabId.ToIdentifier(), out var prefab))
        {
            return new EntryEvaluationInput { Entry = entry };
        }

        var caps = AutoBuildHelpers.GetPrefabCapabilities(prefab);
        var indexed = ItemIndex.FindByPrefab(prefab.Identifier);

        var storageItems = new List<StorageItemSnapshot>();
        for (int i = 0; i < indexed.Count; i++)
        {
            var item = indexed[i].Item;
            if (!AutoBuildHelpers.IsAllowedStorageItem(item, allowedSubs)) { continue; }

            bool isReserved = Reservations.IsItemReservedByAnyJob(item.ID, now) ||
                              LoadoutCoordinator.Reservations.IsReservedByOther(item.ID, 0, now);
            storageItems.Add(new StorageItemSnapshot(
                item.ID,
                item.Quality,
                item.ConditionPercentage,
                isReserved,
                AutoBuildHelpers.CanSafelyDeconstructItem(item)));
        }

        int equippedCount = entry.IncludeEquipped
            ? AutoBuildHelpers.CountEquippedByLivingCrew(prefab.Identifier, CharacterTeamType.Team1, now)
            : 0;

        // Find matching fabricators and recipe
        var candidateFabIds = new List<ushort>();
        FabricationRecipe? primaryRecipe = null;
        bool recipeLocked = false;
        Character? checker = onSubBots.FirstOrDefault();

        for (int i = 0; i < fabricators.Count; i++)
        {
            var fab = fabricators[i];
            if (checker != null && !fab.Item.HasAccess(checker)) { continue; }
            if (checker != null && IsEntityUnreachableForBot(checker.ID, fab.Item.ID, now)) { continue; }
            var recipe = AutoBuildHelpers.FindRecipeForFabricator(prefab, fab, checker, out bool locked, entry.RecipeHash);
            if (recipe != null)
            {
                candidateFabIds.Add(fab.Item.ID);
                primaryRecipe ??= recipe;
            }
            else if (locked)
            {
                recipeLocked = true;
            }
        }

        if (candidateFabIds.Count > 0)
        {
            recipeLocked = false;
        }

        var builderBots = new List<BuilderBotSnapshot>();
        var requirements = new List<RecipeRequirementSnapshot>();
        var ingredientPool = new List<IngredientCandidateSnapshot>();
        int batchAmount = caps.DefaultBatchAmount;

        if (primaryRecipe != null)
        {
            batchAmount = Math.Max(1, primaryRecipe.Amount);
            Fabricator? targetFab = fabricators.FirstOrDefault(f => candidateFabIds.Contains(f.Item.ID));

            Character? bestBuilderChar = null;
            BuilderBotSnapshot? bestBuilderSnap = null;
            for (int i = 0; i < onSubBots.Count; i++)
            {
                var bot = onSubBots[i];
                var dist = AutoBuildHelpers.ComputeQualityDistribution(primaryRecipe, bot);
                int outAmt = AutoBuildHelpers.EstimateFabricationOutputAmount(primaryRecipe, bot);
                float reqTime = targetFab != null
                    ? FabricatorAccess.GetRequiredTime(targetFab, primaryRecipe, bot)
                    : primaryRecipe.RequiredTime;
                bool busy = IsBotBusyForAutoBuild(bot, out _);
                int sig = AutoBuildHelpers.ComputeBotCapabilitySignature(bot, primaryRecipe);
                var snap = new BuilderBotSnapshot(
                    bot.ID,
                    bot.Info?.DisplayName ?? bot.Name,
                    dist,
                    outAmt,
                    reqTime,
                    busy,
                    sig);
                builderBots.Add(snap);

                if (!bestBuilderSnap.HasValue || QualityCalculator.CompareBuilderBots(snap, bestBuilderSnap.Value) < 0)
                {
                    bestBuilderSnap = snap;
                    bestBuilderChar = bot;
                }
            }

            var reqPrefabs = new Dictionary<Identifier, bool>();
            foreach (var req in primaryRecipe.RequiredItems)
            {
                var acceptable = req.ItemPrefabs.Select(p => p.Identifier.Value.ToLowerInvariant()).ToList();
                string label = req.ItemPrefabs.FirstOrDefault()?.Name.Value ?? acceptable.FirstOrDefault() ?? "?";
                if (req.MaxCondition < 1f)
                {
                    int maxPct = (int)Math.Round(req.MaxCondition * 100f);
                    label = $"{label} (≤{maxPct}%)";
                }
                requirements.Add(new RecipeRequirementSnapshot(
                    acceptable,
                    req.Amount,
                    req.MinCondition,
                    req.MaxCondition,
                    req.UseCondition,
                    label));

                bool allowsZero = req.MinCondition <= 0f;
                foreach (var p in req.ItemPrefabs)
                {
                    if (reqPrefabs.TryGetValue(p.Identifier, out bool existingAllowsZero))
                    {
                        reqPrefabs[p.Identifier] = existingAllowsZero || allowsZero;
                    }
                    else
                    {
                        reqPrefabs[p.Identifier] = allowsZero;
                    }
                }
            }

            Character? accessChecker = bestBuilderChar ?? checker;
            if (accessChecker != null)
            {
                var seenIds = new HashSet<ushort>();
                foreach (var (reqPrefabId, allowZeroCond) in reqPrefabs)
                {
                    var poolEntries = ItemIndex.FindByPrefab(reqPrefabId);
                    for (int pIdx = 0; pIdx < poolEntries.Count; pIdx++)
                    {
                        var entryItem = poolEntries[pIdx].Item;
                        if (!seenIds.Add(entryItem.ID)) { continue; }
                        Entity root = entryItem.GetRootInventoryOwner() ?? entryItem;
                        if (IsEntityUnreachableForBot(accessChecker.ID, root.ID, now))
                        {
                            continue;
                        }
                        if (!AutoBuildHelpers.IsAllowedIngredientItem(entryItem, accessChecker, targetFab, allowedSubs, allowZeroCond))
                        {
                            continue;
                        }

                        bool available = !Reservations.IsItemReservedByAnyJob(entryItem.ID, now) &&
                                         !LoadoutCoordinator.Reservations.IsReservedByOther(entryItem.ID, 0, now);
                        bool inFabOrLinked = AutoBuildHelpers.IsInFabricatorInputOrLinked(entryItem, targetFab);
                        bool isEmpty = entryItem.OwnInventory == null || entryItem.OwnInventory.IsEmpty();
                        float dist = targetFab != null
                            ? Vector2.Distance(targetFab.Item.WorldPosition, poolEntries[pIdx].WorldPosition)
                            : 0f;

                        ingredientPool.Add(new IngredientCandidateSnapshot(
                            entryItem.ID,
                            entryItem.Prefab.Identifier.Value.ToLowerInvariant(),
                            entryItem.Quality,
                            entryItem.ConditionPercentage,
                            inFabOrLinked,
                            isEmpty,
                            dist,
                            available));
                    }
                }
            }
        }

        var deconBots = new List<DeconstructorBotSnapshot>();
        for (int i = 0; i < onSubBots.Count; i++)
        {
            var bot = onSubBots[i];
            float bonus = AutoBuildHelpers.ComputeDeconstructorBonusScore(prefab, bot);
            float speed = 1f + bot.GetStatValue(StatTypes.DeconstructorSpeedMultiplier);
            bool busy = IsBotBusyForAutoBuild(bot, out _);
            float dist = deconstructors.Count > 0
                ? Vector2.Distance(bot.WorldPosition, deconstructors[0].Item.WorldPosition)
                : 0f;
            deconBots.Add(new DeconstructorBotSnapshot(
                bot.ID,
                bot.Info?.DisplayName ?? bot.Name,
                bonus,
                speed,
                busy,
                dist));
        }

        return new EntryEvaluationInput
        {
            Entry = entry,
            IsCraftable = caps.IsCraftable,
            CanDeconstruct = caps.CanNormalDeconstruct,
            SupportsQuality = caps.SupportsQuality,
            RecipeLocked = recipeLocked,
            RecipeBatchAmount = batchAmount,
            StorageCount = storageItems.Count,
            EquippedCount = equippedCount,
            StorageItems = storageItems,
            Requirements = requirements,
            CandidateFabricatorIds = candidateFabIds,
            BuilderBots = builderBots,
            DeconstructorBots = deconBots,
            IngredientPool = ingredientPool
        };
    }

    private static bool IsBotBusyForAutoBuild(Character bot, out bool idleTurretPreemptible)
    {
        idleTurretPreemptible = false;
        if (AwayTeamCoordinator.IsMember(bot)) { return true; }
        if (GetJobForBot(bot.ID) != null) { return true; }
        if (bot.AIController is not HumanAIController hai) { return true; }

        var current = hai.ObjectiveManager.CurrentObjective;
        if (current == null || current is AIObjectiveIdle)
        {
            return false;
        }

        if (current is AIObjectiveOperateItem op &&
            op.Component is Turret turret &&
            hai.ObjectiveManager.CurrentOrder == op &&
            AutoBuildHelpers.IsTurretIdleAndSafe(turret))
        {
            idleTurretPreemptible = true;
            return false;
        }

        return current.Priority > AutoBuildObjective.DefaultBasePriority;
    }

    private static void DispatchAction(PlannedAutoBuildAction action, double now)
    {
        if (Entity.FindEntityByID(action.BotId) is not Character bot ||
            bot.AIController is not HumanAIController hai)
        {
            return;
        }

        if (Entity.FindEntityByID(action.MachineItemId) is not Item machineItem || machineItem.Removed)
        {
            return;
        }

        uint recipeHash = 0;
        int batchAmt = 1;
        if (action.Kind is AutoBuildActionKind.Build or AutoBuildActionKind.QualityReplace)
        {
            var fab = machineItem.GetComponent<Fabricator>();
            if (fab == null || !ItemPrefab.Prefabs.TryGet(action.PrefabId.ToIdentifier(), out var prefab))
            {
                return;
            }
            var recipe = AutoBuildHelpers.FindRecipeForFabricator(prefab, fab, bot, out _, action.RecipeHash);
            if (recipe == null) { return; }
            recipeHash = recipe.RecipeHash;
            batchAmt = AutoBuildHelpers.EstimateFabricationOutputAmount(recipe, bot);
        }

        var job = new AutoBuildJob
        {
            Kind = action.Kind,
            PrefabId = action.PrefabId,
            RecipeHash = recipeHash,
            MachineItemId = action.MachineItemId,
            AssignedBotId = action.BotId,
            PreferredCollectorBotId = action.BotId,
            Phase = action.Kind == AutoBuildActionKind.DeconstructExcess
                ? AutoBuildJobPhase.DeconstructingItem
                : AutoBuildJobPhase.GatheringIngredients,
            TargetOldItemId = action.TargetOldItemId,
            TargetOldItemQuality = action.TargetOldItemQuality,
            TargetDeconstructItemId = action.TargetDeconstructItemId,
            BotCapabilitySignature = action.BotCapabilitySignature,
            BatchOutputAmount = batchAmt
        };

        job.ReservedIngredientIds.AddRange(action.IngredientItemIds);

        if (!Reservations.TryReserveMachine(action.MachineItemId, job.Id, action.BotId, now))
        {
            return;
        }

        var itemsToReserve = new List<ushort>(action.IngredientItemIds.Count + 2);
        itemsToReserve.AddRange(action.IngredientItemIds);
        if (action.TargetOldItemId.HasValue) { itemsToReserve.Add(action.TargetOldItemId.Value); }
        if (action.TargetDeconstructItemId.HasValue) { itemsToReserve.Add(action.TargetDeconstructItemId.Value); }

        if (itemsToReserve.Count > 0 && !Reservations.TryReserveItems(itemsToReserve, job.Id, action.BotId, now))
        {
            Reservations.ReleaseJob(job.Id);
            return;
        }

        lock (JobsLock)
        {
            ActiveJobs[job.Id] = job;
        }

        var obj = EnsureObjective(bot, hai);
        obj.SetJob(job.Id);
        hai.ObjectiveManager.SortObjectives();
    }

    private static AutoBuildObjective EnsureObjective(Character bot, HumanAIController hai)
    {
        var existing = hai.ObjectiveManager.Objectives.OfType<AutoBuildObjective>().FirstOrDefault();
        if (existing != null) { return existing; }

        var created = new AutoBuildObjective(bot, hai.ObjectiveManager);
        hai.ObjectiveManager.AddObjective(created);
        return created;
    }
}
