using ImprovedBots.Core.AwayTeam;
using Xunit;

namespace ImprovedBots.Tests.AwayTeam;

public class AwayTeamRosterTests
{
    [Fact]
    public void Toggle_AddsThenRemoves()
    {
        var roster = new AwayTeamRoster();
        Assert.Equal(AwayTeamToggleAction.Added, roster.Toggle("bot-a"));
        Assert.True(roster.Contains("bot-a"));
        Assert.Equal(1, roster.Count);

        Assert.Equal(AwayTeamToggleAction.Removed, roster.Toggle("bot-a"));
        Assert.False(roster.Contains("bot-a"));
        Assert.Equal(0, roster.Count);
    }

    [Fact]
    public void Add_Remove_Clear()
    {
        var roster = new AwayTeamRoster();
        Assert.True(roster.Add("a"));
        Assert.False(roster.Add("a"));
        Assert.True(roster.Add("b"));
        Assert.Equal(2, roster.Count);

        Assert.True(roster.Remove("a"));
        Assert.False(roster.Remove("a"));
        roster.Clear();
        Assert.Equal(0, roster.Count);
    }

    [Fact]
    public void Toggle_RejectsEmptyIdentifier()
    {
        var roster = new AwayTeamRoster();
        Assert.Throws<ArgumentException>(() => roster.Toggle(" "));
    }
}
