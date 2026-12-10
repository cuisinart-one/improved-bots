using System;
using FluentAssertions;
using ImprovedBots.Core.AwayTeam;
using Xunit;

namespace ImprovedBots.Tests.AwayTeam;

public sealed class AwayTeamRosterTests
{
    [Fact]
    public void ToggleOrSetRole_AddsSwitchesAndRemovesOnReclick()
    {
        var roster = new AwayTeamRoster();

        roster.ToggleOrSetRole("bot_alpha", AwayTeamRole.Security).Should().Be(AwayTeamRoleAction.Added);
        roster.Count.Should().Be(1);
        roster.Contains("bot_alpha").Should().BeTrue();
        roster.TryGetRole("bot_alpha", out var role).Should().BeTrue();
        role.Should().Be(AwayTeamRole.Security);

        // 1-click role switch
        roster.ToggleOrSetRole("bot_alpha", AwayTeamRole.Support).Should().Be(AwayTeamRoleAction.SwitchedRole);
        roster.Count.Should().Be(1);
        roster.TryGetRole("bot_alpha", out role).Should().BeTrue();
        role.Should().Be(AwayTeamRole.Support);

        // Re-clicking active role removes
        roster.ToggleOrSetRole("bot_alpha", AwayTeamRole.Support).Should().Be(AwayTeamRoleAction.Removed);
        roster.Count.Should().Be(0);
        roster.Contains("bot_alpha").Should().BeFalse();
    }

    [Fact]
    public void Clear_And_Remove_ManageMultipleEntries()
    {
        var roster = new AwayTeamRoster();
        roster.ToggleOrSetRole("bot_1", AwayTeamRole.Security);
        roster.ToggleOrSetRole("bot_2", AwayTeamRole.Support);
        roster.ToggleOrSetRole("bot_3", AwayTeamRole.Support);

        roster.Remove("bot_2").Should().BeTrue();
        roster.Remove("bot_2").Should().BeFalse();
        roster.Count.Should().Be(2);

        roster.Clear();
        roster.Count.Should().Be(0);
    }

    [Fact]
    public void RemovingAllMembersOneByOne_DisbandsRoster()
    {
        var roster = new AwayTeamRoster();
        roster.ToggleOrSetRole("bot_1", AwayTeamRole.Security);
        roster.ToggleOrSetRole("bot_2", AwayTeamRole.Support);

        roster.Remove("bot_1").Should().BeTrue();
        roster.Count.Should().Be(1);
        roster.Contains("bot_1").Should().BeFalse();
        roster.Contains("bot_2").Should().BeTrue();

        roster.Remove("bot_2").Should().BeTrue();
        roster.Count.Should().Be(0);
        roster.Entries.Should().BeEmpty();
        roster.TryGetRole("bot_2", out _).Should().BeFalse();
    }

    [Fact]
    public void ToggleOrSetRole_ThrowsOnBlankIdentifier()
    {
        var roster = new AwayTeamRoster();
        Action act = () => roster.ToggleOrSetRole("  ", AwayTeamRole.Support);
        act.Should().Throw<ArgumentException>();
    }
}
