namespace ImprovedBots.Core.AwayTeam;

/// <summary>
/// Pure 2D distance checks for Security attack-range leashing and stale-combat disengagement.
/// </summary>
public static class AwayTeamLeash
{
    public static bool IsWithinAttackRange(
        float anchorX,
        float anchorY,
        float targetX,
        float targetY,
        float attackRangeDisplayUnits)
    {
        if (attackRangeDisplayUnits <= 0f)
        {
            return false;
        }

        float dx = targetX - anchorX;
        float dy = targetY - anchorY;
        float distSq = (dx * dx) + (dy * dy);
        return distSq <= attackRangeDisplayUnits * attackRangeDisplayUnits;
    }

    public static bool IsBeyondDisengageRange(
        float anchorX,
        float anchorY,
        float targetX,
        float targetY,
        float attackRangeDisplayUnits)
    {
        if (attackRangeDisplayUnits <= 0f)
        {
            return true;
        }

        float threshold = attackRangeDisplayUnits * AwayTeamConfig.DisengageMultiplier;
        float dx = targetX - anchorX;
        float dy = targetY - anchorY;
        float distSq = (dx * dx) + (dy * dy);
        return distSq > threshold * threshold;
    }

    public static bool ShouldAbandonStaleTarget(
        float anchorX,
        float anchorY,
        float targetX,
        float targetY,
        float attackRangeDisplayUnits,
        float elapsedBeyondDisengageSeconds) =>
        elapsedBeyondDisengageSeconds >= AwayTeamConfig.DisengageTimeoutSeconds &&
        IsBeyondDisengageRange(anchorX, anchorY, targetX, targetY, attackRangeDisplayUnits);
}
