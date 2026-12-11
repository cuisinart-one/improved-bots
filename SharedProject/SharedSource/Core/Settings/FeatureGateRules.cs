namespace ImprovedBots.Core.Settings;

/// <summary>
/// Pure soft-gate composition rules shared across features.
/// Keeps cross-module enablement policy testable without Barotrauma types.
/// </summary>
public static class FeatureGateRules
{
    /// <summary>
    /// Auto-build Mod Settings master gate sits above the in-window pause (<paramref name="configEnabled"/>).
    /// </summary>
    public static bool IsAutoBuildDispatchEnabled(bool featureEnabled, bool configEnabled) =>
        featureEnabled && configEnabled;

    /// <summary>
    /// Mission start commands require the feature; cancel/recall is always accepted so leftover
    /// mid-round work can still be stopped after a pending disable.
    /// </summary>
    public static bool ShouldAcceptMissionCommand(bool featureEnabled, bool isCancel) =>
        featureEnabled || isCancel;

    /// <summary>
    /// Loadout cleanup protection: shared <c>ItemReservationManager</c> claims (Mine Resources /
    /// Loot Corpses scooter/cutter borrows) stay protected even when the Loadout feature is soft-off.
    /// Assignment-based loadout item protection only applies while Loadout is enabled.
    /// </summary>
    public static bool ShouldBlockCleanupForLoadoutPath(
        bool loadoutFeatureEnabled,
        bool reservedByOther,
        bool protectedByLoadoutAssignment)
    {
        if (reservedByOther)
        {
            return true;
        }

        if (!loadoutFeatureEnabled)
        {
            return false;
        }

        return protectedByLoadoutAssignment;
    }

    /// <summary>
    /// Loadout behavior soft-gate (scans, Gear up, diving-gear keep/unequip patches).
    /// Does not gate the shared reservation table used by other features.
    /// </summary>
    public static bool ShouldRunLoadoutBehavior(bool loadoutFeatureEnabled) =>
        loadoutFeatureEnabled;
}
