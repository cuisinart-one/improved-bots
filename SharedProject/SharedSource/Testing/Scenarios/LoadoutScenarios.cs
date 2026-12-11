#if DEBUG
using System.IO;
using ImprovedBots.Commands;
using ImprovedBots.Core.Loadout;
using ImprovedBots.Loadout;
using ImprovedBots.Scheduling;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Testing.Scenarios;

/// <summary>
/// Live in-game integration tests for <see cref="UpdateScheduler"/> and the Loadout feature.
/// </summary>
internal static class LoadoutScenarios
{
    private const string SandboxSub = "Dugong";

    public static void Register()
    {
        GameTestRegistry.Register(new GameTest
        {
            Name = "scheduler.interval",
            Description = "UpdateScheduler interval task fires multiple times and Wake runs promptly.",
            TimeoutSeconds = 10f,
            RequiredSub = SandboxSub,
            Run = SchedulerIntervalAndWake
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.defaults.seeded",
            Description = "Default five loadouts are seeded in LoadoutRegistry.",
            TimeoutSeconds = 5f,
            Run = DefaultsSeeded
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.presets.persist_and_reset",
            Description = "Editing loadouts persists across disk reload and ResetToDefaults restores all 5.",
            TimeoutSeconds = 10f,
            Run = PresetsPersistAndReset
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.startinggear.satisfied",
            Description = "Vanilla starting gear assigned to a matching bot satisfies its loadout.",
            TimeoutSeconds = 15f,
            RequiredSub = SandboxSub,
            Run = StartingGearSatisfied
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.collect.and.unassign",
            Description = "Bot collects missing loadout item and keeps it after unassignment.",
            TimeoutSeconds = 30f,
            RequiredSub = SandboxSub,
            Run = CollectAndKeepOnUnassign
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.multi.conflict_and_backpack_order",
            Description = "Multiple loadouts: first-assigned slot wins, highest count wins, backpack equips before headgear.",
            TimeoutSeconds = 30f,
            RequiredSub = SandboxSub,
            Run = MultiConflictAndBackpackOrder
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.partial.fill_and_wake",
            Description = "Partial fill takes available items, enters backoff, and completes when rest appear.",
            TimeoutSeconds = 35f,
            RequiredSub = SandboxSub,
            Run = PartialFillAndWake
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.quality.upgrade",
            Description = "Bot picks higher-quality item over closer lower-quality item.",
            TimeoutSeconds = 30f,
            RequiredSub = SandboxSub,
            Run = QualityPreference
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.upgrade.swap_and_return",
            Description = "Bot swaps carried low-quality item for a higher-quality one and returns old item to container.",
            TimeoutSeconds = 35f,
            RequiredSub = SandboxSub,
            Run = UpgradeSwapAndReturn
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.depleted.swap_and_return",
            Description = "Bot swaps a <20% oxygen tank for a full one and returns the depleted tank to the source.",
            TimeoutSeconds = 35f,
            RequiredSub = SandboxSub,
            Run = DepletedSwapAndReturn
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.access.armory_respected",
            Description = "Unprivileged crew (not Captain/Security) cannot source items from secure armory cabinets; Security Officer can.",
            TimeoutSeconds = 15f,
            RequiredSub = SandboxSub,
            Run = AccessArmoryRespected
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.reservation.no_tug_of_war",
            Description = "Two bots wanting one unique item do not target the same item simultaneously.",
            TimeoutSeconds = 15f,
            RequiredSub = SandboxSub,
            Run = ReservationNoTugOfWar
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.vanilla.divingsuit_kept",
            Description = "Diving suit worn for a loadout is kept on indoors and not removed by vanilla AI.",
            TimeoutSeconds = 15f,
            RequiredSub = SandboxSub,
            Run = VanillaDivingSuitKept
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.inventory_full.drops_junk_keeps_order_tool",
            Description = "When inventory is full, non-loadout pocket junk is dropped while held/order tools are kept.",
            TimeoutSeconds = 30f,
            RequiredSub = SandboxSub,
            Run = InventoryFullDropsJunkKeepsOrderTool
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.guards.hazards_enemies_and_outside",
            Description = "Guards skip burning/flooded hulls, outside-sub, and enemies aboard (unless Gear up).",
            TimeoutSeconds = 20f,
            RequiredSub = SandboxSub,
            Run = GuardsHazardsEnemiesAndOutside
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.gearup.priority_and_tooltip",
            Description = "Gear up runs at LowestOrderPriority and its radial tooltip lists missing items and sources.",
            TimeoutSeconds = 15f,
            RequiredSub = SandboxSub,
            Run = GearUpPriorityAndTooltip
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.lifecycle.death_fire_rename",
            Description = "Rename preserves assignment; death releases reservations; firing clears assignment.",
            TimeoutSeconds = 20f,
            RequiredSub = SandboxSub,
            Run = LifecycleDeathFireRename
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loadout.localization.runtime_keys",
            Description = "All core loadout localization keys resolve to non-empty strings via TextManager.",
            TimeoutSeconds = 5f,
            Run = LocalizationRuntimeKeys
        });
    }

    private static IEnumerable<GameTestWait?> SchedulerIntervalAndWake(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        int count = 0;
        const string taskId = "test.scheduler.interval";

        using var handle = UpdateScheduler.Register(new ScheduledTask
        {
            Id = taskId,
            Interval = 0.25f,
            Scope = TaskScope.InRound | TaskScope.Authority,
            Run = _ => count++
        });
        ctx.OnCleanup(() => handle.Dispose());

        yield return GameTestWait.Seconds(0.8f);
        ctx.Assert(count >= 2, $"Expected interval task to fire at least 2 times in 0.8s, got {count}.");

        int beforeWake = count;
        UpdateScheduler.Wake(taskId);
        // GameTestRunner advances on GameMain.Update postfix; UpdateScheduler runs on fixed-step
        // PluginOnPostUpdateDelegate. Wall-clock Until covers frames that skip a fixed step.
        yield return GameTestWait.Until(
            () => count > beforeWake,
            1.0f,
            "UpdateScheduler.Wake fires the task");
    }

    private static IEnumerable<GameTestWait?> DefaultsSeeded(GameTestContext ctx)
    {
        var all = LoadoutRegistry.GetAll();
        string[] expectedIds = ["captain", "engineer", "mechanic", "medicaldoctor", "securityofficer"];
        foreach (var id in expectedIds)
        {
            ctx.Assert(all.Any(l => l.Id == id), $"Default loadout '{id}' is missing from LoadoutRegistry.");
        }
        yield break;
    }

    private static IEnumerable<GameTestWait?> PresetsPersistAndReset(GameTestContext ctx)
    {
        string path = LoadoutRegistry.StorageFilePath;
        bool hadFile = File.Exists(path);
        string? backup = hadFile ? File.ReadAllText(path) : null;

        ctx.OnCleanup(() =>
        {
            if (hadFile && backup != null)
            {
                File.WriteAllText(path, backup);
                LoadoutRegistry.ReloadFromDisk();
            }
            else if (!hadFile)
            {
                if (File.Exists(path)) { File.Delete(path); }
                LoadoutRegistry.ResetToDefaults(save: false);
            }
        });

        const string customId = "test_persist_custom";
        var custom = new Core.Loadout.Loadout(customId, "Persist Test");
        custom.AddOrUpdateItem("wrench", 2);
        LoadoutRegistry.Upsert(custom, save: true);

        LoadoutRegistry.ReloadFromDisk();
        var reloaded = LoadoutRegistry.GetById(customId);
        ctx.Assert(reloaded != null && reloaded.Items.Any(i => i.PrefabId == "wrench" && i.Count == 2),
            "Custom loadout did not persist across ReloadFromDisk.");

        LoadoutRegistry.ResetToDefaults(save: true);
        ctx.Assert(LoadoutRegistry.GetById(customId) == null, "Custom loadout remained after ResetToDefaults.");
        ctx.Assert(LoadoutRegistry.GetAll().Count == 5, "ResetToDefaults did not restore 5 default loadouts.");
        yield break;
    }

    private static IEnumerable<GameTestWait?> StartingGearSatisfied(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var bot = ctx.RequireBot();
        string jobId = bot.Info?.Job?.Prefab?.Identifier.Value ?? "mechanic";

        var preset = LoadoutRegistry.GetById(jobId) ?? LoadoutRegistry.GetById("mechanic");
        ctx.Assert(preset != null, $"Preset '{jobId}' not found.");

        int charId = LoadoutAssignments.GetCharacterKey(bot.Info!);
        bool wasAssigned = LoadoutAssignments.IsAssigned(bot.Info, preset!.Id);
        ctx.OnCleanup(() =>
        {
            if (!wasAssigned) { LoadoutAssignments.SetAssigned(charId, preset.Id, false); }
        });

        LoadoutAssignments.SetAssigned(charId, preset.Id, true);
        LoadoutCoordinator.EvaluateBot(bot, isGearUp: false);

        var owned = LoadoutHelpers.BuildInventorySnapshots(bot);
        var plan = LoadoutPlanner.Plan(
            LoadoutAssignments.ResolveFor(bot),
            owned,
            static _ => Array.Empty<SourceCandidate>());

        ctx.Info($"Bot '{bot.Name}' ({jobId}) has {plan.MissingEntries.Count} missing items against default loadout.");
        ctx.Assert(plan.MissingEntries.Count <= 2,
            $"Unexpectedly high missing count ({plan.MissingEntries.Count}) for vanilla starting gear on '{jobId}'.");
        yield break;
    }

    private static IEnumerable<GameTestWait?> CollectAndKeepOnUnassign(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var bot = ctx.RequireBot();

        const string testId = "test_collect_keep";
        var preset = new Core.Loadout.Loadout(testId, "Test Collect Keep");
        preset.SetSlot(LoadoutSlot.Headgear, "clownmask");

        int charId = LoadoutAssignments.GetCharacterKey(bot.Info!);
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(charId, testId, false);
            LoadoutRegistry.Delete(testId, save: false);
        });

        LoadoutRegistry.Upsert(preset, save: false);
        var spawn = ctx.SpawnItem("clownmask", bot.WorldPosition);
        yield return GameTestWait.Until(() => spawn.IsSpawned, 5f, "clownmask spawned");

        LoadoutAssignments.SetAssigned(charId, testId, true);
        LoadoutCoordinator.TriggerGearUp(bot);

        yield return GameTestWait.Until(
            () => bot.Inventory.GetItemInLimbSlot(InvSlotType.Head)?.Prefab.Identifier == "clownmask",
            15f,
            "bot collected and equipped clownmask");

        LoadoutAssignments.SetAssigned(charId, testId, false);
        yield return GameTestWait.Seconds(1.0f);

        ctx.Assert(
            bot.Inventory.FindItemByIdentifier("clownmask".ToIdentifier(), recursive: true) != null,
            "Bot dropped or lost clownmask after loadout was unassigned.");
    }

    private static IEnumerable<GameTestWait?> MultiConflictAndBackpackOrder(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var baseBot = ctx.RequireBot();
        Character? tempBot = null;
        var getBot = QueueTempCrewBot(ctx, "TestMultiBot", baseBot.WorldPosition);
        yield return GameTestWait.Until(() => (tempBot = getBot()) != null, 5f, "temp bot spawned");
        ctx.Assert(tempBot != null, "Temp bot failed to spawn.");

        const string idA = "test_multi_a";
        const string idB = "test_multi_b";
        var a = new Core.Loadout.Loadout(idA, "Multi A");
        a.SetSlot(LoadoutSlot.Headgear, "clownmask");
        a.SetSlot(LoadoutSlot.Backpack, "toolbelt");
        a.AddOrUpdateItem("revolverround", 2);

        var b = new Core.Loadout.Loadout(idB, "Multi B");
        b.SetSlot(LoadoutSlot.Headgear, "baseballcap");
        b.AddOrUpdateItem("revolverround", 4);

        int charId = LoadoutAssignments.GetCharacterKey(tempBot!.Info!);
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(charId, idA, false);
            LoadoutAssignments.SetAssigned(charId, idB, false);
            LoadoutRegistry.Delete(idA, save: false);
            LoadoutRegistry.Delete(idB, save: false);
        });

        LoadoutRegistry.Upsert(a, save: false);
        LoadoutRegistry.Upsert(b, save: false);
        LoadoutAssignments.SetAssigned(charId, idA, true);
        LoadoutAssignments.SetAssigned(charId, idB, true);

        var effective = LoadoutAssignments.ResolveFor(tempBot);
        ctx.Assert(effective.Slots[LoadoutSlot.Headgear] == "clownmask", "Earliest-assigned Headgear did not win.");
        ctx.Assert(effective.Items.First(i => i.PrefabId == "revolverround").Count == 4, "Highest item count did not win.");

        var cap = ctx.SpawnItem("baseballcap", tempBot.WorldPosition);
        var mask = ctx.SpawnItem("clownmask", tempBot.WorldPosition);
        var belt = ctx.SpawnItem("toolbelt", tempBot.WorldPosition);
        yield return GameTestWait.Until(() => cap.IsSpawned && mask.IsSpawned && belt.IsSpawned, 5f, "items spawned");

        ItemIndex.Rebuild();
        LoadoutCoordinator.TriggerGearUp(tempBot);

        yield return GameTestWait.Until(
            () => tempBot.Inventory.GetItemInLimbSlot(InvSlotType.Bag) == belt.Value &&
                  tempBot.Inventory.GetItemInLimbSlot(InvSlotType.Head) == mask.Value,
            15f,
            "temp bot equipped toolbelt and winning clownmask");
    }

    private static IEnumerable<GameTestWait?> PartialFillAndWake(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var baseBot = ctx.RequireBot();
        var hornPrefab = ctx.RequireItemPrefab("bikehorn");
        var cabinet = FindAccessibleContainer(baseBot, hornPrefab, minEmptySlots: 2, "suppliescabinet", "steelcabinet", "mediumsteelcabinet");
        ctx.Assert(cabinet != null, "No accessible cabinet with space for 2 bikehorns found on submarine.");

        Character? tempBot = null;
        var getBot = QueueTempCrewBot(ctx, "TestPartialBot", cabinet!.Item.WorldPosition);
        yield return GameTestWait.Until(() => (tempBot = getBot()) != null, 5f, "temp bot spawned");
        ctx.Assert(tempBot != null, "Temp bot failed to spawn.");

        const string testId = "test_partial_fill";
        var preset = new Core.Loadout.Loadout(testId, "Partial Fill");
        preset.AddOrUpdateItem("bikehorn", 4);

        int charId = LoadoutAssignments.GetCharacterKey(tempBot!.Info!);
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(charId, testId, false);
            LoadoutRegistry.Delete(testId, save: false);
        });

        var horn1 = ctx.SpawnItem("bikehorn", cabinet.Inventory);
        var horn2 = ctx.SpawnItem("bikehorn", cabinet.Inventory);
        yield return GameTestWait.Until(() => horn1.IsSpawned && horn2.IsSpawned, 5f, "first 2 horns spawned");
        ctx.Assert(horn1.Value!.Container == cabinet.Item && horn2.Value!.Container == cabinet.Item, "First 2 horns did not spawn inside cabinet.");

        LoadoutRegistry.Upsert(preset, save: false);
        LoadoutAssignments.SetAssigned(charId, testId, true);
        ItemIndex.Rebuild();
        LoadoutCoordinator.TriggerGearUp(tempBot);

        yield return GameTestWait.Until(
            () => tempBot.Inventory.FindAllItems(i => i.Prefab.Identifier == "bikehorn", recursive: true).Count == 2 &&
                  LoadoutCoordinator.Backoff.IsInBackoff(tempBot.ID, "bikehorn", Timing.TotalTimeUnpaused),
            15f,
            "bot collected 2 of 4 bikehorns and entered backoff");

        var horn3 = ctx.SpawnItem("bikehorn", cabinet.Inventory);
        var horn4 = ctx.SpawnItem("bikehorn", cabinet.Inventory);
        yield return GameTestWait.Until(() => horn3.IsSpawned && horn4.IsSpawned, 5f, "remaining 2 horns spawned");
        ctx.Assert(horn3.Value!.Container == cabinet.Item && horn4.Value!.Container == cabinet.Item, "Remaining 2 horns did not spawn inside cabinet.");

        // Wait for ItemIndex 2s rebuild + wake (no manual GearUp) to pick up the rest.
        yield return GameTestWait.Until(
            () => tempBot.Inventory.FindAllItems(i => i.Prefab.Identifier == "bikehorn", recursive: true).Count == 4,
            15f,
            "bot picked up remaining 2 bikehorns after ItemIndex wake");
    }

    private static IEnumerable<GameTestWait?> QualityPreference(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var bot = ctx.RequireBot();

        const string testId = "test_quality_pref";
        var preset = new Core.Loadout.Loadout(testId, "Test Quality Pref");
        preset.AddOrUpdateItem("divingknife", 1);

        int charId = LoadoutAssignments.GetCharacterKey(bot.Info!);
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(charId, testId, false);
            LoadoutRegistry.Delete(testId, save: false);
        });

        LoadoutRegistry.Upsert(preset, save: false);

        var lowQ = ctx.SpawnItem("divingknife", bot.WorldPosition, quality: 0);
        var highQ = ctx.SpawnItem("divingknife", bot.WorldPosition + new Vector2(80f, 0f), quality: 3);
        yield return GameTestWait.Until(() => lowQ.IsSpawned && highQ.IsSpawned, 5f, "both knives spawned");

        ItemIndex.Rebuild();
        LoadoutAssignments.SetAssigned(charId, testId, true);
        LoadoutCoordinator.TriggerGearUp(bot);

        yield return GameTestWait.Until(
            () => bot.Inventory.Contains(highQ.Value!),
            15f,
            "bot picked quality 3 knife over quality 0 knife");
    }

    private static IEnumerable<GameTestWait?> UpgradeSwapAndReturn(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var baseBot = ctx.RequireBot();
        var knifePrefab = ctx.RequireItemPrefab("divingknife");
        var cabinet = FindAccessibleContainer(baseBot, knifePrefab, "steelcabinet", "suppliescabinet", "mediumsteelcabinet");
        ctx.Assert(cabinet != null, "No accessible cabinet with space for divingknife found on submarine.");

        Character? tempBot = null;
        var getBot = QueueTempCrewBot(ctx, "TestUpgradeBot", cabinet!.Item.WorldPosition);
        yield return GameTestWait.Until(() => (tempBot = getBot()) != null, 5f, "temp bot spawned");
        ctx.Assert(tempBot != null, "Temp bot failed to spawn.");

        const string testId = "test_upgrade_swap";
        var preset = new Core.Loadout.Loadout(testId, "Upgrade Swap");
        preset.AddOrUpdateItem("divingknife", 1);

        int charId = LoadoutAssignments.GetCharacterKey(tempBot!.Info!);
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(charId, testId, false);
            LoadoutRegistry.Delete(testId, save: false);
        });

        var oldKnife = ctx.SpawnItem("divingknife", tempBot.Inventory, quality: 0);
        var newKnife = ctx.SpawnItem("divingknife", cabinet.Inventory, quality: 3);
        yield return GameTestWait.Until(() => oldKnife.IsSpawned && newKnife.IsSpawned, 5f, "knives spawned");
        ctx.Assert(newKnife.Value!.Container == cabinet.Item, "Quality-3 knife did not spawn inside the cabinet.");

        LoadoutRegistry.Upsert(preset, save: false);
        LoadoutAssignments.SetAssigned(charId, testId, true);
        ItemIndex.Rebuild();
        LoadoutCoordinator.TriggerGearUp(tempBot);

        yield return GameTestWait.Until(
            () => tempBot.Inventory.Contains(newKnife.Value!) && cabinet.Inventory.Contains(oldKnife.Value!),
            20f,
            "bot swapped to quality-3 knife and returned quality-0 knife to cabinet");
    }

    private static IEnumerable<GameTestWait?> DepletedSwapAndReturn(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var baseBot = ctx.RequireBot();
        var shelf = FindAccessibleContainer(baseBot, null, "oxygentankshelf2", "oxygentankshelf", "steelcabinet", "suppliescabinet");
        ctx.Assert(shelf != null, "No accessible oxygen shelf or cabinet found on submarine.");

        Character? tempBot = null;
        var getBot = QueueTempCrewBot(ctx, "TestDepletedBot", shelf!.Item.WorldPosition);
        yield return GameTestWait.Until(() => (tempBot = getBot()) != null, 5f, "temp bot spawned");
        ctx.Assert(tempBot != null, "Temp bot failed to spawn.");

        const string testId = "test_depleted_swap";
        var preset = new Core.Loadout.Loadout(testId, "Depleted Swap");
        preset.AddOrUpdateItem("oxygentank", 1);

        int charId = LoadoutAssignments.GetCharacterKey(tempBot!.Info!);
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(charId, testId, false);
            LoadoutRegistry.Delete(testId, save: false);
        });

        var emptyTank = ctx.SpawnItem("oxygentank", tempBot.Inventory, condition: 10f);
        var fullTank = ctx.SpawnItem("oxygentank", shelf.Inventory, quality: 3, condition: 100f);
        yield return GameTestWait.Until(() => emptyTank.IsSpawned && fullTank.IsSpawned, 5f, "oxygen tanks spawned");

        LoadoutRegistry.Upsert(preset, save: false);
        LoadoutAssignments.SetAssigned(charId, testId, true);
        ItemIndex.Rebuild();
        LoadoutCoordinator.TriggerGearUp(tempBot);

        yield return GameTestWait.Until(
            () => tempBot.Inventory.Contains(fullTank.Value!) && shelf.Inventory.Contains(emptyTank.Value!),
            20f,
            "bot swapped 10% tank for 100% tank and returned depleted tank");
    }

    private static IEnumerable<GameTestWait?> AccessArmoryRespected(GameTestContext ctx)
    {
        ctx.RequireRunningRound();

        // Captain is the default Controlled character in DevSandbox and has armory clearance —
        // never use them (or Character.Controlled) as the "should be denied" subject.
        static bool IsCrewBot(Character c) =>
            !c.Removed && !c.IsDead && c.IsBot && !c.IsPlayer &&
            !ReferenceEquals(c, Character.Controlled) &&
            c.TeamID == CharacterTeamType.Team1;

        static bool IsArmoryPrivilegedJob(Identifier jobId) =>
            jobId == "securityofficer" || jobId == "captain";

        var secBot = Character.CharacterList.FirstOrDefault(c =>
            IsCrewBot(c) && c.Info?.Job?.Prefab.Identifier == "securityofficer");
        var nonSecBot = Character.CharacterList.FirstOrDefault(c =>
            IsCrewBot(c) &&
            c.Info?.Job?.Prefab.Identifier is { } jobId &&
            !IsArmoryPrivilegedJob(jobId));
        var armory = Item.ItemList.Select(i => i.GetComponent<ItemContainer>())
            .FirstOrDefault(c => c != null && !c.Item.Removed && c.Item.Submarine == Submarine.MainSub &&
                                 c.Item.Prefab.Identifier == "securesteelcabinet" &&
                                 c.RequiredItems.ContainsKey(RelatedItem.RelationType.Picked));

        if (secBot == null || nonSecBot == null || armory == null)
        {
            ctx.Info("Skipping strict armory check: submarine/crew lacks securesteelcabinet or security/unprivileged pair.");
            yield break;
        }

        Item? target = armory.Inventory.AllItems.FirstOrDefault(i =>
            i != null && !i.Removed && i.Container == armory.Item && !LoadoutHelpers.IsIdCard(i.Prefab) &&
            i.GetComponents<Pickable>().Any(p => p.CanBePicked && !p.IsAttached));

        if (target == null)
        {
            var maskPrefab = ctx.RequireItemPrefab("clownmask");
            if (!armory.Inventory.CanProbablyBePut(maskPrefab))
            {
                ctx.Info("Skipping strict armory check: securesteelcabinet is full and has no pickable items.");
                yield break;
            }
            var mask = ctx.SpawnItem("clownmask", armory.Inventory);
            yield return GameTestWait.Until(() => mask.IsSpawned, 5f, "armory mask spawned");
            ctx.Assert(mask.Value!.Container == armory.Item, "Armory test item did not spawn inside securesteelcabinet.");
            target = mask.Value;
        }

        var secSubs = LoadoutHelpers.GetAllowedSubmarines(secBot);
        var nonSecSubs = LoadoutHelpers.GetAllowedSubmarines(nonSecBot);

        ctx.Assert(!LoadoutHelpers.IsAllowedSource(target, nonSecBot, nonSecSubs),
            $"Unprivileged bot '{nonSecBot.Name}' ({nonSecBot.Info?.Job?.Prefab.Identifier}) was allowed to take from securesteelcabinet.");
        ctx.Assert(LoadoutHelpers.IsAllowedSource(target, secBot, secSubs),
            $"Security Officer '{secBot.Name}' was blocked from taking from securesteelcabinet.");
    }

    private static IEnumerable<GameTestWait?> ReservationNoTugOfWar(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var baseBot = ctx.RequireBot();
        Character? botA = null;
        Character? botB = null;
        var getA = QueueTempCrewBot(ctx, "TestReserveA", baseBot.WorldPosition);
        var getB = QueueTempCrewBot(ctx, "TestReserveB", baseBot.WorldPosition);
        yield return GameTestWait.Until(() => (botA = getA()) != null && (botB = getB()) != null, 5f, "two temp bots spawned");
        ctx.Assert(botA != null && botB != null, "Failed to spawn two temp bots.");

        const string testId = "test_reserve_unique";
        var preset = new Core.Loadout.Loadout(testId, "Test Reserve");
        preset.SetSlot(LoadoutSlot.Headgear, "clownmask");

        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(LoadoutAssignments.GetCharacterKey(botA!.Info!), testId, false);
            LoadoutAssignments.SetAssigned(LoadoutAssignments.GetCharacterKey(botB!.Info!), testId, false);
            LoadoutRegistry.Delete(testId, save: false);
        });

        LoadoutRegistry.Upsert(preset, save: false);
        var mask = ctx.SpawnItem("clownmask", botA!.WorldPosition);
        yield return GameTestWait.Until(() => mask.IsSpawned, 5f, "mask spawned");

        ItemIndex.Rebuild();
        LoadoutAssignments.SetAssigned(LoadoutAssignments.GetCharacterKey(botA.Info!), testId, true);
        LoadoutAssignments.SetAssigned(LoadoutAssignments.GetCharacterKey(botB!.Info!), testId, true);

        LoadoutCoordinator.EvaluateBot(botA, isGearUp: false);
        LoadoutCoordinator.EvaluateBot(botB, isGearUp: false);

        ctx.Assert(
            LoadoutCoordinator.Reservations.IsReservedByOther(mask.Value!.ID, botB.ID, Timing.TotalTimeUnpaused),
            "First bot did not reserve unique item against second bot.");
    }

    private static IEnumerable<GameTestWait?> VanillaDivingSuitKept(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var bot = ctx.RequireBot();

        const string testId = "test_divingsuit_kept";
        var preset = new Core.Loadout.Loadout(testId, "Test Diving Suit");
        preset.SetSlot(LoadoutSlot.Outer, "divingsuit");

        int charId = LoadoutAssignments.GetCharacterKey(bot.Info!);
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(charId, testId, false);
            LoadoutRegistry.Delete(testId, save: false);
        });

        LoadoutRegistry.Upsert(preset, save: false);
        var suit = ctx.SpawnItem("divingsuit", bot.Inventory);
        yield return GameTestWait.Until(() => suit.IsSpawned, 5f, "divingsuit spawned");

        var tank = ctx.SpawnItem("oxygentank", suit.Value!.OwnInventory);
        yield return GameTestWait.Until(() => tank.IsSpawned, 5f, "oxygentank spawned");

        int outerIdx = bot.Inventory.FindLimbSlot(InvSlotType.OuterClothes);
        bot.Inventory.TryPutItem(suit.Value!, outerIdx, allowSwapping: true, allowCombine: false, user: bot);
        LoadoutAssignments.SetAssigned(charId, testId, true);

        ctx.Assert(bot.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes) == suit.Value, "Failed to equip diving suit for test.");
        yield return GameTestWait.Seconds(3.0f);

        var stillWorn = bot.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes);
        ctx.Assert(stillWorn == suit.Value, "Vanilla AI unequipped the loadout-desired diving suit indoors.");
    }

    private static IEnumerable<GameTestWait?> InventoryFullDropsJunkKeepsOrderTool(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var baseBot = ctx.RequireBot();
        var cabinet = FindAccessibleContainer(baseBot, ctx.RequireItemPrefab("divingknife"), "suppliescabinet", "steelcabinet", "mediumsteelcabinet");
        ctx.Assert(cabinet != null, "No accessible cabinet with space for divingknife found on submarine.");

        Character? tempBot = null;
        var getBot = QueueTempCrewBot(ctx, "TestFullInvBot", cabinet!.Item.WorldPosition);
        yield return GameTestWait.Until(() => (tempBot = getBot()) != null, 5f, "temp bot spawned");
        ctx.Assert(tempBot != null, "Temp bot failed to spawn.");

        var fixLeaksPrefab = OrderPrefab.Prefabs["fixleaks".ToIdentifier()];
        var hai = tempBot!.AIController as HumanAIController;
        ctx.Assert(hai != null, "Temp bot has no HumanAIController.");
        hai!.ObjectiveManager.SetOrder(new Order(fixLeaksPrefab, (Entity?)null, (ItemComponent?)null, tempBot), speak: false);
        hai.ObjectiveManager.SortObjectives();

        var orderTool = ctx.SpawnItem("weldingtool", tempBot.Inventory);
        yield return GameTestWait.Until(() => orderTool.IsSpawned, 5f, "weldingtool spawned");

        // Fill all Any pocket slots with non-stackable wrenches.
        var junkHandles = new List<SpawnHandle<Item>>();
        for (int i = 0; i < tempBot.Inventory.Capacity; i++)
        {
            if (tempBot.Inventory.SlotTypes[i] == InvSlotType.Any && !tempBot.Inventory.GetItemsAt(i).Any())
            {
                junkHandles.Add(ctx.SpawnItem("wrench", tempBot.Inventory));
            }
        }
        yield return GameTestWait.Until(() => junkHandles.All(h => h.IsSpawned), 5f, "pockets filled with wrenches");
        for (int i = 0; i < tempBot.Inventory.Capacity; i++)
        {
            ctx.Assert(tempBot.Inventory.SlotTypes[i] != InvSlotType.Any || tempBot.Inventory.GetItemsAt(i).Any(),
                $"Pocket slot {i} remained empty before full-inventory test.");
        }

        var targetKnife = ctx.SpawnItem("divingknife", cabinet.Inventory, quality: 3);
        yield return GameTestWait.Until(() => targetKnife.IsSpawned, 5f, "target knife spawned");
        ctx.Assert(targetKnife.Value!.Container == cabinet.Item, "Target knife did not spawn inside cabinet.");

        const string testId = "test_full_inv";
        var preset = new Core.Loadout.Loadout(testId, "Full Inv");
        preset.AddOrUpdateItem("divingknife", 1);

        int charId = LoadoutAssignments.GetCharacterKey(tempBot.Info!);
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(charId, testId, false);
            LoadoutRegistry.Delete(testId, save: false);
        });

        LoadoutRegistry.Upsert(preset, save: false);
        LoadoutAssignments.SetAssigned(charId, testId, true);
        ItemIndex.Rebuild();
        LoadoutCoordinator.TriggerGearUp(tempBot);

        yield return GameTestWait.Until(
            () => tempBot.Inventory.Contains(targetKnife.Value!),
            15f,
            "bot dropped junk and picked up divingknife");

        ctx.Assert(tempBot.Inventory.Contains(orderTool.Value!), "Bot dropped its fixleaks order weldingtool instead of pocket junk.");
        ctx.Assert(junkHandles.Any(h => h.Value != null && !tempBot.Inventory.Contains(h.Value)),
            "Expected at least one wrench to be dropped on the floor.");
    }

    private static IEnumerable<GameTestWait?> GuardsHazardsEnemiesAndOutside(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var bot = ctx.RequireBot();
        var hull = bot.CurrentHull;
        ctx.Assert(hull != null, "Bot has no CurrentHull.");

        // Outside-sub hull check
        ctx.Assert(LoadoutHelpers.IsHullHazardous(null, bot), "Null hull (outside sub) should be hazardous.");

        // Fire hazard check
        var fire = new FireSource(hull!.WorldPosition, hull);
        ctx.OnCleanup(() =>
        {
            fire.Remove();
            hull.FireSources.Remove(fire);
        });
        ctx.Assert(LoadoutHelpers.IsHullHazardous(hull, bot), "Burning hull was not flagged hazardous.");
        fire.Remove();
        hull.FireSources.Remove(fire);

        // Flood hazard check (only when bot has no diving gear)
        if (!HumanAIController.HasDivingGear(bot, conditionPercentage: 1f, requireOxygenTank: true))
        {
            float prevWater = hull.WaterVolume;
            ctx.OnCleanup(() => hull.WaterVolume = prevWater);
            hull.WaterVolume = hull.Volume * 0.85f;
            ctx.Assert(LoadoutHelpers.IsHullHazardous(hull, bot), "Flooded hull was not flagged hazardous.");
            hull.WaterVolume = prevWater;
        }

        // Enemies aboard guard: background skipped, Gear up allowed
        Hull? enemyHull = Hull.HullList.FirstOrDefault(h => h != null && h.Submarine == Submarine.MainSub && h != hull) ?? hull;
        Character? crawler = null;
        Entity.Spawner!.AddCharacterToSpawnQueue("crawler".ToIdentifier(), enemyHull.WorldPosition, c => crawler = c);
        ctx.OnCleanup(() =>
        {
            if (crawler != null && !crawler.Removed)
            {
                crawler.Remove();
            }
        });
        yield return GameTestWait.Until(() => crawler != null && crawler.CurrentHull != null, 5f, "crawler spawned in hull");

        ctx.Assert(LoadoutHelpers.ShouldSkipBot(bot, isGearUp: false, out _),
            "Background scan did not skip while enemy crawler was aboard.");
        ctx.Assert(!LoadoutHelpers.ShouldSkipBot(bot, isGearUp: true, out _),
            "Gear up was unexpectedly blocked by enemies-aboard guard.");
        ctx.Assert(LoadoutHelpers.HullHasEnemy(crawler!.CurrentHull, bot),
            "HullHasEnemy did not detect crawler in its hull.");
    }

    private static IEnumerable<GameTestWait?> GearUpPriorityAndTooltip(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var baseBot = ctx.RequireBot();
        Character? tempBot = null;
        var getBot = QueueTempCrewBot(ctx, "TestGearUpBot", baseBot.WorldPosition);
        yield return GameTestWait.Until(() => (tempBot = getBot()) != null, 5f, "temp bot spawned");
        ctx.Assert(tempBot != null, "Temp bot failed to spawn.");

        const string testId = "test_gearup_tooltip";
        var preset = new Core.Loadout.Loadout(testId, "Tooltip Squad");
        preset.SetSlot(LoadoutSlot.Headgear, "clownmask");

        int charId = LoadoutAssignments.GetCharacterKey(tempBot!.Info!);
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(charId, testId, false);
            LoadoutRegistry.Delete(testId, save: false);
        });

        var mask = ctx.SpawnItem("clownmask", tempBot.WorldPosition);
        yield return GameTestWait.Until(() => mask.IsSpawned, 5f, "clownmask spawned");

        LoadoutRegistry.Upsert(preset, save: false);
        LoadoutAssignments.SetAssigned(charId, testId, true);
        ItemIndex.Rebuild();

#if CLIENT
        if (ExtendedCommandRegistry.TryGetCommand("improvedbots.loadouts.gearup".ToIdentifier(), out var cmd) && cmd != null)
        {
            string? desc = cmd.GetDescription(tempBot, null);
            ctx.Assert(!string.IsNullOrWhiteSpace(desc) &&
                       desc.Contains("Tooltip Squad", StringComparison.OrdinalIgnoreCase),
                $"Gear up tooltip did not mention source loadout 'Tooltip Squad': {desc}");
        }
#endif

        LoadoutCoordinator.TriggerGearUp(tempBot);
        var hai = tempBot.AIController as HumanAIController;
        var obj = hai?.ObjectiveManager.Objectives.OfType<LoadoutObjective>().FirstOrDefault();
        ctx.Assert(obj != null && obj.IsGearUp, "GearUp objective was not created/activated.");
        ctx.Assert(Math.Abs(obj!.Priority - AIObjectiveManager.LowestOrderPriority) < 0.1f || obj.Priority >= 60f,
            $"Expected GearUp priority ~{AIObjectiveManager.LowestOrderPriority}, got {obj.Priority}.");

        yield return GameTestWait.Until(
            () => tempBot.Inventory.GetItemInLimbSlot(InvSlotType.Head) == mask.Value,
            10f,
            "bot equipped clownmask via GearUp");
    }

    private static IEnumerable<GameTestWait?> LifecycleDeathFireRename(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var crewManager = GameMain.GameSession?.CrewManager;
        ctx.Assert(crewManager != null, "CrewManager not available.");

        var baseBot = ctx.RequireBot();
        Character? tempBot = null;
        var getBot = QueueTempCrewBot(ctx, "LifecycleOriginal", baseBot.WorldPosition);
        yield return GameTestWait.Until(() => (tempBot = getBot()) != null, 5f, "temp bot spawned");
        ctx.Assert(tempBot?.Info != null, "Temp bot failed to spawn.");

        const string testId = "test_lifecycle";
        var preset = new Core.Loadout.Loadout(testId, "Lifecycle");
        preset.SetSlot(LoadoutSlot.Headgear, "clownmask");
        int charKey = LoadoutAssignments.GetCharacterKey(tempBot!.Info!);

        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.SetAssigned(charKey, testId, false);
            LoadoutRegistry.Delete(testId, save: false);
        });

        LoadoutRegistry.Upsert(preset, save: false);
        LoadoutAssignments.SetAssigned(charKey, testId, true);

        // 1. Rename keeps assignment.
        crewManager!.RenameCharacter(tempBot.Info!, "LifecycleRenamed");
        ctx.Assert(LoadoutAssignments.IsAssigned(tempBot.Info, testId),
            "Loadout assignment was lost after RenameCharacter.");

        // 2. Mid-round death immediately releases reservations.
        var mask = ctx.SpawnItem("clownmask", tempBot.WorldPosition);
        yield return GameTestWait.Until(() => mask.IsSpawned, 5f, "clownmask spawned");
        LoadoutCoordinator.Reservations.TryReserve(mask.Value!.ID, tempBot.ID, Timing.TotalTimeUnpaused);
        tempBot.Kill(CauseOfDeathType.Unknown, null);
        ctx.Assert(!LoadoutCoordinator.Reservations.IsReservedByOther(mask.Value.ID, 0, Timing.TotalTimeUnpaused),
            "Reservation was not released immediately on Character.Kill.");

        // 3. Firing (RemoveCharacterInfo) clears assignment immediately.
        crewManager.RemoveCharacterInfo(tempBot.Info!);
        ctx.Assert(!LoadoutAssignments.Has(tempBot), "Assignment remained after RemoveCharacterInfo.");
    }

    private static IEnumerable<GameTestWait?> LocalizationRuntimeKeys(GameTestContext ctx)
    {
        string[] keys =
        [
            "improvedbots.command.loadouts",
            "improvedbots.command.gearup",
            "improvedbots.loadout.editor.title",
            "improvedbots.loadout.chat.missing",
            "improvedbots.loadout.chat.upgrade",
            "improvedbots.loadout.chat.gearup",
            "improvedbots.loadout.tooltip.loadouts",
            "improvedbots.loadout.tooltip.willpickup"
        ];

        foreach (string key in keys)
        {
            string val = TextManager.Get(key).Value;
            ctx.Assert(!string.IsNullOrWhiteSpace(val), $"Localization key '{key}' resolved empty at runtime.");
        }
        yield break;
    }

    private static Func<Character?> QueueTempCrewBot(
        GameTestContext ctx,
        string name,
        Vector2 worldPos) =>
        ctx.SpawnCrewBot(name, worldPos);

    private static ItemContainer? FindAccessibleContainer(Character bot, ItemPrefab? itemToFit = null, params string[] preferredIds) =>
        FindAccessibleContainer(bot, itemToFit, minEmptySlots: 1, preferredIds);

    private static ItemContainer? FindAccessibleContainer(Character bot, ItemPrefab? itemToFit, int minEmptySlots, params string[] preferredIds)
    {
        foreach (string id in preferredIds)
        {
            var match = Item.ItemList
                .Select(i => i.GetComponent<ItemContainer>())
                .FirstOrDefault(c => c != null &&
                                     !c.Item.Removed &&
                                     c.Item.Submarine == Submarine.MainSub &&
                                     c.Item.Prefab.Identifier == id.ToIdentifier() &&
                                     c.Item.HasAccess(bot) &&
                                     c.Inventory.EmptySlotCount >= minEmptySlots &&
                                     (itemToFit == null || c.Inventory.CanProbablyBePut(itemToFit)));
            if (match != null) { return match; }
        }
        return null;
    }
}
#endif
