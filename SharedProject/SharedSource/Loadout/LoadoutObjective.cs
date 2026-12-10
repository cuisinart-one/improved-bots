using System;
using System.Collections.Generic;
using System.Linq;
using ImprovedBots.AwayTeam;
using ImprovedBots.Core.Loadout;
using ImprovedBots.LootCorpses;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Loadout;

/// <summary>
/// AI objective handling both low-priority background loadout maintenance and the player-ordered "Gear up" command.
/// </summary>
public sealed class LoadoutObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "improvedbots.loadout".ToIdentifier();
    public override bool ForceRun => true;
    public override bool AllowMultipleInstances => false;
    protected override bool AllowOutsideSubmarine => false;
    protected override bool AllowInFriendlySubs => true;
    protected override bool RequireOneHandAvailable => true;

    public override bool KeepDivingGearOn => LoadoutCoordinator.IsWearingLoadoutDivingGear(character);

    private bool _isGearUp;
    public bool IsGearUp
    {
        get => _isGearUp;
        set
        {
            _isGearUp = value;
            if (!value)
            {
                _announcedGearUp = false;
            }
        }
    }

    private LoadoutTaskPlan? _activeTask;
    private Item? _targetItem;
    private AIObjectiveGoTo? _goToObjective;
    private bool _announcedGearUp;

    public LoadoutObjective(Character character, AIObjectiveManager objectiveManager, float priorityModifier = 1f)
        : base(character, objectiveManager, priorityModifier)
    {
        AbandonIfDisallowed = false;
    }

    public void SetTask(
        LoadoutTaskPlan? task,
        Item? targetItem,
        bool isGearUp,
        IReadOnlyList<(string PrefabId, int Count)>? plannedItems = null)
    {
        bool sameTask = _activeTask != null &&
                        task != null &&
                        _targetItem == targetItem &&
                        _activeTask.Kind == task.Kind &&
                        _activeTask.TargetSlot == task.TargetSlot &&
                        _activeTask.SwapOutItemId == task.SwapOutItemId;

        if (!sameTask)
        {
            if (_targetItem != null && _targetItem != targetItem)
            {
                LoadoutCoordinator.Reservations.Release(_targetItem.ID, character.ID);
            }

            _goToObjective = null;
            subObjectives.Clear();
        }

        _activeTask = task;
        _targetItem = targetItem;
        IsGearUp |= isGearUp;

        if (IsGearUp && !_announcedGearUp)
        {
            _announcedGearUp = true;
            character.Speak(
                LoadoutCoordinator.FormatGearUpMessage(plannedItems),
                identifier: "improvedbots.loadout.gearup".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
        }
    }

    public void ClearTask()
    {
        if (_targetItem != null)
        {
            LoadoutCoordinator.Reservations.Release(_targetItem.ID, character.ID);
        }
        _activeTask = null;
        _targetItem = null;
        _goToObjective = null;
        subObjectives.Clear();
    }

    protected override float GetPriority()
    {
        if (!IsAllowed || _activeTask == null || _targetItem == null || _targetItem.Removed)
        {
            return 0f;
        }

        if (!LoadoutAssignments.Has(character))
        {
            ClearTask();
            IsGearUp = false;
            return 0f;
        }

        if (LoadoutHelpers.ShouldSkipBot(character, IsGearUp, out var allowedSubs))
        {
            if (character.Submarine == null || (allowedSubs.Count > 0 && !allowedSubs.Contains(character.Submarine)))
            {
                ClearTask();
                IsGearUp = false;
            }
            return 0f;
        }

        if (!IsGearUp && LootCorpsesCoordinator.IsBotLooting(character))
        {
            return 0f;
        }

        if (AwayTeamCoordinator.IsMember(character))
        {
            return AIObjectiveManager.HighestOrderPriority + 1f; // 71: outranks away-team Follow/Wait while aboard an allowed sub
        }

        return IsGearUp
            ? AIObjectiveManager.LowestOrderPriority // 60: overrides idle & low-prio work, yields to combat & FindSafety (~80-100)
            : 20f;                                   // low background priority above Idle (~10)
    }

    protected override bool CheckObjectiveState()
    {
        if (!IsGearUp)
        {
            // Background objective stays alive until nothing left to do for now.
            return false;
        }

        // Gear up finishes when no active task remains.
        return _activeTask == null;
    }

    protected override void Act(float deltaTime)
    {
        if (_activeTask == null || _targetItem == null || _targetItem.Removed)
        {
            ClearTask();
            LoadoutCoordinator.EvaluateBot(character, IsGearUp);
            return;
        }

        if (LoadoutHelpers.ShouldSkipBot(character, IsGearUp, out var allowedSubs))
        {
            ClearTask();
            return;
        }

        // Fast-path: equipping a wearable item we already carry in our own inventory.
        if (_activeTask.Kind == LoadoutNeedKind.WearableEquipOwned && _targetItem.GetRootInventoryOwner() == character)
        {
            TryEquipWearableOwned(_targetItem, _activeTask.TargetSlot!.Value);
            ClearTask();
            LoadoutCoordinator.EvaluateBot(character, IsGearUp);
            return;
        }

        if (!LoadoutHelpers.IsAllowedSource(_targetItem, character, allowedSubs))
        {
            HandleCandidateFailed(_activeTask.PrefabId, backoff: false);
            return;
        }

        Entity rootOwner = _targetItem.GetRootInventoryOwner() ?? _targetItem;
        Hull? targetHull = (rootOwner as Item)?.CurrentHull ?? _targetItem.CurrentHull;
        if (LoadoutHelpers.IsHullHazardous(targetHull, character) || LoadoutHelpers.HullHasEnemy(targetHull, character))
        {
            HandleCandidateFailed(_activeTask.PrefabId, backoff: true);
            return;
        }

        float dist = Vector2.Distance(character.WorldPosition, rootOwner.WorldPosition);
        if (dist <= AIObjectiveGetItem.MaxReach && character.CurrentHull == targetHull)
        {
            if (!ExecuteTransfer(_activeTask, _targetItem, allowedSubs))
            {
                LoadoutCoordinator.RecordTaskFailure(character.ID, _activeTask.PrefabId, backoff: true);
            }
            ClearTask();
            LoadoutCoordinator.EvaluateBot(character, IsGearUp);
            return;
        }

        TryAddSubObjective(
            ref _goToObjective,
            constructor: () => new AIObjectiveGoTo(rootOwner, character, objectiveManager, getDivingGearIfNeeded: false)
            {
                AllowGoingOutside = false,
                SpeakIfFails = false,
                CloseEnough = AIObjectiveGetItem.DefaultReach,
                ExtraNodeFilter = node =>
                    !LoadoutHelpers.IsHullHazardous(node.Waypoint?.CurrentHull, character) &&
                    !LoadoutHelpers.HullHasEnemy(node.Waypoint?.CurrentHull, character)
            },
            onCompleted: () =>
            {
                if (_activeTask == null || _targetItem == null || _targetItem.Removed)
                {
                    ClearTask();
                    return;
                }

                Entity currentOwner = _targetItem.GetRootInventoryOwner() ?? _targetItem;
                if (Vector2.Distance(character.WorldPosition, currentOwner.WorldPosition) <= AIObjectiveGetItem.MaxReach)
                {
                    if (!ExecuteTransfer(_activeTask, _targetItem, allowedSubs))
                    {
                        LoadoutCoordinator.RecordTaskFailure(character.ID, _activeTask.PrefabId, backoff: true);
                    }
                }
                else
                {
                    LoadoutCoordinator.RecordTaskFailure(character.ID, _activeTask.PrefabId, backoff: true);
                }

                ClearTask();
                LoadoutCoordinator.EvaluateBot(character, IsGearUp);
            },
            onAbandon: () =>
            {
                string prefab = _activeTask?.PrefabId ?? string.Empty;
                HandleCandidateFailed(prefab, backoff: true);
            });
    }

    public override void OnSelected()
    {
        base.OnSelected();
        if (_activeTask != null && _targetItem != null && !_targetItem.Removed &&
            _activeTask.Kind != LoadoutNeedKind.WearableEquipOwned)
        {
            if (!LoadoutCoordinator.Reservations.TryReserve(_targetItem.ID, character.ID, Timing.TotalTimeUnpaused))
            {
                ClearTask();
                LoadoutCoordinator.EvaluateBot(character, IsGearUp);
            }
        }
    }

    public override void OnDeselected()
    {
        base.OnDeselected();
        LoadoutCoordinator.Reservations.ReleaseAllForBot(character.ID);
    }

    private void HandleCandidateFailed(string prefabId, bool backoff)
    {
        ClearTask();
        if (!string.IsNullOrEmpty(prefabId) && backoff)
        {
            LoadoutCoordinator.RecordTaskFailure(character.ID, prefabId, backoff: true);
        }
        LoadoutCoordinator.EvaluateBot(character, IsGearUp);
    }

    private bool ExecuteTransfer(LoadoutTaskPlan task, Item targetItem, HashSet<Submarine> allowedSubs)
    {
        if (targetItem.Removed || !LoadoutHelpers.IsAllowedSource(targetItem, character, allowedSubs))
        {
            return false;
        }

        ItemContainer? sourceContainer = targetItem.Container?.GetComponent<ItemContainer>();
        Item? swapOutItem = task.SwapOutItemId.HasValue
            ? character.Inventory.FindAllItems(recursive: true).FirstOrDefault(i => i.ID == task.SwapOutItemId.Value && !i.Removed)
            : null;

        if (swapOutItem != null &&
            task.Kind is LoadoutNeedKind.WearableUpgrade or LoadoutNeedKind.GeneralUpgrade)
        {
            string msg = Localization.GetFormatted(
                "improvedbots.loadout.chat.upgrade",
                ("[itemname]", targetItem.Prefab.Name.Value)).Value;
            if (!string.IsNullOrWhiteSpace(msg))
            {
                character.Speak(msg, identifier: "improvedbots.loadout.upgrade".ToIdentifier(), minDurationBetweenSimilar: 2f);
            }
        }

        // Detach swap-out item temporarily so slot or bag space is freed before picking up replacement.
        if (swapOutItem != null)
        {
            swapOutItem.Drop(character, createNetworkEvent: true);
        }

        var effective = LoadoutAssignments.ResolveFor(character);
        var desiredIds = LoadoutPlanner.GetDesiredOwnedItemIds(
            effective,
            LoadoutHelpers.BuildInventorySnapshots(character));

        bool acquired = task.TargetSlot.HasValue
            ? TryEquipIntoWearableSlot(targetItem, task.TargetSlot.Value, desiredIds)
            : TryStoreGeneralItem(targetItem, desiredIds);

        if (!acquired && swapOutItem != null)
        {
            // Restore previous item if transfer failed.
            if (task.TargetSlot.HasValue)
            {
                TryEquipIntoWearableSlot(swapOutItem, task.TargetSlot.Value, desiredIds);
            }
            else
            {
                TryStoreGeneralItem(swapOutItem, desiredIds);
            }
            return false;
        }

        if (acquired && swapOutItem != null && !swapOutItem.Removed)
        {
            if (sourceContainer != null && !sourceContainer.Item.Removed)
            {
                if (!sourceContainer.Inventory.TryPutItem(swapOutItem, character, createNetworkEvent: true))
                {
                    swapOutItem.Drop(character, createNetworkEvent: true);
                }
            }
            else
            {
                swapOutItem.Drop(character, createNetworkEvent: true);
            }
        }

        return acquired;
    }

    private bool TryEquipWearableOwned(Item item, LoadoutSlot slot)
    {
        var effective = LoadoutAssignments.ResolveFor(character);
        var desiredIds = LoadoutPlanner.GetDesiredOwnedItemIds(
            effective,
            LoadoutHelpers.BuildInventorySnapshots(character));
        return TryEquipIntoWearableSlot(item, slot, desiredIds);
    }

    private bool TryEquipIntoWearableSlot(Item item, LoadoutSlot slot, HashSet<ushort> desiredIds)
    {
        InvSlotType invSlot = slot.ToInvSlotType();
        int slotIndex = character.Inventory.FindLimbSlot(invSlot);
        if (slotIndex < 0) { return false; }

        // Vacate existing item in that wearable slot if needed.
        var existing = character.Inventory.GetItemInLimbSlot(invSlot);
        if (existing != null && existing != item)
        {
            if (!character.Inventory.TryPutItem(existing, character, new[] { InvSlotType.Any }) &&
                !TryPutInOwnedContainer(existing))
            {
                existing.Drop(character, createNetworkEvent: true);
            }
        }

        if (character.Inventory.TryPutItem(item, slotIndex, allowSwapping: false, allowCombine: false, user: character, createNetworkEvent: true))
        {
            return true;
        }

        return character.Inventory.TryPutItem(item, character, new[] { invSlot }, createNetworkEvent: true);
    }

    private bool TryStoreGeneralItem(Item item, HashSet<ushort> desiredIds)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (character.Inventory.TryPutItem(item, character, new[] { InvSlotType.Any }, createNetworkEvent: true) ||
                TryPutInOwnedContainer(item))
            {
                return true;
            }

            // Inventory full: drop one non-loadout, non-protected item on the floor where we stand.
            if (!TryDropOneNonLoadoutItem(desiredIds))
            {
                break;
            }
        }
        return false;
    }

    private bool TryPutInOwnedContainer(Item item)
    {
        var bag = character.Inventory.GetItemInLimbSlot(InvSlotType.Bag);
        if (bag?.OwnInventory != null && bag.OwnInventory.TryPutItem(item, character, createNetworkEvent: true))
        {
            return true;
        }

        foreach (var carried in character.Inventory.AllItemsMod)
        {
            if (carried != null && carried != bag && carried.OwnInventory != null &&
                carried.OwnInventory.TryPutItem(item, character, createNetworkEvent: true))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryDropOneNonLoadoutItem(HashSet<ushort> desiredIds)
    {
        var snapshotsById = LoadoutHelpers.BuildInventorySnapshots(character)
            .ToDictionary(s => s.ItemId);

        bool CanDrop(Item? candidate)
        {
            if (candidate == null || candidate.Removed) { return false; }
            if (desiredIds.Contains(candidate.ID)) { return false; }
            return !snapshotsById.TryGetValue(candidate.ID, out var snap) || !snap.IsProtectedFromDrop;
        }

        // Only drop items directly in pocket slots (InvSlotType.Any) or inside the equipped Bag/Toolbelt,
        // never nested batteries/tanks inside headsets, tools, or suits.
        for (int i = 0; i < character.Inventory.Capacity; i++)
        {
            if (character.Inventory.SlotTypes[i] != InvSlotType.Any) { continue; }
            foreach (var item in character.Inventory.GetItemsAt(i))
            {
                if (CanDrop(item))
                {
                    item.Drop(character, createNetworkEvent: true);
                    return true;
                }
            }
        }

        var bag = character.Inventory.GetItemInLimbSlot(InvSlotType.Bag);
        if (bag?.OwnInventory != null)
        {
            foreach (var item in bag.OwnInventory.AllItemsMod)
            {
                if (CanDrop(item))
                {
                    item.Drop(character, createNetworkEvent: true);
                    return true;
                }
            }
        }

        return false;
    }
}
