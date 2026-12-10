using System;
using System.Collections.Generic;

namespace ImprovedBots.Core.AwayTeam;

/// <summary>
/// Role assigned to an away-team member.
/// </summary>
public enum AwayTeamRole
{
    Support = 0,
    Security = 1,
}

/// <summary>
/// Outcome of toggling or switching an away-team member's role.
/// </summary>
public enum AwayTeamRoleAction
{
    Added = 0,
    SwitchedRole = 1,
    Removed = 2,
}

/// <summary>
/// Pure roster tracking away-team members by rename-safe crew identifier.
/// </summary>
public sealed class AwayTeamRoster
{
    private readonly Dictionary<string, AwayTeamRole> _roles = new(StringComparer.Ordinal);

    public int Count => _roles.Count;

    public IReadOnlyDictionary<string, AwayTeamRole> Entries => _roles;

    public bool Contains(string? identifier) =>
        !string.IsNullOrEmpty(identifier) && _roles.ContainsKey(identifier);

    public bool TryGetRole(string? identifier, out AwayTeamRole role)
    {
        if (string.IsNullOrEmpty(identifier))
        {
            role = default;
            return false;
        }
        return _roles.TryGetValue(identifier, out role);
    }

    /// <summary>
    /// Assigns <paramref name="role"/> if not yet on the team, switches role if currently assigned the other role,
    /// or removes the member if already assigned <paramref name="role"/>.
    /// </summary>
    public AwayTeamRoleAction ToggleOrSetRole(string identifier, AwayTeamRole role)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            throw new ArgumentException("Identifier must not be empty.", nameof(identifier));
        }

        if (_roles.TryGetValue(identifier, out AwayTeamRole existing))
        {
            if (existing == role)
            {
                _roles.Remove(identifier);
                return AwayTeamRoleAction.Removed;
            }

            _roles[identifier] = role;
            return AwayTeamRoleAction.SwitchedRole;
        }

        _roles[identifier] = role;
        return AwayTeamRoleAction.Added;
    }

    public bool Remove(string? identifier) =>
        !string.IsNullOrEmpty(identifier) && _roles.Remove(identifier);

    public void Clear() => _roles.Clear();
}
