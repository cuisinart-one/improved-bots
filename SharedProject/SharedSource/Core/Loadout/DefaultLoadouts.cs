using System.Collections.Generic;

namespace ImprovedBots.Core.Loadout;

/// <summary>
/// Hardcoded empty default loadout groups (Captain, Engineer, Mechanic, Medic, Security Officer,
/// plus the special protected Away Team loadout) seeded on first run or when resetting to defaults.
/// </summary>
public static class DefaultLoadouts
{
    public const string AwayTeamLoadoutId = "awayteam";

    public static bool IsProtectedLoadoutId(string? id) =>
        !string.IsNullOrWhiteSpace(id) &&
        string.Equals(id.Trim(), AwayTeamLoadoutId, System.StringComparison.OrdinalIgnoreCase);

    public static List<Loadout> CreateAll() =>
    [
        CreateCaptain(),
        CreateEngineer(),
        CreateMechanic(),
        CreateMedic(),
        CreateSecurityOfficer(),
        CreateAwayTeam()
    ];

    public static Loadout CreateCaptain() => new("captain", "Captain");

    public static Loadout CreateEngineer() => new("engineer", "Engineer");

    public static Loadout CreateMechanic() => new("mechanic", "Mechanic");

    public static Loadout CreateMedic() => new("medicaldoctor", "Medic");

    public static Loadout CreateSecurityOfficer() => new("securityofficer", "Security Officer");

    public static Loadout CreateAwayTeam() => new(AwayTeamLoadoutId, "Away Team");
}
