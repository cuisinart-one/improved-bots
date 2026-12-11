using System;
using System.Collections.Generic;

namespace ImprovedBots.Core.AwayTeam;

/// <summary>
/// High-level movement order directive computed for an away-team member.
/// </summary>
public enum AwayTeamDirective
{
    None = 0,
    FollowLeader = 1,
    HoldPosition = 2,
}

/// <summary>
/// Per-tick snapshot of a crew member belonging to the away team.
/// </summary>
public readonly record struct AwayTeamMemberSnapshot(
    string Identifier,
    ushort CharacterId,
    bool IsAlive,
    bool IsControlled,
    bool IsActiveMiner,
    float WorldX,
    float WorldY,
    ushort HullId);

/// <summary>
/// Previously applied directive and hold anchor for a member from the prior tick.
/// </summary>
public readonly record struct AwayTeamPreviousPlan(
    AwayTeamDirective Directive,
    ushort LeaderId,
    float AnchorX,
    float AnchorY,
    ushort AnchorHullId);

/// <summary>
/// Planned directive and follow/hold anchor for a living away-team member.
/// </summary>
public readonly record struct AwayTeamMemberPlan(
    ushort CharacterId,
    AwayTeamDirective Directive,
    ushort LeaderId,
    float AnchorX,
    float AnchorY,
    ushort AnchorHullId,
    bool ReanchorHold);

/// <summary>
/// Pure planner resolving the current away-team leader and per-member follow/hold directives.
/// </summary>
public static class AwayTeamPlanner
{
    public static ushort Plan(
        IReadOnlyList<AwayTeamMemberSnapshot> members,
        IReadOnlyDictionary<ushort, AwayTeamPreviousPlan> previousPlans,
        List<AwayTeamMemberPlan> output)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(previousPlans);
        ArgumentNullException.ThrowIfNull(output);

        output.Clear();

        ushort leaderId = 0;
        float leaderX = 0f;
        float leaderY = 0f;
        ushort leaderHullId = 0;

        // Controlled away-team member always wins. Otherwise an active miner leads so escorts follow them.
        for (int i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (m.IsAlive && m.IsControlled && m.CharacterId != 0)
            {
                leaderId = m.CharacterId;
                leaderX = m.WorldX;
                leaderY = m.WorldY;
                leaderHullId = m.HullId;
                break;
            }
        }

        if (leaderId == 0)
        {
            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (m.IsAlive && m.IsActiveMiner && m.CharacterId != 0)
                {
                    leaderId = m.CharacterId;
                    leaderX = m.WorldX;
                    leaderY = m.WorldY;
                    leaderHullId = m.HullId;
                    break;
                }
            }
        }

        for (int i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (!m.IsAlive || m.CharacterId == 0)
            {
                continue;
            }

            if (leaderId != 0)
            {
                if (m.CharacterId == leaderId)
                {
                    output.Add(new AwayTeamMemberPlan(
                        m.CharacterId,
                        AwayTeamDirective.None,
                        leaderId,
                        leaderX,
                        leaderY,
                        leaderHullId,
                        ReanchorHold: false));
                }
                else
                {
                    output.Add(new AwayTeamMemberPlan(
                        m.CharacterId,
                        AwayTeamDirective.FollowLeader,
                        leaderId,
                        leaderX,
                        leaderY,
                        leaderHullId,
                        ReanchorHold: false));
                }
            }
            else
            {
                bool alreadyHolding = previousPlans.TryGetValue(m.CharacterId, out var prev) &&
                                      prev.Directive == AwayTeamDirective.HoldPosition;

                float anchorX = alreadyHolding ? prev.AnchorX : m.WorldX;
                float anchorY = alreadyHolding ? prev.AnchorY : m.WorldY;
                ushort anchorHullId = alreadyHolding ? prev.AnchorHullId : m.HullId;

                output.Add(new AwayTeamMemberPlan(
                    m.CharacterId,
                    AwayTeamDirective.HoldPosition,
                    LeaderId: 0,
                    anchorX,
                    anchorY,
                    anchorHullId,
                    ReanchorHold: !alreadyHolding));
            }
        }

        return leaderId;
    }
}
