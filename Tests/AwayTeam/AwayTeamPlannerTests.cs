using System.Collections.Generic;
using ImprovedBots.Core.AwayTeam;
using Xunit;

namespace ImprovedBots.Tests.AwayTeam;

public class AwayTeamPlannerTests
{
    [Fact]
    public void Plan_ControlledMemberIsLeader_OthersFollow()
    {
        var members = new List<AwayTeamMemberSnapshot>
        {
            new("a", 1, IsAlive: true, IsControlled: false, IsActiveMiner: false, 10f, 20f, 5),
            new("b", 2, IsAlive: true, IsControlled: false, IsActiveMiner: false, 30f, 40f, 5),
            new("c", 3, IsAlive: true, IsControlled: true, IsActiveMiner: false, 50f, 60f, 7),
        };
        var previous = new Dictionary<ushort, AwayTeamPreviousPlan>();
        var output = new List<AwayTeamMemberPlan>();

        ushort leader = AwayTeamPlanner.Plan(members, previous, output);

        Assert.Equal((ushort)3, leader);
        Assert.Equal(3, output.Count);
        Assert.Contains(output, p => p.CharacterId == 3 && p.Directive == AwayTeamDirective.None);
        Assert.Contains(output, p => p.CharacterId == 1 && p.Directive == AwayTeamDirective.FollowLeader && p.LeaderId == 3);
        Assert.Contains(output, p => p.CharacterId == 2 && p.Directive == AwayTeamDirective.FollowLeader && p.LeaderId == 3);
    }

    [Fact]
    public void Plan_NoControlledMember_HoldsAndReanchors()
    {
        var members = new List<AwayTeamMemberSnapshot>
        {
            new("a", 1, IsAlive: true, IsControlled: false, IsActiveMiner: false, 10f, 20f, 5),
            new("b", 2, IsAlive: true, IsControlled: false, IsActiveMiner: false, 30f, 40f, 6),
        };
        var previous = new Dictionary<ushort, AwayTeamPreviousPlan>();
        var output = new List<AwayTeamMemberPlan>();

        ushort leader = AwayTeamPlanner.Plan(members, previous, output);

        Assert.Equal((ushort)0, leader);
        Assert.All(output, p =>
        {
            Assert.Equal(AwayTeamDirective.HoldPosition, p.Directive);
            Assert.True(p.ReanchorHold);
        });

        previous[1] = new AwayTeamPreviousPlan(AwayTeamDirective.HoldPosition, 0, 10f, 20f, 5);
        previous[2] = new AwayTeamPreviousPlan(AwayTeamDirective.HoldPosition, 0, 30f, 40f, 6);
        // Move members; hold anchors should stay.
        members = new List<AwayTeamMemberSnapshot>
        {
            new("a", 1, IsAlive: true, IsControlled: false, IsActiveMiner: false, 99f, 99f, 5),
            new("b", 2, IsAlive: true, IsControlled: false, IsActiveMiner: false, 88f, 88f, 6),
        };
        AwayTeamPlanner.Plan(members, previous, output);

        Assert.Contains(output, p => p.CharacterId == 1 && !p.ReanchorHold && p.AnchorX == 10f && p.AnchorY == 20f);
        Assert.Contains(output, p => p.CharacterId == 2 && !p.ReanchorHold && p.AnchorX == 30f && p.AnchorY == 40f);
    }

    [Fact]
    public void Plan_ActiveMinerLeads_WhenNoControlledMember()
    {
        var members = new List<AwayTeamMemberSnapshot>
        {
            new("escort", 1, IsAlive: true, IsControlled: false, IsActiveMiner: false, 10f, 20f, 5),
            new("miner", 2, IsAlive: true, IsControlled: false, IsActiveMiner: true, 30f, 40f, 5),
            new("medic", 3, IsAlive: true, IsControlled: false, IsActiveMiner: false, 50f, 60f, 5),
        };
        var output = new List<AwayTeamMemberPlan>();

        ushort leader = AwayTeamPlanner.Plan(members, new Dictionary<ushort, AwayTeamPreviousPlan>(), output);

        Assert.Equal((ushort)2, leader);
        Assert.Contains(output, p => p.CharacterId == 2 && p.Directive == AwayTeamDirective.None);
        Assert.Contains(output, p => p.CharacterId == 1 && p.Directive == AwayTeamDirective.FollowLeader && p.LeaderId == 2);
        Assert.Contains(output, p => p.CharacterId == 3 && p.Directive == AwayTeamDirective.FollowLeader && p.LeaderId == 2);
    }

    [Fact]
    public void Plan_ControlledMemberBeatsActiveMiner()
    {
        var members = new List<AwayTeamMemberSnapshot>
        {
            new("miner", 1, IsAlive: true, IsControlled: false, IsActiveMiner: true, 10f, 20f, 5),
            new("player", 2, IsAlive: true, IsControlled: true, IsActiveMiner: false, 30f, 40f, 5),
        };
        var output = new List<AwayTeamMemberPlan>();

        ushort leader = AwayTeamPlanner.Plan(members, new Dictionary<ushort, AwayTeamPreviousPlan>(), output);

        Assert.Equal((ushort)2, leader);
        Assert.Contains(output, p => p.CharacterId == 2 && p.Directive == AwayTeamDirective.None);
        Assert.Contains(output, p => p.CharacterId == 1 && p.Directive == AwayTeamDirective.FollowLeader && p.LeaderId == 2);
    }

    [Fact]
    public void Plan_SingleMember_ControlledGetsNone()
    {
        var members = new List<AwayTeamMemberSnapshot>
        {
            new("solo", 9, IsAlive: true, IsControlled: true, IsActiveMiner: false, 1f, 2f, 0),
        };
        var output = new List<AwayTeamMemberPlan>();
        ushort leader = AwayTeamPlanner.Plan(members, new Dictionary<ushort, AwayTeamPreviousPlan>(), output);

        Assert.Equal((ushort)9, leader);
        Assert.Single(output);
        Assert.Equal(AwayTeamDirective.None, output[0].Directive);
    }
}
