using FluentAssertions;
using ImprovedBots.Core.AwayTeam;
using Xunit;

namespace ImprovedBots.Tests.AwayTeam;

public sealed class AwayTeamLeashTests
{
    [Fact]
    public void IsWithinAttackRange_ChecksEuclideanDistanceInclusive()
    {
        // 3-4-5 triangle: distance = 1500
        AwayTeamLeash.IsWithinAttackRange(0f, 0f, 900f, 1200f, 1500f).Should().BeTrue();
        AwayTeamLeash.IsWithinAttackRange(0f, 0f, 901f, 1200f, 1500f).Should().BeFalse();
        AwayTeamLeash.IsWithinAttackRange(100f, 100f, 100f, 100f, 0f).Should().BeFalse();
    }

    [Fact]
    public void ShouldAbandonStaleTarget_RequiresBothBeyond1_5xAnd5Seconds()
    {
        // Range = 1000 -> disengage threshold = 1500
        AwayTeamLeash.ShouldAbandonStaleTarget(0f, 0f, 1600f, 0f, 1000f, 4.9f).Should().BeFalse();
        AwayTeamLeash.ShouldAbandonStaleTarget(0f, 0f, 1499f, 0f, 1000f, 6.0f).Should().BeFalse();
        AwayTeamLeash.ShouldAbandonStaleTarget(0f, 0f, 1501f, 0f, 1000f, 5.0f).Should().BeTrue();
    }
}
