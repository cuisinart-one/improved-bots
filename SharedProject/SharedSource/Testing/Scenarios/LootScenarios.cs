#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ImprovedBots.Common;
using ImprovedBots.Core.Loot;
using ImprovedBots.Loot;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Testing.Scenarios;

/// <summary>
/// Live in-game integration tests for the Loot feature.
/// </summary>
internal static class LootScenarios
{
    private const string SandboxSub = "Dugong";

    public static void Register()
    {
        GameTestRegistry.Register(new GameTest
        {
            Name = "loot.tag_eligibility_and_untag",
            Description = "Verifies on-sub vs off-sub tagging eligibility, storage container filtering, explicit item-in-container tagging, and untagging.",
            TimeoutSeconds = 20f,
            RequiredSub = SandboxSub,
            Run = TagEligibilityAndUntag
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loot.container_and_loose_item_single_trip",
            Description = "Bot loots explicitly tagged items inside an outside crate (leaving untagged empties/ID card) and a loose item, drops them on floor without re-grabbing, speaks once, and stays assigned.",
            TimeoutSeconds = 150f,
            RequiredSub = SandboxSub,
            Run = ContainerAndLooseItemSingleTrip
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loot.corpse_inventory_extraction",
            Description = "Tagging items inside an outside corpse inventory makes the assigned looter extract those items (leaving untagged ID card & empty tank), drop them aboard, and clear the item tags.",
            TimeoutSeconds = 150f,
            RequiredSub = SandboxSub,
            Run = CorpseInventoryExtraction
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loot.hand_carry_bulky_items",
            Description = "Bot carries two one-handed coilgun ammo boxes in both hands on trip 1, keeps suit on to drop them, then carries a two-handed railgun shell on trip 2.",
            TimeoutSeconds = 180f,
            RequiredSub = SandboxSub,
            Run = HandCarryBulkyItems
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loot.persistent_standby_auto_resume",
            Description = "Assigned looter waits idle at priority 0 when nothing is tagged, then automatically wakes up when a new item is tagged.",
            TimeoutSeconds = 150f,
            RequiredSub = SandboxSub,
            Run = PersistentStandbyAutoResume
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loot.unassign_mid_mission_drains",
            Description = "Unassigning a looter carrying loot immediately clears roster/badge, drains back to sub, stows suit, and drops carried loot.",
            TimeoutSeconds = 150f,
            RequiredSub = SandboxSub,
            Run = UnassignMidMissionDrains
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loot.range_slider_filtering",
            Description = "Lowering Loot Range excludes distant tagged items; raising range wakes the looter to retrieve them.",
            TimeoutSeconds = 150f,
            RequiredSub = SandboxSub,
            Run = RangeSliderFiltering
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loot.two_looters_split_targets",
            Description = "Two assigned looters coordinate via reservations to retrieve two separate tagged items cleanly.",
            TimeoutSeconds = 160f,
            RequiredSub = SandboxSub,
            Run = TwoLootersSplitTargets
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "loot.openwater_detour_past_hull",
            Description = "Tagged loot below the keel forces OpenWaterNavigator to route around the sub hull instead of swimming through it, then return via airlock.",
            TimeoutSeconds = 160f,
            RequiredSub = SandboxSub,
            Run = OpenWaterDetourPastHull
        });

#if CLIENT
        GameTestRegistry.Register(new GameTest
        {
            Name = "loot.crew_list_badge",
            Description = "Assigning a bot as looter adds the crew-list badge; unassigning removes it immediately.",
            TimeoutSeconds = 20f,
            RequiredSub = SandboxSub,
            Run = CrewListBadge
        });
#endif
    }

    private static IEnumerable<GameTestWait?> TagEligibilityAndUntag(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");
        var getBot = ctx.SpawnCrewBot("LootTesterElig", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        // 1. An item inside the player's own sub must NOT be eligible for tagging.
        Item? onboardItem = Item.ItemList.FirstOrDefault(it =>
            it != null && !it.Removed && it.Submarine == sub && it.GetComponent<Pickable>() != null);
        ctx.Assert(onboardItem != null, "Expected at least one pickable item aboard Dugong.");
        ctx.Assert(!LootHelpers.CanTagForLooting(onboardItem, null), "On-sub item should not be eligible for tagging.");
        ctx.Assert(!LootCoordinator.SetItemTagged(onboardItem!, null, tag: true), "SetItemTagged should reject on-sub items.");

        // 2. Spawn an outside metal crate containing good loot + 0% oxygen tank + ID card.
        Vector2 outsidePos = GetOutsideRoofPosition(sub, xOffset: 0f);
        Item crate = SpawnWorldItem(ctx, "metalcrate", outsidePos);
        var crateInv = crate.OwnInventory!;
        Item fuel = SpawnInInventory(ctx, "weldingfueltank", crateInv);
        Item emptyTank = SpawnInInventory(ctx, "oxygentank", crateInv);
        emptyTank.Condition = 0f;
        Item idCard = SpawnInInventory(ctx, "idcard", crateInv);
        yield return GameTestWait.Frames(2);

        ctx.Assert(BotLootAndReturnHelpers.IsStorageContainerItem(crate, out _), "metalcrate should be recognized as a storage container.");
        ctx.Assert(!LootHelpers.CanTagForLooting(crate, null), "Outside metalcrate itself should NOT be eligible for tagging.");
        ctx.Assert(!LootCoordinator.SetItemTagged(crate, null, tag: true), "SetItemTagged should reject whole storage containers.");
        ctx.Assert(LootHelpers.CanTagForLooting(fuel, null), "Items inside an outside crate should be eligible for tagging.");
        ctx.Assert(LootHelpers.CanTagForLooting(emptyTank, null), "Explicitly tagging a 0% item inside an outside crate should be eligible.");

        var collected = new List<Item>();
        LootHelpers.CollectLootableFromStorageContainer(crate, bot, new HashSet<ushort>(), collected);
        ctx.Assert(collected.Contains(fuel), "Container-level extraction helper should include non-empty fuel tank.");
        ctx.Assert(!collected.Contains(emptyTank), "Container-level extraction helper should skip untagged 0% empty items.");
        ctx.Assert(!collected.Contains(idCard), "Container-level extraction helper should skip untagged ID cards.");

        // 3. Tag & untag round-trip through LootCoordinator on a nested item (not the crate).
        bool tagged = LootCoordinator.SetItemTagged(fuel, null, tag: true);
        ctx.Assert(tagged, "Tagging fuel inside outside crate should succeed.");
        ctx.Assert(TaggedLootRegistry.IsTagged(fuel.ID), "Fuel should be present in TaggedLootRegistry.");

        bool untagged = LootCoordinator.SetItemTagged(fuel, null, tag: false);
        ctx.Assert(untagged, "Untagging fuel should succeed.");
        ctx.Assert(!TaggedLootRegistry.IsTagged(fuel.ID), "Fuel should be removed from TaggedLootRegistry.");
    }

    private static IEnumerable<GameTestWait?> ContainerAndLooseItemSingleTrip(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("LootTesterSingle", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        Vector2 posA = GetOutsideRoofPosition(sub, xOffset: -40f);
        Vector2 posB = GetOutsideRoofPosition(sub, xOffset: 40f);

        Item crate = SpawnWorldItem(ctx, "metalcrate", posA);
        var crateInv = crate.OwnInventory!;
        Item fuel = SpawnInInventory(ctx, "weldingfueltank", crateInv);
        Item titanium = SpawnInInventory(ctx, "titanium", crateInv);
        Item emptyTank = SpawnInInventory(ctx, "oxygentank", crateInv);
        emptyTank.Condition = 0f;
        Item idCard = SpawnInInventory(ctx, "idcard", crateInv);

        Item looseBlood = SpawnWorldItem(ctx, "alienblood", posB);
        yield return GameTestWait.Frames(3);

        ctx.Assert(LootCoordinator.SetItemTagged(fuel, null, tag: true), "Tag fuel inside crate.");
        ctx.Assert(LootCoordinator.SetItemTagged(titanium, null, tag: true), "Tag titanium inside crate.");
        ctx.Assert(LootCoordinator.SetItemTagged(looseBlood, null, tag: true), "Tag loose alienblood.");
        LootCoordinator.SetLooter(bot, null, assign: true, speak: false);

        yield return WaitForLooterIdleWithNoTargets(ctx, bot, 130f, "single trip loot completion");

        ctx.Assert(LootCoordinator.IsLooter(bot), "Bot should remain assigned as Looter on standby.");
        ctx.Assert(bot.Submarine == sub && bot.CurrentHull != null, "Bot should be back inside the submarine.");
        ctx.Assert(!TaggedLootRegistry.IsTagged(fuel.ID), "Fuel should be atomically untagged on pickup.");
        ctx.Assert(!TaggedLootRegistry.IsTagged(titanium.ID), "Titanium should be atomically untagged on pickup.");
        ctx.Assert(!TaggedLootRegistry.IsTagged(looseBlood.ID), "Loose item should be atomically untagged on pickup.");

        // Crate stays outside with untagged items still inside!
        ctx.Assert(crate.Submarine != sub, $"Storage crate should NOT be carried aboard the sub (sub={crate.Submarine?.Info?.Name ?? "null"}).");
        ctx.Assert(emptyTank.ParentInventory == crateInv, "Untagged 0% empty tank should be left in the crate.");
        ctx.Assert(idCard.ParentInventory == crateInv, "Untagged ID card should be left in the crate.");

        // Immediately on settling Idle, all looted items are aboard the sub and dropped (not still held by LootObjective).
        var obj = FindLootObjective(bot);
        ctx.Assert(obj != null && obj.TrackedLootCount == 0, "LootObjective should have zero tracked items after drop.");
        foreach (var looted in new[] { fuel, titanium, looseBlood })
        {
            ctx.Assert(looted.Submarine == sub && looted.CurrentHull != null, $"{looted.Prefab.Identifier} should be inside Dugong (sub={looted.Submarine?.Info?.Name ?? "null"}, hull={looted.CurrentHull?.RoomName ?? "null"}).");
            ctx.Assert(looted.ParentInventory == null || looted.ParentInventory.Owner != bot, $"{looted.Prefab.Identifier} should be dropped off and not still carried by the bot.");
        }

        // Diving suit stowed!
        ctx.Assert(!BotLootAndReturnHelpers.HasRemovableDivingSuit(bot), "Bot should stow removable diving suit once idle.");

        // Wait 1.5 s to verify zero drop-off / re-grab race (LootObjective stays Idle and never re-wakes).
        yield return GameTestWait.Seconds(1.5f);
        ctx.Assert(!LootCoordinator.IsBotActivelyLooting(bot), "Bot should remain Idle with no re-grab loop.");
    }

    private static IEnumerable<GameTestWait?> CorpseInventoryExtraction(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("LootTesterCorpse", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        Vector2 outsidePos = GetOutsideRoofPosition(sub, xOffset: 0f);
        Character? corpse = null;
        var fuel = new SpawnHandle<Item>();
        var emptyTank = new SpawnHandle<Item>();
        var idCard = new SpawnHandle<Item>();

        var info = new CharacterInfo("human".ToIdentifier(), "DeadPirateLoot");
        Entity.Spawner!.AddCharacterToSpawnQueue("human".ToIdentifier(), outsidePos, info, c =>
        {
            if (c == null || c.Removed) { return; }
            c.TeamID = CharacterTeamType.Team2;
            c.Kill(CauseOfDeathType.Unknown, null, log: false);
            corpse = c;

            // Spawn loot directly into the corpse inventory via the entity spawner (never `new Item` in open water).
            fuel = ctx.SpawnItem("weldingfueltank", c.Inventory);
            emptyTank = ctx.SpawnItem("oxygentank", c.Inventory, condition: 0f);
            idCard = ctx.SpawnItem("idcard", c.Inventory);
        });
        ctx.OnCleanup(() =>
        {
            if (corpse != null && !corpse.Removed)
            {
                Entity.Spawner?.AddEntityToRemoveQueue(corpse);
            }
        });

        yield return GameTestWait.Until(
            () => corpse != null && corpse.IsDead && fuel.IsSpawned && emptyTank.IsSpawned && idCard.IsSpawned,
            10f,
            "spawn dead human with inventory loot");

        ctx.Assert(fuel.Value!.ParentInventory == corpse!.Inventory, "Fuel should be in the corpse inventory.");
        ctx.Assert(!LootHelpers.CanTagCorpseForLooting(corpse, null), "Whole corpses should not be eligible for tagging.");
        ctx.Assert(!LootCoordinator.SetCorpseTagged(corpse, null, tag: true), "SetCorpseTagged should reject whole corpses.");
        ctx.Assert(LootHelpers.CanTagForLooting(fuel.Value, null), "Items inside an outside corpse inventory should be eligible for tagging.");
        ctx.Assert(LootCoordinator.SetItemTagged(fuel.Value, null, tag: true), "Tagging fuel on corpse should succeed.");
        ctx.Assert(TaggedLootRegistry.IsTagged(fuel.Value.ID), "Fuel ID should be present in TaggedLootRegistry.");

        LootCoordinator.SetLooter(bot, null, assign: true, speak: false);
        yield return WaitForLooterIdleWithNoTargets(ctx, bot, 130f, "corpse inventory loot completion");

        ctx.Assert(LootCoordinator.IsLooter(bot), "Bot should remain assigned as Looter.");
        ctx.Assert(!TaggedLootRegistry.IsTagged(fuel.Value.ID), "Fuel tag should clear on pickup.");
        ctx.Assert(fuel.Value!.Submarine == sub && fuel.Value.CurrentHull != null, "Fuel tank should be brought aboard Dugong.");
        ctx.Assert(fuel.Value.ParentInventory == null || fuel.Value.ParentInventory.Owner != bot, "Fuel tank should be dropped off.");
        ctx.Assert(emptyTank.Value!.ParentInventory == corpse.Inventory, "Untagged empty tank should remain on the corpse.");
        ctx.Assert(idCard.Value!.ParentInventory == corpse.Inventory, "ID card should remain on the corpse.");
    }

    private static IEnumerable<GameTestWait?> HandCarryBulkyItems(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("LootTesterHands", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        Vector2 pos1 = GetOutsideRoofPosition(sub, xOffset: -60f);
        Vector2 pos2 = GetOutsideRoofPosition(sub, xOffset: 0f);
        Vector2 pos3 = GetOutsideRoofPosition(sub, xOffset: 60f);

        Item ammo1 = SpawnWorldItem(ctx, "coilgunammobox", pos1);
        Item ammo2 = SpawnWorldItem(ctx, "coilgunammobox", pos2);
        Item depthCharge = SpawnWorldItem(ctx, "depthchargeshell", pos3);
        yield return GameTestWait.Frames(3);

        ctx.Assert(BotLootAndReturnHelpers.FitsInSingleHand(ammo1), "coilgunammobox should fit in a single hand.");
        ctx.Assert(BotLootAndReturnHelpers.RequiresBothHands(depthCharge), "depthchargeshell should require both hands.");

        ctx.Assert(LootCoordinator.SetItemTagged(ammo1, null, tag: true), "Tag ammo1.");
        ctx.Assert(LootCoordinator.SetItemTagged(ammo2, null, tag: true), "Tag ammo2.");
        ctx.Assert(LootCoordinator.SetItemTagged(depthCharge, null, tag: true), "Tag depthchargeshell.");
        LootCoordinator.SetLooter(bot, null, assign: true, speak: false);

        yield return WaitForLooterIdleWithNoTargets(ctx, bot, 165f, "multi-trip hand-carry loot completion");

        ctx.Assert(LootCoordinator.IsLooter(bot), "Bot should stay assigned as Looter.");
        ctx.Assert(bot.Submarine == sub && bot.CurrentHull != null, "Bot should be back inside Dugong.");

        foreach (var bulky in new[] { ammo1, ammo2, depthCharge })
        {
            ctx.Assert(!TaggedLootRegistry.IsTagged(bulky.ID), $"{bulky.Prefab.Identifier} should be untagged.");
            ctx.Assert(bulky.Submarine == sub && bulky.CurrentHull != null, $"{bulky.Prefab.Identifier} should be brought aboard Dugong (sub={bulky.Submarine?.Info?.Name ?? "null"}).");
            ctx.Assert(bulky.ParentInventory == null || bulky.ParentInventory.Owner != bot, $"{bulky.Prefab.Identifier} should be dropped on the floor.");
        }
    }

    private static IEnumerable<GameTestWait?> PersistentStandbyAutoResume(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("LootTesterStandby", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        // Assign looter with ZERO tagged items.
        LootCoordinator.SetLooter(bot, null, assign: true, speak: false);
        yield return GameTestWait.Seconds(1.5f);

        ctx.Assert(LootCoordinator.IsLooter(bot), "Bot should be in Looter roster.");
        ctx.Assert(!LootCoordinator.IsBotActivelyLooting(bot), "Standby looter with no targets should NOT be actively looting.");
        var obj = FindLootObjective(bot);
        ctx.Assert(obj != null && obj.Phase == LootPhase.Idle, $"Expected Idle phase, got {obj?.Phase}.");
        ctx.Assert(bot.CurrentHull != null, "Standby looter should stay inside the submarine.");

        // Now tag a new outside item — bot should wake up automatically without re-issuing the order!
        Item item = SpawnWorldItem(ctx, "alienblood", GetOutsideRoofPosition(sub, xOffset: 0f));
        yield return GameTestWait.Frames(2);
        ctx.Assert(LootCoordinator.SetItemTagged(item, null, tag: true), "Tag new outside item.");

        yield return WaitForLooterIdleWithNoTargets(ctx, bot, 130f, "auto-resume retrieval");

        ctx.Assert(item.Submarine == sub && item.CurrentHull != null, "Auto-resumed looter should bring the newly tagged item aboard.");
        ctx.Assert(LootCoordinator.IsLooter(bot), "Bot should return to standby Looter state.");
        ctx.Assert(!LootCoordinator.IsBotActivelyLooting(bot), "Bot should be back in Idle standby.");
    }

    private static IEnumerable<GameTestWait?> UnassignMidMissionDrains(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("LootTesterUnassign", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        Item item1 = SpawnWorldItem(ctx, "alienblood", GetOutsideRoofPosition(sub, xOffset: -20f));
        Item item2 = SpawnWorldItem(ctx, "titanium", GetOutsideRoofPosition(sub, xOffset: 120f));
        yield return GameTestWait.Frames(3);

        LootCoordinator.SetItemTagged(item1, null, tag: true);
        LootCoordinator.SetItemTagged(item2, null, tag: true);
        LootCoordinator.SetLooter(bot, null, assign: true, speak: false);

        // Wait until the bot has picked up at least one tracked loot item.
        Item? pickedItem = null;
        yield return GameTestWait.Until(() =>
        {
            var o = FindLootObjective(bot);
            if (o != null && o.TrackedLootCount > 0)
            {
                if (item1.ParentInventory?.Owner == bot) { pickedItem = item1; }
                else if (item2.ParentInventory?.Owner == bot) { pickedItem = item2; }
                return pickedItem != null;
            }
            return false;
        }, 90f, "bot picks up first loot item");

        // Unassign mid-mission!
        LootCoordinator.SetLooter(bot, null, assign: false, speak: false);
        ctx.Assert(!LootCoordinator.IsLooter(bot), "Unassigning must immediately remove bot from Looter roster.");

        // Wait for draining objective to return, stow suit, drop carried loot, and complete.
        yield return GameTestWait.Until(() => FindLootObjective(bot) == null, 90f, "draining objective completes");

        ctx.Assert(bot.Submarine == sub && bot.CurrentHull != null, "Drained bot should be back inside the submarine.");
        ctx.Assert(pickedItem!.Submarine == sub && pickedItem.CurrentHull != null, $"Picked loot item ({pickedItem.Prefab.Identifier}) should be dropped inside Dugong.");
        ctx.Assert(pickedItem.ParentInventory == null || pickedItem.ParentInventory.Owner != bot, "Bot should not still hold carried loot after draining.");
        ctx.Assert(!BotLootAndReturnHelpers.HasRemovableDivingSuit(bot), "Bot should stow diving suit after draining.");
    }

    private static IEnumerable<GameTestWait?> RangeSliderFiltering(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx, () => LootSettings.SetRangeMetersForTesting(null));

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("LootTesterRange", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        // Spawn an item ~13 m above the sub hull (1300 px > 10 m min slider).
        var bounds = BotLootAndReturnHelpers.GetSubWorldBounds(sub);
        Vector2 farPos = new Vector2(GetAirlockX(sub, bounds), bounds.MaxY + 1300f);
        Item farItem = SpawnWorldItem(ctx, "alienblood", farPos);
        if (farItem.body != null)
        {
            farItem.body.FarseerBody.IgnoreGravity = true;
            farItem.body.LinearVelocity = Vector2.Zero;
        }
        yield return GameTestWait.Frames(2);

        LootSettings.SetRangeMetersForTesting(10f); // 10 m = 1000 px < 1300 px
        LootCoordinator.SetItemTagged(farItem, null, tag: true);
        LootCoordinator.SetLooter(bot, null, assign: true, speak: false);

        yield return GameTestWait.Seconds(2.5f);
        ctx.Assert(!LootCoordinator.IsBotActivelyLooting(bot), "Bot should ignore tagged item beyond the configured Loot Range.");
        ctx.Assert(bot.CurrentHull != null, "Bot should remain inside while target is out of range.");

        // Raise range to 100 m — bot should immediately wake up and retrieve it!
        LootSettings.SetRangeMetersForTesting(100f);
        yield return WaitForLooterIdleWithNoTargets(ctx, bot, 130f, "retrieve item after raising range");

        ctx.Assert(farItem.Submarine == sub && farItem.CurrentHull != null, "Bot should retrieve item once Loot Range includes it.");
    }

    private static IEnumerable<GameTestWait?> TwoLootersSplitTargets(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBotA = ctx.SpawnCrewBot("LootTesterAlpha", spawnHull!.WorldPosition);
        var getBotB = ctx.SpawnCrewBot("LootTesterBeta", spawnHull.WorldPosition);
        yield return GameTestWait.Until(() =>
            getBotA() != null && getBotA()!.Submarine == sub && getBotA()!.CurrentHull != null &&
            getBotB() != null && getBotB()!.Submarine == sub && getBotB()!.CurrentHull != null,
            10f, "spawn two crew bots");
        var botA = getBotA()!;
        var botB = getBotB()!;

        Item item1 = SpawnWorldItem(ctx, "alienblood", GetOutsideRoofPosition(sub, xOffset: -120f));
        Item item2 = SpawnWorldItem(ctx, "titanium", GetOutsideRoofPosition(sub, xOffset: 120f));
        yield return GameTestWait.Frames(3);

        LootCoordinator.SetItemTagged(item1, null, tag: true);
        LootCoordinator.SetItemTagged(item2, null, tag: true);
        LootCoordinator.SetLooter(botA, null, assign: true, speak: false);
        LootCoordinator.SetLooter(botB, null, assign: true, speak: false);

        yield return GameTestWait.Until(() =>
            !TaggedLootRegistry.IsTagged(item1.ID) &&
            !TaggedLootRegistry.IsTagged(item2.ID) &&
            !LootCoordinator.IsBotActivelyLooting(botA) &&
            !LootCoordinator.IsBotActivelyLooting(botB),
            145f, "both looters finish and settle idle");

        ctx.Assert(item1.Submarine == sub && item1.CurrentHull != null, "item1 should be aboard Dugong.");
        ctx.Assert(item2.Submarine == sub && item2.CurrentHull != null, "item2 should be aboard Dugong.");
        ctx.Assert(botA.Submarine == sub && botB.Submarine == sub, "Both looters should return inside Dugong.");
    }

    private static IEnumerable<GameTestWait?> OpenWaterDetourPastHull(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("LootTesterDetour", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        // Place loot under the keel midships so a straight line from airlock exit through the hull AABB
        // would clip the sub — OpenWaterNavigator must detour around bow/stern.
        Item keelItem = SpawnWorldItem(ctx, "alienblood", GetOutsideKeelPosition(sub, xOffset: 0f));
        if (keelItem.body != null)
        {
            keelItem.body.FarseerBody.IgnoreGravity = true;
            keelItem.body.LinearVelocity = Vector2.Zero;
        }
        yield return GameTestWait.Frames(2);

        ctx.Assert(LootCoordinator.SetItemTagged(keelItem, null, tag: true), "Tag keel-side loot.");
        LootCoordinator.SetLooter(bot, null, assign: true, speak: false);

        yield return WaitForLooterIdleWithNoTargets(ctx, bot, 145f, "retrieve keel-side loot via open-water detour");

        ctx.Assert(keelItem.Submarine == sub && keelItem.CurrentHull != null, "Keel-side loot should be aboard Dugong.");
        ctx.Assert(bot.Submarine == sub && bot.CurrentHull != null, "Looter should return inside Dugong.");
        ctx.Assert(!TaggedLootRegistry.IsTagged(keelItem.ID), "Keel-side item should be untagged after pickup.");
    }

#if CLIENT
    private static IEnumerable<GameTestWait?> CrewListBadge(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        var sub = Submarine.MainSub!;
        RegisterLootCleanup(ctx);

        var spawnHull = FindDryInteriorHull(sub);
        ctx.Assert(spawnHull != null, "No dry interior hull found.");

        var getBot = ctx.SpawnCrewBot("LootTesterBadge", spawnHull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getBot()!.Submarine == sub && getBot()!.CurrentHull != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        yield return GameTestWait.Frames(5);
        var crewManager = GameMain.GameSession?.CrewManager;
        ctx.Assert(crewManager != null, "CrewManager should exist.");

        LootCoordinator.SetLooter(bot, null, assign: true, speak: false);
        yield return GameTestWait.Frames(5);

        var crewList = AccessTools.Field(typeof(CrewManager), "crewList")?.GetValue(crewManager) as GUIListBox;
        ctx.Assert(crewList != null, "CrewManager.crewList should exist.");
        var row = crewList!.Content.Children.FirstOrDefault(c => c?.UserData == bot);
        ctx.Assert(row != null, "Bot should have a crew-list row.");
        var badge = row!.FindChild(c => c?.UserData as string == ImprovedBots.Client.Loot.LootCrewListBadge.BadgeUserData, recursive: true);
        ctx.Assert(badge != null && badge.Visible, "Loot crew-list badge should be created and visible when assigned.");

        LootCoordinator.SetLooter(bot, null, assign: false, speak: false);
        yield return GameTestWait.Frames(5);

        var badgeAfter = row.FindChild(c => c?.UserData as string == ImprovedBots.Client.Loot.LootCrewListBadge.BadgeUserData, recursive: true);
        ctx.Assert(badgeAfter == null || !badgeAfter.Visible, "Loot crew-list badge should be hidden/removed immediately when unassigned.");
    }
#endif

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static LootObjective? FindLootObjective(Character bot)
    {
        return (bot.AIController as HumanAIController)?.ObjectiveManager.Objectives
            .OfType<LootObjective>()
            .FirstOrDefault();
    }

    private static void RegisterLootCleanup(GameTestContext ctx, Action? extraCleanup = null)
    {
        ctx.OnCleanup(() =>
        {
            LootCoordinator.ClearAll();
            extraCleanup?.Invoke();
        });
    }

    private static GameTestWait WaitForLooterIdleWithNoTargets(GameTestContext ctx, Character bot, float timeoutSeconds, string description)
    {
        LootPhase? lastPhase = null;
        return GameTestWait.Until(() =>
        {
            var obj = FindLootObjective(bot);
            if (obj != null && obj.Phase != lastPhase)
            {
                lastPhase = obj.Phase;
                string curObj = (bot.AIController as HumanAIController)?.ObjectiveManager.CurrentObjective?.DebugTag ?? "null";
                ctx.Info($"[{bot.Name}] LootPhase -> {obj.Phase} (reason={obj.LastTransitionReason}, carried={obj.TrackedLootCount}, tagged={TaggedLootRegistry.Count}, hull={bot.CurrentHull?.RoomName ?? "outside"}, activeObj={curObj})");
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
        // Spawn via Entity.Spawner so physics/init run correctly; pin against buoyancy until looted.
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
        // Drain the spawn queue synchronously for tests that need the item immediately.
        Entity.Spawner.Update();
        ctx.Assert(spawned != null && !spawned.Removed, $"Failed to spawn '{prefabId}' in world.");
        ctx.OnCleanup(() =>
        {
            if (spawned != null && !spawned.Removed) { Entity.Spawner?.AddEntityToRemoveQueue(spawned); }
        });
        return spawned!;
    }

    private static Item SpawnInInventory(GameTestContext ctx, string prefabId, Inventory inventory, float? condition = null)
    {
        var prefab = ItemPrefab.Find(null, prefabId.ToIdentifier());
        ctx.Assert(prefab != null, $"ItemPrefab '{prefabId}' not found.");
        Item? spawned = null;
        Entity.Spawner!.AddItemToSpawnQueue(prefab!, inventory, condition, quality: null, onSpawned: item =>
        {
            spawned = item;
        });
        Entity.Spawner.Update();
        ctx.Assert(spawned != null && !spawned.Removed, $"Failed to spawn '{prefabId}' into inventory.");
        ctx.Assert(spawned!.ParentInventory == inventory, $"'{prefabId}' must remain inside the target inventory (not floating in water).");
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

    private static float GetAirlockX(Submarine sub, Core.Spatial.WorldBounds bounds)
    {
        foreach (Hull hull in Hull.HullList)
        {
            if (hull.Submarine == sub && hull.IsAirlock)
            {
                return hull.WorldPosition.X;
            }
        }
        return (bounds.MinX + bounds.MaxX) * 0.5f;
    }

    private static Vector2 GetOutsideRoofPosition(Submarine sub, float xOffset)
    {
        var bounds = BotLootAndReturnHelpers.GetSubWorldBounds(sub);
        float x = GetAirlockX(sub, bounds) + xOffset;
        var pos = new Vector2(x, bounds.MaxY + 120f);
        for (int i = 0; i < 10 && Hull.FindHull(pos) != null; i++)
        {
            pos.Y += 100f;
        }
        return pos;
    }

    private static Vector2 GetOutsideKeelPosition(Submarine sub, float xOffset)
    {
        var bounds = BotLootAndReturnHelpers.GetSubWorldBounds(sub);
        float x = ((bounds.MinX + bounds.MaxX) * 0.5f) + xOffset;
        var pos = new Vector2(x, bounds.MinY - 180f);
        for (int i = 0; i < 10 && Hull.FindHull(pos) != null; i++)
        {
            pos.Y -= 100f;
        }
        return pos;
    }

}
#endif
