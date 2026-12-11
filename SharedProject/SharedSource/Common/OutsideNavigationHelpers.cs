using System;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Common;

/// <summary>
/// Shared airlock exit/entry and return helpers for outside missions
/// (Loot, Loot Corpses, Mine Resources) that hand off exterior swimming to
/// <c>OpenWaterNavigator</c>.
/// </summary>
public static class OutsideNavigationHelpers
{
    /// <summary>
    /// Finds the exterior waypoint on <paramref name="sub"/> (CurrentHull == null) closest to
    /// <paramref name="towardsWorldPos"/>, preferring true open-water exterior nodes
    /// (not sitting on a door/gap threshold) that connect within 1-2 hops to an interior node
    /// so bots open the airlock door and walk completely outside the hull.
    /// </summary>
    public static WayPoint? FindNearestExteriorWaypoint(Submarine? sub, Vector2 towardsWorldPos)
    {
        if (sub == null || sub.Removed) { return null; }

        WayPoint? bestOpenConnected = null;
        float bestOpenConnectedDistSq = float.MaxValue;
        WayPoint? bestOpenAny = null;
        float bestOpenAnyDistSq = float.MaxValue;
        WayPoint? bestConnected = null;
        float bestConnectedDistSq = float.MaxValue;
        WayPoint? bestAny = null;
        float bestAnyDistSq = float.MaxValue;

        foreach (WayPoint wp in WayPoint.WayPointList)
        {
            if (wp == null || wp.Removed || wp.Submarine != sub || wp.CurrentHull != null)
            {
                continue;
            }
            if (wp.SpawnType != SpawnType.Path) { continue; }

            float distSq = Vector2.DistanceSquared(wp.WorldPosition, towardsWorldPos);
            bool isOpenExterior = wp.ConnectedGap == null && wp.ConnectedDoor == null;
            bool connectsToInterior = false;

            if (wp.linkedTo != null)
            {
                for (int i = 0; i < wp.linkedTo.Count; i++)
                {
                    if (wp.linkedTo[i] is not WayPoint neighbor) { continue; }
                    if (neighbor.CurrentHull != null)
                    {
                        connectsToInterior = true;
                        break;
                    }
                    // Check 2-hop connection through an exterior airlock door/gap waypoint.
                    if ((neighbor.ConnectedGap != null || neighbor.ConnectedDoor != null) && neighbor.linkedTo != null)
                    {
                        for (int j = 0; j < neighbor.linkedTo.Count; j++)
                        {
                            if (neighbor.linkedTo[j] is WayPoint hop2 && hop2.CurrentHull != null)
                            {
                                connectsToInterior = true;
                                break;
                            }
                        }
                        if (connectsToInterior) { break; }
                    }
                }
            }

            if (isOpenExterior && connectsToInterior && distSq < bestOpenConnectedDistSq)
            {
                bestOpenConnected = wp;
                bestOpenConnectedDistSq = distSq;
            }
            if (isOpenExterior && distSq < bestOpenAnyDistSq)
            {
                bestOpenAny = wp;
                bestOpenAnyDistSq = distSq;
            }
            if (connectsToInterior && distSq < bestConnectedDistSq)
            {
                bestConnected = wp;
                bestConnectedDistSq = distSq;
            }
            if (distSq < bestAnyDistSq)
            {
                bestAny = wp;
                bestAnyDistSq = distSq;
            }
        }

        return bestOpenConnected ?? bestOpenAny ?? bestConnected ?? bestAny;
    }

    /// <summary>
    /// Attempts to open a closed exterior airlock door attached to <paramref name="bot"/>'s current hull,
    /// supporting both integrated door buttons and separate wired airlock button controllers.
    /// Used as a recovery nudge if <see cref="IndoorsSteeringManager"/> finishes its path before opening the outer door.
    /// </summary>
    public static bool TryOpenNearbyExteriorDoor(Character bot, out string? detail)
    {
        detail = null;
        if (bot == null || bot.Removed || bot.CurrentHull == null || bot.BothHandsDisabled)
        {
            return false;
        }

        Hull hull = bot.CurrentHull;
        Door? bestDoor = null;
        float bestDoorDistSq = float.MaxValue;

        if (hull.ConnectedGaps != null)
        {
            for (int i = 0; i < hull.ConnectedGaps.Count; i++)
            {
                Gap gap = hull.ConnectedGaps[i];
                if (gap == null || gap.Removed || gap.IsRoomToRoom) { continue; }
                Door? door = gap.ConnectedDoor;
                if (door == null || door.Item == null || door.Item.Removed) { continue; }
                if (door.IsOpen || door.IsBroken || door.Stuck >= 90f) { continue; }
                if (!door.HasAccess(bot)) { continue; }

                float dSq = Vector2.DistanceSquared(bot.WorldPosition, door.Item.WorldPosition);
                if (dSq < 260f * 260f && dSq < bestDoorDistSq)
                {
                    bestDoor = door;
                    bestDoorDistSq = dSq;
                }
            }
        }

        if (bestDoor == null) { return false; }

        if (bestDoor.HasIntegratedButtons && bot.CanInteractWith(bestDoor.Item))
        {
            if (bestDoor.Item.TryInteract(bot, ignoreRequiredItems: false, forceSelectKey: true))
            {
                detail = $"integrated_door={bestDoor.Item.ID}";
                return true;
            }
        }

        // Wired/button-controlled airlock door: find the closest reachable button/controller in this hull.
        Controller? bestButton = null;
        float bestButtonScore = float.MaxValue;
        foreach (Item item in Item.ItemList)
        {
            if (item == null || item.Removed || item.CurrentHull != hull) { continue; }
            var ctrl = item.GetComponent<Controller>();
            if (ctrl == null) { continue; }
            if (!bot.CanInteractWith(item)) { continue; }

            float dSq = Vector2.DistanceSquared(bot.WorldPosition, item.WorldPosition);
            if (dSq > 260f * 260f) { continue; }

            bool directlyLinked = bestDoor.Item.linkedTo.Contains(item) || item.linkedTo.Contains(bestDoor.Item);
            bool wiredToDoor = false;
            if (!directlyLinked && item.Connections != null)
            {
                for (int c = 0; c < item.Connections.Count; c++)
                {
                    var conn = item.Connections[c];
                    if (conn?.Recipients == null) { continue; }
                    for (int r = 0; r < conn.Recipients.Count; r++)
                    {
                        Item? targetItem = conn.Recipients[r]?.Item;
                        if (targetItem == bestDoor.Item)
                        {
                            wiredToDoor = true;
                            break;
                        }
                    }
                    if (wiredToDoor) { break; }
                }
            }

            // Prefer buttons wired or linked to this exterior door, then buttons physically closest to the exterior door.
            float doorDistSq = Vector2.DistanceSquared(item.WorldPosition, bestDoor.Item.WorldPosition);
            if (!directlyLinked && !wiredToDoor && doorDistSq > 160f * 160f) { continue; }

            float score = (directlyLinked || wiredToDoor) ? dSq * 0.1f : doorDistSq + dSq * 0.25f;
            if (score < bestButtonScore)
            {
                bestButton = ctrl;
                bestButtonScore = score;
            }
        }

        if (bestButton != null && bestButton.Item.TryInteract(bot, ignoreRequiredItems: false, forceSelectKey: true))
        {
            detail = $"button={bestButton.Item.ID},door={bestDoor.Item.ID}";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Finds the best accessible exterior entry point (open hull breach or open/accessible exterior airlock)
    /// on a foreign submarine/wreck so an outside bot can swim into it before pathing through its interior.
    /// </summary>
    public static ISpatialEntity? FindBestSubEntryTarget(Character bot, Submarine? targetSub, Vector2 targetWorldPos)
    {
        if (bot == null || targetSub == null || targetSub.Removed) { return null; }

        Gap? bestOpenGap = null;
        float bestOpenGapScore = float.MaxValue;
        Gap? bestDoorGap = null;
        float bestDoorGapScore = float.MaxValue;

        foreach (Gap gap in Gap.GapList)
        {
            if (gap == null || gap.Removed || gap.Submarine != targetSub || gap.IsRoomToRoom)
            {
                continue;
            }

            bool isOpenBreach = gap.ConnectedDoor == null && gap.Open > 0.35f;
            bool isUsableDoor = gap.ConnectedDoor != null &&
                                (gap.Open > 0.35f ||
                                 gap.ConnectedDoor.IsOpen ||
                                 gap.ConnectedDoor.IsBroken ||
                                 gap.ConnectedDoor.HasAccess(bot));

            if (!isOpenBreach && !isUsableDoor) { continue; }

            float score = Vector2.Distance(gap.WorldPosition, targetWorldPos) +
                          Vector2.Distance(gap.WorldPosition, bot.WorldPosition) * 0.35f;

            if (isOpenBreach && score < bestOpenGapScore)
            {
                bestOpenGap = gap;
                bestOpenGapScore = score;
            }
            else if (isUsableDoor && score < bestDoorGapScore)
            {
                bestDoorGap = gap;
                bestDoorGapScore = score;
            }
        }

        if (bestOpenGap != null) { return bestOpenGap; }
        if (bestDoorGap != null) { return bestDoorGap; }

        return FindNearestExteriorWaypoint(targetSub, targetWorldPos);
    }

    /// <summary>
    /// Builds the return sub-objective: either a direct GoTo into a dry/any hull when
    /// <paramref name="forceDirectAirlockReturn"/> is set (vanilla Return completed still outside),
    /// or the shared <see cref="BotLootAndReturnHelpers.CreateReturnObjective"/>.
    /// </summary>
    public static AIObjective CreateAirlockOrReturnObjective(
        Character character,
        Character? issuer,
        AIObjectiveManager objectiveManager,
        Submarine? preferredTarget,
        bool forceDirectAirlockReturn)
    {
        if (forceDirectAirlockReturn && preferredTarget != null)
        {
            Hull? targetHull = preferredTarget.GetHulls(alsoFromConnectedSubs: false)
                    .FirstOrDefault(h => h != null && BotLootAndReturnHelpers.IsDrySafeHull(h, character))
                ?? preferredTarget.GetHulls(alsoFromConnectedSubs: false).FirstOrDefault(h => h != null);
            if (targetHull != null)
            {
                return new AIObjectiveGoTo(targetHull, character, objectiveManager)
                {
                    AllowGoingOutside = true,
                    SpeakIfFails = false,
                    requiredCondition = () => character.CurrentHull != null
                };
            }
        }

        return BotLootAndReturnHelpers.CreateReturnObjective(character, issuer, objectiveManager, preferredTarget);
    }
}
