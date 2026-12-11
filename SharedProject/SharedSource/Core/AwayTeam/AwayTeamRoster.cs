using System;
using System.Collections.Generic;

namespace ImprovedBots.Core.AwayTeam;

/// <summary>
/// Outcome of toggling away-team membership.
/// </summary>
public enum AwayTeamToggleAction
{
    Added = 0,
    Removed = 1,
}

/// <summary>
/// Pure roster tracking away-team members by rename-safe crew identifier.
/// </summary>
public sealed class AwayTeamRoster
{
    private readonly HashSet<string> _members = new(StringComparer.Ordinal);

    public int Count => _members.Count;

    public IReadOnlyCollection<string> Members => _members;

    public bool Contains(string? identifier) =>
        !string.IsNullOrEmpty(identifier) && _members.Contains(identifier);

    /// <summary>
    /// Adds the member if absent, or removes them if already on the team.
    /// </summary>
    public AwayTeamToggleAction Toggle(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            throw new ArgumentException("Identifier must not be empty.", nameof(identifier));
        }

        if (_members.Remove(identifier))
        {
            return AwayTeamToggleAction.Removed;
        }

        _members.Add(identifier);
        return AwayTeamToggleAction.Added;
    }

    public bool Add(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            throw new ArgumentException("Identifier must not be empty.", nameof(identifier));
        }

        return _members.Add(identifier);
    }

    public bool Remove(string? identifier) =>
        !string.IsNullOrEmpty(identifier) && _members.Remove(identifier);

    public void Clear() => _members.Clear();
}
