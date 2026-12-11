#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using ImprovedBots.Common;
using ImprovedBots.Core.Loot;
using ImprovedBots.Core.MineResources;
using ImprovedBots.Core.Spatial;
using ImprovedBots.Loadout;
using ImprovedBots.Loot;
using ImprovedBots.LootCorpses;
using ImprovedBots.MineResources;
using ImprovedBots.Scheduling;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Testing.Scenarios;

/// <summary>
/// Live in-game tests for <see cref="Navigation.OpenWaterNavigator"/> cave/ice pathfinding:
/// detour around permanent rock, plasma breakthrough of ice walls, and unreachable walled-off targets.
/// </summary>
internal static class OutsideNavScenarios
{
    private const string SandboxSub = "Dugong";

    private static readonly string[] OrePrefabCandidates =
    {
        "iron", "copper", "tin", "lead", "titanium", "physicorium", "uranium", "thorium"
    };

    public static void Register()
    {
        GameTestRegistry.Register(new GameTest
        {
            Name = "outsidenav.cavewall_detour",
            Description = "Permanent rock wall blocking the direct swim forces OpenWaterNavigator to detour; tagged loot is retrieved and the wall stays intact.",
            TimeoutSeconds = 170f,
            RequiredSub = SandboxSub,
            Run = CaveWallDetour
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "outsidenav.icewall_breakthrough",
            Description = "Ice wall sealing a rock chamber forces plasma breakthrough; bot cuts ice, harvests attached ore inside, and returns gear.",
            TimeoutSeconds = 200f,
            RequiredSub = SandboxSub,
            Run = IceWallBreakthrough
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "outsidenav.walled_off_unreachable",
            Description = "Loot sealed inside a permanent rock box is reported unreachable; looter skips it and returns idle without retrieving it.",
            TimeoutSeconds = 120f,
            RequiredSub = SandboxSub,
            Run = WalledOffUnreachable
        });
    }

    // -------------------------------------------------------------------------
    // Scenarios
    // -------------------------------------------------------------------------

    private static IEnumerable<GameTestWait?> CaveWallDetour(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("OutsideNavDetour", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(
            () => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null,
            10f,
            "spawn crew bot");
        var bot = getBot()!;

        Vector2 airlockOutside = GetOutsideAirlockPosition(sub);
        // Direct path from airlock exit toward loot is blocked by a freestanding rock slab;
        // open water on both sides lets A* detour. Keep the slab thick enough that Farseer
        // accepts the triangle fixtures (area must be >= 1 sim² ≈ 100x100 display).
        Vector2 wallCenter = airlockOutside + new Vector2(0f, 320f);
        Vector2 lootPos = airlockOutside + new Vector2(0f, 620f);

        var wall = SpawnPermanentWall(
            ctx,
            wallCenter,
            width: 700f,
            height: 220f,
            label: "detour rock slab");
        AssertWallBlocksRay(ctx, airlockOutside, lootPos, "detour rock slab");

        Item loot = SpawnWorldItem(ctx, "alienblood", lootPos);
        yield return GameTestWait.Frames(2);

        ctx.Assert(LootCoordinator.SetItemTagged(loot, null, tag: true), "Tag loot past the rock slab.");
        LootCoordinator.SetLooter(bot, null, assign: true, speak: false);

        yield return WaitForLooterIdleWithNoActiveWork(ctx, bot, 155f, "retrieve loot via cave-wall detour");

        ctx.Assert(loot.Submarine == sub && loot.CurrentHull != null, "Loot past the rock slab should be aboard Dugong.");
        ctx.Assert(bot.Submarine == sub && bot.CurrentHull != null, "Looter should return inside Dugong.");
        ctx.Assert(wall.Body != null && wall.Cells.Count > 0, "Permanent rock slab must remain intact after the detour.");
        ctx.Assert(!TaggedLootRegistry.IsTagged(loot.ID), "Loot item should be untagged after pickup.");
    }

    private static IEnumerable<GameTestWait?> IceWallBreakthrough(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        DisableMiningScooter(ctx);
        DisableMiningPlants(ctx);
        var sub = Submarine.MainSub!;

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("OutsideNavIce", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        ReserveExistingCutters(ctx, bot);
        Item cabinet = FindCutterCabinet(ctx, bot, sub);
        var cabinetInv = cabinet.GetComponent<ItemContainer>()!.Inventory;
        var cutter = ctx.SpawnItem("plasmacutter", cabinetInv);
        yield return GameTestWait.Until(() => cutter.IsSpawned, 10f, "spawn plasma cutter");
        var oxygen = ctx.SpawnItem("oxygentank", cutter.Value!.OwnInventory!);
        yield return GameTestWait.Until(() => oxygen.IsSpawned, 10f, "spawn cutter oxygen tank");
        ctx.Assert(MineResourcesHelpers.IsCutterFueled(cutter.Value), "Spawned plasma cutter must be fueled.");
        ItemIndex.Rebuild();

        Vector2 airlockOutside = GetOutsideAirlockPosition(sub);
        Vector2 chamberCenter = airlockOutside + new Vector2(0f, 560f);
        // Rock U-chamber: left/right/back permanent walls. Ice seals the front (airlock-facing) opening.
        // Thickness stays well above the Farseer min-triangle-area threshold.
        const float halfW = 280f;
        const float halfH = 260f;
        const float thickness = 200f;

        SpawnPermanentWall(ctx,
            chamberCenter + new Vector2(-halfW - thickness * 0.5f, 0f),
            width: thickness,
            height: halfH * 2f + thickness,
            label: "chamber left");
        SpawnPermanentWall(ctx,
            chamberCenter + new Vector2(halfW + thickness * 0.5f, 0f),
            width: thickness,
            height: halfH * 2f + thickness,
            label: "chamber right");
        SpawnPermanentWall(ctx,
            chamberCenter + new Vector2(0f, halfH + thickness * 0.5f),
            width: halfW * 2f + thickness * 2f,
            height: thickness,
            label: "chamber back");

        Vector2 iceCenter = chamberCenter + new Vector2(0f, -halfH - thickness * 0.5f);
        var ice = SpawnIceWall(
            ctx,
            iceCenter,
            width: halfW * 2f + 40f,
            height: thickness,
            health: 100f,
            label: "chamber ice door");

        AssertWallBlocksRay(ctx, airlockOutside, chamberCenter, "chamber ice door");

        // Keep the mission focused on the chamber ore — natural level minerals would otherwise
        // let the bot finish without ever approaching the ice door.
        RemoveCompetingOutsideResources(ctx, bot, keep: null);

        string oreId = ResolveOrePrefabId(ctx);
        Item ore = SpawnAttachedOre(ctx, oreId, chamberCenter, bot);
        RemoveCompetingOutsideResources(ctx, bot, keep: ore);

        var subBounds = BotLootAndReturnHelpers.GetSubWorldBounds(sub);
        float distDisplay = MathF.Sqrt(BoundsMath.DistanceSquaredToBounds(chamberCenter.X, chamberCenter.Y, subBounds));
        float neededRange = distDisplay / BoundsMath.DisplayUnitsPerMeter + 25f;
        MineResourcesSettings.SetRangeMetersForTesting(MathF.Max(neededRange, 40f));
        ctx.OnCleanup(() => MineResourcesSettings.SetRangeMetersForTesting(null));
        ctx.Info($"Mining range set to {MineResourcesSettings.RangeMeters:F0} m for chamber ore.");

        MineResourcesCoordinator.StartOrToggle(bot, null);
        ctx.Assert(MineResourcesCoordinator.IsBotMining(bot), "Bot should begin mining with a fueled cutter and sealed chamber ore.");

        MineResourcesPhase? lastPhase = null;
        string lastNav = string.Empty;
        yield return GameTestWait.Until(() =>
        {
            var obj = MineResourcesCoordinator.GetActiveObjective(bot);
            if (obj != null && obj.Phase != lastPhase)
            {
                lastPhase = obj.Phase;
                ctx.Info($"[{bot.Name}] Phase -> {obj.Phase} (reason={obj.LastTransitionReason}, iceDestroyed={ice.Destroyed}, iceHp={ice.Health:F0}, oreSub={ore.Submarine?.Info?.Name ?? "outside"}, hull={bot.CurrentHull?.RoomName ?? "outside"})");
            }

            string nav = obj?.DescribeOpenWaterNavForTesting() ?? string.Empty;
            if (!string.IsNullOrEmpty(nav) && nav != lastNav)
            {
                lastNav = nav;
                ctx.Info($"[{bot.Name}] Nav: {nav}");
            }

            return !MineResourcesCoordinator.IsBotMining(bot);
        }, 185f, "bot finishes ice breakthrough mining and returns");

        ctx.Info($"After breakthrough: iceDestroyed={ice.Destroyed}, iceHp={ice.Health:F0}, oreSub={ore.Submarine?.Info?.Name}, oreParent={ore.ParentInventory?.Owner}, cutterParent={cutter.Value!.ParentInventory?.Owner}");
        ctx.Assert(ore.ParentInventory == null && ore.Submarine == sub, "Chamber ore should be dropped on the sub floor.");
        ctx.Assert(ice.Destroyed, "Ice door should be destroyed after plasma breakthrough.");
        ctx.Assert(bot.CurrentHull != null && bot.Submarine == sub, "Bot should be back inside the submarine.");
        ctx.Assert(cutter.Value!.ParentInventory == cabinetInv, "Borrowed plasma cutter should be returned to its original cabinet.");
    }

    private static IEnumerable<GameTestWait?> WalledOffUnreachable(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("OutsideNavUnreach", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(
            () => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null,
            10f,
            "spawn crew bot");
        var bot = getBot()!;

        Vector2 airlockOutside = GetOutsideAirlockPosition(sub);
        Vector2 boxCenter = airlockOutside + new Vector2(0f, 520f);
        const float half = 220f;
        const float thickness = 200f;

        SpawnPermanentWall(ctx, boxCenter + new Vector2(0f, half), width: half * 2f + thickness, height: thickness, label: "box top");
        SpawnPermanentWall(ctx, boxCenter + new Vector2(0f, -half), width: half * 2f + thickness, height: thickness, label: "box bottom");
        SpawnPermanentWall(ctx, boxCenter + new Vector2(-half, 0f), width: thickness, height: half * 2f, label: "box left");
        SpawnPermanentWall(ctx, boxCenter + new Vector2(half, 0f), width: thickness, height: half * 2f, label: "box right");

        AssertWallBlocksRay(ctx, airlockOutside, boxCenter, "sealed rock box");

        Item loot = SpawnWorldItem(ctx, "alienblood", boxCenter);
        yield return GameTestWait.Frames(2);

        ctx.Assert(LootCoordinator.SetItemTagged(loot, null, tag: true), "Tag loot sealed inside the rock box.");
        LootCoordinator.SetLooter(bot, null, assign: true, speak: false);

        // Bot should leave, conclude the sealed item is unreachable, skip it, and settle idle aboard
        // without bringing the item back.
        yield return GameTestWait.Until(() =>
        {
            var obj = FindLootObjective(bot);
            bool idle = obj == null ||
                        (obj.Phase == LootPhase.Idle && !obj.DrainingOnUnassign) ||
                        !LootCoordinator.IsBotActivelyLooting(bot);
            return idle && bot.CurrentHull != null;
        }, 100f, "looter skips unreachable sealed loot and returns idle");

        ctx.Assert(bot.Submarine == sub && bot.CurrentHull != null, "Looter should end inside Dugong.");
        ctx.Assert(
            loot.Submarine == null && loot.CurrentHull == null,
            "Sealed loot must remain outside (never retrieved).");
        ctx.Assert(
            LootCoordinator.IsLooter(bot),
            "Looter should stay assigned on standby after skipping the unreachable target.");
    }

    // -------------------------------------------------------------------------
    // Wall / ice helpers
    // -------------------------------------------------------------------------

    private static List<Vector2> LocalRectVertices(float width, float height)
    {
        float hx = width * 0.5f;
        float hy = height * 0.5f;
        // GiftWrap is unnecessary for an axis-aligned rect; keep winding CCW.
        return new List<Vector2>
        {
            new(-hx, -hy),
            new(hx, -hy),
            new(hx, hy),
            new(-hx, hy)
        };
    }

    /// <summary>
    /// Spawn a permanent (non-destructible) rock slab using the same local-vert + Body.Position
    /// pattern as vanilla <c>Level.CreateIceChunk</c>, so Farseer fixtures land in world space.
    /// </summary>
    private static LevelWall SpawnPermanentWall(
        GameTestContext ctx,
        Vector2 center,
        float width,
        float height,
        string label)
    {
        ctx.Assert(Level.Loaded != null, "Level.Loaded required to spawn test walls.");
        ctx.Assert(width * height >= 20000f, $"Wall '{label}' too small for Farseer fixtures (need width*height >= 20000 display²).");

        var wall = new LevelWall(LocalRectVertices(width, height), Color.Gray, Level.Loaded, giftWrap: false);
        wall.Body.Position = ConvertUnits.ToSimUnits(center);
        wall.Cells.ForEach(c => c.Translation = center);
        wall.Body.BodyType = BodyType.Static;
        wall.Body.FixedRotation = true;
        wall.Body.IgnoreGravity = true;
        wall.Body.SleepingAllowed = false;
        Level.Loaded!.ExtraWalls.Add(wall);

        int fixtures = CountFixtures(wall.Body);
        ctx.Info($"Spawned permanent wall '{label}' center={center} size={width}x{height} fixtures={fixtures}.");
        ctx.Assert(fixtures > 0, $"Permanent wall '{label}' was created with 0 Farseer fixtures (not collidable).");
        ctx.OnCleanup(() => RemoveWall(wall));
        return wall;
    }

    /// <summary>
    /// Spawn destructible ice using the same setup as vanilla <c>Level.CreateIceChunk</c>.
    /// </summary>
    private static DestructibleLevelWall SpawnIceWall(
        GameTestContext ctx,
        Vector2 center,
        float width,
        float height,
        float health,
        string label)
    {
        ctx.Assert(Level.Loaded != null, "Level.Loaded required to spawn ice walls.");
        ctx.Assert(width * height >= 20000f, $"Ice '{label}' too small for Farseer fixtures (need width*height >= 20000 display²).");

        var ice = new DestructibleLevelWall(
            LocalRectVertices(width, height),
            Color.LightCyan,
            Level.Loaded,
            health,
            giftWrap: false);
        ice.Body.Position = ConvertUnits.ToSimUnits(center);
        ice.Cells.ForEach(c => c.Translation = center);
        ice.Body.BodyType = BodyType.Static;
        ice.Body.FixedRotation = true;
        ice.Body.IgnoreGravity = true;
        ice.Body.SleepingAllowed = false;
        ice.Body.Mass *= 10f;
        Level.Loaded!.ExtraWalls.Add(ice);

        int fixtures = CountFixtures(ice.Body);
        ctx.Info($"Spawned ice wall '{label}' hp={ice.Health:F0} center={center} size={width}x{height} fixtures={fixtures}.");
        ctx.Assert(fixtures > 0, $"Ice wall '{label}' was created with 0 Farseer fixtures (not collidable).");
        ctx.Assert(ice.Cells.All(c => c.IsDestructible), $"Ice wall '{label}' cells must be marked IsDestructible.");
        ctx.OnCleanup(() => RemoveWall(ice));
        return ice;
    }

    private static int CountFixtures(Body? body) => body?.FixtureList?.Count ?? 0;

    private static void AssertWallBlocksRay(GameTestContext ctx, Vector2 fromWorld, Vector2 toWorld, string label)
    {
        Body? hit = Submarine.PickBody(
            ConvertUnits.ToSimUnits(fromWorld),
            ConvertUnits.ToSimUnits(toWorld),
            ignoredBodies: null,
            collisionCategory: Physics.CollisionLevel,
            ignoreSensors: true,
            allowInsideFixture: false);
        ctx.Assert(
            hit != null,
            $"Synthetic wall '{label}' does not block PickBody from {fromWorld} to {toWorld} (hit=null).");
        ctx.Info($"PickBody through '{label}' hit UserData={hit!.UserData?.GetType().Name ?? "null"}.");
    }

    private static void RemoveWall(LevelWall wall)
    {
        try
        {
            Level.Loaded?.ExtraWalls?.Remove(wall);
            // LevelWall.Dispose() only frees client render buffers — it does NOT remove the
            // Farseer body. Leaving the body in GameMain.World ghosts collision into later
            // scenarios on the same round (detour rock blocking icewall breakthrough).
            if (wall is DestructibleLevelWall destructible)
            {
                if (!destructible.Destroyed)
                {
                    destructible.Destroy();
                }
                return;
            }

            if (wall.Body != null)
            {
                GameMain.World.Remove(wall.Body);
            }

            wall.Dispose();
        }
        catch
        {
            // Ignore during round teardown.
        }
    }

    // -------------------------------------------------------------------------
    // Shared mission helpers
    // -------------------------------------------------------------------------

    private static void RegisterLootCleanup(GameTestContext ctx)
    {
        ctx.OnCleanup(LootCoordinator.ClearAll);
    }

    private static void DisableMiningScooter(GameTestContext ctx)
    {
        MineResourcesSettings.SetUseScooterForTesting(false);
        ctx.OnCleanup(() => MineResourcesSettings.SetUseScooterForTesting(null));
    }

    private static void DisableMiningPlants(GameTestContext ctx)
    {
        MineResourcesSettings.SetIncludePlantsForTesting(false);
        ctx.OnCleanup(() => MineResourcesSettings.SetIncludePlantsForTesting(null));
    }

    /// <summary>
    /// Remove every eligible outside mining target except <paramref name="keep"/> so the bot
    /// cannot finish the mission on a natural level mineral.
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

    private static Item FindCutterCabinet(GameTestContext ctx, Character bot, Submarine sub)
    {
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
        return cabinet!;
    }

    private static Item SpawnAttachedOre(GameTestContext ctx, string prefabId, Vector2 worldPos, Character bot)
    {
        Item ore = SpawnOutsideResource(ctx, prefabId, worldPos, bot);
        var holdable = ore.GetComponent<Holdable>();
        ctx.Assert(holdable != null, $"Ore '{prefabId}' must have a Holdable component to attach.");
        holdable!.Attached = true;
        ctx.Assert(MineResourcesHelpers.RequiresPlasmaCutter(ore), "Attached ore must require a plasma cutter.");
        ctx.Assert(
            MineResourcesHelpers.IsEligibleResourceItem(ore, bot, includePlants: false),
            "Attached ore must remain an eligible mining target.");
        return ore;
    }

    private static Item SpawnOutsideResource(GameTestContext ctx, string prefabId, Vector2 worldPos, Character bot)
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
        ctx.Assert(
            MineResourcesHelpers.IsEligibleResourceItem(spawned!, bot, includePlants: false),
            $"Spawned '{prefabId}' is not an eligible mining resource.");
        ctx.Assert(
            spawned!.Submarine == null && spawned.CurrentHull == null,
            "Resource must spawn outside sub.");

        ctx.OnCleanup(() =>
        {
            if (spawned != null && !spawned.Removed)
            {
                Entity.Spawner?.AddEntityToRemoveQueue(spawned);
            }
        });
        return spawned;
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

    private static LootObjective? FindLootObjective(Character bot) =>
        (bot.AIController as HumanAIController)?.ObjectiveManager.Objectives
            .OfType<LootObjective>()
            .FirstOrDefault();

    private static GameTestWait WaitForLooterIdleWithNoActiveWork(
        GameTestContext ctx,
        Character bot,
        float timeoutSeconds,
        string description)
    {
        LootPhase? lastPhase = null;
        return GameTestWait.Until(() =>
        {
            var obj = FindLootObjective(bot);
            if (obj != null && obj.Phase != lastPhase)
            {
                lastPhase = obj.Phase;
                string curObj = (bot.AIController as HumanAIController)?.ObjectiveManager.CurrentObjective?.DebugTag ?? "null";
                ctx.Info($"[{bot.Name}] LootPhase -> {obj.Phase} (reason={obj.LastTransitionReason}, tagged={TaggedLootRegistry.Count}, hull={bot.CurrentHull?.RoomName ?? "outside"}, activeObj={curObj})");
            }

            return TaggedLootRegistry.Count == 0 &&
                   !LootCoordinator.IsBotActivelyLooting(bot) &&
                   bot.CurrentHull != null;
        }, timeoutSeconds, description);
    }

    private static Item SpawnWorldItem(GameTestContext ctx, string prefabId, Vector2 worldPos)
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
        ctx.OnCleanup(() =>
        {
            if (spawned != null && !spawned.Removed) { Entity.Spawner?.AddEntityToRemoveQueue(spawned); }
        });
        return spawned!;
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
