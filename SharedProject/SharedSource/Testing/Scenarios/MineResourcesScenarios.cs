#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using ImprovedBots.Core.LootCorpses;
using ImprovedBots.Core.MineResources;
using ImprovedBots.Loadout;
using ImprovedBots.LootCorpses;
using ImprovedBots.MineResources;
using ImprovedBots.Scheduling;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Testing.Scenarios;

/// <summary>
/// Live in-game integration tests for the Mine Resources feature.
/// </summary>
internal static class MineResourcesScenarios
{
    private const string SandboxSub = "Dugong";

    private static readonly string[] OrePrefabCandidates =
    {
        "iron", "copper", "tin", "lead", "titanium", "physicorium", "uranium", "thorium"
    };

    private static readonly string[] PlantPrefabCandidates =
    {
        "fiberplant", "elastinplant", "aquaticpoppy", "saltplant", "slimebacteria"
    };

    public static void Register()
    {
        GameTestRegistry.Register(new GameTest
        {
            Name = "mineresources.no_resources_in_range",
            Description = "Issuing Mine resources with no outside ores/plants in range keeps the bot inside.",
            TimeoutSeconds = 15f,
            RequiredSub = SandboxSub,
            Run = NoResourcesInRange
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "mineresources.inventory_full_preflight",
            Description = "Bot with full inventory and no matching partial stacks refuses without leaving sub.",
            TimeoutSeconds = 20f,
            RequiredSub = SandboxSub,
            Run = InventoryFullPreflight
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "mineresources.settings_range_filter",
            Description = "Adjusting MineResourcesSettings range excludes resources beyond the new radius.",
            TimeoutSeconds = 20f,
            RequiredSub = SandboxSub,
            Run = SettingsRangeFilter
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "mineresources.include_plants_filter",
            Description = "Harvest Plants While Mining excludes plant-only targets when disabled and accepts them when enabled.",
            TimeoutSeconds = 25f,
            RequiredSub = SandboxSub,
            Run = IncludePlantsFilter
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "mineresources.too_hurt_preflight",
            Description = "Bot below the low-health safety cutoff refuses outside mining without leaving the sub.",
            TimeoutSeconds = 20f,
            RequiredSub = SandboxSub,
            Run = TooHurtPreflight
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "mineresources.loose_ore_harvest_and_return",
            Description = "Bot equips diving gear, collects a loose outside ore, returns, stows suit, and drops the ore.",
            TimeoutSeconds = 150f,
            RequiredSub = SandboxSub,
            Run = LooseOreHarvestAndReturn
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "mineresources.standing_order_override_and_cancel",
            Description = "Mine resources overrides standing orders at priority 71 and cancels when a new vanilla order is issued.",
            TimeoutSeconds = 20f,
            RequiredSub = SandboxSub,
            Run = StandingOrderOverrideAndCancel
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "mineresources.scooter_borrow_and_return",
            Description = "When Grab Diving Scooter (Mining) is enabled, bot borrows a charged scooter, mines outside, and returns the scooter.",
            TimeoutSeconds = 150f,
            RequiredSub = SandboxSub,
            Run = ScooterBorrowAndReturn
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "mineresources.no_cutter_preflight",
            Description = "Attached ore with no available plasma cutter refuses without leaving the sub.",
            TimeoutSeconds = 25f,
            RequiredSub = SandboxSub,
            Run = NoCutterPreflight
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "mineresources.cutter_borrow_and_return",
            Description = "Bot borrows a fueled plasma cutter, cuts an attached outside ore, returns, and puts the cutter back in its cabinet.",
            TimeoutSeconds = 180f,
            RequiredSub = SandboxSub,
            Run = CutterBorrowAndReturn
        });
    }

    private static IEnumerable<GameTestWait?> NoResourcesInRange(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        DisableScooter(ctx);
        var sub = Submarine.MainSub!;
        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("MineTesterEmpty", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;
        RemoveCompetingOutsideResources(ctx, bot, keep: null);

        MineResourcesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Frames(5);

        ctx.Assert(!MineResourcesCoordinator.IsBotMining(bot), "Bot should not start mining when no resources are in range.");
        ctx.Assert(bot.CurrentHull != null, "Bot should remain inside the submarine.");
    }

    private static IEnumerable<GameTestWait?> InventoryFullPreflight(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        DisableScooter(ctx);
        var sub = Submarine.MainSub!;
        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("MineTesterFull", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        var wrenches = new List<SpawnHandle<Item>>();
        for (int i = 0; i < bot.Inventory.Capacity; i++)
        {
            if (bot.Inventory.SlotTypes[i] == InvSlotType.Any && !bot.Inventory.GetItemsAt(i).Any())
            {
                wrenches.Add(ctx.SpawnItem("wrench", bot.Inventory));
            }
        }
        yield return GameTestWait.Until(() => wrenches.All(w => w.IsSpawned), 10f, "fill bot pockets");

        string oreId = ResolveOrePrefabId(ctx);
        Vector2 outsidePos = GetOutsideAirlockPosition(sub);
        Item ore = SpawnOutsideResource(ctx, oreId, outsidePos, bot, includePlants: false);
        ctx.Assert(
            !MineResourcesHelpers.RequiresPlasmaCutter(ore),
            "Inventory-full preflight ore must be detached so cutter availability is irrelevant.");

        MineResourcesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Frames(5);

        ctx.Assert(!MineResourcesCoordinator.IsBotMining(bot), "Bot with full inventory and no partial stack match should refuse.");
        ctx.Assert(bot.CurrentHull != null, "Bot should stay inside.");
    }

    private static IEnumerable<GameTestWait?> SettingsRangeFilter(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        DisableScooter(ctx);
        var sub = Submarine.MainSub!;
        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("MineTesterRange", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        var bounds = LootCorpsesHelpers.GetSubWorldBounds(sub);
        // Place ore 25 m (2500 display units) outside right edge of sub.
        Vector2 farPos = new Vector2(bounds.MaxX + 2500f, (bounds.MinY + bounds.MaxY) * 0.5f);
        for (int i = 0; i < 10 && Hull.FindHull(farPos) != null; i++)
        {
            farPos.Y += 100f;
        }

        string oreId = ResolveOrePrefabId(ctx);
        SpawnOutsideResource(ctx, oreId, farPos, bot, includePlants: false);

        MineResourcesSettings.SetRangeMetersForTesting(15f);
        ctx.OnCleanup(() => MineResourcesSettings.SetRangeMetersForTesting(null));

        MineResourcesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Frames(5);
        ctx.Assert(!MineResourcesCoordinator.IsBotMining(bot), "Ore at 25 m should be ignored when range is 15 m.");

        MineResourcesSettings.SetRangeMetersForTesting(40f);
        MineResourcesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Frames(2);
        ctx.Assert(MineResourcesCoordinator.IsBotMining(bot), "Ore at 25 m should be accepted when range is 40 m.");

        MineResourcesCoordinator.StartOrToggle(bot, null, forceCancel: true);
    }

    private static IEnumerable<GameTestWait?> IncludePlantsFilter(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        DisableScooter(ctx);
        var sub = Submarine.MainSub!;
        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("MineTesterPlants", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        string plantId = ResolvePlantPrefabId(ctx);
        Vector2 outsidePos = GetOutsideAirlockPosition(sub);
        Item plant = SpawnOutsideResource(ctx, plantId, outsidePos, bot, includePlants: true);
        ctx.Assert(plant.HasTag(MineResourcesHelpers.PlantTag), "Plant prefab must carry the plant tag.");

        MineResourcesSettings.SetIncludePlantsForTesting(false);
        ctx.OnCleanup(() => MineResourcesSettings.SetIncludePlantsForTesting(null));

        MineResourcesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Frames(5);
        ctx.Assert(!MineResourcesCoordinator.IsBotMining(bot), "Plant-only target should be ignored when Harvest Plants is disabled.");

        MineResourcesSettings.SetIncludePlantsForTesting(true);
        MineResourcesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Frames(2);
        ctx.Assert(MineResourcesCoordinator.IsBotMining(bot), "Plant-only target should be accepted when Harvest Plants is enabled.");

        MineResourcesCoordinator.StartOrToggle(bot, null, forceCancel: true);
    }

    private static IEnumerable<GameTestWait?> TooHurtPreflight(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        DisableScooter(ctx);
        var sub = Submarine.MainSub!;
        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("MineTesterHurt", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        string oreId = ResolveOrePrefabId(ctx);
        Vector2 outsidePos = GetOutsideAirlockPosition(sub);
        SpawnOutsideResource(ctx, oreId, outsidePos, bot, includePlants: false);

        for (int i = 0; i < 30 && bot.HealthPercentage >= LootCorpsesConfig.MinHealthAbortPercent && !bot.IsDead; i++)
        {
            bot.CharacterHealth.ApplyAffliction(
                bot.AnimController.MainLimb,
                AfflictionPrefab.InternalDamage.Instantiate(8f));
        }

        ctx.Assert(!bot.IsDead, "Hurt-preflight bot must stay alive.");
        ctx.Assert(
            bot.HealthPercentage < LootCorpsesConfig.MinHealthAbortPercent,
            $"Bot health {bot.HealthPercentage:0.#}% must be below {LootCorpsesConfig.MinHealthAbortPercent}%.");

        MineResourcesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Frames(5);

        ctx.Assert(!MineResourcesCoordinator.IsBotMining(bot), "Hurt bot should refuse outside mining.");
        ctx.Assert(bot.CurrentHull != null, "Hurt bot should stay inside.");
    }

    private static IEnumerable<GameTestWait?> LooseOreHarvestAndReturn(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        DisableScooter(ctx);
        var sub = Submarine.MainSub!;
        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("MineTesterLoose", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        string oreId = ResolveOrePrefabId(ctx);
        Vector2 outsidePos = GetOutsideAirlockPosition(sub) + new Vector2(80f, 0f);
        Item ore = SpawnOutsideResource(ctx, oreId, outsidePos, bot, includePlants: false);
        ctx.Assert(!MineResourcesHelpers.RequiresPlasmaCutter(ore), "Happy-path ore must be detached (no cutter phase).");

        MineResourcesCoordinator.StartOrToggle(bot, null);
        ctx.Assert(MineResourcesCoordinator.IsBotMining(bot), "Bot should begin mining.");

        yield return WaitForMiningCompletion(ctx, bot, 140f, "bot finishes mining and returns");

        ctx.Info($"After mine: botHull={bot.CurrentHull?.RoomName}, oreParent={ore.ParentInventory?.Owner}, oreSub={ore.Submarine?.Info?.Name}");
        ctx.Assert(bot.CurrentHull != null && bot.Submarine == sub, "Bot should be back inside the submarine.");
        ctx.Assert(ore.ParentInventory == null && ore.Submarine == sub, "Mined ore should be dropped on the sub floor.");
        ctx.Assert(bot.Inventory.FindEquippedItemByTag(Tags.HeavyDivingGear) == null, "Diving suit should be stowed/removed on return.");
    }

    private static IEnumerable<GameTestWait?> StandingOrderOverrideAndCancel(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        DisableScooter(ctx);
        var sub = Submarine.MainSub!;
        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("MineTesterOrders", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;
        var hai = (HumanAIController)bot.AIController;

        string oreId = ResolveOrePrefabId(ctx);
        Vector2 outsidePos = GetOutsideAirlockPosition(sub) + new Vector2(120f, 0f);
        SpawnOutsideResource(ctx, oreId, outsidePos, bot, includePlants: false);

        var cleanupPrefab = OrderPrefab.Prefabs["cleanupitems".ToIdentifier()];
        hai.ObjectiveManager.SetOrder(new Order(cleanupPrefab, Identifier.Empty, null, orderGiver: null), speak: false);
        yield return GameTestWait.Frames(2);

        MineResourcesCoordinator.StartOrToggle(bot, null);
        ctx.Assert(MineResourcesCoordinator.IsBotMining(bot), "Mine resources should override standing order.");
        yield return GameTestWait.Until(
            () => hai.ObjectiveManager.CurrentObjective is MineResourcesObjective,
            5f,
            "MineResourcesObjective becomes CurrentObjective");

        var waitPrefab = OrderPrefab.Prefabs["wait".ToIdentifier()];
        hai.ObjectiveManager.SetOrder(new Order(waitPrefab, Identifier.Empty, null, orderGiver: null), speak: false);
        yield return GameTestWait.Frames(2);

        ctx.Assert(!MineResourcesCoordinator.IsBotMining(bot), "Issuing a new vanilla order should cancel Mine resources.");
    }

    private static IEnumerable<GameTestWait?> ScooterBorrowAndReturn(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("MineTesterScooter", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        Item? cabinet = Item.ItemList.FirstOrDefault(it =>
            it.Submarine == sub &&
            it.CurrentHull != null &&
            !it.HasTag(Tags.DontTakeItems) &&
            !it.HasTag(Tags.DivingGear) &&
            it.HasAccess(bot) &&
            it.GetComponent<ItemContainer>() is { Inventory: not null } cont &&
            !cont.Inventory.IsFull() &&
            cont.DrawInventory);
        ctx.Assert(cabinet != null, "No accessible cabinet with empty space found on sub.");

        var cabinetInv = cabinet!.GetComponent<ItemContainer>()!.Inventory;
        var scooter = ctx.SpawnItem("underwaterscooter", cabinetInv);
        yield return GameTestWait.Until(() => scooter.IsSpawned, 10f, "spawn scooter");

        var battery = ctx.SpawnItem("batterycell", scooter.Value!.OwnInventory!);
        yield return GameTestWait.Until(() => battery.IsSpawned, 10f, "spawn scooter battery");

        string oreId = ResolveOrePrefabId(ctx);
        Vector2 outsidePos = GetOutsideAirlockPosition(sub) + new Vector2(80f, 0f);
        Item ore = SpawnOutsideResource(ctx, oreId, outsidePos, bot, includePlants: false);

        MineResourcesSettings.SetUseScooterForTesting(false);
        ctx.OnCleanup(() => MineResourcesSettings.SetUseScooterForTesting(null));

        MineResourcesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Frames(5);
        ctx.Assert(!LootCorpsesHelpers.BotHasScooter(bot), "Bot must not grab scooter when mining scooter setting is disabled.");
        MineResourcesCoordinator.StartOrToggle(bot, null, forceCancel: true);
        yield return GameTestWait.Frames(2);

        MineResourcesSettings.SetUseScooterForTesting(true);
        MineResourcesCoordinator.StartOrToggle(bot, null);
        ctx.Assert(MineResourcesCoordinator.IsBotMining(bot), "Bot should begin mining with scooter enabled.");

        yield return WaitForMiningCompletion(ctx, bot, 140f, "bot finishes mining and returns scooter");

        ctx.Assert(bot.CurrentHull != null && bot.Submarine == sub, "Bot should be back inside the submarine.");
        ctx.Assert(ore.ParentInventory == null && ore.Submarine == sub, "Mined ore should be dropped on the sub floor.");
        ctx.Assert(!LootCorpsesHelpers.BotHasScooter(bot), "Bot should no longer carry the borrowed scooter.");
        ctx.Assert(scooter.Value!.ParentInventory == cabinetInv, "Borrowed scooter should be returned to its original cabinet.");
    }

    private static IEnumerable<GameTestWait?> NoCutterPreflight(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        DisableScooter(ctx);
        DisablePlants(ctx);
        var sub = Submarine.MainSub!;
        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("MineTesterNoCutter", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        ReserveExistingCutters(ctx, bot);

        string oreId = ResolveOrePrefabId(ctx);
        Vector2 outsidePos = GetOutsideAirlockPosition(sub) + new Vector2(80f, 0f);
        Item ore = SpawnAttachedOre(ctx, oreId, outsidePos, bot);
        ctx.Assert(MineResourcesHelpers.RequiresPlasmaCutter(ore), "No-cutter ore must require a plasma cutter.");

        MineResourcesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Frames(5);

        ctx.Assert(!MineResourcesCoordinator.IsBotMining(bot), "Bot should refuse mining when only attached ores are in range and no cutter is available.");
        ctx.Assert(bot.CurrentHull != null, "Bot should stay inside.");
    }

    private static IEnumerable<GameTestWait?> CutterBorrowAndReturn(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        DisableScooter(ctx);
        DisablePlants(ctx);
        var sub = Submarine.MainSub!;
        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("MineTesterCutter", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        // Hide stock cutters so the bot must borrow the one we spawn and return to our cabinet.
        ReserveExistingCutters(ctx, bot);

        Item? cabinet = Item.ItemList.FirstOrDefault(it =>
            it.Submarine == sub &&
            it.CurrentHull != null &&
            !it.HasTag(Tags.DontTakeItems) &&
            !it.HasTag(Tags.DivingGear) &&
            it.HasAccess(bot) &&
            it.GetComponent<ItemContainer>() is { Inventory: not null } cont &&
            cont.Inventory.CanProbablyBePut(ctx.RequireItemPrefab("plasmacutter")) &&
            cont.Inventory.EmptySlotCount >= 1 &&
            cont.DrawInventory);
        ctx.Assert(cabinet != null, "No accessible cabinet that can hold a plasma cutter found on sub.");

        var cabinetInv = cabinet!.GetComponent<ItemContainer>()!.Inventory;
        var cutter = ctx.SpawnItem("plasmacutter", cabinetInv);
        yield return GameTestWait.Until(() => cutter.IsSpawned, 10f, "spawn plasma cutter");

        var oxygen = ctx.SpawnItem("oxygentank", cutter.Value!.OwnInventory!);
        yield return GameTestWait.Until(() => oxygen.IsSpawned, 10f, "spawn cutter oxygen tank");
        ctx.Assert(MineResourcesHelpers.IsCutterFueled(cutter.Value), "Spawned plasma cutter must be fueled.");

        // FindBestAvailableCutterOnSub reads ItemIndex; rebuild so the freshly spawned cutter is visible
        // (stock cutters keep the cuttingequipment bucket non-empty, so the helper won't auto-rebuild).
        ItemIndex.Rebuild();

        string oreId = ResolveOrePrefabId(ctx);
        Vector2 outsidePos = GetOutsideAirlockPosition(sub) + new Vector2(80f, 0f);
        Item ore = SpawnAttachedOre(ctx, oreId, outsidePos, bot);

        var homeSub = LootCorpsesHelpers.ResolveHomeSub(bot, out var allowedSubs);
        ctx.Assert(homeSub != null, "Bot must resolve a home submarine.");
        Item? indexedCutter = MineResourcesHelpers.FindBestAvailableCutterOnSub(bot, allowedSubs, Timing.TotalTimeUnpaused);
        ctx.Assert(
            indexedCutter == cutter.Value,
            $"Preflight must see the spawned cabinet cutter (found={indexedCutter?.Prefab.Identifier.Value ?? "null"}#{indexedCutter?.ID}).");

        MineResourcesCoordinator.StartOrToggle(bot, null);
        ctx.Assert(MineResourcesCoordinator.IsBotMining(bot), "Bot should begin mining with a fueled cutter available.");

        yield return WaitForMiningCompletion(ctx, bot, 170f, "bot finishes cutting ore and returns cutter");

        ctx.Info($"After cut: botHull={bot.CurrentHull?.RoomName}, oreParent={ore.ParentInventory?.Owner}, oreSub={ore.Submarine?.Info?.Name}, cutterParent={cutter.Value!.ParentInventory?.Owner}");
        ctx.Assert(bot.CurrentHull != null && bot.Submarine == sub, "Bot should be back inside the submarine.");
        ctx.Assert(ore.ParentInventory == null && ore.Submarine == sub, "Cut ore should be dropped on the sub floor.");
        ctx.Assert(cutter.Value!.ParentInventory == cabinetInv, "Borrowed plasma cutter should be returned to its original cabinet.");
        ctx.Assert(bot.Inventory.FindEquippedItemByTag(Tags.HeavyDivingGear) == null, "Diving suit should be stowed/removed on return.");
        ctx.Assert(
            bot.Inventory.FindAllItems(MineResourcesHelpers.IsPlasmaCutterItem, recursive: true).Count == 0,
            "Bot should no longer carry the borrowed plasma cutter.");
    }

    private static void DisableScooter(GameTestContext ctx)
    {
        MineResourcesSettings.SetUseScooterForTesting(false);
        ctx.OnCleanup(() => MineResourcesSettings.SetUseScooterForTesting(null));
    }

    private static void DisablePlants(GameTestContext ctx)
    {
        MineResourcesSettings.SetIncludePlantsForTesting(false);
        ctx.OnCleanup(() => MineResourcesSettings.SetIncludePlantsForTesting(null));
    }

    /// <summary>
    /// Remove every eligible outside mining target except <paramref name="keep"/> so the bot
    /// cannot finish (or stall) on a natural level mineral.
    /// </summary>
    private static void RemoveCompetingOutsideResources(GameTestContext ctx, Character bot, Item? keep)
    {
        int removed = 0;
        foreach (Item item in Item.ItemList.ToArray())
        {
            if (item == null || item.Removed || ReferenceEquals(item, keep)) { continue; }
            if (item.Submarine != null || item.CurrentHull != null) { continue; }
            if (!MineResourcesHelpers.IsEligibleResourceItem(item, bot, includePlants: true)) { continue; }

            Entity.Spawner?.AddEntityToRemoveQueue(item);
            removed++;
        }

        Entity.Spawner?.Update();
        ctx.Info($"Removed {removed} competing outside resource(s).");
    }

    /// <summary>
    /// Reserves every existing plasma cutter so preflight / grab logic cannot use stock Dugong tools.
    /// Uses a long TTL and releases on cleanup so later scenarios are unaffected.
    /// </summary>
    private static void ReserveExistingCutters(GameTestContext ctx, Character bot)
    {
        const ushort fakeOwnerId = ushort.MaxValue;
        const double ttlSeconds = 300.0;
        var reservedIds = new List<ushort>();
        double now = Timing.TotalTimeUnpaused;

        foreach (Item item in Item.ItemList)
        {
            if (!MineResourcesHelpers.IsPlasmaCutterItem(item) || item.Removed) { continue; }
            if (item.GetRootInventoryOwner() is Character owner && owner == bot) { continue; }

            if (LoadoutCoordinator.Reservations.TryReserve(item.ID, fakeOwnerId, now, ttlSeconds))
            {
                reservedIds.Add(item.ID);
            }
        }

        ctx.Info($"Reserved {reservedIds.Count} existing plasma cutter(s) away from the mining bot.");
        ctx.OnCleanup(() =>
        {
            for (int i = 0; i < reservedIds.Count; i++)
            {
                LoadoutCoordinator.Reservations.Release(reservedIds[i], fakeOwnerId);
            }
        });
    }

    private static Item SpawnAttachedOre(GameTestContext ctx, string prefabId, Vector2 worldPos, Character bot)
    {
        Item ore = SpawnOutsideResource(ctx, prefabId, worldPos, bot, includePlants: false);
        var holdable = ore.GetComponent<Holdable>();
        ctx.Assert(holdable != null, $"Ore '{prefabId}' must have a Holdable component to attach.");
        ctx.Assert(
            MineResourcesHelpers.GetLevelResourceComponent(ore) != null,
            $"Ore '{prefabId}' must have a LevelResource component.");

        holdable!.Attached = true;
        ctx.Assert(MineResourcesHelpers.IsLevelResourceAttached(ore), "Ore Holdable.Attached must report as attached.");
        ctx.Assert(MineResourcesHelpers.RequiresPlasmaCutter(ore), "Attached ore must require a plasma cutter.");
        ctx.Assert(
            MineResourcesHelpers.IsEligibleResourceItem(ore, bot, includePlants: false),
            "Attached ore must remain an eligible mining target.");
        ctx.Info($"Attached ore '{prefabId}' (#{ore.ID}) for cutter scenarios.");
        return ore;
    }

    private static GameTestWait WaitForMiningCompletion(GameTestContext ctx, Character bot, float timeoutSeconds, string description)
    {
        MineResourcesPhase? lastPhase = null;
        double nextHeartbeat = Timing.TotalTimeUnpaused + 15.0;
        return GameTestWait.Until(() =>
        {
            var obj = MineResourcesCoordinator.GetActiveObjective(bot);
            double now = Timing.TotalTimeUnpaused;
            if (obj != null && (obj.Phase != lastPhase || now >= nextHeartbeat))
            {
                lastPhase = obj.Phase;
                nextHeartbeat = now + 15.0;
                var om = (bot.AIController as HumanAIController)?.ObjectiveManager;
                string curObj = om?.CurrentObjective?.DebugTag ?? "none";
                string leafObj = om?.CurrentObjective?.GetSubObjectivesRecursive(true).LastOrDefault()?.DebugTag ?? "none";
                ctx.Info($"[{bot.Name}] Phase -> {obj.Phase} (reason={obj.LastTransitionReason}, hull={bot.CurrentHull?.RoomName ?? "outside"}, pos={bot.WorldPosition}, activeObj={curObj}, leaf={leafObj})");
            }
            return !MineResourcesCoordinator.IsBotMining(bot);
        }, timeoutSeconds, description);
    }

    private static string ResolveOrePrefabId(GameTestContext ctx)
    {
        foreach (string id in OrePrefabCandidates)
        {
            if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var prefab) &&
                prefab != null &&
                prefab.Tags.Contains(MineResourcesHelpers.OreTag))
            {
                return id;
            }
        }

        throw ctx.Fail(
            "No ore-tagged mineral prefab found among candidates: " + string.Join(", ", OrePrefabCandidates));
    }

    private static string ResolvePlantPrefabId(GameTestContext ctx)
    {
        foreach (string id in PlantPrefabCandidates)
        {
            if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var prefab) &&
                prefab != null &&
                prefab.Tags.Contains(MineResourcesHelpers.PlantTag))
            {
                return id;
            }
        }

        throw ctx.Fail(
            "No plant-tagged prefab found among candidates: " + string.Join(", ", PlantPrefabCandidates));
    }

    private static Item SpawnOutsideResource(
        GameTestContext ctx,
        string prefabId,
        Vector2 worldPos,
        Character bot,
        bool includePlants)
    {
        var prefab = ItemPrefab.Find(null, prefabId.ToIdentifier());
        ctx.Assert(prefab != null, $"ItemPrefab '{prefabId}' not found.");

        Item? spawned = null;
        Entity.Spawner!.AddItemToSpawnQueue(prefab!, worldPos, onSpawned: item =>
        {
            spawned = item;
            if (item?.body != null)
            {
                item.body.FarseerBody.IgnoreGravity = true;
                item.body.LinearVelocity = Vector2.Zero;
            }
        });
        Entity.Spawner.Update();
        ctx.Assert(spawned != null && !spawned.Removed, $"Failed to spawn '{prefabId}' in world.");

        // Plants often require LevelResource or an attached Pickable/Holdable to be eligible.
        if (spawned!.HasTag(MineResourcesHelpers.PlantTag) &&
            !MineResourcesHelpers.IsEligibleResourceItem(spawned, bot, includePlants: true))
        {
            var holdable = spawned.GetComponent<Holdable>();
            if (holdable != null)
            {
                holdable.Attached = true;
            }
        }

        ctx.Assert(
            MineResourcesHelpers.IsEligibleResourceItem(spawned, bot, includePlants),
            $"Spawned '{prefabId}' at {worldPos} is not an eligible mining resource " +
            $"(sub={spawned.Submarine?.Info?.Name ?? "null"}, hull={spawned.CurrentHull?.RoomName ?? "null"}, " +
            $"attached={MineResourcesHelpers.IsLevelResourceAttached(spawned)}, " +
            $"levelResource={MineResourcesHelpers.GetLevelResourceComponent(spawned) != null}).");
        ctx.Assert(
            spawned.Submarine == null && spawned.CurrentHull == null,
            $"Resource must spawn outside sub (sub={spawned.Submarine}, hull={spawned.CurrentHull}).");

        ctx.OnCleanup(() =>
        {
            if (spawned != null && !spawned.Removed)
            {
                Entity.Spawner?.AddEntityToRemoveQueue(spawned);
            }
        });
        // Natural DevSandbox minerals must not steal or stall the scenario after our target is handled.
        RemoveCompetingOutsideResources(ctx, bot, keep: spawned);
        ctx.Info($"Spawned outside resource '{prefabId}' at {spawned.WorldPosition}.");
        return spawned;
    }

    private static Hull? FindDryInteriorHull(Submarine sub)
    {
        Hull? airlock = Hull.HullList.FirstOrDefault(h => h.Submarine == sub && h.IsAirlock);
        Hull? bestWithSuitLocker = null;
        float bestWithSuitLockerDistSq = float.MaxValue;
        Hull? bestDry = null;
        float bestDryDistSq = float.MaxValue;

        foreach (Hull hull in Hull.HullList)
        {
            if (hull.Submarine != sub || hull.IsWetRoom || hull.WaterPercentage >= 5f) { continue; }

            float distSq = airlock != null
                ? Vector2.DistanceSquared(hull.WorldPosition, airlock.WorldPosition)
                : 0f;

            bool hasSuitLocker = Item.ItemList.Any(it =>
                it.CurrentHull == hull &&
                it.HasTag("diving".ToIdentifier()) &&
                it.GetComponent<ItemContainer>() != null);

            if (hasSuitLocker && distSq < bestWithSuitLockerDistSq)
            {
                bestWithSuitLocker = hull;
                bestWithSuitLockerDistSq = distSq;
            }
            if (distSq < bestDryDistSq)
            {
                bestDry = hull;
                bestDryDistSq = distSq;
            }
        }

        return bestWithSuitLocker ?? bestDry;
    }

    private static Vector2 GetOutsideAirlockPosition(Submarine sub)
    {
        var bounds = LootCorpsesHelpers.GetSubWorldBounds(sub);
        float x = (bounds.MinX + bounds.MaxX) * 0.5f;
        foreach (Hull hull in Hull.HullList)
        {
            if (hull.Submarine == sub && hull.IsAirlock)
            {
                x = hull.WorldPosition.X;
                break;
            }
        }

        var pos = new Vector2(x, bounds.MaxY + 180f);
        for (int i = 0; i < 10 && Hull.FindHull(pos) != null; i++)
        {
            pos.Y += 100f;
        }
        return pos;
    }
}
#endif
