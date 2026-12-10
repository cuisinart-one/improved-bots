using FluentAssertions;
using ImprovedBots.Core.AwayTeam;
using Xunit;

namespace ImprovedBots.Tests.AwayTeam;

public sealed class AwayTeamConfigTests
{
    [Fact]
    public void Defaults_MatchSpecification()
    {
        AwayTeamConfig.DefaultAttackRangeMeters.Should().Be(15f);
        AwayTeamConfig.MinAttackRangeMeters.Should().Be(5f);
        AwayTeamConfig.MaxAttackRangeMeters.Should().Be(50f);
        AwayTeamConfig.MetersToDisplayUnits(AwayTeamConfig.DefaultAttackRangeMeters).Should().Be(1500f);

        AwayTeamConfig.DefaultFollowDistanceMeters.Should().Be(2.5f);
        AwayTeamConfig.MinFollowDistanceMeters.Should().Be(1f);
        AwayTeamConfig.MaxFollowDistanceMeters.Should().Be(10f);
        AwayTeamConfig.FollowDistanceMetersToDisplayUnits(AwayTeamConfig.DefaultFollowDistanceMeters).Should().Be(250f);
    }

    [Theory]
    [InlineData(1f, 5f)]
    [InlineData(5f, 5f)]
    [InlineData(15f, 15f)]
    [InlineData(50f, 50f)]
    [InlineData(120f, 50f)]
    [InlineData(float.NaN, 15f)]
    [InlineData(float.PositiveInfinity, 15f)]
    public void ClampAttackRangeMeters_ClampsAndHandlesNonFinite(float input, float expected)
    {
        AwayTeamConfig.ClampAttackRangeMeters(input).Should().Be(expected);
    }

    [Theory]
    [InlineData(0.2f, 1f)]
    [InlineData(1f, 1f)]
    [InlineData(2.5f, 2.5f)]
    [InlineData(10f, 10f)]
    [InlineData(25f, 10f)]
    [InlineData(float.NaN, 2.5f)]
    [InlineData(float.NegativeInfinity, 2.5f)]
    public void ClampFollowDistanceMeters_ClampsAndHandlesNonFinite(float input, float expected)
    {
        AwayTeamConfig.ClampFollowDistanceMeters(input).Should().Be(expected);
    }

    [Fact]
    public void GetStaggeredFollowDistanceDisplayUnits_SpreadsSlotsAroundBaseDistance()
    {
        float slot0 = AwayTeamConfig.GetStaggeredFollowDistanceDisplayUnits(2.5f, 0);
        float slot1 = AwayTeamConfig.GetStaggeredFollowDistanceDisplayUnits(2.5f, 1);
        float slot2 = AwayTeamConfig.GetStaggeredFollowDistanceDisplayUnits(2.5f, 2);

        slot0.Should().BeApproximately(212.5f, 0.01f);
        slot1.Should().BeApproximately(287.5f, 0.01f);
        slot2.Should().BeApproximately(362.5f, 0.01f);
        slot0.Should().BeLessThan(slot1);
        slot1.Should().BeLessThan(slot2);

        // Never drops below MinFollowDistanceMeters (1 m = 100 display units)
        AwayTeamConfig.GetStaggeredFollowDistanceDisplayUnits(1f, 0).Should().Be(100f);
    }
}
