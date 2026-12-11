using System;
using System.Collections.Generic;
using System.Linq;
using ImprovedBots.Common;
using ImprovedBots.Core.LootCorpses;
using ImprovedBots.Core.Looting;
using ImprovedBots.Core.Spatial;
using ImprovedBots.Diagnostics;
using ImprovedBots.AwayTeam;
using ImprovedBots.Loadout;
using ImprovedBots.MineResources;
using ImprovedBots.Navigation;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace ImprovedBots.LootCorpses;

/// <summary>
/// AI objective driving the Loot Corpses mission: outbound navigation to corpses,
/// 3-tier stack-preferring looting, safe return to sub, dry-hull diving suit stowing,
/// and dropping tracked loot on the floor.
/// </summary>
public sealed class LootCorpsesObjective : AIObjective
{
    private const float RecheckIntervalSeconds = 1.0f;
    private const float StuckTimeoutSeconds = 8.0f;
    private const float StuckProgressThreshold = 40.0f;
    private const float ReturnStuckTimeoutSeconds = 8.0f;
    private const int MaxCorpseGoToAttempts = 3;
    private const int MaxDryHullAttempts = 3;
    private const float GrabScooterTimeoutSeconds = 15f;
    private const float ReturnScooterTimeoutSeconds = 20f;
    private const int MaxReturnScooterAttempts = 2;

    public override Identifier Identifier { get; set; } = "improvedbots.lootcorpses".ToIdentifier();
    public override bool ForceRun => true;
    public override bool AllowMultipleInstances => false;
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;

    public override bool KeepDivingGearOn => Phase is
        LootCorpsesPhase.SelectingCorpse or
        LootCorpsesPhase.GoingToCorpse or
        LootCorpsesPhase.LootingCorpse or
        LootCorpsesPhase.ReturningToSub or
        LootCorpsesPhase.MovingToDryHull or
        LootCorpsesPhase.StowingDivingSuit;

    public bool IsOutsideLootingPhase => Phase is
        LootCorpsesPhase.SelectingCorpse or
        LootCorpsesPhase.GoingToCorpse or
        LootCorpsesPhase.LootingCorpse or
        LootCorpsesPhase.ReturningToSub;

    public LootCorpsesPhase Phase { get; private set; } = LootCorpsesPhase.GrabbingScooter;
    public string LastTransitionReason { get; private set; } = string.Empty;

    private Submarine? _homeSub;
    private readonly Character? _issuer;
    private Character? _targetCorpse;
    private readonly HashSet<ushort> _lootedItemIds = new();
    private readonly HashSet<ushort> _skippedCorpseIds = new();
    private readonly Dictionary<ushort, int> _corpseAttempts = new();

    private Item? _borrowedScooter;
    private Item? _scooterOriginContainer;
    private Submarine? _scooterOriginSubmarine;
    private Hull? _scooterOriginHull;
    private Vector2 _scooterOriginLocalPos;
    private bool _scooterAttempted;
    private bool _holdingScooterReservation;

    private AIObjectiveGetItem? _getScooterObjective;
    private AIObjectiveFindDivingGear? _findDivingGearObjective;
    private AIObjectiveGoTo? _goToObjective;
    private AIObjective? _returnObjective;
    private AIObjectiveMoveItem? _stowSuitObjective;
    private AIObjectiveMoveItem? _returnScooterMoveObjective;
    private AIObjectiveGoTo? _returnScooterGoToObjective;

    private float _recheckTimer;
    private float _stuckTimer;
    private float _retryGoToCooldown;
    private float _scooterPhaseTimer;
    private int _dryHullAttempts;
    private int _returnScooterAttempts;
    private Vector2 _lastProgressPos;
    private bool _selectedCorpseOnArrival;
    private bool _exitingHomeSub;
    private float _airlockNudgeCooldown;
    private bool _enteringForeignSub;
    private bool _returnUseAirlockFallback;
    private float _returnStuckTimer;
    private float _outsideDuration;
    private Vector2 _returnLastProgressPos;
    private float _diagHeartbeatTimer;
    private readonly OpenWaterNavigator _openWaterNav = new();

    private string BuildDiagDetails(string? extra = null)
    {
        string targetInfo = _targetCorpse != null && !_targetCorpse.Removed
            ? $"target={_targetCorpse.Name}(#{_targetCorpse.ID},dist={Vector2.Distance(character.WorldPosition, _targetCorpse.WorldPosition):F0})"
            : "target=none";
        string navInfo = _openWaterNav.DescribeState(character);
        string baseDetails = $"{targetInfo}; {navInfo}; stuck={_stuckTimer:F1}s; looted={_lootedItemIds.Count}";
        return string.IsNullOrEmpty(extra) ? baseDetails : $"{baseDetails}; {extra}";
    }

    private void LogDiag(string evt, string? extra = null) =>
        MissionDiagnosticsLog.Write(character, objectiveManager, "loot", Phase.ToString(), evt, BuildDiagDetails(extra));

    private void TransitionTo(LootCorpsesPhase next, string reason)
    {
        if (TryCompleteInPlaceForAwayTeam(next, reason))
        {
            return;
        }

        LootCorpsesPhase prev = Phase;
        if (next != LootCorpsesPhase.GoingToCorpse)
        {
            _exitingHomeSub = false;
            _enteringForeignSub = false;
            RemoveSubObjective(ref _findDivingGearObjective);
        }
        _openWaterNav.Reset();
        if (next == LootCorpsesPhase.ReturningToSub)
        {
            _returnUseAirlockFallback = false;
            _returnStuckTimer = 0f;
            _returnLastProgressPos = character.WorldPosition;
        }
        LastTransitionReason = reason;
        Phase = next;
        LogDiag("transition", $"from={prev}; reason={reason}");
    }

    public LootCorpsesObjective(
        Character character,
        Character? issuer,
        Submarine? homeSub,
        AIObjectiveManager objectiveManager,
        float priorityModifier = 1f)
        : base(character, objectiveManager, priorityModifier)
    {
        _issuer = issuer;
        _homeSub = homeSub;
        _lastProgressPos = character.WorldPosition;
        AbandonIfDisallowed = false;
        AbandonWhenCannotCompleteSubObjectives = false;
        LogDiag("start");
    }

    protected override float GetPriority()
    {
        if (!IsAllowed ||
            Phase is LootCorpsesPhase.Completed or LootCorpsesPhase.Aborted ||
            character.Removed ||
            character.IsDead ||
            character.IsPlayer)
        {
            return 0f;
        }

        return AIObjectiveManager.HighestOrderPriority + 1f;
    }

    protected override bool CheckObjectiveState() =>
        Phase is LootCorpsesPhase.Completed or LootCorpsesPhase.Aborted;

    public void Recall()
    {
        if (Phase is LootCorpsesPhase.Completed or LootCorpsesPhase.Aborted)
        {
            return;
        }

        ReleaseCurrentCorpseReservation();
        ReleaseScooterReservation();
        RemoveSubObjective(ref _getScooterObjective);
        RemoveSubObjective(ref _findDivingGearObjective);
        RemoveSubObjective(ref _goToObjective);
        _targetCorpse = null;

        if (Phase is LootCorpsesPhase.ReturningToSub or
            LootCorpsesPhase.MovingToDryHull or
            LootCorpsesPhase.StowingDivingSuit or
            LootCorpsesPhase.DroppingLoot or
            LootCorpsesPhase.ReturningScooter)
        {
            return;
        }

        character.Speak(
            Localization.Get("improvedbots.lootcorpses.chat.recalled", "Returning to the sub."),
            delay: 1f,
            identifier: "improvedbots.lootcorpses.recalled".ToIdentifier(),
            minDurationBetweenSimilar: 3f);

        _homeSub ??= LootCorpsesHelpers.ResolveHomeSub(character, out _);
        if (character.CurrentHull != null && _homeSub != null && character.Submarine == _homeSub)
        {
            if (_lootedItemIds.Count > 0 ||
                LootCorpsesHelpers.HasRemovableDivingSuit(character) ||
                HasBorrowedScooter())
            {
                TransitionTo(LootCorpsesPhase.StowingDivingSuit, "recalled_inside");
            }
            else
            {
                FinishMission(LootCorpsesPhase.Aborted);
            }
        }
        else
        {
            TransitionTo(LootCorpsesPhase.ReturningToSub, "recalled_outside");
        }
    }

    public void CancelImmediately()
    {
        LogDiag("cancel_immediately");
        ReleaseCurrentCorpseReservation();
        ReleaseScooterReservation();
        RemoveSubObjective(ref _getScooterObjective);
        RemoveSubObjective(ref _findDivingGearObjective);
        RemoveSubObjective(ref _goToObjective);
        RemoveSubObjective(ref _returnObjective);
        RemoveSubObjective(ref _stowSuitObjective);
        RemoveSubObjective(ref _returnScooterMoveObjective);
        RemoveSubObjective(ref _returnScooterGoToObjective);
        _targetCorpse = null;
        FinishMission(LootCorpsesPhase.Aborted);
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);

        if (Phase is LootCorpsesPhase.Completed or LootCorpsesPhase.Aborted ||
            character.Removed ||
            character.IsDead ||
            character.IsPlayer ||
            objectiveManager.CurrentObjective != this)
        {
            return;
        }

        _diagHeartbeatTimer += deltaTime;
        if (_diagHeartbeatTimer >= MissionDiagnosticsLog.HeartbeatIntervalSeconds)
        {
            _diagHeartbeatTimer = 0f;
            LogDiag("heartbeat");
        }

        if (character.CurrentHull == null)
        {
            _outsideDuration += deltaTime;
            // Once the bot exits our airlock into open water, hand off immediately to OpenWaterNavigator.
            if (Phase == LootCorpsesPhase.GoingToCorpse && _exitingHomeSub && _goToObjective != null)
            {
                _exitingHomeSub = false;
                RemoveSubObjective(ref _goToObjective);
                _openWaterNav.Reset();
                LogDiag("exit_home_sub_handoff_to_astar");
            }
        }
        else
        {
            _outsideDuration = 0f;
            _openWaterNav.Reset();
            if (_enteringForeignSub && _goToObjective != null)
            {
                _enteringForeignSub = false;
                RemoveSubObjective(ref _goToObjective);
                LogDiag("entered_foreign_sub_handoff_to_interior");
            }
        }

        // Barotrauma's AIObjective.TryComplete skips Act() whenever a sub-objective is active,
        // so run critical safety, arrival, and stuck watchdogs here in Update().
        if (Phase == LootCorpsesPhase.GoingToCorpse && _goToObjective != null)
        {
            MonitorGoingToCorpse(deltaTime);
        }
        else if (Phase == LootCorpsesPhase.ReturningToSub && _returnObjective != null)
        {
            MonitorReturningToSub(deltaTime);
        }
        else if (Phase == LootCorpsesPhase.ReturningScooter &&
                 (_returnScooterMoveObjective != null || _returnScooterGoToObjective != null))
        {
            _scooterPhaseTimer -= deltaTime;
            if (_scooterPhaseTimer <= 0f)
            {
                if (character.CurrentHull != null && HasBorrowedScooter())
                {
                    _borrowedScooter!.Drop(character);
                }
                RemoveSubObjective(ref _returnScooterMoveObjective);
                RemoveSubObjective(ref _returnScooterGoToObjective);
                LogDiag("return_scooter_timeout_update");
            }
        }
    }

    private void MonitorGoingToCorpse(float deltaTime)
    {
        if (_targetCorpse == null || _targetCorpse.Removed)
        {
            ReleaseCurrentCorpseReservation();
            RemoveSubObjective(ref _goToObjective);
            _targetCorpse = null;
            TransitionTo(LootCorpsesPhase.SelectingCorpse, "target_removed");
            return;
        }

        _recheckTimer -= deltaTime;
        if (_recheckTimer <= 0f)
        {
            _recheckTimer = RecheckIntervalSeconds;
            double now = Timing.TotalTimeUnpaused;
            LootCorpsesCoordinator.Reservations.Renew(_targetCorpse.ID, character.ID, now);

            if (character.CurrentHull == null && LootCorpsesHelpers.IsLowOxygenOrHealth(character))
            {
                ReleaseCurrentCorpseReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetCorpse = null;
                TransitionTo(LootCorpsesPhase.ReturningToSub, "low_o2_or_health");
                return;
            }

            _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
            if (_homeSub == null || !LootCorpsesHelpers.IsEligibleCorpseCharacter(_targetCorpse, character, allowedSubs))
            {
                ReleaseCurrentCorpseReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetCorpse = null;
                TransitionTo(LootCorpsesPhase.SelectingCorpse, "target_ineligible");
                return;
            }

            var bounds = LootCorpsesHelpers.GetSubWorldBounds(_homeSub);
            float hysteresisDisplay = LootCorpsesConfig.ActiveTargetHysteresisMeters * LootCorpsesConfig.DisplayUnitsPerMeter;
            var snapshot = new CorpseCandidateSnapshot(
                _targetCorpse.ID,
                _targetCorpse.WorldPosition.X,
                _targetCorpse.WorldPosition.Y,
                LootCorpsesHelpers.EnumerateLootableCorpseItems(_targetCorpse, character).Count > 0,
                IsFriendlyCrewOrOutpostNpc: false,
                IsInAllowedSubOrOutpost: false);

            if (!CorpseTargetSelector.IsStillValidActiveTarget(
                    in snapshot,
                    bounds,
                    LootCorpsesSettings.RangeDisplayUnits,
                    hysteresisDisplay,
                    character.ID,
                    LootCorpsesCoordinator.Reservations,
                    now))
            {
                ReleaseCurrentCorpseReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetCorpse = null;
                TransitionTo(LootCorpsesPhase.SelectingCorpse, "target_out_of_range_or_empty");
                return;
            }
        }

        float reach = LootCorpsesHelpers.GetCorpseLootReach(_targetCorpse);
        if (LootCorpsesHelpers.IsWithinCorpseLootReach(character, _targetCorpse, reach))
        {
            RemoveSubObjective(ref _goToObjective);
            character.SelectCharacter(_targetCorpse);
            character.DeselectCharacter();
            _selectedCorpseOnArrival = true;
            TransitionTo(LootCorpsesPhase.LootingCorpse, "direct_swim_arrived");
            return;
        }

        if (character.CurrentHull != null && _exitingHomeSub)
        {
            _airlockNudgeCooldown = Math.Max(0f, _airlockNudgeCooldown - deltaTime);
            bool pathFinishedInside = character.AIController?.SteeringManager is IndoorsSteeringManager ism &&
                                      (ism.CurrentPath == null || ism.CurrentPath.Finished);
            if (pathFinishedInside && _airlockNudgeCooldown <= 0f)
            {
                _airlockNudgeCooldown = 1.5f;
                if (OutsideNavigationHelpers.TryOpenNearbyExteriorDoor(character, out string? doorDetail))
                {
                    LogDiag("exit_airlock_nudge_door", doorDetail);
                }
                if (character.AIController?.SteeringManager is IndoorsSteeringManager ismReset)
                {
                    ismReset.ResetPath();
                }
            }
        }

        if (character.CurrentHull == null)
        {
            float movedSq = Vector2.DistanceSquared(character.WorldPosition, _lastProgressPos);
            if (movedSq >= StuckProgressThreshold * StuckProgressThreshold)
            {
                _lastProgressPos = character.WorldPosition;
                _stuckTimer = 0f;
            }
            else
            {
                _stuckTimer += deltaTime;
                if (_stuckTimer >= StuckTimeoutSeconds)
                {
                    LogDiag("stuck_timeout");
                    _skippedCorpseIds.Add(_targetCorpse.ID);
                    ReleaseCurrentCorpseReservation();
                    RemoveSubObjective(ref _goToObjective);
                    _targetCorpse = null;
                    TransitionTo(LootCorpsesPhase.SelectingCorpse, "stuck_timeout");
                    return;
                }
            }
        }
    }

    private void MonitorReturningToSub(float deltaTime)
    {
        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
        if (character.CurrentHull != null &&
            character.Submarine != null &&
            allowedSubs.Contains(character.Submarine))
        {
            RemoveSubObjective(ref _returnObjective);
            TransitionTo(LootCorpsesPhase.StowingDivingSuit, "returned_to_sub");
            return;
        }

        if (character.CurrentHull != null)
        {
            _returnStuckTimer = 0f;
            _returnLastProgressPos = character.WorldPosition;
            return;
        }

        float movedSq = Vector2.DistanceSquared(character.WorldPosition, _returnLastProgressPos);
        if (movedSq >= StuckProgressThreshold * StuckProgressThreshold)
        {
            _returnLastProgressPos = character.WorldPosition;
            _returnStuckTimer = 0f;
            return;
        }

        _returnStuckTimer += deltaTime;
        if (_returnStuckTimer >= ReturnStuckTimeoutSeconds)
        {
            _returnStuckTimer = 0f;
            _returnLastProgressPos = character.WorldPosition;
            _returnUseAirlockFallback = !_returnUseAirlockFallback;
            LogDiag("return_stuck_recover", $"airlockFallback={_returnUseAirlockFallback}");
            RemoveSubObjective(ref _returnObjective);
        }
    }

    protected override void Act(float deltaTime)
    {
        switch (Phase)
        {
            case LootCorpsesPhase.GrabbingScooter:
                ActGrabbingScooter(deltaTime);
                break;
            case LootCorpsesPhase.SelectingCorpse:
                ActSelectingCorpse();
                break;
            case LootCorpsesPhase.GoingToCorpse:
                ActGoingToCorpse(deltaTime);
                break;
            case LootCorpsesPhase.LootingCorpse:
                ActLootingCorpse();
                break;
            case LootCorpsesPhase.ReturningToSub:
                ActReturningToSub(deltaTime);
                break;
            case LootCorpsesPhase.MovingToDryHull:
                ActMovingToDryHull();
                break;
            case LootCorpsesPhase.StowingDivingSuit:
                ActStowingDivingSuit();
                break;
            case LootCorpsesPhase.DroppingLoot:
                ActDroppingLoot();
                break;
            case LootCorpsesPhase.ReturningScooter:
                ActReturningScooter(deltaTime);
                break;
        }
    }

    private void ActGrabbingScooter(float deltaTime)
    {
        if (_scooterAttempted || !LootCorpsesSettings.UseDivingScooter || LootCorpsesHelpers.BotHasScooter(character))
        {
            ReleaseScooterReservation();
            _scooterAttempted = true;
            TransitionTo(LootCorpsesPhase.SelectingCorpse, "skip_scooter");
            return;
        }

        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
        if (_borrowedScooter == null)
        {
            double now = Timing.TotalTimeUnpaused;
            var bounds = _homeSub != null ? LootCorpsesHelpers.GetSubWorldBounds(_homeSub) : default;
            Item? scooter = LootCorpsesHelpers.FindScooterToGrab(character, _homeSub, allowedSubs, bounds, now);
            if (scooter == null || !LoadoutCoordinator.Reservations.TryReserve(scooter.ID, character.ID, now))
            {
                _scooterAttempted = true;
                TransitionTo(LootCorpsesPhase.SelectingCorpse, "no_scooter_available");
                return;
            }

            _borrowedScooter = scooter;
            _holdingScooterReservation = true;
            _scooterOriginContainer = scooter.Container;
            _scooterOriginSubmarine = scooter.Submarine;
            _scooterOriginHull = (scooter.GetRootInventoryOwner() as Item)?.CurrentHull ?? scooter.CurrentHull;
            _scooterOriginLocalPos = (scooter.GetRootInventoryOwner() as Item)?.Position ?? scooter.Position;
            _scooterPhaseTimer = GrabScooterTimeoutSeconds;
        }

        if (HasBorrowedScooter())
        {
            ReleaseScooterReservation();
            RemoveSubObjective(ref _getScooterObjective);
            _scooterAttempted = true;
            TransitionTo(LootCorpsesPhase.SelectingCorpse, "scooter_grabbed");
            return;
        }

        if (_borrowedScooter.Removed ||
            (_borrowedScooter.GetRootInventoryOwner() is Character owner && owner != character) ||
            _scooterPhaseTimer <= 0f)
        {
            ClearBorrowedScooterTracking();
            RemoveSubObjective(ref _getScooterObjective);
            _scooterAttempted = true;
            TransitionTo(LootCorpsesPhase.SelectingCorpse, "scooter_grab_failed");
            return;
        }

        _scooterPhaseTimer -= deltaTime;
        LoadoutCoordinator.Reservations.TryReserve(_borrowedScooter.ID, character.ID, Timing.TotalTimeUnpaused);

        if (_getScooterObjective == null)
        {
            Item targetScooter = _borrowedScooter;
            bool equipScooter = !targetScooter.AllowedSlots.Contains(InvSlotType.Any);

            TryAddSubObjective(
                ref _getScooterObjective,
                () => new AIObjectiveGetItem(character, targetScooter, objectiveManager, equip: equipScooter)
                {
                    AllowToFindDivingGear = false,
                    AllowStealing = false
                },
                onCompleted: () =>
                {
                    RemoveSubObjective(ref _getScooterObjective);
                    if (!HasBorrowedScooter())
                    {
                        ClearBorrowedScooterTracking();
                    }
                    else
                    {
                        ReleaseScooterReservation();
                    }
                    _scooterAttempted = true;
                    TransitionTo(LootCorpsesPhase.SelectingCorpse, "scooter_get_completed");
                },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref _getScooterObjective);
                    if (!HasBorrowedScooter())
                    {
                        ClearBorrowedScooterTracking();
                    }
                    else
                    {
                        ReleaseScooterReservation();
                    }
                    _scooterAttempted = true;
                    TransitionTo(LootCorpsesPhase.SelectingCorpse, "scooter_get_abandoned");
                });
        }
    }

    private void ActSelectingCorpse()
    {
        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
        if (_homeSub == null)
        {
            FinishMission(LootCorpsesPhase.Aborted);
            return;
        }

        if (character.CurrentHull == null && LootCorpsesHelpers.IsLowOxygenOrHealth(character))
        {
            TransitionTo(LootCorpsesPhase.ReturningToSub, "low_o2_or_health");
            return;
        }

        double now = Timing.TotalTimeUnpaused;
        LootCorpsesCoordinator.Reservations.PruneExpired(now);

        var bounds = LootCorpsesHelpers.GetSubWorldBounds(_homeSub);
        var snapshots = LootCorpsesHelpers.GatherCorpseSnapshots(character, allowedSubs, out var corpseById);
        var chosen = CorpseTargetSelector.SelectNearest(
            snapshots,
            character.WorldPosition.X,
            character.WorldPosition.Y,
            bounds,
            LootCorpsesSettings.RangeDisplayUnits,
            character.ID,
            LootCorpsesCoordinator.Reservations,
            _skippedCorpseIds,
            now);

        if (chosen.HasValue &&
            corpseById.TryGetValue(chosen.Value.CharacterId, out var corpse) &&
            LootCorpsesCoordinator.Reservations.TryReserve(corpse.ID, character.ID, now))
        {
            _targetCorpse = corpse;
            _recheckTimer = RecheckIntervalSeconds;
            _stuckTimer = 0f;
            _lastProgressPos = character.WorldPosition;
            _selectedCorpseOnArrival = false;
            TransitionTo(LootCorpsesPhase.GoingToCorpse, "selected_corpse");
            return;
        }

        if (character.CurrentHull != null && allowedSubs.Contains(character.Submarine!))
        {
            if (_lootedItemIds.Count > 0 ||
                LootCorpsesHelpers.HasRemovableDivingSuit(character) ||
                HasBorrowedScooter())
            {
                TransitionTo(LootCorpsesPhase.StowingDivingSuit, "no_more_corpses_inside");
            }
            else
            {
                LastTransitionReason = "no_more_corpses_done";
                FinishMission(LootCorpsesPhase.Completed);
            }
        }
        else
        {
            TransitionTo(LootCorpsesPhase.ReturningToSub, "no_more_corpses_outside");
        }
    }

    private void ActGoingToCorpse(float deltaTime)
    {
        if (_targetCorpse == null || _targetCorpse.Removed)
        {
            ReleaseCurrentCorpseReservation();
            RemoveSubObjective(ref _goToObjective);
            TransitionTo(LootCorpsesPhase.SelectingCorpse, "target_removed");
            return;
        }

        _recheckTimer -= deltaTime;
        if (_recheckTimer <= 0f)
        {
            _recheckTimer = RecheckIntervalSeconds;
            double now = Timing.TotalTimeUnpaused;
            LootCorpsesCoordinator.Reservations.Renew(_targetCorpse.ID, character.ID, now);

            if (character.CurrentHull == null && LootCorpsesHelpers.IsLowOxygenOrHealth(character))
            {
                ReleaseCurrentCorpseReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetCorpse = null;
                TransitionTo(LootCorpsesPhase.ReturningToSub, "low_o2_or_health");
                return;
            }

            _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
            if (_homeSub == null || !LootCorpsesHelpers.IsEligibleCorpseCharacter(_targetCorpse, character, allowedSubs))
            {
                ReleaseCurrentCorpseReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetCorpse = null;
                TransitionTo(LootCorpsesPhase.SelectingCorpse, "target_ineligible");
                return;
            }

            var bounds = LootCorpsesHelpers.GetSubWorldBounds(_homeSub);
            float hysteresisDisplay = LootCorpsesConfig.ActiveTargetHysteresisMeters * LootCorpsesConfig.DisplayUnitsPerMeter;
            var snapshot = new CorpseCandidateSnapshot(
                _targetCorpse.ID,
                _targetCorpse.WorldPosition.X,
                _targetCorpse.WorldPosition.Y,
                LootCorpsesHelpers.EnumerateLootableCorpseItems(_targetCorpse, character).Count > 0,
                IsFriendlyCrewOrOutpostNpc: false,
                IsInAllowedSubOrOutpost: false);

            if (!CorpseTargetSelector.IsStillValidActiveTarget(
                    in snapshot,
                    bounds,
                    LootCorpsesSettings.RangeDisplayUnits,
                    hysteresisDisplay,
                    character.ID,
                    LootCorpsesCoordinator.Reservations,
                    now))
            {
                ReleaseCurrentCorpseReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetCorpse = null;
                TransitionTo(LootCorpsesPhase.SelectingCorpse, "target_out_of_range_or_empty");
                return;
            }
        }

        float reach = LootCorpsesHelpers.GetCorpseLootReach(_targetCorpse);

        if (LootCorpsesHelpers.IsWithinCorpseLootReach(character, _targetCorpse, reach))
        {
            RemoveSubObjective(ref _goToObjective);
            character.SelectCharacter(_targetCorpse);
            character.DeselectCharacter();
            _selectedCorpseOnArrival = true;
            TransitionTo(LootCorpsesPhase.LootingCorpse, "direct_swim_arrived");
            return;
        }

        if (character.CurrentHull == null && _goToObjective != null)
        {
            float movedSq = Vector2.DistanceSquared(character.WorldPosition, _lastProgressPos);
            if (movedSq >= StuckProgressThreshold * StuckProgressThreshold)
            {
                _lastProgressPos = character.WorldPosition;
                _stuckTimer = 0f;
            }
            else
            {
                _stuckTimer += deltaTime;
                if (_stuckTimer >= StuckTimeoutSeconds)
                {
                    _skippedCorpseIds.Add(_targetCorpse.ID);
                    ReleaseCurrentCorpseReservation();
                    RemoveSubObjective(ref _goToObjective);
                    _targetCorpse = null;
                    TransitionTo(LootCorpsesPhase.SelectingCorpse, "stuck_timeout");
                    return;
                }
            }
        }

        if (_retryGoToCooldown > 0f)
        {
            _retryGoToCooldown -= deltaTime;
            return;
        }

        if (_goToObjective == null && _findDivingGearObjective == null)
        {
            var corpse = _targetCorpse;
            _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
            bool insideHomeSub = character.CurrentHull != null &&
                                 character.Submarine != null &&
                                 allowedSubs.Contains(character.Submarine);
            bool corpseInsideHomeSub = corpse.CurrentHull != null &&
                                       corpse.Submarine != null &&
                                       allowedSubs.Contains(corpse.Submarine);
            bool corpseInForeignSub = corpse.Submarine != null && !allowedSubs.Contains(corpse.Submarine);

            // OUTSIDE IN OPEN WATER: unified 2D A* navigator routes smoothly around subs, wrecks, and cave walls.
            if (character.CurrentHull == null)
            {
                if (corpseInForeignSub && corpse.Submarine != null)
                {
                    ISpatialEntity? entryTarget = OutsideNavigationHelpers.FindBestSubEntryTarget(character, corpse.Submarine, corpse.WorldPosition);
                    if (entryTarget == null)
                    {
                        _skippedCorpseIds.Add(corpse.ID);
                        ReleaseCurrentCorpseReservation();
                        _targetCorpse = null;
                        TransitionTo(LootCorpsesPhase.SelectingCorpse, "foreign_sub_no_entry");
                        return;
                    }

                    float distToEntry = Vector2.Distance(character.WorldPosition, entryTarget.WorldPosition);
                    if (distToEntry <= 220f)
                    {
                        _enteringForeignSub = true;
                        _openWaterNav.Reset();
                        Submarine targetForeignSub = corpse.Submarine;
                        LogDiag("enter_foreign_sub_door", $"foreignSub={targetForeignSub.Info.Name}; entry={entryTarget}");
                        TryAddSubObjective(
                            ref _goToObjective,
                            () => new AIObjectiveGoTo(entryTarget, character, objectiveManager, repeat: false, getDivingGearIfNeeded: false, minimumCloseEnoughDistance: 60f)
                            {
                                AllowGoingOutside = true,
                                IgnoreIfTargetDead = false,
                                UsePathingOutside = false,
                                SpeakIfFails = false,
                                requiredCondition = () => character.CurrentHull != null && character.Submarine == targetForeignSub
                            },
                            onCompleted: () =>
                            {
                                _enteringForeignSub = false;
                                RemoveSubObjective(ref _goToObjective);
                            },
                            onAbandon: () =>
                            {
                                _enteringForeignSub = false;
                                RemoveSubObjective(ref _goToObjective);
                                _skippedCorpseIds.Add(corpse.ID);
                                ReleaseCurrentCorpseReservation();
                                _targetCorpse = null;
                                TransitionTo(LootCorpsesPhase.SelectingCorpse, "enter_foreign_sub_abandoned");
                            });
                        return;
                    }

                    var foreignStatus = _openWaterNav.Step(
                        character,
                        entryTarget.WorldPosition,
                        goalAcceptanceRadius: 160f,
                        deltaTime,
                        allowScooter: LootCorpsesSettings.UseDivingScooter,
                        ignoreHullForGoalSub: corpse.Submarine);

                    if (foreignStatus == OpenWaterNavStatus.Unreachable)
                    {
                        LogDiag("astar_unreachable_foreign_sub");
                        _skippedCorpseIds.Add(corpse.ID);
                        ReleaseCurrentCorpseReservation();
                        _targetCorpse = null;
                        TransitionTo(LootCorpsesPhase.SelectingCorpse, "astar_unreachable");
                    }
                    return;
                }

                ISpatialEntity approachTarget = LootCorpsesHelpers.FindBestApproachEntity(character, corpse);
                bool canBreak = MineResourcesHelpers.HasUsablePlasmaCutter(character) &&
                                MineResourcesHelpers.FindEquippedNonPocketableScooter(character) == null;
                var status = _openWaterNav.Step(
                    character,
                    approachTarget.WorldPosition,
                    goalAcceptanceRadius: MathF.Max(reach * 0.85f, 120f),
                    deltaTime,
                    allowScooter: LootCorpsesSettings.UseDivingScooter,
                    canBreakObstacles: canBreak);

                if (status == OpenWaterNavStatus.BreakObstacle)
                {
                    var cutResult = _openWaterNav.CutPendingObstacle(character, deltaTime);
                    if (cutResult == ObstacleCutResult.Destroyed)
                    {
                        LogDiag("obstacle_broken", _openWaterNav.LastPlanInfo);
                    }
                    else if (cutResult is ObstacleCutResult.CannotCut or ObstacleCutResult.TimedOut)
                    {
                        LogDiag("obstacle_cut_failed", $"result={cutResult}; {_openWaterNav.LastPlanInfo}");
                        _skippedCorpseIds.Add(corpse.ID);
                        ReleaseCurrentCorpseReservation();
                        _targetCorpse = null;
                        TransitionTo(LootCorpsesPhase.SelectingCorpse, "obstacle_cut_failed");
                    }
                    return;
                }

                if (status == OpenWaterNavStatus.Arrived)
                {
                    character.SelectCharacter(corpse);
                    character.DeselectCharacter();
                    _selectedCorpseOnArrival = true;
                    TransitionTo(LootCorpsesPhase.LootingCorpse, "astar_arrived");
                }
                else if (status == OpenWaterNavStatus.Unreachable)
                {
                    LogDiag("astar_unreachable_corpse", _openWaterNav.LastPlanInfo);
                    _skippedCorpseIds.Add(corpse.ID);
                    ReleaseCurrentCorpseReservation();
                    _targetCorpse = null;
                    TransitionTo(LootCorpsesPhase.SelectingCorpse, "astar_unreachable");
                }
                return;
            }

            // INSIDE A SUBMARINE: use vanilla AIObjectiveFindDivingGear + AIObjectiveGoTo for interior doors/ladders/airlocks.
            if (insideHomeSub && !corpseInsideHomeSub && !character.IsImmuneToPressure &&
                !HumanAIController.HasDivingSuit(character, AIObjectiveFindDivingGear.GetMinOxygen(character), requireSuitablePressureProtection: false))
            {
                LogDiag("find_diving_gear_start");
                TryAddSubObjective(
                    ref _findDivingGearObjective,
                    () => new AIObjectiveFindDivingGear(character, needsDivingSuit: true, objectiveManager),
                    onCompleted: () =>
                    {
                        RemoveSubObjective(ref _findDivingGearObjective);
                        LogDiag("find_diving_gear_completed");
                    },
                    onAbandon: () =>
                    {
                        RemoveSubObjective(ref _findDivingGearObjective);
                        bool stillLacksSuit = !character.IsImmuneToPressure &&
                                              !HumanAIController.HasDivingSuit(character, AIObjectiveFindDivingGear.GetMinOxygen(character), requireSuitablePressureProtection: false);
                        if (stillLacksSuit)
                        {
                            character.Speak(
                                Localization.Get("improvedbots.lootcorpses.chat.nodivinggear", "Cannot go outside to loot without a diving suit and oxygen."),
                                identifier: "improvedbots.lootcorpses.nodivinggear".ToIdentifier(),
                                minDurationBetweenSimilar: 10f);
                            ReleaseCurrentCorpseReservation();
                            _targetCorpse = null;
                            LastTransitionReason = "find_diving_gear_abandoned";
                            FinishMission(LootCorpsesPhase.Aborted);
                        }
                    });
                return;
            }

            // Exit our home sub via its nearest exterior airlock waypoint so OpenWaterNavigator takes over outside.
            if (insideHomeSub && !corpseInsideHomeSub && _homeSub != null)
            {
                WayPoint? exitWp = OutsideNavigationHelpers.FindNearestExteriorWaypoint(_homeSub, corpse.WorldPosition);
                if (exitWp != null)
                {
                    _exitingHomeSub = true;
                    _airlockNudgeCooldown = 0.8f;
                    WayPoint capturedExitWp = exitWp;
                    LogDiag("exit_home_sub_start", $"exitWp={exitWp.ID}");
                    TryAddSubObjective(
                        ref _goToObjective,
                        () => new AIObjectiveGoTo(capturedExitWp, character, objectiveManager, repeat: false, getDivingGearIfNeeded: true, minimumCloseEnoughDistance: 60f)
                        {
                            AllowGoingOutside = true,
                            IgnoreIfTargetDead = false,
                            SpeakIfFails = false,
                            endNodeFilter = node => node.Waypoint == capturedExitWp,
                            requiredCondition = () => character.CurrentHull == null
                        },
                        onCompleted: () =>
                        {
                            RemoveSubObjective(ref _goToObjective);
                            _exitingHomeSub = false;
                            LogDiag("exit_home_sub_completed");
                        },
                        onAbandon: () =>
                        {
                            RemoveSubObjective(ref _goToObjective);
                            _exitingHomeSub = false;
                            LogDiag("exit_home_sub_abandoned");
                            if (_targetCorpse != null)
                            {
                                _skippedCorpseIds.Add(_targetCorpse.ID);
                            }
                            ReleaseCurrentCorpseReservation();
                            _targetCorpse = null;
                            TransitionTo(LootCorpsesPhase.SelectingCorpse, "exit_home_sub_failed");
                        });
                    return;
                }
            }

            // If inside a foreign sub/wreck and target is NOT in this same sub, exit the wreck first.
            if (!insideHomeSub && character.Submarine != null && corpse.Submarine != character.Submarine)
            {
                ISpatialEntity? wreckExit = OutsideNavigationHelpers.FindBestSubEntryTarget(character, character.Submarine, corpse.WorldPosition);
                if (wreckExit != null)
                {
                    _exitingHomeSub = true;
                    LogDiag("exit_foreign_sub_for_next", $"foreignSub={character.Submarine.Info.Name}; exit={wreckExit}");
                    TryAddSubObjective(
                        ref _goToObjective,
                        () => new AIObjectiveGoTo(wreckExit, character, objectiveManager, repeat: false, getDivingGearIfNeeded: false, minimumCloseEnoughDistance: 60f)
                        {
                            AllowGoingOutside = true,
                            IgnoreIfTargetDead = false,
                            SpeakIfFails = false,
                            requiredCondition = () => character.CurrentHull == null
                        },
                        onCompleted: () =>
                        {
                            _exitingHomeSub = false;
                            RemoveSubObjective(ref _goToObjective);
                        },
                        onAbandon: () =>
                        {
                            _exitingHomeSub = false;
                            RemoveSubObjective(ref _goToObjective);
                            _skippedCorpseIds.Add(corpse.ID);
                            ReleaseCurrentCorpseReservation();
                            _targetCorpse = null;
                            TransitionTo(LootCorpsesPhase.SelectingCorpse, "exit_foreign_sub_failed");
                        });
                    return;
                }
            }

            // Interior pathing (both bot and corpse are in the same submarine/wreck).
            TryAddSubObjective(
                ref _goToObjective,
                () => new AIObjectiveGoTo(
                    corpse,
                    character,
                    objectiveManager,
                    repeat: false,
                    getDivingGearIfNeeded: false,
                    minimumCloseEnoughDistance: reach)
                {
                    AllowGoingOutside = true,
                    IgnoreIfTargetDead = false,
                    SpeakIfFails = false
                },
                onCompleted: () =>
                {
                    RemoveSubObjective(ref _goToObjective);
                    if (_targetCorpse != null && !_targetCorpse.Removed)
                    {
                        character.SelectCharacter(_targetCorpse);
                        character.DeselectCharacter();
                    }
                    _selectedCorpseOnArrival = true;
                    TransitionTo(LootCorpsesPhase.LootingCorpse, "goto_completed");
                },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref _goToObjective);
                    if (_targetCorpse != null)
                    {
                        int attempts = _corpseAttempts.TryGetValue(_targetCorpse.ID, out int prev) ? prev + 1 : 1;
                        _corpseAttempts[_targetCorpse.ID] = attempts;

                        if (attempts < MaxCorpseGoToAttempts)
                        {
                            _retryGoToCooldown = 0.5f;
                            return;
                        }

                        _skippedCorpseIds.Add(_targetCorpse.ID);
                    }
                    ReleaseCurrentCorpseReservation();
                    _targetCorpse = null;
                    TransitionTo(LootCorpsesPhase.SelectingCorpse, "goto_abandoned_max_attempts");
                });
        }
    }

    private void ActLootingCorpse()
    {
        if (_targetCorpse == null || _targetCorpse.Removed)
        {
            ReleaseCurrentCorpseReservation();
            _targetCorpse = null;
            TransitionTo(LootCorpsesPhase.SelectingCorpse, "target_removed");
            return;
        }

        if (!_selectedCorpseOnArrival)
        {
            character.SelectCharacter(_targetCorpse);
            character.DeselectCharacter();
            _selectedCorpseOnArrival = true;
            return; // Allow 1 tick for any OnLootCharacter talent spawns to materialize.
        }

        var rawItems = LootCorpsesHelpers.EnumerateLootableCorpseItems(_targetCorpse, character);
        var candidateItems = LootCorpsesHelpers.ToCandidateItems(rawItems);
        var botSlots = LootCorpsesHelpers.BuildBotSlotSnapshots(character, rawItems, out var containerMap);
        var plan = LootItemSelector.PlanLooting(candidateItems, botSlots);

        var itemById = new Dictionary<ushort, Item>(rawItems.Count);
        for (int i = 0; i < rawItems.Count; i++)
        {
            itemById[rawItems[i].ID] = rawItems[i];
        }

        for (int i = 0; i < plan.Placements.Count; i++)
        {
            var placement = plan.Placements[i];
            if (!itemById.TryGetValue(placement.ItemId, out var item)) { continue; }

            if (LootCorpsesHelpers.TryExecuteTransfer(character, item, placement, containerMap))
            {
                _lootedItemIds.Add(item.ID);
                LootCorpsesCoordinator.RegisterTrackedLootItem(item.ID);
            }
        }

        ReleaseCurrentCorpseReservation();
        _targetCorpse = null;

        if (plan.RanOutOfSpace)
        {
            character.Speak(
                Localization.Get("improvedbots.lootcorpses.chat.inventoryfull", "Inventory full, returning to the sub."),
                identifier: "improvedbots.lootcorpses.inventoryfull".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
            TransitionTo(LootCorpsesPhase.ReturningToSub, "inventory_full");
            return;
        }

        TransitionTo(LootCorpsesPhase.SelectingCorpse, "corpse_emptied");
    }

    private void ActReturningToSub(float deltaTime)
    {
        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
        if (character.CurrentHull != null &&
            character.Submarine != null &&
            allowedSubs.Contains(character.Submarine))
        {
            RemoveSubObjective(ref _returnObjective);
            _openWaterNav.Reset();
            TransitionTo(LootCorpsesPhase.StowingDivingSuit, "returned_to_sub");
            return;
        }

        if (_returnObjective == null)
        {
            // If currently inside a foreign sub/wreck, exit it first via its nearest breach/airlock.
            if (character.CurrentHull != null &&
                character.Submarine != null &&
                !allowedSubs.Contains(character.Submarine) &&
                _homeSub != null)
            {
                ISpatialEntity? wreckExit = OutsideNavigationHelpers.FindBestSubEntryTarget(character, character.Submarine, _homeSub.WorldPosition);
                if (wreckExit != null)
                {
                    LogDiag("exit_foreign_sub_return", $"foreignSub={character.Submarine.Info.Name}; exit={wreckExit}");
                    TryAddSubObjective(
                        ref _returnObjective,
                        () => new AIObjectiveGoTo(wreckExit, character, objectiveManager, repeat: false, getDivingGearIfNeeded: false, minimumCloseEnoughDistance: 60f)
                        {
                            AllowGoingOutside = true,
                            IgnoreIfTargetDead = false,
                            SpeakIfFails = false,
                            requiredCondition = () => character.CurrentHull == null
                        },
                        onCompleted: () =>
                        {
                            RemoveSubObjective(ref _returnObjective);
                            LogDiag("exit_foreign_sub_completed");
                        },
                        onAbandon: () =>
                        {
                            LogDiag("exit_foreign_sub_abandoned");
                            RemoveSubObjective(ref _returnObjective);
                        });
                    return;
                }
            }

            // Outside in open water: use unified 2D A* to navigate around cave walls & our sub's hull
            // right up to the nearest exterior airlock waypoint, then hand off to AIObjectiveReturn to enter.
            if (character.CurrentHull == null && _homeSub != null)
            {
                WayPoint? homeExitWp = OutsideNavigationHelpers.FindNearestExteriorWaypoint(_homeSub, character.WorldPosition);
                if (homeExitWp != null && Vector2.Distance(character.WorldPosition, homeExitWp.WorldPosition) > 260f)
                {
                    bool canBreak = MineResourcesHelpers.HasUsablePlasmaCutter(character) &&
                                    MineResourcesHelpers.FindEquippedNonPocketableScooter(character) == null;
                    var navStatus = _openWaterNav.Step(
                        character,
                        homeExitWp.WorldPosition,
                        goalAcceptanceRadius: 200f,
                        deltaTime,
                        allowScooter: true,
                        ignoreHullForGoalSub: _homeSub,
                        canBreakObstacles: canBreak);

                    if (navStatus == OpenWaterNavStatus.BreakObstacle)
                    {
                        var cutResult = _openWaterNav.CutPendingObstacle(character, deltaTime);
                        if (cutResult == ObstacleCutResult.Destroyed)
                        {
                            LogDiag("return_obstacle_broken", _openWaterNav.LastPlanInfo);
                        }
                        else if (cutResult == ObstacleCutResult.Cutting)
                        {
                            return;
                        }
                    }

                    if (navStatus == OpenWaterNavStatus.Moving)
                    {
                        return;
                    }
                    _openWaterNav.Reset();
                }
            }

            var targetSub = _homeSub;
            if (targetSub != null && _returnObjective == null)
            {
                // If we're already right next to the hull/airlock, try nudging any exterior airlock door/button open.
                OutsideNavigationHelpers.TryOpenNearbyExteriorDoor(character, out _);
            }

            TryAddSubObjective(
                ref _returnObjective,
                () => OutsideNavigationHelpers.CreateAirlockOrReturnObjective(
                    character, _issuer, objectiveManager, targetSub, _forceDirectAirlockReturn),
                onCompleted: () =>
                {
                    RemoveSubObjective(ref _returnObjective);
                    _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var currentAllowed);
                    if (character.CurrentHull != null &&
                        character.Submarine != null &&
                        currentAllowed.Contains(character.Submarine))
                    {
                        _forceDirectAirlockReturn = false;
                        TransitionTo(LootCorpsesPhase.StowingDivingSuit, "returned_to_sub");
                    }
                    else
                    {
                        // Vanilla AIObjectiveReturn can complete right outside the hull before entering the airlock.
                        // Switch to direct AIObjectiveGoTo targeting the airlock hull so we actually swim inside!
                        _forceDirectAirlockReturn = true;
                        LogDiag("return_completed_still_outside");
                    }
                },
                onAbandon: () =>
                {
                    LogDiag("return_abandoned");
                    _forceDirectAirlockReturn = !_forceDirectAirlockReturn;
                    RemoveSubObjective(ref _returnObjective);
                });
        }
    }

    private bool _forceDirectAirlockReturn;

    private void ActMovingToDryHull()
    {
        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
        if (character.CurrentHull == null || character.Submarine == null || !allowedSubs.Contains(character.Submarine))
        {
            RemoveSubObjective(ref _goToObjective);
            TransitionTo(LootCorpsesPhase.ReturningToSub, "left_home_sub_moving_dry");
            return;
        }

        if (LootCorpsesHelpers.IsDrySafeHull(character.CurrentHull, character))
        {
            RemoveSubObjective(ref _goToObjective);
            TransitionTo(LootCorpsesPhase.DroppingLoot, "in_dry_hull");
            return;
        }

        if (_goToObjective == null)
        {
            Hull? dryHull = LootCorpsesHelpers.FindNearestDrySafeInteriorHull(character, character.Submarine);
            if (dryHull == null || dryHull == character.CurrentHull)
            {
                TransitionTo(LootCorpsesPhase.DroppingLoot, "no_other_dry_hull");
                return;
            }

            TryAddSubObjective(
                ref _goToObjective,
                () => new AIObjectiveGoTo(dryHull, character, objectiveManager, getDivingGearIfNeeded: false)
                {
                    AllowGoingOutside = false,
                    SpeakIfFails = false
                },
                onCompleted: () =>
                {
                    RemoveSubObjective(ref _goToObjective);
                    TransitionTo(LootCorpsesPhase.DroppingLoot, "arrived_dry_hull");
                },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref _goToObjective);
                    _dryHullAttempts++;
                    if (_dryHullAttempts >= MaxDryHullAttempts)
                    {
                        TransitionTo(LootCorpsesPhase.DroppingLoot, "dry_hull_abandoned");
                    }
                });
        }
    }

    private void TransitionAfterStowingSuit(string reason)
    {
        if (_lootedItemIds.Count > 0 && !LootCorpsesHelpers.IsDrySafeHull(character.CurrentHull, character))
        {
            _dryHullAttempts = 0;
            TransitionTo(LootCorpsesPhase.MovingToDryHull, reason);
        }
        else
        {
            TransitionTo(LootCorpsesPhase.DroppingLoot, reason);
        }
    }

    private void ActStowingDivingSuit()
    {
        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
        if (character.CurrentHull == null ||
            character.Submarine == null ||
            !allowedSubs.Contains(character.Submarine))
        {
            RemoveSubObjective(ref _stowSuitObjective);
            LogDiag("stow_blocked_outside_sub");
            TransitionTo(LootCorpsesPhase.ReturningToSub, "still_outside_sub");
            return;
        }

        if (!LootCorpsesHelpers.HasRemovableDivingSuit(character))
        {
            RemoveSubObjective(ref _stowSuitObjective);
            TransitionAfterStowingSuit("no_removable_suit");
            return;
        }

        Item? divingSuit = character.Inventory?.FindEquippedItemByTag(Tags.HeavyDivingGear);
        if (divingSuit == null)
        {
            RemoveSubObjective(ref _stowSuitObjective);
            TransitionAfterStowingSuit("no_suit_found");
            return;
        }

        if (_stowSuitObjective == null)
        {
            Item? locker = LootCorpsesHelpers.FindDivingSuitLocker(character, divingSuit, allowedSubs);
            var lockerContainer = locker?.GetComponent<ItemContainer>();
            if (lockerContainer == null)
            {
                if (LootCorpsesHelpers.IsSafeToStowSuitHull(character.CurrentHull, character) &&
                    LootCorpsesHelpers.ShouldRemoveDivingSuit(character, character.CurrentHull, out _))
                {
                    divingSuit.Drop(character);
                    HumanAIController.ReequipUnequipped();
                }
                TransitionAfterStowingSuit("suit_dropped_no_locker");
                return;
            }

            TryAddSubObjective(
                ref _stowSuitObjective,
                () => new AIObjectiveMoveItem(character, divingSuit, objectiveManager, targetContainer: lockerContainer)
                {
                    DropIfFails = false,
                    AllowToFindDivingGear = false
                },
                onCompleted: () =>
                {
                    RemoveSubObjective(ref _stowSuitObjective);
                    HumanAIController.ReequipUnequipped();
                    TransitionAfterStowingSuit("suit_stowed");
                },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref _stowSuitObjective);
                    if (divingSuit != null && !divingSuit.Removed &&
                        character.HasEquippedItem(divingSuit) &&
                        LootCorpsesHelpers.IsSafeToStowSuitHull(character.CurrentHull, character) &&
                        LootCorpsesHelpers.ShouldRemoveDivingSuit(character, character.CurrentHull, out _))
                    {
                        divingSuit.Drop(character);
                    }
                    HumanAIController.ReequipUnequipped();
                    TransitionAfterStowingSuit("suit_stow_abandoned");
                });
        }
    }

    private void ActDroppingLoot()
    {
        if (LootCorpsesHelpers.ShouldRemoveDivingSuit(character, character.CurrentHull, out var leftoverSuit) &&
            leftoverSuit != null)
        {
            leftoverSuit.Drop(character);
            HumanAIController.ReequipUnequipped();
        }

        bool droppedAny = false;
        if (character.Inventory != null && _lootedItemIds.Count > 0)
        {
            var toDrop = character.Inventory
                .FindAllItems(it => it != null && !it.Removed && _lootedItemIds.Contains(it.ID), recursive: true)
                .ToList();

            for (int i = 0; i < toDrop.Count; i++)
            {
                toDrop[i].Drop(character);
                droppedAny = true;
            }
        }

        if (droppedAny)
        {
            character.Speak(
                Localization.Get("improvedbots.lootcorpses.chat.done", "Dropped off loot from outside."),
                identifier: "improvedbots.lootcorpses.done".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
        }

        if (HasBorrowedScooter())
        {
            _returnScooterAttempts = 0;
            _scooterPhaseTimer = ReturnScooterTimeoutSeconds;
            TransitionTo(LootCorpsesPhase.ReturningScooter, "returning_scooter");
        }
        else
        {
            FinishMission(LootCorpsesPhase.Completed);
        }
    }

    private void ActReturningScooter(float deltaTime)
    {
        if (!HasBorrowedScooter())
        {
            RemoveSubObjective(ref _returnScooterMoveObjective);
            RemoveSubObjective(ref _returnScooterGoToObjective);
            FinishMission(LootCorpsesPhase.Completed);
            return;
        }

        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
        _scooterPhaseTimer -= deltaTime;

        if (_scooterPhaseTimer <= 0f || _returnScooterAttempts >= MaxReturnScooterAttempts)
        {
            if (character.CurrentHull != null)
            {
                _borrowedScooter!.Drop(character);
            }
            RemoveSubObjective(ref _returnScooterMoveObjective);
            RemoveSubObjective(ref _returnScooterGoToObjective);
            FinishMission(LootCorpsesPhase.Completed);
            return;
        }

        if (_returnScooterMoveObjective != null || _returnScooterGoToObjective != null)
        {
            return;
        }

        Item scooter = _borrowedScooter!;
        ItemContainer? targetContainer = null;

        if (_scooterOriginContainer != null &&
            !_scooterOriginContainer.Removed &&
            _scooterOriginContainer.Submarine != null &&
            allowedSubs.Contains(_scooterOriginContainer.Submarine) &&
            _scooterOriginContainer.HasAccess(character) &&
            _scooterOriginContainer.GetComponent<ItemContainer>() is { Inventory: not null } originCont &&
            originCont.CanBeContained(scooter) &&
            originCont.Inventory.CanBePut(scooter))
        {
            targetContainer = originCont;
        }
        else if (_scooterOriginContainer != null && !_scooterOriginContainer.Removed)
        {
            targetContainer = LootCorpsesHelpers.FindFallbackScooterContainer(character, scooter, _scooterOriginHull, allowedSubs);
        }

        if (targetContainer != null)
        {
            TryAddSubObjective(
                ref _returnScooterMoveObjective,
                () => new AIObjectiveMoveItem(character, scooter, objectiveManager, targetContainer: targetContainer)
                {
                    DropIfFails = false,
                    AllowToFindDivingGear = false
                },
                onCompleted: () =>
                {
                    RemoveSubObjective(ref _returnScooterMoveObjective);
                    FinishMission(LootCorpsesPhase.Completed);
                },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref _returnScooterMoveObjective);
                    _returnScooterAttempts++;
                });
            return;
        }

        ISpatialEntity? goToTarget = null;
        if (_scooterOriginContainer != null &&
            !_scooterOriginContainer.Removed &&
            _scooterOriginContainer.Submarine != null &&
            allowedSubs.Contains(_scooterOriginContainer.Submarine))
        {
            goToTarget = _scooterOriginContainer;
        }
        else if (_scooterOriginHull != null &&
                 !_scooterOriginHull.Removed &&
                 _scooterOriginSubmarine != null &&
                 allowedSubs.Contains(_scooterOriginSubmarine))
        {
            goToTarget = new OrderTarget(_scooterOriginLocalPos, _scooterOriginHull, creatingFromExistingData: true);
        }

        if (goToTarget == null)
        {
            if (character.CurrentHull != null)
            {
                scooter.Drop(character);
            }
            FinishMission(LootCorpsesPhase.Completed);
            return;
        }

        TryAddSubObjective(
            ref _returnScooterGoToObjective,
            () => new AIObjectiveGoTo(goToTarget, character, objectiveManager, getDivingGearIfNeeded: false, minimumCloseEnoughDistance: 140f)
            {
                AllowGoingOutside = false,
                AlwaysUseEuclideanDistance = false,
                SpeakIfFails = false,
                requiredCondition = _scooterOriginHull != null && !_scooterOriginHull.Removed
                    ? () => character.CurrentHull == _scooterOriginHull
                    : null
            },
            onCompleted: () =>
            {
                RemoveSubObjective(ref _returnScooterGoToObjective);
                if (HasBorrowedScooter())
                {
                    scooter.Drop(character);
                }
                FinishMission(LootCorpsesPhase.Completed);
            },
            onAbandon: () =>
            {
                RemoveSubObjective(ref _returnScooterGoToObjective);
                _returnScooterAttempts++;
            });
    }

    private bool HasBorrowedScooter() =>
        _borrowedScooter != null &&
        !_borrowedScooter.Removed &&
        character.Inventory != null &&
        character.Inventory.Contains(_borrowedScooter);

    private void ReleaseScooterReservation()
    {
        if (_holdingScooterReservation && _borrowedScooter != null)
        {
            LoadoutCoordinator.Reservations.Release(_borrowedScooter.ID, character.ID);
        }
        _holdingScooterReservation = false;
    }

    private void ClearBorrowedScooterTracking()
    {
        ReleaseScooterReservation();
        _borrowedScooter = null;
        _scooterOriginContainer = null;
        _scooterOriginSubmarine = null;
        _scooterOriginHull = null;
        _scooterOriginLocalPos = Vector2.Zero;
    }

    private void ReleaseCurrentCorpseReservation()
    {
        if (_targetCorpse != null)
        {
            LootCorpsesCoordinator.Reservations.Release(_targetCorpse.ID, character.ID);
        }
        LootCorpsesCoordinator.Reservations.ReleaseAllForBot(character.ID);
    }

    private static bool IsAwayTeamReturnOrStowPhase(LootCorpsesPhase phase) =>
        phase is LootCorpsesPhase.ReturningToSub or
        LootCorpsesPhase.MovingToDryHull or
        LootCorpsesPhase.StowingDivingSuit or
        LootCorpsesPhase.DroppingLoot or
        LootCorpsesPhase.ReturningScooter;

    private bool TryCompleteInPlaceForAwayTeam(LootCorpsesPhase next, string reason)
    {
        if (!AwayTeamCoordinator.ShouldCompleteOutsideMissionInPlace(character) ||
            !IsAwayTeamReturnOrStowPhase(next))
        {
            return false;
        }

        ReleaseCurrentCorpseReservation();
        ReleaseScooterReservation();
        RemoveSubObjective(ref _getScooterObjective);
        RemoveSubObjective(ref _findDivingGearObjective);
        RemoveSubObjective(ref _goToObjective);
        RemoveSubObjective(ref _returnObjective);
        RemoveSubObjective(ref _stowSuitObjective);
        RemoveSubObjective(ref _returnScooterMoveObjective);
        RemoveSubObjective(ref _returnScooterGoToObjective);
        _targetCorpse = null;
        _openWaterNav.Reset();
        _exitingHomeSub = false;
        _enteringForeignSub = false;

        LastTransitionReason = reason;
        bool aborted = reason.Contains("low_o2", StringComparison.Ordinal) ||
                       reason.Contains("recalled", StringComparison.Ordinal);
        LogDiag("awayteam_complete_in_place", reason);
        FinishMission(aborted ? LootCorpsesPhase.Aborted : LootCorpsesPhase.Completed);
        AwayTeamCoordinator.EvaluateImmediate();
        return true;
    }

    private void FinishMission(LootCorpsesPhase finalPhase)
    {
        Phase = finalPhase;
        IsCompleted = true;
        LogDiag("finish", $"reason={LastTransitionReason}");
        ReleaseCurrentCorpseReservation();
        ClearBorrowedScooterTracking();
        LootCorpsesCoordinator.OnMissionFinished(character, _lootedItemIds);
        _lootedItemIds.Clear();
    }

    protected override void OnCompleted()
    {
        ReleaseCurrentCorpseReservation();
        ClearBorrowedScooterTracking();
        LootCorpsesCoordinator.OnMissionFinished(character, _lootedItemIds);
        base.OnCompleted();
    }

    protected override void OnAbandon()
    {
        ReleaseCurrentCorpseReservation();
        ClearBorrowedScooterTracking();
        LootCorpsesCoordinator.OnMissionFinished(character, _lootedItemIds);
        base.OnAbandon();
    }

    public override void Reset()
    {
        base.Reset();
        ReleaseCurrentCorpseReservation();
        ClearBorrowedScooterTracking();
        _getScooterObjective = null;
        _findDivingGearObjective = null;
        _goToObjective = null;
        _returnObjective = null;
        _stowSuitObjective = null;
        _returnScooterMoveObjective = null;
        _returnScooterGoToObjective = null;
        _targetCorpse = null;
        _scooterAttempted = false;
    }
}
