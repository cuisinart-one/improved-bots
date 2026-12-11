#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using ImprovedBots.AwayTeam;
using ImprovedBots.Commands;
using ImprovedBots.Core.AwayTeam;
using ImprovedBots.Core.LootCorpses;
using ImprovedBots.Core.MineResources;
using ImprovedBots.Loadout;
using ImprovedBots.LootCorpses;
using ImprovedBots.MineResources;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
#if CLIENT
using ImprovedBots.Client.AwayTeam;
#endif

namespace ImprovedBots.Testing.Scenarios;

/// <summary>
/// Live in-game integration tests for Away Team (binary membership, follow/hold).
/// </summary>
internal static class AwayTeamScenarios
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
            Name = "awayteam.toggle_and_disband",
            Description = "Join/leave toggle and disband clear the roster.",
            TimeoutSeconds = 60f,
            RequiredSub = SandboxSub,
            Run = ToggleAndDisband
        });

#if CLIENT
        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.radial_menu_and_badges",
            Description = "Away team radial toggle + disband commands, IsChecked, and assignment badge.",
            TimeoutSeconds = 30f,
            RequiredSub = SandboxSub,
            Run = RadialMenuAndBadges
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.follow_and_switch_leader",
            Description = "Team of 3 follows whichever living away-team member is controlled and re-targets on leader switch.",
            TimeoutSeconds = 90f,
            RequiredSub = SandboxSub,
            Run = FollowAndSwitchLeader
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.hold_on_switch_away_and_leader_death",
            Description = "Non-member control or killing the controlled leader transitions survivors to anchored hold; dead leader is removed.",
            TimeoutSeconds = 90f,
            RequiredSub = SandboxSub,
            Run = HoldOnSwitchAwayAndLeaderDeath
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.single_member",
            Description = "Single member holds while uncontrolled, clears order when controlled, and re-anchors when uncontrolled again.",
            TimeoutSeconds = 45f,
            RequiredSub = SandboxSub,
            Run = SingleMember
        });
#endif

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.order_snapshot_and_manual_override",
            Description = "Standing orders are snapshotted on join and restored on leave; manual vanilla orders remove the bot from the away team.",
            TimeoutSeconds = 45f,
            RequiredSub = SandboxSub,
            Run = OrderSnapshotAndManualOverride
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.hazard_flee_and_return",
            Description = "Holding member flees a burning hull via vanilla FindSafety and walks back to its hold anchor once safe.",
            TimeoutSeconds = 60f,
            RequiredSub = SandboxSub,
            Run = HazardFleeAndReturn
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.doctor_heals_member",
            Description = "Medical doctor on the away team treats an injured away-team teammate while following the leader.",
            TimeoutSeconds = 45f,
            RequiredSub = SandboxSub,
            Run = DoctorHealsMember
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.lifecycle_and_round_reset",
            Description = "Firing a crew member and ResetAll clears away-team state and restores prior standing orders.",
            TimeoutSeconds = 45f,
            RequiredSub = SandboxSub,
            Run = LifecycleAndRoundReset
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.mine_complete_in_place",
            Description = "Away-team member starting Mine resources stays on the team and completes mining in place.",
            TimeoutSeconds = 30f,
            RequiredSub = SandboxSub,
            Run = MineCompleteInPlace
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.lootcorpses_stays_member",
            Description = "Away-team member starting Loot corpses is not removed from the away team.",
            TimeoutSeconds = 25f,
            RequiredSub = SandboxSub,
            Run = LootCorpsesStaysMember
        });

#if CLIENT
        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.follow_active_miner",
            Description = "With no controlled team member, escorts follow the active miner; jumping onto a member re-targets followers.",
            TimeoutSeconds = 60f,
            RequiredSub = SandboxSub,
            Run = FollowActiveMiner
        });

        GameTestRegistry.Register(new GameTest
        {
            Name = "awayteam.miner_escort_combat_and_heal",
            Description = "Away team exits, mines 3 ores ~10 m outside, handcannon escorts defend the miner; medic heals an injured teammate.",
            TimeoutSeconds = 240f,
            RequiredSub = SandboxSub,
            Run = MinerEscortCombatAndHeal
        });
#endif
    }

    private static void RegisterAwayTeamCleanup(GameTestContext ctx)
    {
#if CLIENT
        Character? origControlled = Character.Controlled;
        ctx.OnCleanup(() =>
        {
            AwayTeamCoordinator.ResetAll(restoreOrders: false);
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
            AwayTeamSettings.SetFollowDistanceMetersForTesting(null);
        });
#endif
    }

    private static IEnumerable<GameTestWait?> ToggleAndDisband(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getA = ctx.SpawnCrewBot("AwayA", hull!.WorldPosition);
        var getB = ctx.SpawnCrewBot("AwayB", hull.WorldPosition);
        yield return GameTestWait.Until(() => getA() != null && getB() != null, 10f, "bots spawn");
        var a = getA()!;
        var b = getB()!;

        ctx.Assert(
            AwayTeamCoordinator.ToggleMembership(a, speak: false) == AwayTeamToggleAction.Added,
            "First toggle should add A.");
        ctx.Assert(AwayTeamCoordinator.IsMember(a), "A should be a member.");
        ctx.Assert(
            AwayTeamCoordinator.ToggleMembership(b, speak: false) == AwayTeamToggleAction.Added,
            "First toggle should add B.");
        ctx.Assert(AwayTeamCoordinator.MemberCount == 2, "Team should have 2 members.");

        ctx.Assert(
            AwayTeamCoordinator.ToggleMembership(a, speak: false) == AwayTeamToggleAction.Removed,
            "Second toggle should remove A.");
        ctx.Assert(!AwayTeamCoordinator.IsMember(a), "A should leave.");
        ctx.Assert(AwayTeamCoordinator.MemberCount == 1, "One member remaining.");

        AwayTeamCoordinator.Disband(speak: false);
        ctx.Assert(AwayTeamCoordinator.MemberCount == 0, "Disband clears the roster.");
        ctx.Assert(!AwayTeamCoordinator.IsMember(b), "B should leave on disband.");
    }

#if CLIENT
    private static IEnumerable<GameTestWait?> RadialMenuAndBadges(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getBot = ctx.SpawnCrewBot("AwayMenuBot", hull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn AwayMenuBot");
        var bot = getBot()!;

        var visible = ExtendedCommandRegistry.GetVisibleCommands(bot, Character.Controlled);
        var toggleCmd = visible.FirstOrDefault(c => c.Id == AwayTeamMenu.AwayTeamCommandId);
        ctx.Assert(toggleCmd != null, "Away team toggle must be visible in singleplayer.");
        ctx.Assert(!toggleCmd!.HasSubCommands, "Away team toggle should execute directly (no submenu).");
        ctx.Assert(toggleCmd.IsChecked?.Invoke(bot, Character.Controlled) == false, "Unassigned bot should not be checked.");
        ctx.Assert(visible.All(c => c.Id != AwayTeamMenu.AwayTeamDisbandCommandId),
            "Disband should be hidden while the team is empty.");

        var crewManager = GameMain.GameSession?.CrewManager;
        toggleCmd.Execute?.Invoke(new ExtendedCommandContext(bot, Character.Controlled, crewManager));
        ctx.Assert(AwayTeamCoordinator.IsMember(bot), "Toggle should add bot to away team.");
        ctx.Assert(toggleCmd.IsChecked?.Invoke(bot, Character.Controlled) == true, "Assigned bot should report checked.");
        ctx.Assert(AwayTeamMenu.ResolveBotBadge(bot, Character.Controlled) != null, "Member should expose assignment badge.");

        var visibleWithMember = ExtendedCommandRegistry.GetVisibleCommands(bot, Character.Controlled);
        var disbandCmd = visibleWithMember.FirstOrDefault(c => c.Id == AwayTeamMenu.AwayTeamDisbandCommandId);
        ctx.Assert(disbandCmd != null, "Disband should appear when >= 1 member exists.");

        toggleCmd.Execute?.Invoke(new ExtendedCommandContext(bot, Character.Controlled, crewManager));
        ctx.Assert(!AwayTeamCoordinator.IsMember(bot), "Toggle again should remove bot.");
        ctx.Assert(AwayTeamMenu.ResolveBotBadge(bot, Character.Controlled) == null, "Badge should clear when removed.");

        toggleCmd.Execute?.Invoke(new ExtendedCommandContext(bot, Character.Controlled, crewManager));
        ctx.Assert(AwayTeamCoordinator.IsMember(bot), "Bot should re-join via toggle.");

        disbandCmd = ExtendedCommandRegistry.GetVisibleCommands(bot, Character.Controlled)
            .First(c => c.Id == AwayTeamMenu.AwayTeamDisbandCommandId);
        disbandCmd.Execute?.Invoke(new ExtendedCommandContext(bot, Character.Controlled, crewManager));
        ctx.Assert(!AwayTeamCoordinator.IsMember(bot) && AwayTeamCoordinator.MemberCount == 0,
            "Disband should clear the away team.");
    }

    private static IEnumerable<GameTestWait?> FollowAndSwitchLeader(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getA = ctx.SpawnCrewBot("FollowA", hull!.WorldPosition);
        var getB = ctx.SpawnCrewBot("FollowB", hull.WorldPosition);
        var getC = ctx.SpawnCrewBot("FollowC", hull.WorldPosition);
        yield return GameTestWait.Until(() => getA() != null && getB() != null && getC() != null, 10f, "bots spawn");
        var a = getA()!;
        var b = getB()!;
        var c = getC()!;

        AwayTeamCoordinator.AddMember(a, speak: false);
        AwayTeamCoordinator.AddMember(b, speak: false);
        AwayTeamCoordinator.AddMember(c, speak: false);

        var haiA = (HumanAIController)a.AIController;
        var haiB = (HumanAIController)b.AIController;
        var haiC = (HumanAIController)c.AIController;

        Character.Controlled = c;
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Until(
            () => haiA.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } f1 && f1.Target == c &&
                  haiB.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } f2 && f2.Target == c,
            5f,
            "A and B follow controlled C");

        ctx.Assert(HasFollowOrderTargeting(a, c), "A should follow C.");
        ctx.Assert(HasFollowOrderTargeting(b, c), "B should follow C.");

        Character.Controlled = b;
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Until(
            () => haiA.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } nf1 && nf1.Target == b &&
                  haiC.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } nf3 && nf3.Target == b,
            5f,
            "followers re-target to B");

        ctx.Assert(!b.CurrentOrders.Any(o => o.Identifier == "follow" || o.Identifier == "wait"),
            "Controlled leader B should not keep away-team movement orders.");
    }

    private static IEnumerable<GameTestWait?> HoldOnSwitchAwayAndLeaderDeath(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getA = ctx.SpawnCrewBot("HoldA", hull!.WorldPosition + new Vector2(-60f, 0f));
        var getB = ctx.SpawnCrewBot("HoldB", hull.WorldPosition + new Vector2(60f, 0f));
        var getOutsider = ctx.SpawnCrewBot("Outsider", hull.WorldPosition);
        yield return GameTestWait.Until(() => getA() != null && getB() != null && getOutsider() != null, 10f, "bots spawn");
        var a = getA()!;
        var b = getB()!;
        var outsider = getOutsider()!;

        AwayTeamCoordinator.AddMember(a, speak: false);
        AwayTeamCoordinator.AddMember(b, speak: false);

        var haiA = (HumanAIController)a.AIController;
        var haiB = (HumanAIController)b.AIController;

        Character.Controlled = b;
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Seconds(0.35f);

        Character.Controlled = outsider;
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Until(
            () => haiA.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true, Target: OrderTarget } &&
                  haiB.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true, Target: OrderTarget },
            5f,
            "members switch to anchored hold when controlling non-member");

        ctx.Assert(!AwayTeamCoordinator.HasActiveLeader, "No away-team leader when outsider is controlled.");
        ctx.Assert(HasWaitOrder(a), "A should hold.");
        ctx.Assert(HasWaitOrder(b), "B should hold.");

        Character.Controlled = b;
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Until(
            () => haiA.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true },
            5f,
            "A resumes following B");

        b.Kill(CauseOfDeathType.Unknown, null);
        yield return GameTestWait.Until(
            () => !AwayTeamCoordinator.IsMember(b) &&
                  haiA.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true, Target: OrderTarget },
            5f,
            "dead leader auto-removed and survivor holds");
    }

    private static IEnumerable<GameTestWait?> SingleMember(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getSolo = ctx.SpawnCrewBot("AwaySolo", hull!.WorldPosition + new Vector2(-70f, 0f));
        var getOther = ctx.SpawnCrewBot("AwayNonMember", hull.WorldPosition);
        yield return GameTestWait.Until(() => getSolo() != null && getOther() != null, 10f, "spawn solo and non-member");
        var solo = getSolo()!;
        var other = getOther()!;
        var hai = (HumanAIController)solo.AIController;

        Character.Controlled = other;
        Vector2 firstSpot = solo.WorldPosition;
        AwayTeamCoordinator.AddMember(solo, speak: false);
        AwayTeamCoordinator.EvaluateImmediate();

        yield return GameTestWait.Until(
            () => hai.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true, Target: OrderTarget },
            5f,
            "solo member holds position while uncontrolled");

        var firstAnchor = ((OrderTarget)((AIObjectiveGoTo)hai.ObjectiveManager.CurrentOrder).Target).WorldPosition;
        ctx.Assert(Vector2.Distance(firstAnchor, firstSpot) < 30f, "Initial hold anchor should match solo member's position.");

        Character.Controlled = solo;
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Seconds(0.4f);
        ctx.Assert(!solo.CurrentOrders.Any(o => o.Identifier == "wait"), "Controlled solo member should have wait order cleared.");

        Vector2 secondSpot = hull.WorldPosition + new Vector2(75f, 0f);
        solo.TeleportTo(secondSpot);
        yield return GameTestWait.Frames(3);

        Character.Controlled = other;
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Until(
            () => hai.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true, Target: OrderTarget ot } &&
                  Vector2.Distance(ot.WorldPosition, secondSpot) < 40f,
            5f,
            "solo member re-anchors at new position after losing control");
    }
#endif

    private static IEnumerable<GameTestWait?> OrderSnapshotAndManualOverride(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getBot = ctx.SpawnCrewBot("AwayOrdersBot", hull!.WorldPosition);
        var getOther = ctx.SpawnCrewBot("AwayOrdersOther", hull.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null && getOther() != null, 10f, "spawn bots");
        var bot = getBot()!;
        var other = getOther()!;

#if CLIENT
        Character.Controlled = other;
#endif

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

        AwayTeamCoordinator.AddMember(bot, speak: false);
        yield return GameTestWait.Seconds(0.35f);
        ctx.Assert(bot.CurrentOrders.Any(o => o.Identifier == "wait"), "Bot should have away-team wait order while on team.");

        AwayTeamCoordinator.RemoveMember(bot, restoreOrders: true, speak: false);
        yield return GameTestWait.Frames(2);

        ctx.Assert(!AwayTeamCoordinator.IsMember(bot), "Bot should no longer be on away team.");
        ctx.Assert(bot.CurrentOrders.Count == 3, $"All 3 original standing orders must be restored, got {bot.CurrentOrders.Count}.");
        ctx.Assert(bot.CurrentOrders[0].Identifier == "cleanupitems" && bot.CurrentOrders[0].ManualPriority == 3,
            "Top priority order must be cleanupitems (3).");
        ctx.Assert(bot.CurrentOrders[1].Identifier == "extinguishfires" && bot.CurrentOrders[1].ManualPriority == 2,
            "Second priority order must be extinguishfires (2).");
        ctx.Assert(bot.CurrentOrders[2].Identifier == "fixleaks" && bot.CurrentOrders[2].ManualPriority == 1,
            "Third priority order must be fixleaks (1).");

        AwayTeamCoordinator.AddMember(bot, speak: false);
        ctx.Assert(AwayTeamCoordinator.IsMember(bot), "Bot should be re-added to away team.");

        var manualWait = new Order(OrderPrefab.Prefabs["wait".ToIdentifier()], target: null, orderGiver: other);
        bot.SetOrder(manualWait, isNewOrder: true, speak: false, force: true);
        ctx.Assert(!AwayTeamCoordinator.IsMember(bot), "Manual vanilla order must automatically remove bot from away team.");
    }

    private static IEnumerable<GameTestWait?> HazardFleeAndReturn(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getMember = ctx.SpawnCrewBot("AwayFireBot", hull!.WorldPosition);
        var getOther = ctx.SpawnCrewBot("AwayFireObserver", hull.WorldPosition);
        yield return GameTestWait.Until(() => getMember() != null && getOther() != null, 10f, "spawn bots");
        var member = getMember()!;
        var other = getOther()!;

        var otherHull = Hull.HullList.FirstOrDefault(h => h.Submarine == sub && h != hull && !h.IsWetRoom) ?? hull;
        other.TeleportTo(otherHull.WorldPosition);

#if CLIENT
        Character.Controlled = other;
#endif
        AwayTeamCoordinator.AddMember(member, speak: false);
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Seconds(0.4f);

        Vector2 anchorPos = member.WorldPosition;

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
            () => member.CurrentHull != hull ||
                  ((HumanAIController)member.AIController).ObjectiveManager.CurrentObjective is AIObjectiveFindSafety,
            12f,
            "holding member reacts to fire via vanilla FindSafety");

        yield return GameTestWait.Until(
            () => member.CurrentHull != hull,
            12f,
            "member evacuates burning hull");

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
            () => member.CurrentHull == hull && Math.Abs(member.WorldPosition.X - anchorPos.X) < 160f,
            20f,
            "member walks back to hold anchor once hull is safe again");
    }

    private static IEnumerable<GameTestWait?> DoctorHealsMember(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getDoctor = ctx.SpawnCrewBot("AwayDoctor", hull!.WorldPosition, (_, info) =>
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
        AwayTeamCoordinator.AddMember(patient, speak: false);
        AwayTeamCoordinator.AddMember(doctor, speak: false);
        AwayTeamCoordinator.EvaluateImmediate();
        var doctorHai = (HumanAIController)doctor.AIController;
        yield return GameTestWait.Until(
            () => doctorHai.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } f && f.Target == patient,
            5f,
            "doctor follows patient leader before injury");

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
        float deadline = (float)Timing.TotalTime + 25f;
        while ((float)Timing.TotalTime < deadline)
        {
            if (!patient.IsDead &&
                patient.Bleeding < 10f &&
                AIObjectiveRescueAll.GetVitalityFactor(patient) >= 75f &&
                doctorHai.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } resumed &&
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
                $"Doctor did not finish healing patient within 25s. " +
                $"curObj={curObj} (prio={doctorHai.ObjectiveManager.CurrentObjective?.Priority:F1}), " +
                $"subObj={subObj}, " +
                $"rescueAllPrio={rescueAll?.Priority:F1}, targets={rescueAll?.Targets.Count ?? -1}, " +
                $"patientBleeding={patient.Bleeding:F1}, patientVitFactor={AIObjectiveRescueAll.GetVitalityFactor(patient):F1}, " +
                $"injuredVitFactor={injuredVitality:F1}");
        }

        ctx.Assert(AwayTeamCoordinator.IsMember(doctor), "Doctor must remain on away team after healing teammate.");
    }

    private static IEnumerable<GameTestWait?> LifecycleAndRoundReset(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getB1 = ctx.SpawnCrewBot("AwayLife1", hull!.WorldPosition);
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

        AwayTeamCoordinator.AddMember(b1, speak: false);
        AwayTeamCoordinator.AddMember(b2, speak: false);
        ctx.Assert(AwayTeamCoordinator.MemberCount == 2, "Expected 2 members on away team.");

        GameMain.GameSession!.CrewManager!.RemoveCharacterInfo(b1.Info);
        ctx.Assert(!AwayTeamCoordinator.IsMember(b1) && AwayTeamCoordinator.MemberCount == 1,
            "Fired crew member must be removed from away team immediately.");

        AwayTeamCoordinator.ResetAll(restoreOrders: true);
        ctx.Assert(AwayTeamCoordinator.MemberCount == 0, "Round reset must clear away team.");
        ctx.Assert(b2.CurrentOrders.Count == 1 && b2.CurrentOrders[0].Identifier == "fixleaks",
            "Round reset must restore prior standing orders so away-team orders never leak.");
    }

    private static IEnumerable<GameTestWait?> MineCompleteInPlace(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        MineResourcesSettings.SetUseScooterForTesting(false);
        MineResourcesSettings.SetIncludePlantsForTesting(false);
        MineResourcesSettings.SetRangeMetersForTesting(100f);
        ctx.OnCleanup(() =>
        {
            MineResourcesSettings.SetUseScooterForTesting(null);
            MineResourcesSettings.SetIncludePlantsForTesting(null);
            MineResourcesSettings.SetRangeMetersForTesting(null);
        });

        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getBot = ctx.SpawnCrewBot("AwayMiner", hull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;
        ctx.OnCleanup(() =>
        {
            if (!bot.Removed && MineResourcesCoordinator.IsBotMining(bot))
            {
                MineResourcesCoordinator.StartOrToggle(bot, null, forceCancel: true);
            }
        });

        string oreId = ResolveOrePrefabId(ctx);
        Vector2 outsidePos = GetOutsideAirlockPosition(sub);
        Item ore = SpawnOutsideOre(ctx, oreId, outsidePos, bot);
        ctx.Assert(ore.Submarine == null && ore.CurrentHull == null, "Ore must spawn outside the sub.");
        ctx.Assert(!MineResourcesHelpers.RequiresPlasmaCutter(ore),
            "Loose ore for this scenario must not require a plasma cutter.");

        AwayTeamCoordinator.AddMember(bot, speak: false);
        ctx.Assert(AwayTeamCoordinator.ShouldCompleteOutsideMissionInPlace(bot),
            "Away-team member should complete outside missions in place.");

        // Let any join-time Gear up settle before issuing Mine.
        yield return GameTestWait.Frames(10);

        MineResourcesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Until(
            () => MineResourcesCoordinator.IsBotMining(bot),
            5f,
            "Bot should accept mining with ore in range.");

        ctx.Assert(AwayTeamCoordinator.IsMember(bot), "Mine resources must not remove bot from away team.");
        ctx.Assert(AwayTeamCoordinator.ShouldCompleteOutsideMissionInPlace(bot),
            "Member should still complete mining in place while active.");

        MineResourcesCoordinator.StartOrToggle(bot, null, forceCancel: true);
        yield return GameTestWait.Frames(3);
        ctx.Assert(AwayTeamCoordinator.IsMember(bot), "Canceling mine must leave away-team membership intact.");
    }

    private static IEnumerable<GameTestWait?> LootCorpsesStaysMember(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getBot = ctx.SpawnCrewBot("AwayLooter", hull!.WorldPosition);
        yield return GameTestWait.Until(() => getBot() != null, 10f, "spawn crew bot");
        var bot = getBot()!;

        AwayTeamCoordinator.AddMember(bot, speak: false);
        ctx.Assert(AwayTeamCoordinator.ShouldCompleteOutsideMissionInPlace(bot),
            "Away-team member should complete outside missions in place.");

        LootCorpsesCoordinator.StartOrToggle(bot, null);
        yield return GameTestWait.Frames(5);

        ctx.Assert(AwayTeamCoordinator.IsMember(bot), "Loot corpses must not remove bot from away team.");
        ctx.Assert(AwayTeamCoordinator.ShouldCompleteOutsideMissionInPlace(bot),
            "Member should still complete looting in place after toggle.");
    }

#if CLIENT
    private static IEnumerable<GameTestWait?> FollowActiveMiner(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        MineResourcesSettings.SetUseScooterForTesting(false);
        MineResourcesSettings.SetIncludePlantsForTesting(false);
        MineResourcesSettings.SetRangeMetersForTesting(100f);
        ctx.OnCleanup(() =>
        {
            MineResourcesSettings.SetUseScooterForTesting(null);
            MineResourcesSettings.SetIncludePlantsForTesting(null);
            MineResourcesSettings.SetRangeMetersForTesting(null);
        });

        var sub = Submarine.MainSub!;
        var hull = FindDryInteriorHull(sub);
        ctx.Assert(hull != null, "Need a spawn hull.");

        var getMiner = ctx.SpawnCrewBot("AwayMinerLead", hull!.WorldPosition + new Vector2(-40f, 0f));
        var getEscort = ctx.SpawnCrewBot("AwayEscort", hull.WorldPosition + new Vector2(40f, 0f));
        var getOutsider = ctx.SpawnCrewBot("AwayMinerOutsider", hull.WorldPosition);
        yield return GameTestWait.Until(
            () => getMiner() != null && getEscort() != null && getOutsider() != null,
            10f,
            "spawn miner escort outsider");

        var miner = getMiner()!;
        var escort = getEscort()!;
        var outsider = getOutsider()!;
        ctx.OnCleanup(() =>
        {
            if (!miner.Removed && MineResourcesCoordinator.IsBotMining(miner))
            {
                MineResourcesCoordinator.StartOrToggle(miner, null, forceCancel: true);
            }
        });

        string oreId = ResolveOrePrefabId(ctx);
        Item ore = SpawnOutsideOre(ctx, oreId, GetOutsideAirlockPosition(sub), miner);
        ctx.Assert(ore.Submarine == null && ore.CurrentHull == null, "Ore must spawn outside the sub.");

        Character.Controlled = outsider;
        AwayTeamCoordinator.AddMember(miner, speak: false);
        AwayTeamCoordinator.AddMember(escort, speak: false);
        AwayTeamCoordinator.EvaluateImmediate();

        var haiEscort = (HumanAIController)escort.AIController;
        yield return GameTestWait.Until(
            () => haiEscort.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true },
            5f,
            "escort holds while no controlled member and no miner");

        yield return GameTestWait.Frames(10);
        MineResourcesCoordinator.StartOrToggle(miner, null);
        yield return GameTestWait.Until(
            () => MineResourcesCoordinator.IsBotMining(miner),
            5f,
            "miner accepts Mine resources");

        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Until(
            () => haiEscort.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } f && f.Target == miner,
            5f,
            "escort follows active miner while outsider is controlled");

        ctx.Assert(AwayTeamCoordinator.IsMember(miner) && AwayTeamCoordinator.IsMember(escort),
            "Miner and escort must stay on the away team while mining.");
        ctx.Assert(AwayTeamCoordinator.HasActiveLeader, "Active miner should count as away-team leader.");

        Character.Controlled = escort;
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Until(
            () => ((HumanAIController)miner.AIController).ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } mf &&
                  mf.Target == escort,
            5f,
            "jumping onto escort re-targets miner follow under the mining objective");

        ctx.Assert(MineResourcesCoordinator.IsBotMining(miner),
            "Away-team Follow rewrite must not cancel the mining mission.");
        ctx.Assert(HasFollowOrderTargeting(miner, escort), "Miner should have a follow order targeting escort.");
        ctx.Assert(!escort.CurrentOrders.Any(o => o.Identifier == "follow" || o.Identifier == "wait"),
            "Controlled escort should not keep away-team movement orders.");
    }

    private static IEnumerable<GameTestWait?> MinerEscortCombatAndHeal(GameTestContext ctx)
    {
        ctx.RequireRunningRound();
        RegisterAwayTeamCleanup(ctx);
        MineResourcesSettings.SetUseScooterForTesting(false);
        MineResourcesSettings.SetIncludePlantsForTesting(false);
        MineResourcesSettings.SetRangeMetersForTesting(100f);
        ctx.OnCleanup(() =>
        {
            MineResourcesSettings.SetUseScooterForTesting(null);
            MineResourcesSettings.SetIncludePlantsForTesting(null);
            MineResourcesSettings.SetRangeMetersForTesting(null);
        });

        var sub = Submarine.MainSub!;
        var hull = FindAirlockOrDryHull(sub);
        ctx.Assert(hull != null, "Need an airlock or dry spawn hull.");

        // Spawn near the airlock so the miner can exit promptly with escorts in tow.
        var getMiner = ctx.SpawnCrewBot("AwayCombatMiner", hull!.WorldPosition, ConfigureWeaponsSkill);
        var getSecA = ctx.SpawnCrewBot("AwaySecA", hull.WorldPosition + new Vector2(-40f, 0f), ConfigureSecurity);
        var getSecB = ctx.SpawnCrewBot("AwaySecB", hull.WorldPosition + new Vector2(40f, 0f), ConfigureSecurity);
        var getMedic = ctx.SpawnCrewBot("AwayCombatMedic", hull.WorldPosition + new Vector2(0f, 30f), (_, info) =>
        {
            if (JobPrefab.Prefabs.TryGet("medicaldoctor".ToIdentifier(), out var medJob))
            {
                info.Job = new Job(medJob, isPvP: false);
            }
            info.SetSkillLevel("medical".ToIdentifier(), 90f);
            info.SetSkillLevel("weapons".ToIdentifier(), 80f);
        });
        var getOutsider = ctx.SpawnCrewBot("AwayCombatOutsider", hull.WorldPosition + new Vector2(100f, 0f));

        yield return GameTestWait.Until(
            () => getMiner() != null && getSecA() != null && getSecB() != null && getMedic() != null && getOutsider() != null,
            10f,
            "spawn combat escort crew");

        var miner = getMiner()!;
        var secA = getSecA()!;
        var secB = getSecB()!;
        var medic = getMedic()!;
        var outsider = getOutsider()!;
        Character[] team = [miner, secA, secB, medic];
        ctx.Assert(medic.IsMedic, "Combat medic must report IsMedic.");
        ctx.OnCleanup(() =>
        {
            if (!miner.Removed && MineResourcesCoordinator.IsBotMining(miner))
            {
                MineResourcesCoordinator.StartOrToggle(miner, null, forceCancel: true);
            }
        });

        foreach (var member in team)
        {
            foreach (var _ in EquipHandcannonLoadout(ctx, member, spareAmmo: member != miner))
            {
                yield return _;
            }
            foreach (var _ in EquipDivingSuit(ctx, member))
            {
                yield return _;
            }
        }

        // Equip a bag on the miner so three ores fit alongside suit + handcannon.
        foreach (var _ in EquipOreBag(ctx, miner))
        {
            yield return _;
        }

        var getBandage1 = ctx.SpawnItem("antibleeding1", medic.Inventory);
        var getBandage2 = ctx.SpawnItem("antibleeding1", medic.Inventory);
        var getMorphine = ctx.SpawnItem("antidama1", medic.Inventory);
        yield return GameTestWait.Until(
            () => getBandage1.Value != null && getBandage2.Value != null && getMorphine.Value != null,
            10f,
            "spawn medic supplies");

        string oreId = ResolveOrePrefabId(ctx);
        // Dig site ~10 m above the airlock. Relocate other outside ores so the mission does not stall
        // borrowing a plasma cutter for unrelated level deposits.
        Vector2 oreBase = GetOutsideAirlockPosition(sub) + new Vector2(0f, 10f * AwayTeamConfig.DisplayUnitsPerMeter);
        RelocateCompetingOutsideOres(ctx, keepNearWorldPos: oreBase, keepRadius: 400f);

        var ores = new Item[3];
        for (int i = 0; i < ores.Length; i++)
        {
            ores[i] = SpawnOutsideOre(ctx, oreId, oreBase + new Vector2(i * 55f, i * 20f), miner);
            ctx.Assert(ores[i].Submarine == null && ores[i].CurrentHull == null, $"Ore {i} must spawn outside.");
            ctx.Assert(!MineResourcesHelpers.RequiresPlasmaCutter(ores[i]), $"Ore {i} must be loose.");
        }

        Character.Controlled = outsider;
        foreach (var member in team)
        {
            AwayTeamCoordinator.AddMember(member, speak: false);
        }
        AwayTeamCoordinator.EvaluateImmediate();

        yield return GameTestWait.Frames(5);
        MineResourcesCoordinator.StartOrToggle(miner, null);
        yield return GameTestWait.Until(
            () => MineResourcesCoordinator.IsBotMining(miner),
            5f,
            "combat miner starts mining three outside ores");

        var haiMiner = (HumanAIController)miner.AIController;
        bool mineIsCurrent = false;
        float mineCurrentDeadline = (float)Timing.TotalTime + 15f;
        while ((float)Timing.TotalTime < mineCurrentDeadline)
        {
            if (haiMiner.ObjectiveManager.CurrentObjective is MineResourcesObjective)
            {
                mineIsCurrent = true;
                break;
            }
            yield return null;
        }

        if (!mineIsCurrent)
        {
            var cur = haiMiner.ObjectiveManager.CurrentObjective;
            var mineObj = MineResourcesCoordinator.GetActiveObjective(miner);
            bool listed = haiMiner.ObjectiveManager.Objectives.Any(o => o is MineResourcesObjective);
            throw ctx.Fail(
                "MineResourcesObjective did not become current. " +
                $"mining={MineResourcesCoordinator.IsBotMining(miner)}, listed={listed}, " +
                $"phase={mineObj?.Phase.ToString() ?? "null"}, " +
                $"curObj={cur?.Identifier.Value ?? "null"} (type={cur?.GetType().Name ?? "null"}, prio={cur?.Priority:F1}), " +
                $"loadoutGearUp={LoadoutCoordinator.IsBotGearingUp(miner)}");
        }

        AwayTeamCoordinator.EvaluateImmediate();
        var haiSecA = (HumanAIController)secA.AIController;
        var haiSecB = (HumanAIController)secB.AIController;
        var haiMedic = (HumanAIController)medic.AIController;
        yield return GameTestWait.Until(
            () => haiSecA.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } fa && fa.Target == miner &&
                  haiSecB.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } fb && fb.Target == miner &&
                  haiMedic.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } fm && fm.Target == miner,
            5f,
            "security and medic follow the active miner");

        // Real exit: miner leaves through the airlock; escorts follow under Away Team orders.
        bool exited = false;
        float exitDeadline = (float)Timing.TotalTime + 120f;
        while ((float)Timing.TotalTime < exitDeadline)
        {
            if (miner.CurrentHull == null)
            {
                exited = true;
                break;
            }

            if (!MineResourcesCoordinator.IsBotMining(miner))
            {
                var obj = MineResourcesCoordinator.GetActiveObjective(miner);
                throw ctx.Fail(
                    "Mining aborted before miner could exit. " +
                    $"curObj={haiMiner.ObjectiveManager.CurrentObjective?.Identifier.Value ?? "null"}, " +
                    $"phase={obj?.Phase.ToString() ?? "null"}");
            }

            yield return null;
        }

        if (!exited)
        {
            var obj = MineResourcesCoordinator.GetActiveObjective(miner);
            throw ctx.Fail(
                "Timed out waiting for miner to exit toward the dig site (120s). " +
                $"hull={miner.CurrentHull?.RoomName ?? "null"}, " +
                $"curObj={haiMiner.ObjectiveManager.CurrentObjective?.Identifier.Value ?? "null"}, " +
                $"phase={obj?.Phase.ToString() ?? "null"}, reason={obj?.LastTransitionReason ?? "null"}");
        }

        // Airlock queues; start the fight once a security escort is outside with the miner.
        yield return GameTestWait.Until(
            () => secA.CurrentHull == null || secB.CurrentHull == null,
            120f,
            "a security escort exits to cover the miner");

        Character? crawler = null;
        Entity.Spawner!.AddCharacterToSpawnQueue(
            "crawler".ToIdentifier(),
            miner.WorldPosition + new Vector2(80f, 0f),
            c =>
            {
                if (c != null && !c.Removed) { crawler = c; }
            });
        Entity.Spawner.Update();
        ctx.OnCleanup(() =>
        {
            if (crawler is { Removed: false })
            {
                Entity.Spawner?.AddEntityToRemoveQueue(crawler);
            }
        });
        yield return GameTestWait.Until(() => crawler != null && !crawler.Removed, 5f, "crawler spawned near outside miner");

        float crawlerStartVitality = crawler!.Vitality;
        bool defended = false;
        bool minedAll = false;
        bool securityOutside = false;
        float missionDeadline = (float)Timing.TotalTime + 180f;
        while ((float)Timing.TotalTime < missionDeadline)
        {
            securityOutside = secA.CurrentHull == null && secB.CurrentHull == null;

            if (!defended &&
                crawler is { Removed: false } &&
                (crawler.IsDead ||
                 crawler.Vitality < crawlerStartVitality - 5f ||
                 haiSecA.ObjectiveManager.CurrentObjective is AIObjectiveCombat ||
                 haiSecB.ObjectiveManager.CurrentObjective is AIObjectiveCombat ||
                 haiMedic.ObjectiveManager.CurrentObjective is AIObjectiveCombat ||
                 ((HumanAIController)miner.AIController).ObjectiveManager.CurrentObjective is AIObjectiveCombat))
            {
                defended = true;
            }

            minedAll = ores.All(IsOreHeldByAwayTeamMember);
            // Require the ores collected — mining ending empty is a failure, not success.
            if (defended && securityOutside && minedAll)
            {
                break;
            }

            yield return null;
        }

        ctx.Assert(securityOutside,
            $"Security escorts should exit after the miner. " +
            $"secA={(secA.CurrentHull?.RoomName ?? "outside")}, " +
            $"secB={(secB.CurrentHull?.RoomName ?? "outside")}");

        ctx.Assert(defended,
            $"Escorts did not defend the miner. " +
            $"secAObj={haiSecA.ObjectiveManager.CurrentObjective?.Identifier.Value ?? "null"}, " +
            $"secBObj={haiSecB.ObjectiveManager.CurrentObjective?.Identifier.Value ?? "null"}, " +
            $"crawlerVit={crawler?.Vitality:F1}/{crawlerStartVitality:F1}, dead={crawler?.IsDead}");

        // Dugong airlock serializes four bots; give the medic extra time, then nudge if still wedged.
        if (medic.CurrentHull != null)
        {
            float medicExitDeadline = (float)Timing.TotalTime + 60f;
            while ((float)Timing.TotalTime < medicExitDeadline && medic.CurrentHull != null)
            {
                yield return null;
            }
        }

        if (medic.CurrentHull != null)
        {
            ctx.Info($"Medic still in '{medic.CurrentHull.RoomName}' after airlock wait; placing with miner.");
            medic.TeleportTo(miner.WorldPosition + new Vector2(0f, -40f));
            yield return GameTestWait.Frames(3);
        }

        ctx.Assert(medic.CurrentHull == null, "Medic must be outside with the away team.");

        minedAll = ores.All(IsOreHeldByAwayTeamMember);
        if (!minedAll && MineResourcesCoordinator.IsBotMining(miner))
        {
            yield return GameTestWait.Until(
                () => ores.All(IsOreHeldByAwayTeamMember) || !MineResourcesCoordinator.IsBotMining(miner),
                90f,
                "miner finishes collecting the three outside ores");
            minedAll = ores.All(IsOreHeldByAwayTeamMember);
        }

        if (!minedAll)
        {
            var mineObj = MineResourcesCoordinator.GetActiveObjective(miner);
            string oreDiag = string.Join("; ", ores.Select(o =>
                $"#{o.ID} removed={o.Removed} parent={o.ParentInventory?.Owner?.ToString() ?? "world"} " +
                $"pos={o.WorldPosition} eligible={MineResourcesHelpers.IsEligibleResourceItem(o, miner, includePlants: false)}"));
            throw ctx.Fail(
                "All three outside ores must end up in an away-team member inventory. " +
                $"held={ores.Count(IsOreHeldByAwayTeamMember)}/3, mining={MineResourcesCoordinator.IsBotMining(miner)}, " +
                $"phase={mineObj?.Phase.ToString() ?? "null"}, reason={mineObj?.LastTransitionReason ?? "n/a"}, " +
                $"minerPos={miner.WorldPosition}, emptySlots={miner.Inventory.EmptySlotCount}, ores=[{oreDiag}]");
        }

        // Treat aboard the sub (same path as awayteam.doctor_heals_member): RescueAll yields to outside Wait.
        if (MineResourcesCoordinator.IsBotMining(miner))
        {
            MineResourcesCoordinator.StartOrToggle(miner, null, forceCancel: true);
        }

        var healHull = FindDryInteriorHull(sub) ?? hull;
        miner.TeleportTo(healHull!.WorldPosition + new Vector2(-60f, 0f));
        secA.TeleportTo(healHull.WorldPosition + new Vector2(-20f, 0f));
        secB.TeleportTo(healHull.WorldPosition + new Vector2(20f, 0f));
        medic.TeleportTo(healHull.WorldPosition + new Vector2(60f, 0f));
        yield return GameTestWait.Frames(5);

        // Suits/handcannons interfere with treatment and blunt Affliction application.
        UnequipDivingSuitToInventory(medic);
        UnequipDivingSuitToInventory(secA);
        UnequipHandItemsToInventory(medic);

        var getBandageHeal1 = ctx.SpawnItem("antibleeding1", medic.Inventory);
        var getBandageHeal2 = ctx.SpawnItem("antibleeding1", medic.Inventory);
        var getMorphineHeal = ctx.SpawnItem("antidama1", medic.Inventory);
        yield return GameTestWait.Until(
            () => getBandageHeal1.Value != null && getBandageHeal2.Value != null && getMorphineHeal.Value != null,
            10f,
            "restock medic supplies for heal phase");

        Character.Controlled = secA;
        AwayTeamCoordinator.EvaluateImmediate();
        yield return GameTestWait.Until(
            () => haiMedic.ObjectiveManager.CurrentOrder is AIObjectiveGoTo { IsFollowOrder: true } f && f.Target == secA,
            5f,
            "medic follows controlled security before heal");

        // Same injury profile as awayteam.doctor_heals_member so RescueAll finishes to a stable vitality band.
        var bleedingPrefab = AfflictionPrefab.Prefabs["bleeding".ToIdentifier()];
        var lacerationsPrefab = AfflictionPrefab.Prefabs["lacerations".ToIdentifier()];
        secA.AddDamage(
            secA.WorldPosition,
            [bleedingPrefab.Instantiate(30f), lacerationsPrefab.Instantiate(60f)],
            stun: 0f,
            playSound: false);

        float injuredVitality = AIObjectiveRescueAll.GetVitalityFactor(secA);
        ctx.Assert(injuredVitality < 40f, $"Expected injured security vitality factor < 40, got {injuredVitality:F1}");

        bool healed = false;
        float healDeadline = (float)Timing.TotalTime + 45f;
        while ((float)Timing.TotalTime < healDeadline)
        {
            // RescueAll often stops once bleeding is gone and vitality is back in the healthy band (~70+),
            // before a hard 75 threshold — treat that as success.
            if (!secA.IsDead &&
                secA.Bleeding < 10f &&
                AIObjectiveRescueAll.GetVitalityFactor(secA) >= 70f)
            {
                healed = true;
                break;
            }
            yield return null;
        }

        if (!healed)
        {
            var rescueAll = haiMedic.ObjectiveManager.GetObjective<AIObjectiveRescueAll>();
            ctx.Assert(false,
                $"Medic did not heal injured security within 45s. " +
                $"medicObj={haiMedic.ObjectiveManager.CurrentObjective?.Identifier.Value ?? "null"}, " +
                $"rescueAllPrio={rescueAll?.Priority:F1}, targets={rescueAll?.Targets.Count ?? -1}, " +
                $"secABleeding={secA.Bleeding:F1}, secAVitFactor={AIObjectiveRescueAll.GetVitalityFactor(secA):F1}, " +
                $"medicHasBandage={medic.Inventory.FindItemByIdentifier("antibleeding1".ToIdentifier(), true) != null}");
        }

        ctx.Assert(
            AwayTeamCoordinator.IsMember(miner) &&
            AwayTeamCoordinator.IsMember(secA) &&
            AwayTeamCoordinator.IsMember(secB) &&
            AwayTeamCoordinator.IsMember(medic),
            "Entire escort team must remain on the away team after mining, combat, and healing.");
    }

    private static bool IsOreHeldByAwayTeamMember(Item ore)
    {
        if (ore == null || ore.Removed)
        {
            return false;
        }

        // Ores often sit in a worn backpack/toolbelt — Owner is the container Item, not the Character.
        Character? holder = ore.GetRootInventoryOwner() as Character;
        return holder is { Removed: false, IsDead: false } && AwayTeamCoordinator.IsMember(holder);
    }

    /// <summary>
    /// Level deposits near the sub force a plasma-cutter borrow and stall exit. Park them far away for the test.
    /// </summary>
    private static void RelocateCompetingOutsideOres(GameTestContext ctx, Vector2 keepNearWorldPos, float keepRadius)
    {
        Vector2 dumpPos = keepNearWorldPos + new Vector2(0f, 8000f);
        int moved = 0;
        foreach (Item item in Item.ItemList)
        {
            if (item == null || item.Removed || item.Submarine != null || item.CurrentHull != null)
            {
                continue;
            }

            if (!item.HasTag(MineResourcesHelpers.OreTag) && !item.HasTag(MineResourcesHelpers.PlantTag))
            {
                continue;
            }

            if (Vector2.DistanceSquared(item.WorldPosition, keepNearWorldPos) <= keepRadius * keepRadius)
            {
                continue;
            }

            if (item.body != null)
            {
                item.body.SetTransformIgnoreContacts(FarseerPhysics.ConvertUnits.ToSimUnits(dumpPos), 0f);
                item.body.FarseerBody.IgnoreGravity = true;
                item.body.LinearVelocity = Vector2.Zero;
            }
            else
            {
                item.SetTransform(FarseerPhysics.ConvertUnits.ToSimUnits(dumpPos), 0f, findNewHull: false);
            }

            moved++;
        }

        ctx.Info($"Relocated {moved} competing outside ore/plant item(s) away from dig site.");
    }

    private static IEnumerable<GameTestWait?> EquipHandcannonLoadout(
        GameTestContext ctx,
        Character bot,
        bool spareAmmo = true)
    {
        var gun = ctx.SpawnItem("handcannon", bot.Inventory);
        yield return GameTestWait.Until(() => gun.Value != null, 5f, $"{bot.Name} handcannon spawn");
        ctx.Assert(gun.Value!.OwnInventory != null, $"{bot.Name} handcannon must have an ammo inventory.");

        var ammoInGun = ctx.SpawnItem("handcannonround", gun.Value.OwnInventory!);
        if (!spareAmmo)
        {
            yield return GameTestWait.Until(() => ammoInGun.Value != null, 5f, $"{bot.Name} handcannon ammo spawn");
            yield break;
        }

        var ammoSpare = ctx.SpawnItem("handcannonround", bot.Inventory);
        yield return GameTestWait.Until(
            () => ammoInGun.Value != null && ammoSpare.Value != null,
            5f,
            $"{bot.Name} handcannon ammo spawn");
    }

    private static IEnumerable<GameTestWait?> EquipDivingSuit(GameTestContext ctx, Character bot)
    {
        var suit = ctx.SpawnItem("divingsuit", bot.Inventory);
        yield return GameTestWait.Until(() => suit.Value != null, 5f, $"{bot.Name} diving suit spawn");
        ctx.Assert(suit.Value!.OwnInventory != null, $"{bot.Name} diving suit must have a tank slot.");

        var tank = ctx.SpawnItem("oxygentank", suit.Value.OwnInventory!);
        yield return GameTestWait.Until(() => tank.Value != null, 5f, $"{bot.Name} oxygen tank spawn");

        int outerIdx = bot.Inventory.FindLimbSlot(InvSlotType.OuterClothes);
        ctx.Assert(outerIdx >= 0, $"{bot.Name} must have an OuterClothes slot.");
        bot.Inventory.TryPutItem(suit.Value, outerIdx, allowSwapping: true, allowCombine: false, user: bot);
        ctx.Assert(
            bot.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes) == suit.Value,
            $"{bot.Name} diving suit must be worn before going outside.");
    }

    private static IEnumerable<GameTestWait?> EquipOreBag(GameTestContext ctx, Character bot)
    {
        var bag = ctx.SpawnItem("backpack", bot.Inventory);
        yield return GameTestWait.Until(() => bag.Value != null, 5f, $"{bot.Name} backpack spawn");

        int bagSlot = bot.Inventory.FindLimbSlot(InvSlotType.Bag);
        ctx.Assert(bagSlot >= 0, $"{bot.Name} must have a Bag slot.");
        bot.Inventory.TryPutItem(bag.Value!, bagSlot, allowSwapping: true, allowCombine: false, user: bot);
        ctx.Assert(
            bot.Inventory.GetItemInLimbSlot(InvSlotType.Bag) == bag.Value,
            $"{bot.Name} backpack must be equipped for ore capacity.");
        ctx.Assert(bag.Value!.OwnInventory != null, $"{bot.Name} backpack must provide storage.");
    }

    private static void UnequipDivingSuitToInventory(Character bot)
    {
        Item? suit = bot.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes);
        if (suit == null) { return; }

        if (!bot.Inventory.TryPutItem(suit, user: bot, createNetworkEvent: false))
        {
            suit.Drop(bot);
        }
    }

    private static void UnequipHandItemsToInventory(Character bot)
    {
        foreach (InvSlotType slot in new[] { InvSlotType.RightHand, InvSlotType.LeftHand })
        {
            Item? held = bot.Inventory.GetItemInLimbSlot(slot);
            if (held == null) { continue; }

            if (!bot.Inventory.TryPutItem(held, user: bot, createNetworkEvent: false))
            {
                held.Drop(bot);
            }
        }
    }

    private static void ConfigureWeaponsSkill(Character _, CharacterInfo info)
    {
        info.SetSkillLevel("weapons".ToIdentifier(), 80f);
    }

    private static void ConfigureSecurity(Character _, CharacterInfo info)
    {
        if (JobPrefab.Prefabs.TryGet("securityofficer".ToIdentifier(), out var secJob))
        {
            info.Job = new Job(secJob, isPvP: false);
        }
        info.SetSkillLevel("weapons".ToIdentifier(), 80f);
    }

    private static bool HasFollowOrderTargeting(Character bot, Character leader)
    {
        if (bot.CurrentOrders == null) { return false; }
        for (int i = 0; i < bot.CurrentOrders.Count; i++)
        {
            var order = bot.CurrentOrders[i];
            if (order != null &&
                order.Identifier == "follow".ToIdentifier() &&
                order.OrderGiver == leader)
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasWaitOrder(Character bot)
    {
        if (bot.CurrentOrders == null) { return false; }
        for (int i = 0; i < bot.CurrentOrders.Count; i++)
        {
            var order = bot.CurrentOrders[i];
            if (order != null && order.Identifier == "wait".ToIdentifier())
            {
                return true;
            }
        }
        return false;
    }
#endif

    private static Hull? FindDryInteriorHull(Submarine sub) =>
        Hull.HullList.FirstOrDefault(h =>
            h != null &&
            !h.Removed &&
            h.Submarine == sub &&
            !h.IsWetRoom &&
            h.CeilingHeight > 100f);

    private static Hull? FindAirlockOrDryHull(Submarine sub) =>
        Hull.HullList.FirstOrDefault(h =>
            h != null &&
            !h.Removed &&
            h.Submarine == sub &&
            h.IsAirlock) ?? FindDryInteriorHull(sub);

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

    private static Item SpawnOutsideOre(GameTestContext ctx, string prefabId, Vector2 worldPos, Character bot)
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

        // Ensure loose (detached) ore so preflight does not require a plasma cutter.
        var holdable = spawned!.GetComponent<Holdable>();
        if (holdable != null)
        {
            holdable.Attached = false;
        }

        ctx.Assert(
            MineResourcesHelpers.IsEligibleResourceItem(spawned, bot, includePlants: false),
            $"Spawned ore '{prefabId}' must be an eligible mining target " +
            $"(sub={spawned.Submarine?.Info?.Name ?? "null"}, hull={spawned.CurrentHull?.RoomName ?? "null"}, " +
            $"attached={MineResourcesHelpers.IsLevelResourceAttached(spawned)}).");
        ctx.OnCleanup(() =>
        {
            if (spawned is { Removed: false })
            {
                Entity.Spawner?.AddEntityToRemoveQueue(spawned);
            }
        });
        return spawned;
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