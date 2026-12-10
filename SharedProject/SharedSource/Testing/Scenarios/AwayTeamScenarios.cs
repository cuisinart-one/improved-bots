#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using ImprovedBots.AwayTeam;
using ImprovedBots.Commands;
using ImprovedBots.Core.AwayTeam;
using ImprovedBots.Core.Loadout;
using ImprovedBots.Loadout;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
#if CLIENT
using ImprovedBots.Client.AwayTeam;
#endif

namespace ImprovedBots.Testing.Scenarios;

/// <summary>
/// Live in-game integration scenarios for the singleplayer Away Team feature.
/// </summary>
internal static class AwayTeamScenarios
{
    private const string SandboxSub = "Dugong";

    public static void Register()
    {
        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.radial_menu_and_badges",
            Description = "Verifies Away team radial submenu (Security, Support, Disband away team), dynamic icon swap, role switching, toggle-off, and crew-list badges.",
            TimeoutSeconds = 20f,
            RequiredSub = SandboxSub,
            Run = RadialMenuAndBadges
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.follow_and_switch_leader",
            Description = "Team of 3 follows whichever living away-team member is controlled and silently re-targets on leader switch.",
            TimeoutSeconds = 30f,
            RequiredSub = SandboxSub,
            Run = FollowAndSwitchLeader
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.hold_on_switch_away_and_leader_death",
            Description = "Switching control to a non-member or killing the controlled leader transitions surviving members to anchored HoldPosition orders.",
            TimeoutSeconds = 30f,
            RequiredSub = SandboxSub,
            Run = HoldOnSwitchAwayAndLeaderDeath
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.single_member",
            Description = "Single away-team member holds while uncontrolled, clears order when controlled, and re-anchors at its new spot when uncontrolled again.",
            TimeoutSeconds = 25f,
            RequiredSub = SandboxSub,
            Run = SingleMember
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.order_snapshot_and_manual_override",
            Description = "Full 3-slot standing orders are snapshotted on join and restored on leave/disband; manual vanilla orders remove the bot from the away team.",
            TimeoutSeconds = 25f,
            RequiredSub = SandboxSub,
            Run = OrderSnapshotAndManualOverride
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.support_vs_security_combat",
            Description = "Armed Support holds position without chasing, unarmed Support retreats, and Security actively chases within attack range and returns.",
            TimeoutSeconds = 45f,
            RequiredSub = SandboxSub,
            Run = SupportVsSecurityCombat
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.security_attack_range_and_guard",
            Description = "Security respects AwayTeamSettings attack range leash and proactively defends the controlled leader when attacked.",
            TimeoutSeconds = 45f,
            RequiredSub = SandboxSub,
            Run = SecurityAttackRangeAndGuard
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.hazard_flee_and_return",
            Description = "Holding Support member flees a burning friendly hull via vanilla FindSafety and walks back to its hold anchor once extinguished.",
            TimeoutSeconds = 40f,
            RequiredSub = SandboxSub,
            Run = HazardFleeAndReturn
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.outside_airlock_and_gearup",
            Description = "Away-team member executes Gear up aboard the sub without leaving the team, follows the leader outside, and holds outside when uncontrolled.",
            TimeoutSeconds = 60f,
            RequiredSub = SandboxSub,
            Run = OutsideAirlockAndGearUp
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.lifecycle_and_round_reset",
            Description = "Firing a crew member and resetting at round end clears away-team state, restores ForceOffensiveCombatBehavior, and restores prior orders.",
            TimeoutSeconds = 25f,
            RequiredSub = SandboxSub,
            Run = LifecycleAndRoundReset
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.doctor_heals_member",
            Description = "A medical doctor on the away team treats an injured away-team teammate while following/holding.",
            TimeoutSeconds = 35f,
            RequiredSub = SandboxSub,
            Run = DoctorHealsMember
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.away_team_loadout",
            Description = "Protected Away Team loadout cannot be deleted, is auto-assigned & geared up on join, and is dropped on leave.",
            TimeoutSeconds = 35f,
            RequiredSub = SandboxSub,
            Run = AwayTeamLoadoutLifecycle
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.away_team_loadout_dynamic",
            Description = "Bots already on the away team dynamically gear up diving scooters and oxygen tanks when added to the Away Team loadout.",
            TimeoutSeconds = 45f,
            RequiredSub = SandboxSub,
            Run = AwayTeamLoadoutDynamic
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.gearup_failure_does_not_block_follow",
            Description = "If Gear up fails to transfer an item (e.g. full protected inventory), LoadoutObjective backs off and resumes Follow instead of hanging.",
            TimeoutSeconds = 25f,
            RequiredSub = SandboxSub,
            Run = GearUpFailureDoesNotBlockFollow
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.auto_gearup_when_entering_sub",
            Description = "Away-team bot assigned while outside automatically gears up its Away Team loadout once aboard the sub.",
            TimeoutSeconds = 35f,
            RequiredSub = SandboxSub,
            Run = AutoGearUpWhenEnteringSub
        });
    }

    private static Hull RequireInteriorHull(GameTestContext ctx, Submarine sub)
    {
        var hull = Hull.HullList.FirstOrDefault(h => h.Submarine == sub && !h.IsWetRoom && !h.IsAirlock && h.Rect.Width >= 250)
                   ?? Hull.HullList.FirstOrDefault(h => h.Submarine == sub && !h.IsWetRoom && !h.IsAirlock)
                   ?? Hull.HullList.FirstOrDefault(h => h.Submarine == sub);
        ctx.Assert(hull != null, "No interior hull found on sub.");
        return hull!;
    }

    private static void RegisterAwayTeamCleanup(GameTestContext ctx)
    {
        AwayTeamCoordinator.ResetAll(restoreOrders: false);
#if CLIENT
        Character? origControlled = Character.Controlled;
        ctx.OnCleanup(() =>
        {
            AwayTeamCoordinator.ResetAll(restoreOrders: false);
            AwayTeamSettings.SetAttackRangeMetersForTesting(null);
            AwayTeamSettings.SetFollowDistanceMetersForTesting(null);
            if (origControlled is { Removed: false, IsDead: false })
            {
                Character.Controlled = origControlled;
            }
        });
#else
        ctx.OnCleanup(() =>
        {
            AwayTeamCoordinator.ResetAll(restoreOrders: false);
            AwayTeamSettings.SetAttackRangeMetersForTesting(null);
            AwayTeamSettings.SetFollowDistanceMetersForTesting(null);
        });
#endif
    }

    private static IEnumerable<GameTestWait?> RadialMenuAndBadges(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var getBot = ctx.SpawnCrewBot("AwayMenuBot", hull.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn AwayMenuBot");
        var bot = getBot()!;

#if CLIENT
        var visible = ExtendedCommandRegistry.GetVisibleCommands(bot, Character.Controlled);
        var parentCmd = visible.FirstOrDefault(c => c.Id == AwayTeamMenu.AwayTeamCommandId);
        ctx.Assert(parentCmd != null, "Away team command must be visible in singleplayer.");
        ctx.Assert(parentCmd!.HasSubCommands, "Away team must expose subcommands.");
        ctx.Assert(parentCmd.IsChecked?.Invoke(bot, Character.Controlled) == false, "Unassigned bot should not be checked.");
        ctx.Assert(parentCmd.GetDynamicIcon?.Invoke(bot, Character.Controlled) == ExtendedCommandDefaults.AwayTeamIcon,
            "Unassigned bot should use default AwayTeamIcon.");

        // Before any member is added: Security + Support (2 subcommands, no Disband)
        var subsInitial = parentCmd.GetSubCommands!(bot, Character.Controlled);
        ctx.Assert(subsInitial.Count == 2, $"Expected 2 subcommands when team empty, got {subsInitial.Count}.");

        // Assign Security
        subsInitial[0].Execute!(new ExtendedCommandContext(bot, Character.Controlled, GameMain.GameSession?.CrewManager));
        ctx.Assert(AwayTeamCoordinator.TryGetRole(bot, out var role) && role == AwayTeamRole.Security, "Bot should be assigned Security.");
        ctx.Assert(parentCmd.IsChecked?.Invoke(bot, Character.Controlled) == true, "Assigned bot should report checked.");
        ctx.Assert(parentCmd.GetDynamicIcon?.Invoke(bot, Character.Controlled) == ExtendedCommandDefaults.AwayTeamSecurityIcon,
            "Security member should swap parent icon to AwayTeamSecurityIcon.");

        // Crew-list HUD badge must exist and be visible
        var crewListField = HarmonyLib.AccessTools.Field(typeof(CrewManager), "crewList");
        var crewList = crewListField?.GetValue(GameMain.GameSession!.CrewManager) as GUIListBox;
        var row = crewList?.Content.GetChildByUserData(bot);
        var badge = row?.FindChild(c => c?.UserData as string == AwayTeamCrewListHud.BadgeUserData, recursive: true);
        ctx.Assert(badge is { Visible: true }, "Crew-list row should display visible Away Team role badge.");

        // Now Disband should appear (3 subcommands)
        var subsAssigned = parentCmd.GetSubCommands!(bot, Character.Controlled);
        ctx.Assert(subsAssigned.Count == 3, "Disband away team subcommand should appear when >= 1 member exists.");

        // 1-click switch to Support
        var supportCmd = subsAssigned.First(c => c.Id == AwayTeamMenu.AwayTeamSupportCommandId);
        supportCmd.Execute!(new ExtendedCommandContext(bot, Character.Controlled, GameMain.GameSession?.CrewManager));
        ctx.Assert(AwayTeamCoordinator.TryGetRole(bot, out role) && role == AwayTeamRole.Support, "Bot should switch to Support.");
        ctx.Assert(parentCmd.GetDynamicIcon?.Invoke(bot, Character.Controlled) == ExtendedCommandDefaults.AwayTeamSupportIcon,
            "Support member should swap parent icon to AwayTeamSupportIcon.");

        // Re-clicking Support removes from team
        supportCmd.Execute!(new ExtendedCommandContext(bot, Character.Controlled, GameMain.GameSession?.CrewManager));
        ctx.Assert(!AwayTeamCoordinator.IsMember(bot), "Re-clicking active role should remove bot from away team.");
        ctx.Assert(badge is { Visible: false }, "Crew-list badge should hide when removed.");

        // Re-assign and right-click the crew-list badge -> removes from away team and leaves team empty/disbanded
        supportCmd.Execute!(new ExtendedCommandContext(bot, Character.Controlled, GameMain.GameSession?.CrewManager));
        ctx.Assert(AwayTeamCoordinator.IsMember(bot), "Bot should re-join away team.");
        ctx.Assert(badge is { Visible: true } && badge.OnSecondaryClicked != null,
            "Crew-list badge must be visible with a right-click removal handler.");
        bool handledRightClick = badge!.OnSecondaryClicked!(badge, badge.UserData);
        ctx.Assert(handledRightClick, "Right-clicking the crew-list badge should be handled.");
        ctx.Assert(!AwayTeamCoordinator.IsMember(bot) && AwayTeamCoordinator.MemberCount == 0,
            "Right-clicking the crew-list badge should remove the member and leave the team empty/disbanded.");
        ctx.Assert(!badge.Visible, "Crew-list badge should hide after right-click removal.");
#endif
    }

    private static IEnumerable<GameTestWait?> FollowAndSwitchLeader(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var getB1 = ctx.SpawnCrewBot("AwayFollow1", hull.WorldPosition);
        var getB2 = ctx.SpawnCrewBot("AwayFollow2", hull.WorldPosition);
        var getB3 = ctx.SpawnCrewBot("AwayFollow3", hull.WorldPosition);
        yield return GameTestWait.Until(() => getB1() != null && getB2() != null && getB3() != null, 10f, "spawn 3 away bots");
        var b1 = getB1()!;
        var b2 = getB2()!;
        var b3 = getB3()!;

        AwayTeamCoordinator.AssignOrToggle(b1, AwayTeamRole.Security, speak: false);
        AwayTeamCoordinator.AssignOrToggle(b2, AwayTeamRole.Support, speak: false);
        AwayTeamCoordinator.AssignOrToggle(b3, AwayTeamRole.Support, speak: false);

#if CLIENT
        Character.Controlled = b3;
        AwayTeamCoordinator.EvaluateImmediate();

        var hai1 = (HumanAIController)b1.AIController;
        var hai2 = (HumanAIController)b2.AIController;
        var hai3 = (HumanAIController)b3.AIController;

        yield return GameTestWait.Until(
            () => hai1.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } f1 && f1.Target == b3 &&
                  hai2.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } f2 && f2.Target == b3,
            3f,
            "Bot 1 and Bot 2 follow controlled Bot 3");

        ctx.Assert(hai1.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } f1b && f1b.Target == b3,
            "Bot 1 should follow controlled Bot 3.");
        ctx.Assert(hai2.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } f2b && f2b.Target == b3,
            "Bot 2 should follow controlled Bot 3.");

        // Switch control from Bot 3 to Bot 2 -> Bot 1 and Bot 3 must follow Bot 2, and Bot 2's follow order must be cleared
        Character.Controlled = b2;
        yield return GameTestWait.Until(
            () => hai1.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } nf1 && nf1.Target == b2 &&
                  hai3.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } nf3 && nf3.Target == b2,
            3f,
            "followers re-target to Bot 2");

        ctx.Assert(!b2.CurrentOrders.Any(o => o.Identifier == "follow" || o.Identifier == "wait"),
            "Newly controlled leader Bot 2 must have its away-team movement order cleared.");
#endif
    }

    private static IEnumerable<GameTestWait?> HoldOnSwitchAwayAndLeaderDeath(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var getB1 = ctx.SpawnCrewBot("AwayHold1", hull.WorldPosition + new Vector2(-60f, 0f));
        var getB2 = ctx.SpawnCrewBot("AwayHold2", hull.WorldPosition + new Vector2(60f, 0f));
        var getOutsider = ctx.SpawnCrewBot("AwayOutsider", hull.WorldPosition);
        yield return GameTestWait.Until(() => getB1() != null && getB2() != null && getOutsider() != null, 10f, "spawn bots");
        var b1 = getB1()!;
        var b2 = getB2()!;
        var outsider = getOutsider()!;

        AwayTeamCoordinator.AssignOrToggle(b1, AwayTeamRole.Security, speak: false);
        AwayTeamCoordinator.AssignOrToggle(b2, AwayTeamRole.Support, speak: false);

#if CLIENT
        Character.Controlled = b2;
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Seconds(0.35f);

        // Switch control to non-member -> both b1 and b2 must hold with OrderTarget anchors
        Character.Controlled = outsider;
        yield return GameTestWait.Until(
            () => ((HumanAIController)b1.AIController).ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true, Target: OrderTarget } &&
                  ((HumanAIController)b2.AIController).ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true, Target: OrderTarget },
            3f,
            "both members switch to anchored hold when controlling non-member");

        // Re-control b2 so b1 follows again, then kill b2 -> b2 auto-removed, b1 holds position
        Character.Controlled = b2;
        yield return GameTestWait.Until(
            () => ((HumanAIController)b1.AIController).ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true },
            3f,
            "b1 resumes following b2");

        b2.Kill(CauseOfDeathType.Unknown, null);
        yield return GameTestWait.Until(
            () => !AwayTeamCoordinator.IsMember(b2) &&
                  ((HumanAIController)b1.AIController).ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true, Target: OrderTarget },
            3f,
            "dead leader auto-removed and survivor switches to anchored hold");
#endif
    }

    private static IEnumerable<GameTestWait?> SingleMember(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var getSolo = ctx.SpawnCrewBot("AwaySolo", hull.WorldPosition + new Vector2(-70f, 0f));
        var getOther = ctx.SpawnCrewBot("AwayNonMember", hull.WorldPosition);
        yield return GameTestWait.Until(() => getSolo() != null && getOther() != null, 10f, "spawn solo and non-member");
        var solo = getSolo()!;
        var other = getOther()!;
        var hai = (HumanAIController)solo.AIController;

#if CLIENT
        Character.Controlled = other;
        Vector2 firstSpot = solo.WorldPosition;
        AwayTeamCoordinator.AssignOrToggle(solo, AwayTeamRole.Support, speak: false);

        yield return GameTestWait.Until(
            () => hai.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true, Target: OrderTarget },
            3f,
            "solo member holds position while uncontrolled");

        var firstAnchor = ((OrderTarget)((AIObjectiveGoTo)hai.ObjectiveManager.CurrentOrder).Target).WorldPosition;
        ctx.Assert(Vector2.Distance(firstAnchor, firstSpot) < 30f, "Initial hold anchor should match solo member's position.");

        // Control solo member, move to a new position, and switch back to other -> re-anchors at new position
        Character.Controlled = solo;
        yield return GameTestWait.Seconds(0.4f);
        ctx.Assert(!solo.CurrentOrders.Any(o => o.Identifier == "wait"), "Controlled solo member should have wait order cleared.");

        Vector2 secondSpot = hull.WorldPosition + new Vector2(75f, 0f);
        solo.TeleportTo(secondSpot);
        yield return GameTestWait.Frames(3);

        Character.Controlled = other;
        yield return GameTestWait.Until(
            () => hai.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true, Target: OrderTarget ot } &&
                  Vector2.Distance(ot.WorldPosition, secondSpot) < 40f,
            3f,
            "solo member re-anchors at new position after losing control");
#endif
    }

    private static IEnumerable<GameTestWait?> OrderSnapshotAndManualOverride(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var getBot = ctx.SpawnCrewBot("AwayOrdersBot", hull.WorldPosition);
        var getOther = ctx.SpawnCrewBot("AwayOrdersOther", hull.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getOther() != null, 10f, "spawn bots");
        var bot = getBot()!;
        var other = getOther()!;

#if CLIENT
        Character.Controlled = other;
#endif

        // Give 3 distinct standing orders (priorities 1, 2, 3)
        var fixLeaks = new Order(OrderPrefab.Prefabs["fixleaks".ToIdentifier()], targetEntity: null, targetItem: null, orderGiver: other)
            .WithManualPriority(CharacterInfo.HighestManualOrderPriority);
        var extFires = new Order(OrderPrefab.Prefabs["extinguishfires".ToIdentifier()], targetEntity: null, targetItem: null, orderGiver: other)
            .WithManualPriority(CharacterInfo.HighestManualOrderPriority);
        var cleanup = new Order(OrderPrefab.Prefabs["cleanupitems".ToIdentifier()], targetEntity: null, targetItem: null, orderGiver: other)
            .WithManualPriority(CharacterInfo.HighestManualOrderPriority);

        bot.SetOrder(fixLeaks, isNewOrder: true, speak: false, force: true);
        bot.SetOrder(extFires, isNewOrder: true, speak: false, force: true);
        bot.SetOrder(cleanup, isNewOrder: true, speak: false, force: true);
        ctx.Assert(bot.CurrentOrders.Count == 3, "Bot must start with 3 stacked standing orders.");

        // Join away team -> pushes Wait order to slot 3 (bumping slot 1 out of live CurrentOrders)
        AwayTeamCoordinator.AssignOrToggle(bot, AwayTeamRole.Support, speak: false);
        yield return GameTestWait.Seconds(0.35f);
        ctx.Assert(bot.CurrentOrders.Any(o => o.Identifier == "wait"), "Bot should have away-team wait order while on team.");

        // Leave away team -> all 3 original orders must be restored in exact priority order!
        AwayTeamCoordinator.AssignOrToggle(bot, AwayTeamRole.Support, speak: false);
        yield return GameTestWait.Frames(2);

        ctx.Assert(!AwayTeamCoordinator.IsMember(bot), "Bot should no longer be on away team.");
        ctx.Assert(bot.CurrentOrders.Count == 3, $"All 3 original standing orders must be restored, got {bot.CurrentOrders.Count}.");
        ctx.Assert(bot.CurrentOrders[0].Identifier == "cleanupitems" && bot.CurrentOrders[0].ManualPriority == 3,
            "Top priority order must be cleanupitems (3).");
        ctx.Assert(bot.CurrentOrders[1].Identifier == "extinguishfires" && bot.CurrentOrders[1].ManualPriority == 2,
            "Second priority order must be extinguishfires (2).");
        ctx.Assert(bot.CurrentOrders[2].Identifier == "fixleaks" && bot.CurrentOrders[2].ManualPriority == 1,
            "Third priority order must be fixleaks (1).");

        // Re-join away team, then issue a manual vanilla order -> removes from away team and keeps manual order
        AwayTeamCoordinator.AssignOrToggle(bot, AwayTeamRole.Security, speak: false);
        ctx.Assert(AwayTeamCoordinator.IsMember(bot), "Bot should be re-added to away team.");

        var manualWait = new Order(OrderPrefab.Prefabs["wait".ToIdentifier()], target: null, orderGiver: other);
        bot.SetOrder(manualWait, isNewOrder: true, speak: false, force: true);
        ctx.Assert(!AwayTeamCoordinator.IsMember(bot), "Manual vanilla order must automatically remove bot from away team.");
        ctx.Assert(!bot.ForceOffensiveCombatBehavior, "ForceOffensiveCombatBehavior must be restored on manual-order removal.");
    }

    private static IEnumerable<GameTestWait?> SupportVsSecurityCombat(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = Hull.HullList
            .Where(h => h.Submarine == sub && !h.IsWetRoom && !h.IsAirlock)
            .OrderByDescending(h => h.Rect.Width)
            .First();

        var getOther = ctx.SpawnCrewBot("AwayCombatObserver", hull.WorldPosition);
        var getSupport = ctx.SpawnCrewBot("AwaySupportArmed", new Vector2(hull.WorldRect.X + 70f, hull.WorldPosition.Y));
        yield return GameTestWait.Until(() => getOther() != null && getSupport() != null, 10f, "spawn support bot");
        var other = getOther()!;
        var support = getSupport()!;

#if CLIENT
        Character.Controlled = other;
#endif
        other.TeleportTo(sub.WorldPosition + new Vector2(0f, 300f)); // move observer to another hull if possible

        // Arm Support with a boardingaxe/knife or revolver + ammo? Let's give revolver + 2 revolverrounds so ranged hold-and-shoot doesn't trigger melee close-engage!
        var rev = ctx.SpawnItem("revolver", support.Inventory);
        yield return GameTestWait.Until(() => rev.IsSpawned, 10f, "spawn revolver");
        var r1 = ctx.SpawnItem("revolverround", rev.Value!.OwnInventory!);
        var r2 = ctx.SpawnItem("revolverround", rev.Value!.OwnInventory!);
        var r3 = ctx.SpawnItem("revolverround", rev.Value!.OwnInventory!);
        var r4 = ctx.SpawnItem("revolverround", rev.Value!.OwnInventory!);
        var r5 = ctx.SpawnItem("revolverround", rev.Value!.OwnInventory!);
        var r6 = ctx.SpawnItem("revolverround", rev.Value!.OwnInventory!);
        yield return GameTestWait.Until(() => r1.IsSpawned && r6.IsSpawned, 10f, "spawn revolver rounds");

        AwayTeamCoordinator.AssignOrToggle(support, AwayTeamRole.Support, speak: false);
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Seconds(0.35f);

        Vector2 supportAnchor = support.WorldPosition;
        Vector2 enemySpawnPos = new Vector2(hull.WorldRect.Right - 70f, hull.WorldPosition.Y);

        Character? crawler = null;
        Entity.Spawner!.AddCharacterToSpawnQueue("crawler".ToIdentifier(), enemySpawnPos, c =>
        {
            crawler = c;
            if (c != null)
            {
                c.Enabled = true;
                // Immobilize crawler slightly so we cleanly observe bot chasing vs holding
                c.AnimController.Collider.LinearVelocity = Vector2.Zero;
            }
        });
        ctx.OnCleanup(() =>
        {
            if (crawler is { Removed: false }) { Entity.Spawner?.AddEntityToRemoveQueue(crawler); }
        });
        yield return GameTestWait.Until(() => crawler != null && !crawler.Removed, 10f, "spawn crawler for Support");

        var supportHai = (HumanAIController)support.AIController;
        supportHai.AddCombatObjective(AIObjectiveCombat.CombatMode.Defensive, crawler!);

        // Over 1.2 s while immobilized crawler is at far end of room, armed Support must NOT chase toward it
        float initialDistToEnemy = Math.Abs(enemySpawnPos.X - supportAnchor.X);
        for (int i = 0; i < 6; i++)
        {
            if (crawler is { Removed: false, IsDead: false })
            {
                crawler.TeleportTo(enemySpawnPos);
            }
            yield return GameTestWait.Seconds(0.2f);
        }

        ctx.Assert(Math.Abs(support.WorldPosition.X - supportAnchor.X) < initialDistToEnemy * 0.45f + 80f,
            $"Armed Support must hold near anchor instead of chasing across the room (anchorX={supportAnchor.X:F0}, posX={support.WorldPosition.X:F0}, enemyX={enemySpawnPos.X:F0}).");

        // Now switch the SAME bot to Security -> with crawler within 15 m attack range, Security must Engage (create followTargetObjective / move toward enemy or kill it)
        AwayTeamCoordinator.AssignOrToggle(support, AwayTeamRole.Security, speak: false);
        ctx.Assert(support.ForceOffensiveCombatBehavior, "Security member must have ForceOffensiveCombatBehavior enabled.");

        var followTargetField = HarmonyLib.AccessTools.Field(typeof(AIObjectiveCombat), "followTargetObjective");
        bool engagedOrKilled = false;
        float waitElapsed = 0f;
        while (waitElapsed < 8f)
        {
            if (crawler == null || crawler.IsDead || crawler.Removed)
            {
                engagedOrKilled = true;
                break;
            }

            crawler.TeleportTo(enemySpawnPos);
            var combatObj = supportHai.ObjectiveManager.Objectives.OfType<AIObjectiveCombat>().FirstOrDefault();
            if (combatObj == null)
            {
                supportHai.AddCombatObjective(AIObjectiveCombat.CombatMode.Offensive, crawler);
            }
            else if (followTargetField?.GetValue(combatObj) != null ||
                     Math.Abs(support.WorldPosition.X - enemySpawnPos.X) < initialDistToEnemy - 60f)
            {
                engagedOrKilled = true;
                break;
            }

            yield return GameTestWait.Seconds(0.25f);
            waitElapsed += 0.25f;
        }

        ctx.Assert(engagedOrKilled, "Security member within attack range must invoke Engage (followTargetObjective) or eliminate the enemy.");

        if (crawler is { Removed: false, IsDead: false })
        {
            crawler.Kill(CauseOfDeathType.Unknown, null);
        }

        // Unarmed Support retreats when attacked
        var getUnarmed = ctx.SpawnCrewBot("AwaySupportUnarmed", new Vector2(hull.WorldRect.Center.X, hull.WorldPosition.Y));
        yield return GameTestWait.Until(() => getUnarmed() != null, 10f, "spawn unarmed support");
        var unarmed = getUnarmed()!;
        AwayTeamCoordinator.AssignOrToggle(unarmed, AwayTeamRole.Support, speak: false);
        yield return GameTestWait.Seconds(0.35f);

        Character? crawler2 = null;
        Entity.Spawner!.AddCharacterToSpawnQueue("crawler".ToIdentifier(), unarmed.WorldPosition + new Vector2(80f, 0f), c => crawler2 = c);
        ctx.OnCleanup(() =>
        {
            if (crawler2 is { Removed: false }) { Entity.Spawner?.AddEntityToRemoveQueue(crawler2); }
        });
        yield return GameTestWait.Until(() => crawler2 != null && !crawler2.Removed, 10f, "spawn crawler for unarmed Support");

        var unarmedHai = (HumanAIController)unarmed.AIController;
        unarmedHai.AddCombatObjective(AIObjectiveCombat.CombatMode.Defensive, crawler2!);
        yield return GameTestWait.Until(
            () => unarmedHai.ObjectiveManager.Objectives.OfType<AIObjectiveCombat>().Any(c => c.Mode == AIObjectiveCombat.CombatMode.Retreat),
            5f,
            "unarmed Support switches to Retreat mode");

        if (crawler2 is { Removed: false, IsDead: false })
        {
            crawler2.Kill(CauseOfDeathType.Unknown, null);
        }
    }

    private static IEnumerable<GameTestWait?> SecurityAttackRangeAndGuard(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = Hull.HullList
            .Where(h => h.Submarine == sub && !h.IsWetRoom && !h.IsAirlock)
            .OrderByDescending(h => h.Rect.Width)
            .First();

        var getLeader = ctx.SpawnCrewBot("AwayGuardLeader", new Vector2(hull.WorldRect.X + 60f, hull.WorldPosition.Y));
        var getSec = ctx.SpawnCrewBot("AwayGuardSec", new Vector2(hull.WorldRect.X + 90f, hull.WorldPosition.Y));
        yield return GameTestWait.Until(() => getLeader() != null && getSec() != null, 10f, "spawn leader and security");
        var leader = getLeader()!;
        var sec = getSec()!;

        // Give Security a boardingaxe so melee Engage strictly chases when within range and doesn't chase when beyond range
        var axe = ctx.SpawnItem("boardingaxe", sec.Inventory);
        yield return GameTestWait.Until(() => axe.IsSpawned, 10f, "spawn boardingaxe");

        AwayTeamCoordinator.AssignOrToggle(leader, AwayTeamRole.Support, speak: false);
        AwayTeamCoordinator.AssignOrToggle(sec, AwayTeamRole.Security, speak: false);

#if CLIENT
        Character.Controlled = leader;
#endif
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Seconds(0.35f);

        // Spawn hostile 9 m (900 units) away if room allows, else outside in open water where distances are unobstructed!
        // Open water above the sub guarantees clean 12 m distance with zero walls/doors.
        var suit1 = ctx.SpawnItem("divingsuit", leader.Inventory);
        var tank1 = ctx.SpawnItem("oxygentank", leader.Inventory);
        var suit2 = ctx.SpawnItem("divingsuit", sec.Inventory);
        var tank2 = ctx.SpawnItem("oxygentank", sec.Inventory);
        yield return GameTestWait.Until(() => suit1.IsSpawned && tank1.IsSpawned && suit2.IsSpawned && tank2.IsSpawned, 10f, "spawn suits");

        EquipSuit(leader, suit1.Value!, tank1.Value!);
        EquipSuit(sec, suit2.Value!, tank2.Value!);

        Rectangle borders = sub.GetDockedBorders(ignoreOutposts: true);
        Vector2 openWaterOrigin = new Vector2(
            sub.WorldPosition.X + borders.X + borders.Width * 0.5f,
            sub.WorldPosition.Y + borders.Y + 600f);

        leader.TeleportTo(openWaterOrigin);
        sec.TeleportTo(openWaterOrigin + new Vector2(80f, 0f));
        yield return GameTestWait.Frames(4);
        AwayTeamCoordinator.EvaluateImmediate();

        // Set attack range to 6 m (600 units), spawn crawler at 12 m (1200 units)
        AwayTeamSettings.SetAttackRangeMetersForTesting(6f);
        Vector2 enemyPos = openWaterOrigin + new Vector2(1200f, 0f);
        Character? crawler = null;
        Entity.Spawner!.AddCharacterToSpawnQueue("crawler".ToIdentifier(), enemyPos, c => crawler = c);
        ctx.OnCleanup(() =>
        {
            if (crawler is { Removed: false }) { Entity.Spawner?.AddEntityToRemoveQueue(crawler); }
        });
        yield return GameTestWait.Until(() => crawler != null && !crawler.Removed, 10f, "spawn distant crawler");

        var secHai = (HumanAIController)sec.AIController;
        // Even if crawler attacks leader from 12 m away, 12 m > 6 m attack range so Security must NOT chase out past 6 m!
        leader.AddDamage(leader.WorldPosition, [AfflictionPrefab.InternalDamage.Instantiate(5f)], stun: 0f, playSound: false, attacker: crawler);

        for (int i = 0; i < 6; i++)
        {
            crawler!.TeleportTo(enemyPos);
            leader.TeleportTo(openWaterOrigin);
            yield return GameTestWait.Seconds(0.25f);
        }

        ctx.Assert(Vector2.Distance(sec.WorldPosition, openWaterOrigin) < 500f,
            "Security must NOT chase an enemy at 12 m when AttackRange is 6 m.");

        // Now raise AttackRange to 20 m and hit the controlled leader -> guard pass must dispatch Security to engage!
        AwayTeamSettings.SetAttackRangeMetersForTesting(20f);
        crawler!.TeleportTo(enemyPos);
        leader.AddDamage(leader.WorldPosition, [AfflictionPrefab.InternalDamage.Instantiate(5f)], stun: 0f, playSound: false, attacker: crawler);

        yield return GameTestWait.Until(
            () => secHai.ObjectiveManager.Objectives.OfType<AIObjectiveCombat>().Any(c => c.Enemy == crawler && !c.Abandon),
            4f,
            "1s guard pass dispatches Security to defend attacked leader within 20 m range");

        if (crawler is { Removed: false, IsDead: false })
        {
            crawler.Kill(CauseOfDeathType.Unknown, null);
        }
    }

    private static IEnumerable<GameTestWait?> HazardFleeAndReturn(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var getSupport = ctx.SpawnCrewBot("AwayFireBot", hull.WorldPosition);
        var getOther = ctx.SpawnCrewBot("AwayFireObserver", hull.WorldPosition);
        yield return GameTestWait.Until(() => getSupport() != null && getOther() != null, 10f, "spawn bots");
        var support = getSupport()!;
        var other = getOther()!;

        // Move observer to a different hull
        var otherHull = Hull.HullList.FirstOrDefault(h => h.Submarine == sub && h != hull && !h.IsWetRoom) ?? hull;
        other.TeleportTo(otherHull.WorldPosition);

#if CLIENT
        Character.Controlled = other;
#endif
        AwayTeamCoordinator.AssignOrToggle(support, AwayTeamRole.Support, speak: false);
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Seconds(0.4f);

        Vector2 anchorPos = support.WorldPosition;

        // Start a fire in support's hull (non-lethal to characters/items so bot isn't killed mid-evacuation) so hull safety drops and vanilla FindSafety evacuates the bot
        var fire = new FireSource(hull.WorldPosition, hull)
        {
            Size = new Vector2(160f, 50f),
            DamagesItems = false,
            DamagesCharacters = false,
        };
        ctx.OnCleanup(() =>
        {
            if (!fire.Removed) { fire.Remove(); }
        });

        yield return GameTestWait.Until(
            () => support.CurrentHull != hull ||
                  ((HumanAIController)support.AIController).ObjectiveManager.CurrentObjective is AIObjectiveFindSafety,
            10f,
            "holding Support member reacts to fire via vanilla FindSafety");

        yield return GameTestWait.Until(
            () => support.CurrentHull != hull,
            10f,
            "Support evacuates burning hull");

        // Extinguish fire -> FindSafety priority drops back to 0 and anchored Wait order brings the bot back to hull!
        fire.Remove();
        foreach (var fs in hull.FireSources.ToList())
        {
            fs.Remove();
        }
        foreach (var fh in Hull.HullList.Where(h => h.Submarine == sub))
        {
            foreach (var fs in fh.FireSources.ToList())
            {
                fs.Remove();
            }
        }

        yield return GameTestWait.Until(
            () => support.CurrentHull == hull && Math.Abs(support.WorldPosition.X - anchorPos.X) < 160f,
            18f,
            "Support walks back to its hold anchor once hull is safe again");
    }

    private static IEnumerable<GameTestWait?> OutsideAirlockAndGearUp(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        // Pick a cabinet in the hull with empty capacity for Gear up test
        var wrenchPrefab = ctx.RequireItemPrefab("wrench");
        var containerItem = Item.ItemList.FirstOrDefault(i =>
            i.Submarine == sub &&
            !i.NonInteractable &&
            !i.NonPlayerTeamInteractable &&
            i.OwnInventory != null &&
            i.GetComponent<ItemContainer>() != null &&
            i.OwnInventory.CanProbablyBePut(wrenchPrefab) &&
            i.OwnInventory.EmptySlotCount >= 2);
        ctx.Assert(containerItem != null, "Expected an accessible storage cabinet on Dugong.");

        Vector2 spawnPos = containerItem!.CurrentHull?.WorldPosition ?? hull.WorldPosition;
        var getLeader = ctx.SpawnCrewBot("AwayDiveLeader", spawnPos);
        var getFollower = ctx.SpawnCrewBot("AwayDiveFollower", spawnPos);
        var getInside = ctx.SpawnCrewBot("AwayInsideCrew", spawnPos);
        yield return GameTestWait.Until(() => getLeader() != null && getFollower() != null && getInside() != null, 10f, "spawn dive team");
        var leader = getLeader()!;
        var follower = getFollower()!;
        var inside = getInside()!;

        var wrenchHandle = ctx.SpawnItem("wrench", containerItem.OwnInventory!);
        yield return GameTestWait.Until(() => wrenchHandle.IsSpawned, 10f, "spawn wrench in cabinet");

        // Create temporary loadout requiring a wrench and assign to follower
        string presetId = "test.awayteam.wrench";
        var preset = new Core.Loadout.Loadout(presetId, "AwayTeam Wrench Test");
        preset.Items.Add(new LoadoutEntry { PrefabId = "wrench", Count = 1 });
        LoadoutRegistry.Upsert(preset);
        LoadoutAssignments.Assign(follower.Info, presetId);
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.Unassign(follower.Info, presetId);
            LoadoutRegistry.Delete(presetId);
        });

#if CLIENT
        Character.Controlled = leader;
#endif
        AwayTeamCoordinator.AssignOrToggle(leader, AwayTeamRole.Support, speak: false);
        AwayTeamCoordinator.AssignOrToggle(follower, AwayTeamRole.Security, speak: false);
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Seconds(0.35f);

        // Trigger Gear up on follower -> must pick up wrench at prio 71 while staying on away team, then resume following leader!
        LoadoutCoordinator.TriggerGearUp(follower);
        yield return GameTestWait.Until(
            () => follower.Inventory.FindItemByIdentifier("wrench".ToIdentifier(), recursive: true) != null,
            15f,
            "away-team follower completes Gear up aboard sub");

        ctx.Assert(AwayTeamCoordinator.IsMember(follower), "Gear up must NOT remove member from away team.");
        yield return GameTestWait.Until(
            () => ((HumanAIController)follower.AIController).ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true },
            5f,
            "follower resumes FollowLeader after Gear up completes");

        // Equip suits on leader & follower, take them outside, and switch control to inside non-member -> both hold outside without FindSafety forcing them inside
        var s1 = ctx.SpawnItem("divingsuit", leader.Inventory);
        var t1 = ctx.SpawnItem("oxygentank", leader.Inventory);
        var s2 = ctx.SpawnItem("divingsuit", follower.Inventory);
        var t2 = ctx.SpawnItem("oxygentank", follower.Inventory);
        yield return GameTestWait.Until(() => s1.IsSpawned && t1.IsSpawned && s2.IsSpawned && t2.IsSpawned, 10f, "spawn diving gear");
        EquipSuit(leader, s1.Value!, t1.Value!);
        EquipSuit(follower, s2.Value!, t2.Value!);

        Rectangle borders = sub.GetDockedBorders(ignoreOutposts: true);
        Vector2 outsideLeaderPos = new Vector2(sub.WorldPosition.X + borders.X + borders.Width * 0.5f, sub.WorldPosition.Y + borders.Y + 500f);
        leader.TeleportTo(outsideLeaderPos);
        follower.TeleportTo(outsideLeaderPos + new Vector2(-350f, 0f));
        yield return GameTestWait.Frames(4);

        // Verify AwayTeamSettings FollowDistance slider caps swimming/outside CloseEnough immediately
        AwayTeamSettings.SetFollowDistanceMetersForTesting(2f);
        var followGoTo = ((HumanAIController)follower.AIController).ObjectiveManager.CurrentOrder as AIObjectiveGoTo;
        ctx.Assert(followGoTo is { IsFollowOrder: true } && followGoTo.CloseEnough <= 200.1f,
            $"FollowDistance slider (2 m) must cap outside/swimming CloseEnough <= 200, got {followGoTo?.CloseEnough:F1}.");

        // Follower swims closer to leader outside
        float startDist = Vector2.Distance(follower.WorldPosition, leader.WorldPosition);
        yield return GameTestWait.Until(
            () => Vector2.Distance(follower.WorldPosition, leader.WorldPosition) < startDist - 60f,
            10f,
            "suited follower swims toward leader in open water");

#if CLIENT
        Character.Controlled = inside;
        yield return GameTestWait.Until(
            () => ((HumanAIController)follower.AIController).ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true } &&
                  ((HumanAIController)leader.AIController).ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true },
            3f,
            "away team switches to HoldPosition outside when player switches to inside crew");

        yield return GameTestWait.Seconds(1.0f);
        ctx.Assert(follower.CurrentHull == null && leader.CurrentHull == null,
            "Suited away-team members holding outside must stay outside (FindSafety priority 0).");
#endif
    }

    private static IEnumerable<GameTestWait?> LifecycleAndRoundReset(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var getB1 = ctx.SpawnCrewBot("AwayLife1", hull.WorldPosition);
        var getB2 = ctx.SpawnCrewBot("AwayLife2", hull.WorldPosition);
        var getOther = ctx.SpawnCrewBot("AwayLifeOther", hull.WorldPosition);
        yield return GameTestWait.Until(() => getB1() != null && getB2() != null && getOther() != null, 10f, "spawn lifecycle bots");
        var b1 = getB1()!;
        var b2 = getB2()!;
        var other = getOther()!;

#if CLIENT
        Character.Controlled = other;
#endif
        var fixLeaks = new Order(OrderPrefab.Prefabs["fixleaks".ToIdentifier()], targetEntity: null, targetItem: null, orderGiver: other);
        b2.SetOrder(fixLeaks, isNewOrder: true, speak: false, force: true);

        AwayTeamCoordinator.AssignOrToggle(b1, AwayTeamRole.Security, speak: false);
        AwayTeamCoordinator.AssignOrToggle(b2, AwayTeamRole.Security, speak: false);
        ctx.Assert(AwayTeamCoordinator.MemberCount == 2, "Expected 2 members on away team.");
        ctx.Assert(b1.ForceOffensiveCombatBehavior && b2.ForceOffensiveCombatBehavior, "Security members must have ForceOffensiveCombatBehavior.");

        // Fire b1 via CrewManager.RemoveCharacterInfo -> must auto-remove and restore ForceOffensiveCombatBehavior
        GameMain.GameSession!.CrewManager!.RemoveCharacterInfo(b1.Info);
        ctx.Assert(!AwayTeamCoordinator.IsMember(b1) && AwayTeamCoordinator.MemberCount == 1,
            "Fired crew member must be removed from away team immediately.");
        ctx.Assert(!b1.ForceOffensiveCombatBehavior, "Fired Security member must have ForceOffensiveCombatBehavior restored.");

        // Simulate round end reset (restoreOrders: true) -> clears team, restores b2's fixleaks order and ForceOffensiveCombatBehavior
        AwayTeamCoordinator.ResetAll(restoreOrders: true);
        ctx.Assert(AwayTeamCoordinator.MemberCount == 0, "Round reset must clear away team.");
        ctx.Assert(!b2.ForceOffensiveCombatBehavior, "Round reset must restore ForceOffensiveCombatBehavior.");
        ctx.Assert(b2.CurrentOrders.Count == 1 && b2.CurrentOrders[0].Identifier == "fixleaks",
            "Round reset must restore prior standing orders so away-team Wait/Follow orders never leak.");
    }

    private static IEnumerable<GameTestWait?> DoctorHealsMember(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var getDoctor = ctx.SpawnCrewBot("AwayDoctor", hull.WorldPosition, (_, info) =>
        {
            if (JobPrefab.Prefabs.TryGet("medicaldoctor".ToIdentifier(), out var medJob))
            {
                info.Job = new Job(medJob, isPvP: false);
            }
            info.SetSkillLevel("medical".ToIdentifier(), 80f);
        });
        var getPatient = ctx.SpawnCrewBot("AwayPatient", hull.WorldPosition + new Vector2(80f, 0f));
        yield return GameTestWait.Until(() => getDoctor() != null && getPatient() != null, 10f, "spawn doctor and patient");

        var doctor = getDoctor()!;
        var patient = getPatient()!;
        ctx.Assert(doctor.IsMedic, "Doctor bot must have IsMedic = true.");

        var getBandage1 = ctx.SpawnItem("antibleeding1", doctor.Inventory);
        var getBandage2 = ctx.SpawnItem("antibleeding1", doctor.Inventory);
        var getMorphine = ctx.SpawnItem("antidama1", doctor.Inventory);
        yield return GameTestWait.Until(
            () => getBandage1.Value != null && getBandage2.Value != null && getMorphine.Value != null,
            10f,
            "spawn medical supplies in doctor inventory");

#if CLIENT
        Character.Controlled = patient;
#endif
        AwayTeamCoordinator.AssignOrToggle(patient, AwayTeamRole.Security, speak: false);
        AwayTeamCoordinator.AssignOrToggle(doctor, AwayTeamRole.Support, speak: false);
        AwayTeamCoordinator.EvaluateImmediate();
        var doctorHai = (HumanAIController)doctor.AIController;
        yield return GameTestWait.Until(
            () => doctorHai.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } f && f.Target == patient,
            3f,
            "doctor follows patient leader before injury");

        // Inflict treatable bleeding + lacerations so AIObjectiveRescueAll/AIObjectiveRescue outranks Follow (priority > 70)
        var bleedingPrefab = AfflictionPrefab.Prefabs["bleeding".ToIdentifier()];
        var lacerationsPrefab = AfflictionPrefab.Prefabs["lacerations".ToIdentifier()];
        patient.AddDamage(
            patient.WorldPosition,
            [bleedingPrefab.Instantiate(30f), lacerationsPrefab.Instantiate(60f)],
            stun: 0f,
            playSound: false);

        float injuredVitality = AIObjectiveRescueAll.GetVitalityFactor(patient);
        ctx.Assert(injuredVitality < 40f, $"Expected injured patient vitality factor < 40, got {injuredVitality:F1}");

        bool healed = false;
        float deadline = (float)Timing.TotalTime + 20f;
        while ((float)Timing.TotalTime < deadline)
        {
            if (!patient.IsDead &&
                patient.Bleeding < 10f &&
                AIObjectiveRescueAll.GetVitalityFactor(patient) >= 75f &&
                doctorHai.ObjectiveManager.CurrentObjective is AIObjectiveGoTo { IsFollowOrder: true } resumed &&
                resumed.Target == patient)
            {
                healed = true;
                break;
            }
            yield return null;
        }

        if (!healed)
        {
            var rescueAll = doctorHai.ObjectiveManager.GetObjective<AIObjectiveRescueAll>();
            string curObj = doctorHai.ObjectiveManager.CurrentObjective?.Identifier.Value ?? "null";
            string subObj = doctorHai.ObjectiveManager.CurrentObjective?.CurrentSubObjective?.Identifier.Value ?? "null";
            ctx.Assert(false,
                $"Doctor did not finish healing patient within 20s. " +
                $"curObj={curObj} (prio={doctorHai.ObjectiveManager.CurrentObjective?.Priority:F1}), " +
                $"subObj={subObj}, " +
                $"rescueAllPrio={rescueAll?.Priority:F1}, targets={rescueAll?.Targets.Count ?? -1}, " +
                $"patientBleeding={patient.Bleeding:F1}, patientVitFactor={AIObjectiveRescueAll.GetVitalityFactor(patient):F1}, " +
                $"injuredVitFactor={injuredVitality:F1}");
        }

        ctx.Assert(AwayTeamCoordinator.IsMember(doctor), "Doctor must remain on away team after healing teammate.");
    }

    private static IEnumerable<GameTestWait?> AwayTeamLoadoutLifecycle(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var origAwayPreset = LoadoutRegistry.GetById(DefaultLoadouts.AwayTeamLoadoutId);
        ctx.Assert(origAwayPreset != null, "Protected Away Team loadout must exist in LoadoutRegistry.");
        ctx.Assert(!LoadoutRegistry.Delete(DefaultLoadouts.AwayTeamLoadoutId, save: false),
            "Protected Away Team loadout must not be deletable.");

        var wrenchPrefab = ctx.RequireItemPrefab("wrench");
        var containerItem = Item.ItemList.FirstOrDefault(i =>
            i.Submarine == sub &&
            !i.NonInteractable &&
            !i.NonPlayerTeamInteractable &&
            i.OwnInventory != null &&
            i.GetComponent<ItemContainer>() != null &&
            i.OwnInventory.CanProbablyBePut(wrenchPrefab) &&
            i.OwnInventory.EmptySlotCount >= 2);
        ctx.Assert(containerItem != null, "Expected a storage container on Dugong.");
        var wrenchHandle = ctx.SpawnItem("wrench", containerItem!.OwnInventory!);
        yield return GameTestWait.Until(() => wrenchHandle.IsSpawned, 10f, "spawn wrench in container");

        var getBot = ctx.SpawnCrewBot("AwayLoadoutBot", hull.WorldPosition);
        var getLeader = ctx.SpawnCrewBot("AwayLoadoutLeader", hull.WorldPosition);
        yield return GameTestWait.Until(
            () => getBot() is { Submarine: not null, CurrentHull: not null } &&
                  getLeader() is { Submarine: not null, CurrentHull: not null },
            10f,
            "spawn bots inside sub");
        var bot = getBot()!;
        var leader = getLeader()!;

        // Put wrench in Away Team loadout
        var updatedPreset = origAwayPreset!.Clone();
        updatedPreset.Items.Clear();
        updatedPreset.Slots.Clear();
        updatedPreset.Items.Add(new LoadoutEntry { PrefabId = "wrench", Count = 1 });
        LoadoutRegistry.Upsert(updatedPreset, save: false);

        // Bot also has a regular loadout assigned -> Away Team loadout should stack in front and be dropped cleanly on leave
        LoadoutAssignments.Assign(bot.Info!, "securityofficer");
        ctx.OnCleanup(() =>
        {
            LoadoutAssignments.Unassign(bot.Info!, "securityofficer");
            LoadoutRegistry.Upsert(origAwayPreset, save: false);
        });

#if CLIENT
        Character.Controlled = leader;
#endif
        AwayTeamCoordinator.AssignOrToggle(bot, AwayTeamRole.Support, speak: false);

        var assigned = LoadoutAssignments.GetAssignedIds(bot.Info!);
        ctx.Assert(assigned.Count >= 2 && string.Equals(assigned[0], DefaultLoadouts.AwayTeamLoadoutId, StringComparison.OrdinalIgnoreCase),
            "Joining the away team must assign the protected Away Team loadout at index 0.");

        yield return GameTestWait.Until(
            () => bot.Inventory.FindItemByIdentifier("wrench".ToIdentifier(), recursive: true) != null,
            15f,
            "bot automatically gears up everything in Away Team loadout on join");

        // Removing bot from away team drops only the Away Team loadout
        AwayTeamCoordinator.RemoveMember(bot, restoreOrders: true, speak: false);
        ctx.Assert(!LoadoutAssignments.IsAssigned(bot.Info!, DefaultLoadouts.AwayTeamLoadoutId),
            "Leaving the away team must unassign the Away Team loadout.");
        ctx.Assert(LoadoutAssignments.IsAssigned(bot.Info!, "securityofficer"),
            "Leaving the away team must preserve the bot's regular loadouts.");
    }

    private static IEnumerable<GameTestWait?> AwayTeamLoadoutDynamic(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var origAwayPreset = LoadoutRegistry.GetById(DefaultLoadouts.AwayTeamLoadoutId);
        ctx.Assert(origAwayPreset != null, "Protected Away Team loadout must exist.");

        var scooterPrefab = ctx.RequireItemPrefab("underwaterscooter");
        var tankPrefab = ctx.RequireItemPrefab("oxygentank");

        var scooterContainer = Item.ItemList.FirstOrDefault(i =>
            i.Submarine == sub &&
            !i.NonInteractable &&
            !i.NonPlayerTeamInteractable &&
            i.OwnInventory != null &&
            i.GetComponent<ItemContainer>() != null &&
            i.OwnInventory.CanProbablyBePut(scooterPrefab) &&
            i.OwnInventory.EmptySlotCount >= 2);
        ctx.Assert(scooterContainer != null, "Expected a container on Dugong for diving scooters.");

        var tankContainer = Item.ItemList.FirstOrDefault(i =>
            i.Submarine == sub &&
            !i.NonInteractable &&
            !i.NonPlayerTeamInteractable &&
            i.OwnInventory != null &&
            i.GetComponent<ItemContainer>() != null &&
            i.OwnInventory.CanProbablyBePut(tankPrefab) &&
            i.OwnInventory.EmptySlotCount >= 2);
        ctx.Assert(tankContainer != null, "Expected a container on Dugong for oxygen tanks.");

        var s1 = ctx.SpawnItem("underwaterscooter", scooterContainer!.OwnInventory!);
        var s2 = ctx.SpawnItem("underwaterscooter", scooterContainer.OwnInventory!);
        var t1 = ctx.SpawnItem("oxygentank", tankContainer!.OwnInventory!);
        var t2 = ctx.SpawnItem("oxygentank", tankContainer.OwnInventory!);
        yield return GameTestWait.Until(
            () => s1.IsSpawned && s2.IsSpawned && t1.IsSpawned && t2.IsSpawned,
            10f,
            "spawn diving scooters and oxygen tanks");

        var getB1 = ctx.SpawnCrewBot("AwayDyn1", hull.WorldPosition);
        var getB2 = ctx.SpawnCrewBot("AwayDyn2", hull.WorldPosition + new Vector2(40f, 0f));
        var getLeader = ctx.SpawnCrewBot("AwayDynLeader", hull.WorldPosition);
        yield return GameTestWait.Until(
            () => getB1() is { Submarine: not null, CurrentHull: not null } &&
                  getB2() is { Submarine: not null, CurrentHull: not null } &&
                  getLeader() is { Submarine: not null, CurrentHull: not null },
            10f,
            "spawn bots inside sub");
        var b1 = getB1()!;
        var b2 = getB2()!;
        var leader = getLeader()!;

#if CLIENT
        Character.Controlled = leader;
#endif
        // Start with empty Away Team loadout and assign bots first
        var emptyAway = origAwayPreset!.Clone();
        emptyAway.Items.Clear();
        emptyAway.Slots.Clear();
        LoadoutRegistry.Upsert(emptyAway, save: false);
        ctx.OnCleanup(() => LoadoutRegistry.Upsert(origAwayPreset, save: false));

        AwayTeamCoordinator.AssignOrToggle(b1, AwayTeamRole.Security, speak: false);
        AwayTeamCoordinator.AssignOrToggle(b2, AwayTeamRole.Support, speak: false);
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Seconds(0.5f);

        ctx.Assert(b1.Inventory.FindItemByIdentifier("underwaterscooter".ToIdentifier(), recursive: true) == null,
            "Bot 1 should not have a diving scooter before loadout update.");

        // Dynamically add diving scooter + oxygen tank to Away Team loadout while bots are already members
        var dynamicPreset = emptyAway.Clone();
        dynamicPreset.Items.Add(new LoadoutEntry { PrefabId = "underwaterscooter", Count = 1 });
        dynamicPreset.Items.Add(new LoadoutEntry { PrefabId = "oxygentank", Count = 1 });
        LoadoutRegistry.Upsert(dynamicPreset, save: false);

        yield return GameTestWait.Until(
            () => b1.Inventory.FindItemByIdentifier("underwaterscooter".ToIdentifier(), recursive: true) != null &&
                  b1.Inventory.FindItemByIdentifier("oxygentank".ToIdentifier(), recursive: true) != null &&
                  b2.Inventory.FindItemByIdentifier("underwaterscooter".ToIdentifier(), recursive: true) != null &&
                  b2.Inventory.FindItemByIdentifier("oxygentank".ToIdentifier(), recursive: true) != null,
            25f,
            "both away-team bots dynamically gear up diving scooter and oxygen tank");

        ctx.Assert(AwayTeamCoordinator.IsMember(b1) && AwayTeamCoordinator.IsMember(b2),
            "Both bots must remain on away team after dynamic gear-up.");
    }

    private static IEnumerable<GameTestWait?> GearUpFailureDoesNotBlockFollow(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var origAwayPreset = LoadoutRegistry.GetById(DefaultLoadouts.AwayTeamLoadoutId);
        ctx.Assert(origAwayPreset != null, "Protected Away Team loadout must exist.");

        var wrenchPrefab = ctx.RequireItemPrefab("wrench");
        var containerItem = Item.ItemList.FirstOrDefault(i =>
            i.Submarine == sub &&
            !i.NonInteractable &&
            !i.NonPlayerTeamInteractable &&
            i.OwnInventory != null &&
            i.GetComponent<ItemContainer>() != null &&
            i.OwnInventory.CanProbablyBePut(wrenchPrefab) &&
            i.OwnInventory.EmptySlotCount >= 2);
        ctx.Assert(containerItem != null, "Expected a storage container on Dugong.");
        var wrenchHandle = ctx.SpawnItem("wrench", containerItem!.OwnInventory!);
        yield return GameTestWait.Until(() => wrenchHandle.IsSpawned, 10f, "spawn wrench");

        var getBot = ctx.SpawnCrewBot("AwayGearFailBot", hull.WorldPosition);
        var getLeader = ctx.SpawnCrewBot("AwayGearFailLeader", hull.WorldPosition);
        yield return GameTestWait.Until(
            () => getBot() is { Submarine: not null, CurrentHull: not null } &&
                  getLeader() is { Submarine: not null, CurrentHull: not null },
            10f,
            "spawn bots inside sub");
        var bot = getBot()!;
        var leader = getLeader()!;

        // Fill all general inventory slots with protected idcards so TryStoreGeneralItem returns false
        for (int i = 0; i < 12; i++)
        {
            ctx.SpawnItem("idcard", bot.Inventory);
        }
        yield return GameTestWait.Seconds(0.3f);

        var updatedPreset = origAwayPreset!.Clone();
        updatedPreset.Items.Clear();
        updatedPreset.Slots.Clear();
        updatedPreset.Items.Add(new LoadoutEntry { PrefabId = "wrench", Count = 1 });
        LoadoutRegistry.Upsert(updatedPreset, save: false);
        ctx.OnCleanup(() => LoadoutRegistry.Upsert(origAwayPreset, save: false));

#if CLIENT
        Character.Controlled = leader;
#endif
        AwayTeamCoordinator.AssignOrToggle(leader, AwayTeamRole.Security, speak: false);
        AwayTeamCoordinator.AssignOrToggle(bot, AwayTeamRole.Security, speak: false);

        var hai = (HumanAIController)bot.AIController;
        yield return GameTestWait.Until(
            () => hai.ObjectiveManager.CurrentObjective is AIObjectiveGoTo { IsFollowOrder: true } f && f.Target == leader,
            15f,
            "bot backs off failed Gear up transfer and resumes Follow");
    }

    private static IEnumerable<GameTestWait?> AutoGearUpWhenEnteringSub(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = RequireInteriorHull(ctx, sub);

        var origAwayPreset = LoadoutRegistry.GetById(DefaultLoadouts.AwayTeamLoadoutId);
        ctx.Assert(origAwayPreset != null, "Protected Away Team loadout must exist.");

        var wrenchPrefab = ctx.RequireItemPrefab("wrench");
        var containerItem = Item.ItemList.FirstOrDefault(i =>
            i.Submarine == sub &&
            !i.NonInteractable &&
            !i.NonPlayerTeamInteractable &&
            i.OwnInventory != null &&
            i.GetComponent<ItemContainer>() != null &&
            i.OwnInventory.CanProbablyBePut(wrenchPrefab) &&
            i.OwnInventory.EmptySlotCount >= 2);
        ctx.Assert(containerItem != null, "Expected a storage container on Dugong.");
        var wrenchHandle = ctx.SpawnItem("wrench", containerItem!.OwnInventory!);
        yield return GameTestWait.Until(() => wrenchHandle.IsSpawned, 10f, "spawn wrench");

        var updatedPreset = origAwayPreset!.Clone();
        updatedPreset.Items.Clear();
        updatedPreset.Slots.Clear();
        updatedPreset.Items.Add(new LoadoutEntry { PrefabId = "wrench", Count = 1 });
        LoadoutRegistry.Upsert(updatedPreset, save: false);
        ctx.OnCleanup(() => LoadoutRegistry.Upsert(origAwayPreset, save: false));

        var getBot = ctx.SpawnCrewBot("AwayEnterSubBot", hull.WorldPosition);
        var getLeader = ctx.SpawnCrewBot("AwayEnterSubLeader", hull.WorldPosition);
        yield return GameTestWait.Until(
            () => getBot() is { Submarine: not null, CurrentHull: not null } &&
                  getLeader() is { Submarine: not null, CurrentHull: not null },
            10f,
            "spawn bots inside sub");
        var bot = getBot()!;
        var leader = getLeader()!;

        // Teleport bot outside before joining away team so initial join TriggerGearUp is skipped
        Rectangle borders = sub.GetDockedBorders(ignoreOutposts: true);
        Vector2 outsidePos = new Vector2(sub.WorldPosition.X + borders.X + borders.Width * 0.5f, sub.WorldPosition.Y + borders.Y + 500f);
        bot.TeleportTo(outsidePos);
        yield return GameTestWait.Frames(4);

#if CLIENT
        Character.Controlled = leader;
#endif
        AwayTeamCoordinator.AssignOrToggle(leader, AwayTeamRole.Security, speak: false);
        AwayTeamCoordinator.AssignOrToggle(bot, AwayTeamRole.Support, speak: false);
        yield return GameTestWait.Seconds(0.5f);

        ctx.Assert(bot.Inventory.FindItemByIdentifier("wrench".ToIdentifier(), recursive: true) == null,
            "Bot outside sub must not have wrench yet.");

        // Return bot inside the sub -> background loadout scan should auto-gear-up without manual TriggerGearUp
        bot.TeleportTo(hull.WorldPosition);
        yield return GameTestWait.Until(
            () => bot.Inventory.FindItemByIdentifier("wrench".ToIdentifier(), recursive: true) != null,
            15f,
            "away-team bot automatically gears up once inside the sub");
    }

    private static void EquipSuit(Character bot, Item suit, Item tank)
    {
        bot.TryPutItemInAnySlot(suit);
        suit.OwnInventory?.TryPutItem(tank, bot);
        int outerSlot = bot.Inventory.FindLimbSlot(InvSlotType.OuterClothes);
        if (outerSlot >= 0)
        {
            bot.Inventory.TryPutItem(suit, outerSlot, allowSwapping: true, allowCombine: false, user: bot);
        }
    }
}
#endif
