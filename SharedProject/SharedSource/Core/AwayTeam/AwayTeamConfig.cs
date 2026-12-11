using System;

namespace ImprovedBots.Core.AwayTeam;

/// <summary>
/// Pure configuration constants and unit helpers for the Away Team feature.
/// </summary>
public static class AwayTeamConfig
{
    public const float DisplayUnitsPerMeter = 100f;

    public const float DefaultFollowDistanceMeters = 2.5f;
    public const float MinFollowDistanceMeters = 1f;
    public const float MaxFollowDistanceMeters = 10f;
    public const float FollowDistanceStepMeters = 0.5f;

    public const float TickIntervalSeconds = 0.25f;

    public static float ClampFollowDistanceMeters(float meters)
    {
        if (float.IsNaN(meters) || float.IsInfinity(meters))
        {
            return DefaultFollowDistanceMeters;
        }
        return Math.Clamp(meters, MinFollowDistanceMeters, MaxFollowDistanceMeters);
    }

    public static float FollowDistanceMetersToDisplayUnits(float meters) =>
        ClampFollowDistanceMeters(meters) * DisplayUnitsPerMeter;

    public static float GetStaggeredFollowDistanceDisplayUnits(float baseMeters, int followerSlot)
    {
        float clampedBase = ClampFollowDistanceMeters(baseMeters);
        int bucket = followerSlot < 0 ? 0 : followerSlot % 3;
        float factor = bucket switch
        {
            0 => 0.85f,
            1 => 1.15f,
            _ => 1.45f
        };
        return Math.Max(MinFollowDistanceMeters, clampedBase * factor) * DisplayUnitsPerMeter;
    }
}
