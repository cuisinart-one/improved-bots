using System.Collections.Generic;
using FluentAssertions;
using ImprovedBots.Core.AwayTeam;
using Xunit;

namespace ImprovedBots.Tests.AwayTeam;

public sealed class AwayTeamPlannerTests
{
    [Fact]
    public void ControlledMember_BecomesLeader_AndOthersFollow()
    {
        var members = new[]
        {
            new AwayTeamMemberSnapshot("a", 1, AwayTeamRole.Security, IsAlive: true, IsControlled: false, 100f, 200f, 10),
            new AwayTeamMemberSnapshot("b", 2, AwayTeamRole.Support, IsAlive: true, IsControlled: false, 150f, 200f, 10),
            new AwayTeamMemberSnapshot("c", 3, AwayTeamRole.Support, IsAlive: true, IsControlled: true, 400f, 500f, 12),
        };

        var prev = new Dictionary<ushort, AwayTeamPreviousPlan>();
        var output = new List<AwayTeamMemberPlan>();

        ushort leaderId = AwayTeamPlanner.Plan(members, prev, output);

        leaderId.Should().Be(3);
        output.Should().HaveCount(3);
        output[0].Should().Be(new AwayTeamMemberPlan(1, AwayTeamRole.Security, AwayTeamDirective.FollowLeader, 3, 400f, 500f, 12, false));
        output[1].Should().Be(new AwayTeamMemberPlan(2, AwayTeamRole.Support, AwayTeamDirective.FollowLeader, 3, 400f, 500f, 12, false));
        output[2].Should().Be(new AwayTeamMemberPlan(3, AwayTeamRole.Support, AwayTeamDirective.None, 3, 400f, 500f, 12, false));
    }

    [Fact]
    public void SwitchingControlBetweenMembers_RetargetsFollowersImmediately()
    {
        var members = new[]
        {
            new AwayTeamMemberSnapshot("a", 1, AwayTeamRole.Security, IsAlive: true, IsControlled: false, 100f, 200f, 10),
            new AwayTeamMemberSnapshot("b", 2, AwayTeamRole.Support, IsAlive: true, IsControlled: true, 250f, 300f, 11),
            new AwayTeamMemberSnapshot("c", 3, AwayTeamRole.Support, IsAlive: true, IsControlled: false, 400f, 500f, 12),
        };

        var prev = new Dictionary<ushort, AwayTeamPreviousPlan>
        {
            [1] = new(AwayTeamDirective.FollowLeader, 3, 400f, 500f, 12),
            [2] = new(AwayTeamDirective.FollowLeader, 3, 400f, 500f, 12),
            [3] = new(AwayTeamDirective.None, 3, 400f, 500f, 12),
        };
        var output = new List<AwayTeamMemberPlan>();

        ushort leaderId = AwayTeamPlanner.Plan(members, prev, output);

        leaderId.Should().Be(2);
        output[0].Directive.Should().Be(AwayTeamDirective.FollowLeader);
        output[0].LeaderId.Should().Be(2);
        output[1].Directive.Should().Be(AwayTeamDirective.None);
        output[2].Directive.Should().Be(AwayTeamDirective.FollowLeader);
        output[2].LeaderId.Should().Be(2);
    }

    [Fact]
    public void LosingLeader_AnchorsEachMemberAtOwnPosition_AndPreservesAnchorAcrossTicks()
    {
        var members = new[]
        {
            new AwayTeamMemberSnapshot("a", 1, AwayTeamRole.Security, IsAlive: true, IsControlled: false, 100f, 200f, 10),
            new AwayTeamMemberSnapshot("b", 2, AwayTeamRole.Support, IsAlive: true, IsControlled: false, 300f, 400f, 0),
        };

        var prev = new Dictionary<ushort, AwayTeamPreviousPlan>
        {
            [1] = new(AwayTeamDirective.FollowLeader, 3, 500f, 500f, 10),
            [2] = new(AwayTeamDirective.None, 2, 300f, 400f, 0),
        };
        var output = new List<AwayTeamMemberPlan>();

        ushort leaderId = AwayTeamPlanner.Plan(members, prev, output);
        leaderId.Should().Be(0);
        output.Should().Equal(
            new AwayTeamMemberPlan(1, AwayTeamRole.Security, AwayTeamDirective.HoldPosition, 0, 100f, 200f, 10, ReanchorHold: true),
            new AwayTeamMemberPlan(2, AwayTeamRole.Support, AwayTeamDirective.HoldPosition, 0, 300f, 400f, 0, ReanchorHold: true));

        // Next tick: bot 1 chased an enemy to (800, 900) — planner must preserve the (100, 200) hold anchor!
        var prevTick2 = new Dictionary<ushort, AwayTeamPreviousPlan>
        {
            [1] = new(AwayTeamDirective.HoldPosition, 0, 100f, 200f, 10),
            [2] = new(AwayTeamDirective.HoldPosition, 0, 300f, 400f, 0),
        };
        var movedMembers = new[]
        {
            new AwayTeamMemberSnapshot("a", 1, AwayTeamRole.Security, IsAlive: true, IsControlled: false, 800f, 900f, 15),
            new AwayTeamMemberSnapshot("b", 2, AwayTeamRole.Support, IsAlive: true, IsControlled: false, 310f, 405f, 0),
        };

        AwayTeamPlanner.Plan(movedMembers, prevTick2, output).Should().Be(0);
        output[0].Should().Be(new AwayTeamMemberPlan(1, AwayTeamRole.Security, AwayTeamDirective.HoldPosition, 0, 100f, 200f, 10, ReanchorHold: false));
        output[1].Should().Be(new AwayTeamMemberPlan(2, AwayTeamRole.Support, AwayTeamDirective.HoldPosition, 0, 300f, 400f, 0, ReanchorHold: false));
    }

    [Fact]
    public void DeadControlledLeader_IsIgnored_AndSurvivingMembersHold()
    {
        var members = new[]
        {
            new AwayTeamMemberSnapshot("a", 1, AwayTeamRole.Security, IsAlive: true, IsControlled: false, 120f, 240f, 5),
            new AwayTeamMemberSnapshot("leader", 2, AwayTeamRole.Support, IsAlive: false, IsControlled: true, 999f, 999f, 5),
        };

        var output = new List<AwayTeamMemberPlan>();
        ushort leaderId = AwayTeamPlanner.Plan(members, new Dictionary<ushort, AwayTeamPreviousPlan>(), output);

        leaderId.Should().Be(0);
        output.Should().ContainSingle().Which.Should().Be(
            new AwayTeamMemberPlan(1, AwayTeamRole.Security, AwayTeamDirective.HoldPosition, 0, 120f, 240f, 5, ReanchorHold: true));
    }

    [Fact]
    public void SingleMember_HoldsWhenUncontrolled_NoneWhenControlled_AndReanchorsAtNewSpot()
    {
        var output = new List<AwayTeamMemberPlan>();
        var prev = new Dictionary<ushort, AwayTeamPreviousPlan>();

        // Uncontrolled -> holds at (50, 60)
        AwayTeamPlanner.Plan([new("solo", 7, AwayTeamRole.Security, true, false, 50f, 60f, 1)], prev, output).Should().Be(0);
        output.Should().ContainSingle().Which.Should().Be(
            new AwayTeamMemberPlan(7, AwayTeamRole.Security, AwayTeamDirective.HoldPosition, 0, 50f, 60f, 1, ReanchorHold: true));

        // Player takes control -> None
        prev[7] = new(AwayTeamDirective.HoldPosition, 0, 50f, 60f, 1);
        AwayTeamPlanner.Plan([new("solo", 7, AwayTeamRole.Security, true, true, 500f, 600f, 3)], prev, output).Should().Be(7);
        output.Should().ContainSingle().Which.Directive.Should().Be(AwayTeamDirective.None);

        // Player switches away at (900, 950) -> re-anchors at (900, 950)
        prev[7] = new(AwayTeamDirective.None, 7, 500f, 600f, 3);
        AwayTeamPlanner.Plan([new("solo", 7, AwayTeamRole.Security, true, false, 900f, 950f, 4)], prev, output).Should().Be(0);
        output.Should().ContainSingle().Which.Should().Be(
            new AwayTeamMemberPlan(7, AwayTeamRole.Security, AwayTeamDirective.HoldPosition, 0, 900f, 950f, 4, ReanchorHold: true));
    }
}
