using System;
using System.Collections.Generic;
using Barotrauma;

namespace ImprovedBots.AwayTeam;

/// <summary>
/// Snapshots and restores full 3-slot crew standing orders, issues silent away-team Follow / anchored Wait orders,
/// and suppresses re-entrant manual-order removal while internal orders are being applied.
/// </summary>
internal static class AwayTeamOrders
{
    private static readonly Identifier FollowOrderId = "follow".ToIdentifier();
    private static readonly Identifier WaitOrderId = "wait".ToIdentifier();
    private static readonly Identifier DismissedOrderId = "dismissed".ToIdentifier();

    private static readonly Dictionary<string, List<Order>> SnapshotsByCrewId = new(StringComparer.Ordinal);
    private static int _internalOrderDepth;

    public static bool IsIssuingInternalOrder => _internalOrderDepth > 0;

    public static void CaptureSnapshotIfAbsent(string crewId, Character character)
    {
        if (string.IsNullOrEmpty(crewId) || character?.CurrentOrders == null) { return; }
        if (SnapshotsByCrewId.ContainsKey(crewId)) { return; }

        var copy = new List<Order>(character.CurrentOrders.Count);
        for (int i = 0; i < character.CurrentOrders.Count; i++)
        {
            var ord = character.CurrentOrders[i];
            if (ord != null && !ord.IsDismissal)
            {
                copy.Add(ord.Clone());
            }
        }

        // Sort ascending by ManualPriority (1 -> 2 -> 3) so replaying pushes slot 1 first, then 2, then 3 on top.
        copy.Sort(static (a, b) => a.ManualPriority.CompareTo(b.ManualPriority));
        SnapshotsByCrewId[crewId] = copy;
    }

    public static void DiscardSnapshot(string? crewId)
    {
        if (!string.IsNullOrEmpty(crewId))
        {
            SnapshotsByCrewId.Remove(crewId);
        }
    }

    public static void ClearAllSnapshots() => SnapshotsByCrewId.Clear();

    public static void ApplyFollowOrder(Character member, Character leader)
    {
        if (member == null || member.Removed || member.IsDead) { return; }
        if (leader == null || leader.Removed || leader.IsDead) { return; }
        if (!OrderPrefab.Prefabs.TryGet(FollowOrderId, out var followPrefab)) { return; }

        int priority = member.Info?.GetManualOrderPriority(null) ?? CharacterInfo.HighestManualOrderPriority;
        var order = new Order(followPrefab, targetEntity: null, targetItem: null, orderGiver: leader)
            .WithManualPriority(priority);

        IssueInternalOrder(member, order);
    }

    public static void ApplyHoldOrder(Character member, OrderTarget anchorTarget)
    {
        if (member == null || member.Removed || member.IsDead || anchorTarget == null) { return; }
        if (!OrderPrefab.Prefabs.TryGet(WaitOrderId, out var waitPrefab)) { return; }

        int priority = member.Info?.GetManualOrderPriority(null) ?? CharacterInfo.HighestManualOrderPriority;
        var order = new Order(waitPrefab, anchorTarget, orderGiver: member)
            .WithManualPriority(priority);

        IssueInternalOrder(member, order);
    }

    public static void ClearMovementOrderOnLeader(Character leader)
    {
        if (leader == null || leader.Removed || leader.IsDead || leader.CurrentOrders == null) { return; }

        Order? movementOrder = null;
        for (int i = 0; i < leader.CurrentOrders.Count; i++)
        {
            var cur = leader.CurrentOrders[i];
            if (cur != null && (cur.Identifier == FollowOrderId || cur.Identifier == WaitOrderId))
            {
                movementOrder = cur;
                break;
            }
        }

        if (movementOrder != null && !movementOrder.IsDismissal)
        {
            IssueInternalOrder(leader, movementOrder.GetDismissal());
        }
    }

    public static void RestoreAndRemoveSnapshot(string? crewId, Character? character)
    {
        if (string.IsNullOrEmpty(crewId)) { return; }
        if (!SnapshotsByCrewId.TryGetValue(crewId, out var snapshot))
        {
            return;
        }
        SnapshotsByCrewId.Remove(crewId);

        if (character == null || character.Removed || character.Info == null)
        {
            return;
        }

        // Character.SetOrder -> AIObjectiveManager.SetOrder throws in DEBUG if character.IsDead.
        // For dead characters (in case of mid-round revival), restore CharacterInfo.CurrentOrders directly.
        if (character.IsDead)
        {
            character.Info.CurrentOrders.Clear();
            for (int i = snapshot.Count - 1; i >= 0; i--)
            {
                character.Info.CurrentOrders.Add(snapshot[i].Clone());
            }
            return;
        }

        _internalOrderDepth++;
        try
        {
            if (OrderPrefab.Prefabs.TryGet(DismissedOrderId, out var dismissedPrefab))
            {
                var dismissAll = new Order(dismissedPrefab, Identifier.Empty, targetEntity: null, targetItem: null, orderGiver: character);
                character.SetOrder(dismissAll, isNewOrder: false, speak: false, force: true);
            }
            else
            {
                character.Info.ClearCurrentOrders();
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                var saved = snapshot[i];
                if (saved == null || saved.IsDismissal) { continue; }
                if (saved.TargetEntity is { Removed: true }) { continue; }
                if (saved.OrderGiver is { Removed: true }) { continue; }

                var toApply = saved.Clone().WithManualPriority(CharacterInfo.HighestManualOrderPriority);
                character.SetOrder(toApply, isNewOrder: false, speak: false, force: true);
            }
        }
        finally
        {
            _internalOrderDepth--;
        }
    }

    private static void IssueInternalOrder(Character character, Order order)
    {
        _internalOrderDepth++;
        try
        {
            character.SetOrder(order, isNewOrder: true, speak: false, force: true);
        }
        finally
        {
            _internalOrderDepth--;
        }
    }
}
