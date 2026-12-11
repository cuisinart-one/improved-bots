using ImprovedBots.Core.AwayTeam;
using Xunit;

namespace ImprovedBots.Tests.AwayTeam;

public class AwayTeamConfigTests
{
    [Fact]
    public void FollowDistance_DefaultsAndClamps()
    {
        Assert.Equal(2.5f, AwayTeamConfig.DefaultFollowDistanceMeters);
        Assert.Equal(250f, AwayTeamConfig.FollowDistanceMetersToDisplayUnits(2.5f));
        Assert.Equal(1f, AwayTeamConfig.ClampFollowDistanceMeters(0f));
        Assert.Equal(10f, AwayTeamConfig.ClampFollowDistanceMeters(99f));
        Assert.Equal(AwayTeamConfig.DefaultFollowDistanceMeters, AwayTeamConfig.ClampFollowDistanceMeters(float.NaN));
    }

    [Fact]
    public void StaggeredFollowDistance_VariesByFollowerSlot()
    {
        float a = AwayTeamConfig.GetStaggeredFollowDistanceDisplayUnits(2.5f, 0);
        float b = AwayTeamConfig.GetStaggeredFollowDistanceDisplayUnits(2.5f, 1);
        float c = AwayTeamConfig.GetStaggeredFollowDistanceDisplayUnits(2.5f, 2);
        Assert.True(a < b && b < c);
        Assert.Equal(a, AwayTeamConfig.GetStaggeredFollowDistanceDisplayUnits(2.5f, 3));
    }
}
