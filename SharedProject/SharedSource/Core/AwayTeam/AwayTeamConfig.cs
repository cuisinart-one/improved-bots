using System;

namespace ImprovedBots.Core.AwayTeam;

/// <summary>
/// Pure configuration constants and unit helpers for the Away Team feature.
/// </summary>
public static class AwayTeamConfig
{
    public const float DisplayUnitsPerMeter = 100f;
    public const float DefaultAttackRangeMeters = 15f;
    public const float MinAttackRangeMeters = 5f;
    public const float MaxAttackRangeMeters = 50f;
    public const float AttackRangeStepMeters = 1f;

    public const float DefaultFollowDistanceMeters = 2.5f;
    public const float MinFollowDistanceMeters = 1f;
    public const float MaxFollowDistanceMeters = 10f;
    public const float FollowDistanceStepMeters = 0.5f;

    public const float TickIntervalSeconds = 0.25f;
    public const float GuardIntervalSeconds = 1.0f;
    public const float RecentAttackWindowSeconds = 4.0f;
    public const float DisengageMultiplier = 1.5f;
    public const float DisengageTimeoutSeconds = 5.0f;

    public static float ClampAttackRangeMeters(float meters)
    {
        if (float.IsNaN(meters) || float.IsInfinity(meters))
        {
            return DefaultAttackRangeMeters;
        }
        return Math.Clamp(meters, MinAttackRangeMeters, MaxAttackRangeMeters);
    }

    public static float ClampFollowDistanceMeters(float meters)
    {
        if (float.IsNaN(meters) || float.IsInfinity(meters))
        {
            return DefaultFollowDistanceMeters;
        }
        return Math.Clamp(meters, MinFollowDistanceMeters, MaxFollowDistanceMeters);
    }

    public static float MetersToDisplayUnits(float meters) =>
        ClampAttackRangeMeters(meters) * DisplayUnitsPerMeter;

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
