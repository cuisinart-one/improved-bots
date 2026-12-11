using System;
using System.Collections.Generic;
using System.Linq;
using ImprovedBots.Common;
using ImprovedBots.Core.LootCorpses;
using ImprovedBots.Core.Looting;
using ImprovedBots.Core.MineResources;
using ImprovedBots.Core.Spatial;
using ImprovedBots.Diagnostics;
using ImprovedBots.AwayTeam;
using ImprovedBots.Loadout;
using ImprovedBots.LootCorpses;
using ImprovedBots.Navigation;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;

namespace ImprovedBots.MineResources;

/// <summary>
/// AI objective driving the Mine Resources mission: optional cutter &amp; scooter pickup,
/// outbound navigation to ores and harvestable plants, plasma-cutter detaching and plant picking,
/// stack-preferring collection, safe return to sub, dry-hull diving suit stowing, floor drop-off,
/// and returning borrowed gear.
/// </summary>
public sealed class MineResourcesObjective : AIObjective
{
    private const float RecheckIntervalSeconds = 1.0f;
    private const float StuckTimeoutSeconds = 8.0f;
    private const float StuckProgressThreshold = 40.0f;
    private const float ReturnStuckTimeoutSeconds = 8.0f;
    private const int MaxResourceGoToAttempts = 3;
    private const int MaxDryHullAttempts = 3;
    private const float GrabGearTimeoutSeconds = 15f;
    private const float ReturnGearTimeoutSeconds = 20f;
    private const int MaxReturnGearAttempts = 2;
    private const float CutStallBeforeRepositionSeconds = 2.2f;
    private const float CutRepositionTimeoutSeconds = 2.5f;
    private const int MaxCutRepositions = 4;
    private const float MaxHarvestDurationSeconds = 28f;
    private const float PlantPickReach = 120f;
    private const float ParkedScooterDriftThreshold = 350f;
    private const float ParkedScooterAbandonDistance = 2000f;
    private const float ParkedScooterRecoverTimeoutSeconds = 12f;

    public override Identifier Identifier { get; set; } = "improvedbots.mineresources".ToIdentifier();
    public override bool ForceRun => true;
    public override bool AllowMultipleInstances => false;
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;

    public override bool KeepDivingGearOn => Phase is
        MineResourcesPhase.SelectingResource or
        MineResourcesPhase.GoingToResource or
        MineResourcesPhase.HarvestingResource or
        MineResourcesPhase.ReturningToSub or
        MineResourcesPhase.MovingToDryHull or
        MineResourcesPhase.StowingDivingSuit;

    public bool IsOutsideMiningPhase => Phase is
        MineResourcesPhase.SelectingResource or
        MineResourcesPhase.GoingToResource or
        MineResourcesPhase.HarvestingResource or
        MineResourcesPhase.ReturningToSub;

    public MineResourcesPhase Phase { get; private set; } = MineResourcesPhase.GrabbingCutter;
    public string LastTransitionReason { get; private set; } = string.Empty;

#if DEBUG
    /// <summary>Test-only snapshot of the last open-water plan (stable enough to log on change).</summary>
    public string DescribeOpenWaterNavForTesting() => _openWaterNav.LastPlanInfo;
#endif

    private Submarine? _homeSub;
    private readonly Character? _issuer;
    private readonly bool _needsCutterAtStart;
    private Item? _targetResource;
    private readonly HashSet<ushort> _minedItemIds = new();
    private readonly HashSet<ushort> _skippedResourceIds = new();
    private readonly Dictionary<ushort, int> _resourceAttempts = new();

    private Item? _borrowedCutter;
    private Item? _cutterOriginContainer;
    private Submarine? _cutterOriginSubmarine;
    private Hull? _cutterOriginHull;
    private Vector2 _cutterOriginLocalPos;
    private bool _cutterAttempted;
    private bool _holdingCutterReservation;
    private bool _cutterUnavailable;

    private Item? _borrowedScooter;
    private Item? _scooterOriginContainer;
    private Submarine? _scooterOriginSubmarine;
    private Hull? _scooterOriginHull;
    private Vector2 _scooterOriginLocalPos;
    private bool _scooterAttempted;
    private bool _holdingScooterReservation;
    private Item? _parkedScooter;
    private float _parkedScooterRecoverTimer;

    private AIObjectiveGetItem? _getCutterObjective;
    private AIObjectiveGetItem? _refuelCutterObjective;
    private Item? _refuelO2Tank;
    private bool _holdingRefuelO2Reservation;
    private bool _cutterRefuelAttempted;
    private AIObjectiveGetItem? _getScooterObjective;
    private AIObjectiveFindDivingGear? _findDivingGearObjective;
    private AIObjectiveGoTo? _goToObjective;
    private AIObjective? _returnObjective;
    private AIObjectiveMoveItem? _stowSuitObjective;
    private AIObjectiveMoveItem? _returnGearMoveObjective;
    private AIObjectiveGoTo? _returnGearGoToObjective;

    private float _recheckTimer;
    private float _stuckTimer;
    private float _retryGoToCooldown;
    private float _gearPhaseTimer;
    private float _harvestTimer;
    private float _cutNoProgressTimer;
    private float _lastDeattachTimer;
    private float _cutAimSweepPhase;
    private float _cutAimSweepOffset;
    private float _cutBarrelOffsetSmoothed;
    private Vector2? _cutRepositionTarget;
    private float _cutRepositionTimer;
    private int _cutRepositionCount;
    private readonly List<Vector2> _failedCutPositions = new();
    private bool _plantPickInitiated;
    private int _dryHullAttempts;
    private int _returnGearAttempts;
    private Vector2 _lastProgressPos;
    private bool _exitingHomeSub;
    private float _airlockNudgeCooldown;
    private bool _returnUseAirlockFallback;
    private float _returnStuckTimer;
    private float _outsideDuration;
    private Vector2 _returnLastProgressPos;
    private float _diagHeartbeatTimer;
    private readonly OpenWaterNavigator _openWaterNav = new();

    private string BuildDiagDetails(string? extra = null)
    {
        string targetInfo = _targetResource != null && !_targetResource.Removed
            ? $"target={_targetResource.Prefab.Identifier}(#{_targetResource.ID},dist={Vector2.Distance(character.WorldPosition, _targetResource.WorldPosition):F0},attached={MineResourcesHelpers.IsLevelResourceAttached(_targetResource)})"
            : "target=none";
        string parkedInfo = _parkedScooter != null && !_parkedScooter.Removed
            ? $"parkedScooter={_parkedScooter.Prefab.Identifier}(dist={Vector2.Distance(character.WorldPosition, _parkedScooter.WorldPosition):F0},t={_parkedScooterRecoverTimer:F1}s)"
            : "parkedScooter=none";
        string navInfo = _openWaterNav.DescribeState(character);
        string baseDetails = $"{targetInfo}; {parkedInfo}; {navInfo}; stuck={_stuckTimer:F1}s; mined={_minedItemIds.Count}";
        return string.IsNullOrEmpty(extra) ? baseDetails : $"{baseDetails}; {extra}";
    }

    private void LogDiag(string evt, string? extra = null) =>
        MissionDiagnosticsLog.Write(character, objectiveManager, "mine", Phase.ToString(), evt, BuildDiagDetails(extra));

    private void TransitionTo(MineResourcesPhase next, string reason)
    {
        if (TryCompleteInPlaceForAwayTeam(next, reason))
        {
            return;
        }

        MineResourcesPhase prev = Phase;
        if (next != MineResourcesPhase.GoingToResource)
        {
            _exitingHomeSub = false;
            RemoveSubObjective(ref _findDivingGearObjective);
        }
        _openWaterNav.Reset();
        if (next == MineResourcesPhase.ReturningToSub)
        {
            _returnUseAirlockFallback = false;
            _returnStuckTimer = 0f;
            _returnLastProgressPos = character.WorldPosition;
        }
        LastTransitionReason = reason;
        Phase = next;
        LogDiag("transition", $"from={prev}; reason={reason}");
    }

    public MineResourcesObjective(
        Character character,
        Character? issuer,
        Submarine? homeSub,
        AIObjectiveManager objectiveManager,
        bool needsCutterAtStart,
        float priorityModifier = 1f)
        : base(character, objectiveManager, priorityModifier)
    {
        _issuer = issuer;
        _homeSub = homeSub;
        _needsCutterAtStart = needsCutterAtStart;
        _lastProgressPos = character.WorldPosition;
        AbandonIfDisallowed = false;
        AbandonWhenCannotCompleteSubObjectives = false;
        LogDiag("start", $"needsCutter={_needsCutterAtStart}");
    }

    protected override float GetPriority()
    {
        if (!IsAllowed ||
            Phase is MineResourcesPhase.Completed or MineResourcesPhase.Aborted ||
            character.Removed ||
            character.IsDead ||
            character.IsPlayer)
        {
            return 0f;
        }

        return AIObjectiveManager.HighestOrderPriority + 1f;
    }

    protected override bool CheckObjectiveState() =>
        Phase is MineResourcesPhase.Completed or MineResourcesPhase.Aborted;

    public void Recall()
    {
        if (Phase is MineResourcesPhase.Completed or MineResourcesPhase.Aborted)
        {
            return;
        }

        ReleaseCurrentResourceReservation();
        ReleaseCutterReservation();
        ReleaseRefuelO2Reservation();
        if (_parkedScooter == null || _parkedScooter != _borrowedScooter)
        {
            ReleaseScooterReservation();
        }
        RemoveSubObjective(ref _getCutterObjective);
        RemoveSubObjective(ref _refuelCutterObjective);
        RemoveSubObjective(ref _getScooterObjective);
        RemoveSubObjective(ref _findDivingGearObjective);
        RemoveSubObjective(ref _goToObjective);
        _targetResource = null;

        if (Phase is MineResourcesPhase.ReturningToSub or
            MineResourcesPhase.MovingToDryHull or
            MineResourcesPhase.StowingDivingSuit or
            MineResourcesPhase.DroppingLoot or
            MineResourcesPhase.ReturningScooter or
            MineResourcesPhase.ReturningCutter)
        {
            return;
        }

        character.Speak(
            Localization.Get("improvedbots.mineresources.chat.recalled", "Returning to the sub."),
            delay: 1f,
            identifier: "improvedbots.mineresources.recalled".ToIdentifier(),
            minDurationBetweenSimilar: 3f);

        _homeSub ??= LootCorpsesHelpers.ResolveHomeSub(character, out _);
        if (character.CurrentHull != null && _homeSub != null && character.Submarine == _homeSub)
        {
            if (_minedItemIds.Count > 0 ||
                LootCorpsesHelpers.HasRemovableDivingSuit(character) ||
                HasBorrowedScooter() ||
                HasBorrowedCutter())
            {
                TransitionTo(MineResourcesPhase.StowingDivingSuit, "recalled_inside");
            }
            else
            {
                FinishMission(MineResourcesPhase.Aborted);
            }
        }
        else
        {
            TransitionTo(MineResourcesPhase.ReturningToSub, "recalled_outside");
        }
    }

    public void CancelImmediately()
    {
        LogDiag("cancel_immediately");
        ReleaseCurrentResourceReservation();
        ReleaseCutterReservation();
        ReleaseRefuelO2Reservation();
        if (_parkedScooter == null || _parkedScooter != _borrowedScooter)
        {
            ReleaseScooterReservation();
        }
        RemoveSubObjective(ref _getCutterObjective);
        RemoveSubObjective(ref _refuelCutterObjective);
        RemoveSubObjective(ref _getScooterObjective);
        RemoveSubObjective(ref _findDivingGearObjective);
        RemoveSubObjective(ref _goToObjective);
        RemoveSubObjective(ref _returnObjective);
        RemoveSubObjective(ref _stowSuitObjective);
        RemoveSubObjective(ref _returnGearMoveObjective);
        RemoveSubObjective(ref _returnGearGoToObjective);
        _targetResource = null;
        FinishMission(MineResourcesPhase.Aborted);
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);

        if (Phase is MineResourcesPhase.Completed or MineResourcesPhase.Aborted ||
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
            if (Phase == MineResourcesPhase.GoingToResource && _exitingHomeSub && _goToObjective != null)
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
        }

        // Barotrauma's AIObjective.TryComplete skips Act() whenever a sub-objective is active,
        // so run safety, arrival, and stuck watchdogs here in Update().
        if (Phase == MineResourcesPhase.GoingToResource && _goToObjective != null)
        {
            MonitorGoingToResource(deltaTime);
        }
        else if (Phase == MineResourcesPhase.ReturningToSub && _returnObjective != null)
        {
            MonitorReturningToSub(deltaTime);
        }
        else if (Phase is MineResourcesPhase.ReturningScooter or MineResourcesPhase.ReturningCutter &&
                 (_returnGearMoveObjective != null || _returnGearGoToObjective != null))
        {
            _gearPhaseTimer -= deltaTime;
            if (_gearPhaseTimer <= 0f)
            {
                Item? itemToDrop = Phase == MineResourcesPhase.ReturningScooter ? _borrowedScooter : _borrowedCutter;
                if (character.CurrentHull != null && itemToDrop != null && !itemToDrop.Removed &&
                    character.Inventory != null && character.Inventory.Contains(itemToDrop))
                {
                    itemToDrop.Drop(character);
                }
                RemoveSubObjective(ref _returnGearMoveObjective);
                RemoveSubObjective(ref _returnGearGoToObjective);
                LogDiag("return_gear_timeout_update");
            }
        }
    }

    private void MonitorGoingToResource(float deltaTime)
    {
        if (_targetResource == null || _targetResource.Removed || _targetResource.ParentInventory != null)
        {
            ReleaseCurrentResourceReservation();
            RemoveSubObjective(ref _goToObjective);
            _targetResource = null;
            TransitionTo(MineResourcesPhase.SelectingResource, "target_removed_or_taken");
            return;
        }

        _recheckTimer -= deltaTime;
        if (_recheckTimer <= 0f)
        {
            _recheckTimer = RecheckIntervalSeconds;
            double now = Timing.TotalTimeUnpaused;
            MineResourcesCoordinator.Reservations.Renew(_targetResource.ID, character.ID, now);

            if (character.CurrentHull == null && LootCorpsesHelpers.IsLowOxygenOrHealth(character))
            {
                ReleaseCurrentResourceReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetResource = null;
                character.Speak(
                    Localization.Get("improvedbots.mineresources.chat.lowsafety", "Low on oxygen or hurt, returning to the sub."),
                    identifier: "improvedbots.mineresources.lowsafety".ToIdentifier(),
                    minDurationBetweenSimilar: 5f);
                TransitionTo(MineResourcesPhase.ReturningToSub, "low_o2_or_health");
                return;
            }

            _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out _);
            bool includePlants = MineResourcesSettings.IncludePlants;
            bool hasUsableCutter = !_cutterUnavailable && MineResourcesHelpers.HasUsablePlasmaCutter(character);
            if (_homeSub == null || !MineResourcesHelpers.IsEligibleResourceItem(_targetResource, character, includePlants))
            {
                ReleaseCurrentResourceReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetResource = null;
                TransitionTo(MineResourcesPhase.SelectingResource, "target_ineligible");
                return;
            }

            var bounds = LootCorpsesHelpers.GetSubWorldBounds(_homeSub);
            float hysteresisDisplay = MineResourcesConfig.ActiveTargetHysteresisMeters * MineResourcesConfig.DisplayUnitsPerMeter;
            var snapshot = new ResourceCandidateSnapshot(
                _targetResource.ID,
                _targetResource.WorldPosition.X,
                _targetResource.WorldPosition.Y,
                MineResourcesHelpers.RequiresPlasmaCutter(_targetResource),
                _targetResource.HasTag(MineResourcesHelpers.PlantTag),
                _targetResource.Submarine != null || _targetResource.CurrentHull != null);

            if (!ResourceTargetSelector.IsStillValidActiveTarget(
                    in snapshot,
                    bounds,
                    MineResourcesSettings.RangeDisplayUnits,
                    hysteresisDisplay,
                    hasUsableCutter,
                    includePlants,
                    character.ID,
                    MineResourcesCoordinator.Reservations,
                    now))
            {
                ReleaseCurrentResourceReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetResource = null;
                TransitionTo(MineResourcesPhase.SelectingResource, "target_out_of_range");
                return;
            }
        }

        float harvestReach = GetHarvestReach(_targetResource);
        if (character.CurrentHull == null &&
            Vector2.DistanceSquared(character.WorldPosition, _targetResource.WorldPosition) <= harvestReach * harvestReach &&
            character.CanSeeTarget(_targetResource))
        {
            RemoveSubObjective(ref _goToObjective);
            BeginHarvesting();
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
                    _skippedResourceIds.Add(_targetResource.ID);
                    ReleaseCurrentResourceReservation();
                    RemoveSubObjective(ref _goToObjective);
                    _targetResource = null;
                    TransitionTo(MineResourcesPhase.SelectingResource, "stuck_timeout");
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
            TransitionTo(MineResourcesPhase.StowingDivingSuit, "returned_to_sub");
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
        if (_parkedScooter != null && ShouldRecoverParkedScooterNow())
        {
            if (ActRecoverParkedScooter(deltaTime))
            {
                return;
            }
        }

        switch (Phase)
        {
            case MineResourcesPhase.GrabbingCutter:
                ActGrabbingCutter(deltaTime);
                break;
            case MineResourcesPhase.GrabbingScooter:
                ActGrabbingScooter(deltaTime);
                break;
            case MineResourcesPhase.SelectingResource:
                ActSelectingResource();
                break;
            case MineResourcesPhase.GoingToResource:
                ActGoingToResource(deltaTime);
                break;
            case MineResourcesPhase.HarvestingResource:
                ActHarvestingResource(deltaTime);
                break;
            case MineResourcesPhase.ReturningToSub:
                ActReturningToSub(deltaTime);
                break;
            case MineResourcesPhase.MovingToDryHull:
                ActMovingToDryHull();
                break;
            case MineResourcesPhase.StowingDivingSuit:
                ActStowingDivingSuit();
                break;
            case MineResourcesPhase.DroppingLoot:
                ActDroppingLoot();
                break;
            case MineResourcesPhase.ReturningScooter:
                ActReturningScooter(deltaTime);
                break;
            case MineResourcesPhase.ReturningCutter:
                ActReturningCutter(deltaTime);
                break;
        }
    }

    private void ActGrabbingCutter(float deltaTime)
    {
        if (_cutterAttempted || !_needsCutterAtStart)
        {
            ReleaseCutterReservation();
            ReleaseRefuelO2Reservation();
            _cutterAttempted = true;
            TransitionTo(MineResourcesPhase.GrabbingScooter, "skip_cutter");
            return;
        }

        // If the bot already carries a fueled plasma cutter, we're ready immediately.
        if (MineResourcesHelpers.FindPlasmaCutterInInventory(character, requireFueled: true) != null)
        {
            ReleaseCutterReservation();
            ReleaseRefuelO2Reservation();
            RemoveSubObjective(ref _getCutterObjective);
            RemoveSubObjective(ref _refuelCutterObjective);
            _cutterAttempted = true;
            TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_already_fueled");
            return;
        }

        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);

        // If the bot already carries an unfueled plasma cutter (either owned or just borrowed),
        // refuel it now — first from inventory, otherwise by grabbing an oxygen tank from the sub
        // (oxygen tank shelves, lockers, cabinets, or floor) BEFORE putting on a diving suit.
        Item? carriedCutter = MineResourcesHelpers.FindPlasmaCutterInInventory(character, requireFueled: false);
        if (carriedCutter != null)
        {
            ReleaseCutterReservation();
            RemoveSubObjective(ref _getCutterObjective);

            if (MineResourcesHelpers.TryRefuelCutterFromInventory(character, carriedCutter))
            {
                ReleaseRefuelO2Reservation();
                RemoveSubObjective(ref _refuelCutterObjective);
                _cutterAttempted = true;
                LogDiag("cutter_refueled_from_inventory");
                TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_refueled");
                return;
            }

            if (_cutterRefuelAttempted || character.CurrentHull == null)
            {
                ReleaseRefuelO2Reservation();
                RemoveSubObjective(ref _refuelCutterObjective);
                _cutterAttempted = true;
                _cutterUnavailable = !MineResourcesHelpers.HasUsablePlasmaCutter(character);
                TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_no_oxygen_available");
                return;
            }

            if (_refuelO2Tank == null)
            {
                double now = Timing.TotalTimeUnpaused;
                Item? o2Tank = MineResourcesHelpers.FindBestOxygenTankOnSub(character, allowedSubs, now);
                if (o2Tank == null || !LoadoutCoordinator.Reservations.TryReserve(o2Tank.ID, character.ID, now))
                {
                    _cutterRefuelAttempted = true;
                    _cutterAttempted = true;
                    _cutterUnavailable = !MineResourcesHelpers.HasUsablePlasmaCutter(character);
                    LogDiag("cutter_refuel_no_sub_oxygen");
                    TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_no_oxygen_available");
                    return;
                }

                _refuelO2Tank = o2Tank;
                _holdingRefuelO2Reservation = true;
                _gearPhaseTimer = GrabGearTimeoutSeconds;
                LogDiag("cutter_refuel_grab_o2_start", $"o2={o2Tank.Prefab.Identifier}(#{o2Tank.ID},cond={o2Tank.ConditionPercentage:F0}%,container={o2Tank.Container?.Prefab.Identifier.Value ?? "floor"})");
            }

            if (_refuelO2Tank.Removed ||
                (_refuelO2Tank.GetRootInventoryOwner() is Character o2Owner && o2Owner != character) ||
                _gearPhaseTimer <= 0f)
            {
                ReleaseRefuelO2Reservation();
                _refuelO2Tank = null;
                RemoveSubObjective(ref _refuelCutterObjective);
                _cutterRefuelAttempted = true;
                _cutterAttempted = true;
                _cutterUnavailable = !MineResourcesHelpers.HasUsablePlasmaCutter(character);
                TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_refuel_failed");
                return;
            }

            _gearPhaseTimer -= deltaTime;
            LoadoutCoordinator.Reservations.TryReserve(_refuelO2Tank.ID, character.ID, Timing.TotalTimeUnpaused);

            if (_refuelCutterObjective == null)
            {
                Item targetTank = _refuelO2Tank;
                TryAddSubObjective(
                    ref _refuelCutterObjective,
                    () => new AIObjectiveGetItem(character, targetTank, objectiveManager, equip: false)
                    {
                        AllowToFindDivingGear = false,
                        AllowStealing = false
                    },
                    onCompleted: () =>
                    {
                        RemoveSubObjective(ref _refuelCutterObjective);
                        ReleaseRefuelO2Reservation();
                        _refuelO2Tank = null;
                        _cutterRefuelAttempted = true;
                        Item? cutterNow = MineResourcesHelpers.FindPlasmaCutterInInventory(character, requireFueled: false);
                        if (cutterNow != null)
                        {
                            MineResourcesHelpers.TryRefuelCutterFromInventory(character, cutterNow);
                        }
                        LogDiag("cutter_refuel_o2_completed", $"fueled={MineResourcesHelpers.IsCutterFueled(cutterNow)}");
                        _cutterAttempted = true;
                        _cutterUnavailable = !MineResourcesHelpers.HasUsablePlasmaCutter(character);
                        TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_refuel_completed");
                    },
                    onAbandon: () =>
                    {
                        RemoveSubObjective(ref _refuelCutterObjective);
                        ReleaseRefuelO2Reservation();
                        _refuelO2Tank = null;
                        _cutterRefuelAttempted = true;
                        LogDiag("cutter_refuel_o2_abandoned");
                        _cutterAttempted = true;
                        _cutterUnavailable = !MineResourcesHelpers.HasUsablePlasmaCutter(character);
                        TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_refuel_abandoned");
                    });
            }
            return;
        }

        if (_borrowedCutter == null)
        {
            double now = Timing.TotalTimeUnpaused;
            Item? cutter = MineResourcesHelpers.FindBestAvailableCutterOnSub(character, allowedSubs, now);
            if (cutter == null || !LoadoutCoordinator.Reservations.TryReserve(cutter.ID, character.ID, now))
            {
                _cutterAttempted = true;
                _cutterUnavailable = !MineResourcesHelpers.HasUsablePlasmaCutter(character);
                TransitionTo(MineResourcesPhase.GrabbingScooter, "no_cutter_available");
                return;
            }

            _borrowedCutter = cutter;
            _holdingCutterReservation = true;
            _cutterOriginContainer = cutter.Container;
            _cutterOriginSubmarine = cutter.Submarine;
            _cutterOriginHull = (cutter.GetRootInventoryOwner() as Item)?.CurrentHull ?? cutter.CurrentHull;
            _cutterOriginLocalPos = (cutter.GetRootInventoryOwner() as Item)?.Position ?? cutter.Position;
            _gearPhaseTimer = GrabGearTimeoutSeconds;
        }

        if (HasBorrowedCutter())
        {
            ReleaseCutterReservation();
            RemoveSubObjective(ref _getCutterObjective);
            if (MineResourcesHelpers.TryRefuelCutterFromInventory(character, _borrowedCutter))
            {
                _cutterAttempted = true;
                TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_grabbed");
            }
            // Otherwise stay in GrabbingCutter so the carriedCutter branch above grabs an O2 tank from the sub!
            return;
        }

        if (_borrowedCutter.Removed ||
            (_borrowedCutter.GetRootInventoryOwner() is Character owner && owner != character) ||
            _gearPhaseTimer <= 0f)
        {
            ClearBorrowedCutterTracking();
            RemoveSubObjective(ref _getCutterObjective);
            _cutterAttempted = true;
            _cutterUnavailable = !MineResourcesHelpers.HasUsablePlasmaCutter(character);
            TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_grab_failed");
            return;
        }

        _gearPhaseTimer -= deltaTime;
        LoadoutCoordinator.Reservations.TryReserve(_borrowedCutter.ID, character.ID, Timing.TotalTimeUnpaused);

        if (_getCutterObjective == null)
        {
            Item targetCutter = _borrowedCutter;
            TryAddSubObjective(
                ref _getCutterObjective,
                () => new AIObjectiveGetItem(character, targetCutter, objectiveManager, equip: false)
                {
                    AllowToFindDivingGear = false,
                    AllowStealing = false
                },
                onCompleted: () =>
                {
                    RemoveSubObjective(ref _getCutterObjective);
                    if (!HasBorrowedCutter())
                    {
                        ClearBorrowedCutterTracking();
                        _cutterAttempted = true;
                        TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_get_completed");
                    }
                    else
                    {
                        ReleaseCutterReservation();
                        if (MineResourcesHelpers.TryRefuelCutterFromInventory(character, _borrowedCutter!))
                        {
                            _cutterAttempted = true;
                            TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_get_completed");
                        }
                        // If the borrowed cutter is empty and the bot has no pocket O2, remain in
                        // GrabbingCutter so the next tick grabs an O2 tank from sub shelves/lockers.
                    }
                },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref _getCutterObjective);
                    if (!HasBorrowedCutter())
                    {
                        ClearBorrowedCutterTracking();
                    }
                    else
                    {
                        ReleaseCutterReservation();
                    }
                    _cutterAttempted = true;
                    _cutterUnavailable = !MineResourcesHelpers.HasUsablePlasmaCutter(character);
                    TransitionTo(MineResourcesPhase.GrabbingScooter, "cutter_get_abandoned");
                });
        }
    }

    private void ActGrabbingScooter(float deltaTime)
    {
        if (_scooterAttempted || !MineResourcesSettings.UseDivingScooter || LootCorpsesHelpers.BotHasScooter(character))
        {
            ReleaseScooterReservation();
            _scooterAttempted = true;
            TransitionTo(MineResourcesPhase.SelectingResource, "skip_scooter");
            return;
        }

        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
        if (_borrowedScooter == null)
        {
            double now = Timing.TotalTimeUnpaused;
            Item? scooter = MineResourcesHelpers.FindScooterToGrabForMining(character, _homeSub, allowedSubs, now);
            if (scooter == null || !LoadoutCoordinator.Reservations.TryReserve(scooter.ID, character.ID, now))
            {
                _scooterAttempted = true;
                TransitionTo(MineResourcesPhase.SelectingResource, "no_scooter_available");
                return;
            }

            _borrowedScooter = scooter;
            _holdingScooterReservation = true;
            _scooterOriginContainer = scooter.Container;
            _scooterOriginSubmarine = scooter.Submarine;
            _scooterOriginHull = (scooter.GetRootInventoryOwner() as Item)?.CurrentHull ?? scooter.CurrentHull;
            _scooterOriginLocalPos = (scooter.GetRootInventoryOwner() as Item)?.Position ?? scooter.Position;
            _gearPhaseTimer = GrabGearTimeoutSeconds;
        }

        if (_borrowedCutter != null &&
            !_borrowedCutter.Removed &&
            _borrowedScooter?.OwnInventory != null &&
            _borrowedCutter.ParentInventory == _borrowedScooter.OwnInventory)
        {
            // Move a borrowed plasma cutter out of the cargo scooter now that pockets are clear,
            // before returning the cargo scooter to its storage container.
            character.TryPutItemInAnySlot(_borrowedCutter);
        }

        if (HasBorrowedScooter())
        {
            ReleaseScooterReservation();
            RemoveSubObjective(ref _getScooterObjective);
            _scooterAttempted = true;
            TransitionTo(MineResourcesPhase.SelectingResource, "scooter_grabbed");
            return;
        }

        if (_borrowedScooter == null ||
            _borrowedScooter.Removed ||
            (_borrowedScooter.GetRootInventoryOwner() is Character owner && owner != character) ||
            _gearPhaseTimer <= 0f)
        {
            ClearBorrowedScooterTracking();
            RemoveSubObjective(ref _getScooterObjective);
            _scooterAttempted = true;
            TransitionTo(MineResourcesPhase.SelectingResource, "scooter_grab_failed");
            return;
        }

        _gearPhaseTimer -= deltaTime;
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
                    TransitionTo(MineResourcesPhase.SelectingResource, "scooter_get_completed");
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
                    TransitionTo(MineResourcesPhase.SelectingResource, "scooter_get_abandoned");
                });
        }
    }

    private void ActSelectingResource()
    {
        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
        if (_homeSub == null)
        {
            FinishMission(MineResourcesPhase.Aborted);
            return;
        }

        if (character.CurrentHull == null && LootCorpsesHelpers.IsLowOxygenOrHealth(character))
        {
            character.Speak(
                Localization.Get("improvedbots.mineresources.chat.lowsafety", "Low on oxygen or hurt, returning to the sub."),
                identifier: "improvedbots.mineresources.lowsafety".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
            TransitionTo(MineResourcesPhase.ReturningToSub, "low_o2_or_health");
            return;
        }

        double now = Timing.TotalTimeUnpaused;
        MineResourcesCoordinator.Reservations.PruneExpired(now);

        bool hasUsableCutter = !_cutterUnavailable && MineResourcesHelpers.HasUsablePlasmaCutter(character);
        bool includePlants = MineResourcesSettings.IncludePlants;
        var bounds = LootCorpsesHelpers.GetSubWorldBounds(_homeSub);
        var snapshots = MineResourcesHelpers.GatherResourceSnapshots(character, includePlants, out var itemById);

        // Filter out resources the bot cannot currently fit in inventory.
        var botSlots = LootCorpsesHelpers.BuildBotSlotSnapshots(character, itemById.Values.ToList(), out _);
        bool hasEmptySlot = LootItemSelector.HasAnyEmptySlot(botSlots);

        var carryableSnapshots = new List<ResourceCandidateSnapshot>(snapshots.Count);
        bool sawAnyEligibleInRange = false;
        bool sawAnyBlockedOnlyByCutter = false;

        for (int i = 0; i < snapshots.Count; i++)
        {
            var s = snapshots[i];
            if (!ResourceTargetSelector.IsEligible(
                    in s,
                    bounds,
                    MineResourcesSettings.RangeDisplayUnits,
                    hasUsableCutter: true,
                    includePlants,
                    character.ID,
                    MineResourcesCoordinator.Reservations,
                    _skippedResourceIds,
                    now))
            {
                continue;
            }

            if (s.RequiresPlasmaCutter && !hasUsableCutter)
            {
                sawAnyBlockedOnlyByCutter = true;
                continue;
            }

            sawAnyEligibleInRange = true;
            if (!hasEmptySlot && itemById.TryGetValue(s.ItemId, out var candItem))
            {
                var candList = LootCorpsesHelpers.ToCandidateItems(new[] { candItem });
                if (!LootItemSelector.CanAnyItemFit(candList, botSlots))
                {
                    continue;
                }
            }

            carryableSnapshots.Add(s);
        }

        var chosen = ResourceTargetSelector.SelectNearest(
            carryableSnapshots,
            character.WorldPosition.X,
            character.WorldPosition.Y,
            bounds,
            MineResourcesSettings.RangeDisplayUnits,
            hasUsableCutter,
            includePlants,
            character.ID,
            MineResourcesCoordinator.Reservations,
            _skippedResourceIds,
            now);

        if (chosen.HasValue &&
            itemById.TryGetValue(chosen.Value.ItemId, out var resource) &&
            MineResourcesCoordinator.Reservations.TryReserve(resource.ID, character.ID, now))
        {
            _targetResource = resource;
            _recheckTimer = RecheckIntervalSeconds;
            _stuckTimer = 0f;
            _lastProgressPos = character.WorldPosition;
            TransitionTo(MineResourcesPhase.GoingToResource, "selected_resource");
            return;
        }

        // Speak a clear reason for ending the mining loop before heading back.
        if (sawAnyEligibleInRange && carryableSnapshots.Count == 0)
        {
            character.Speak(
                Localization.Get("improvedbots.mineresources.chat.inventoryfull", "Inventory full, returning to the sub."),
                identifier: "improvedbots.mineresources.inventoryfull".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
        }
        else if (sawAnyBlockedOnlyByCutter)
        {
            character.Speak(
                Localization.Get("improvedbots.mineresources.chat.cutterempty", "My plasma cutter is out of oxygen, returning to the sub."),
                identifier: "improvedbots.mineresources.cutterempty".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
        }
        else if (character.CurrentHull == null)
        {
            character.Speak(
                Localization.Get("improvedbots.mineresources.chat.allcleared", "No more reachable resources nearby, returning to the sub."),
                identifier: "improvedbots.mineresources.allcleared".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
        }

        if (character.CurrentHull != null && allowedSubs.Contains(character.Submarine!))
        {
            if (_minedItemIds.Count > 0 ||
                LootCorpsesHelpers.HasRemovableDivingSuit(character) ||
                HasBorrowedScooter() ||
                HasBorrowedCutter())
            {
                TransitionTo(MineResourcesPhase.StowingDivingSuit, "no_more_resources_inside");
            }
            else
            {
                LastTransitionReason = "no_more_resources_done";
                FinishMission(MineResourcesPhase.Completed);
            }
        }
        else
        {
            TransitionTo(MineResourcesPhase.ReturningToSub, "no_more_resources_outside");
        }
    }

    private void ActGoingToResource(float deltaTime)
    {
        if (_targetResource == null || _targetResource.Removed || _targetResource.ParentInventory != null)
        {
            ReleaseCurrentResourceReservation();
            RemoveSubObjective(ref _goToObjective);
            _targetResource = null;
            TransitionTo(MineResourcesPhase.SelectingResource, "target_removed_or_taken");
            return;
        }

        _recheckTimer -= deltaTime;
        if (_recheckTimer <= 0f)
        {
            _recheckTimer = RecheckIntervalSeconds;
            double now = Timing.TotalTimeUnpaused;
            MineResourcesCoordinator.Reservations.Renew(_targetResource.ID, character.ID, now);

            if (character.CurrentHull == null && LootCorpsesHelpers.IsLowOxygenOrHealth(character))
            {
                ReleaseCurrentResourceReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetResource = null;
                character.Speak(
                    Localization.Get("improvedbots.mineresources.chat.lowsafety", "Low on oxygen or hurt, returning to the sub."),
                    identifier: "improvedbots.mineresources.lowsafety".ToIdentifier(),
                    minDurationBetweenSimilar: 5f);
                TransitionTo(MineResourcesPhase.ReturningToSub, "low_o2_or_health");
                return;
            }

            _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out _);
            bool includePlants = MineResourcesSettings.IncludePlants;
            bool hasUsableCutter = !_cutterUnavailable && MineResourcesHelpers.HasUsablePlasmaCutter(character);
            if (_homeSub == null || !MineResourcesHelpers.IsEligibleResourceItem(_targetResource, character, includePlants))
            {
                ReleaseCurrentResourceReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetResource = null;
                TransitionTo(MineResourcesPhase.SelectingResource, "target_ineligible");
                return;
            }

            var bounds = LootCorpsesHelpers.GetSubWorldBounds(_homeSub);
            float hysteresisDisplay = MineResourcesConfig.ActiveTargetHysteresisMeters * MineResourcesConfig.DisplayUnitsPerMeter;
            var snapshot = new ResourceCandidateSnapshot(
                _targetResource.ID,
                _targetResource.WorldPosition.X,
                _targetResource.WorldPosition.Y,
                MineResourcesHelpers.RequiresPlasmaCutter(_targetResource),
                _targetResource.HasTag(MineResourcesHelpers.PlantTag),
                _targetResource.Submarine != null || _targetResource.CurrentHull != null);

            if (!ResourceTargetSelector.IsStillValidActiveTarget(
                    in snapshot,
                    bounds,
                    MineResourcesSettings.RangeDisplayUnits,
                    hysteresisDisplay,
                    hasUsableCutter,
                    includePlants,
                    character.ID,
                    MineResourcesCoordinator.Reservations,
                    now))
            {
                ReleaseCurrentResourceReservation();
                RemoveSubObjective(ref _goToObjective);
                _targetResource = null;
                TransitionTo(MineResourcesPhase.SelectingResource, "target_out_of_range");
                return;
            }
        }

        float harvestReach = GetHarvestReach(_targetResource);
        if (character.CurrentHull == null &&
            Vector2.DistanceSquared(character.WorldPosition, _targetResource.WorldPosition) <= harvestReach * harvestReach &&
            character.CanSeeTarget(_targetResource))
        {
            RemoveSubObjective(ref _goToObjective);
            BeginHarvesting();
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
                    _skippedResourceIds.Add(_targetResource.ID);
                    ReleaseCurrentResourceReservation();
                    RemoveSubObjective(ref _goToObjective);
                    _targetResource = null;
                    TransitionTo(MineResourcesPhase.SelectingResource, "stuck_timeout");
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
            // OUTSIDE IN OPEN WATER: unified 2D A* navigator routes smoothly around subs, wrecks, cave walls,
            // and hazards (spikes, seaweed, vents) — and cuts through destructible ice blocks / spikes if needed.
            if (character.CurrentHull == null)
            {
                bool canBreak = !_cutterUnavailable && MineResourcesHelpers.HasUsablePlasmaCutter(character);
                var status = _openWaterNav.Step(
                    character,
                    _targetResource.WorldPosition,
                    goalAcceptanceRadius: MathF.Max(harvestReach * 0.9f, 110f),
                    deltaTime,
                    allowScooter: MineResourcesSettings.UseDivingScooter,
                    canBreakObstacles: canBreak);

                if (status == OpenWaterNavStatus.BreakObstacle)
                {
                    Item? nonPocketableScooter = MineResourcesHelpers.FindEquippedNonPocketableScooter(character);
                    if (nonPocketableScooter != null)
                    {
                        nonPocketableScooter.Drop(character);
                        _parkedScooter = nonPocketableScooter;
                        _parkedScooterRecoverTimer = 0f;
                        LogDiag("scooter_parked_for_obstacle", $"scooter={nonPocketableScooter.Prefab.Identifier}(#{nonPocketableScooter.ID})");
                    }

                    var cutResult = _openWaterNav.CutPendingObstacle(character, deltaTime);
                    if (cutResult == ObstacleCutResult.Destroyed)
                    {
                        LogDiag("obstacle_broken", _openWaterNav.LastPlanInfo);
                    }
                    else if (cutResult is ObstacleCutResult.CannotCut or ObstacleCutResult.TimedOut)
                    {
                        LogDiag("obstacle_cut_failed", $"result={cutResult}; {_openWaterNav.LastPlanInfo}");
                        _skippedResourceIds.Add(_targetResource.ID);
                        ReleaseCurrentResourceReservation();
                        _targetResource = null;
                        TransitionTo(MineResourcesPhase.SelectingResource, "obstacle_cut_failed");
                    }
                    return;
                }

                if (status == OpenWaterNavStatus.Arrived)
                {
                    BeginHarvesting();
                }
                else if (status == OpenWaterNavStatus.Unreachable)
                {
                    LogDiag("astar_unreachable_resource", _openWaterNav.LastPlanInfo);
                    _skippedResourceIds.Add(_targetResource.ID);
                    ReleaseCurrentResourceReservation();
                    _targetResource = null;
                    TransitionTo(MineResourcesPhase.SelectingResource, "astar_unreachable");
                }
                return;
            }

            _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
            bool insideHomeSub = character.CurrentHull != null &&
                                 character.Submarine != null &&
                                 allowedSubs.Contains(character.Submarine);

            // Explicitly put on a diving suit first while inside the sub.
            if (insideHomeSub && !character.IsImmuneToPressure &&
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
                                Localization.Get("improvedbots.mineresources.chat.nodivinggear", "Cannot go outside to mine without a diving suit and oxygen."),
                                identifier: "improvedbots.mineresources.nodivinggear".ToIdentifier(),
                                minDurationBetweenSimilar: 10f);
                            ReleaseCurrentResourceReservation();
                            _targetResource = null;
                            LastTransitionReason = "find_diving_gear_abandoned";
                            FinishMission(MineResourcesPhase.Aborted);
                        }
                    });
                return;
            }

            // Inside our home sub: use vanilla AIObjectiveGoTo to walk out the nearest exterior airlock waypoint,
            // then hand off to OpenWaterNavigator the instant we step into open water.
            if (insideHomeSub && _homeSub != null)
            {
                WayPoint? exitWp = OutsideNavigationHelpers.FindNearestExteriorWaypoint(_homeSub, _targetResource.WorldPosition);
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
                            if (_targetResource != null)
                            {
                                _skippedResourceIds.Add(_targetResource.ID);
                            }
                            ReleaseCurrentResourceReservation();
                            _targetResource = null;
                            TransitionTo(MineResourcesPhase.SelectingResource, "exit_home_sub_failed");
                        });
                    return;
                }
            }

            // Fallback if inside a non-home sub/wreck: exit it first.
            if (character.Submarine != null)
            {
                ISpatialEntity? subExit = OutsideNavigationHelpers.FindBestSubEntryTarget(character, character.Submarine, _targetResource.WorldPosition);
                if (subExit != null)
                {
                    _exitingHomeSub = true;
                    TryAddSubObjective(
                        ref _goToObjective,
                        () => new AIObjectiveGoTo(subExit, character, objectiveManager, repeat: false, getDivingGearIfNeeded: false, minimumCloseEnoughDistance: 60f)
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
                            _skippedResourceIds.Add(_targetResource.ID);
                            ReleaseCurrentResourceReservation();
                            _targetResource = null;
                            TransitionTo(MineResourcesPhase.SelectingResource, "exit_sub_failed");
                        });
                }
            }
        }
    }

    private void BeginHarvesting()
    {
        _harvestTimer = 0f;
        _cutNoProgressTimer = 0f;
        _lastDeattachTimer = _targetResource != null ? MineResourcesHelpers.GetDeattachTimer(_targetResource) : 0f;
        _cutAimSweepPhase = 0f;
        _cutAimSweepOffset = 0f;
        _cutBarrelOffsetSmoothed = 0f;
        _cutRepositionTarget = null;
        _cutRepositionTimer = 0f;
        _cutRepositionCount = 0;
        _failedCutPositions.Clear();
        _plantPickInitiated = false;
        TransitionTo(MineResourcesPhase.HarvestingResource, "arrived_at_resource");
    }

    private void ActHarvestingResource(float deltaTime)
    {
        if (_targetResource == null || _targetResource.Removed)
        {
            ReleaseCurrentResourceReservation();
            _targetResource = null;
            TransitionTo(MineResourcesPhase.SelectingResource, "resource_removed");
            return;
        }

        // Already collected into this bot's inventory (e.g. plant Pick coroutine completed).
        if (_targetResource.IsOwnedBy(character))
        {
            OnResourceCollected(_targetResource);
            return;
        }

        // Taken by someone else.
        if (_targetResource.ParentInventory != null)
        {
            ReleaseCurrentResourceReservation();
            _targetResource = null;
            TransitionTo(MineResourcesPhase.SelectingResource, "resource_taken_by_other");
            return;
        }

        if (character.CurrentHull == null && LootCorpsesHelpers.IsLowOxygenOrHealth(character))
        {
            ReleaseCurrentResourceReservation();
            _targetResource = null;
            character.Speak(
                Localization.Get("improvedbots.mineresources.chat.lowsafety", "Low on oxygen or hurt, returning to the sub."),
                identifier: "improvedbots.mineresources.lowsafety".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
            TransitionTo(MineResourcesPhase.ReturningToSub, "low_o2_or_health_harvest");
            return;
        }

        _harvestTimer += deltaTime;
        if (_harvestTimer >= MaxHarvestDurationSeconds)
        {
            _skippedResourceIds.Add(_targetResource.ID);
            ReleaseCurrentResourceReservation();
            _targetResource = null;
            TransitionTo(MineResourcesPhase.SelectingResource, "harvest_timeout");
            return;
        }

        double now = Timing.TotalTimeUnpaused;
        MineResourcesCoordinator.Reservations.Renew(_targetResource.ID, character.ID, now);

        // Case 1: Attached ore requiring plasma cutter.
        if (MineResourcesHelpers.RequiresPlasmaCutter(_targetResource))
        {
            ActCutAttachedOre(deltaTime);
            return;
        }

        // Case 2: Attached harvestable plant requiring Pickable interaction.
        if (_targetResource.HasTag(MineResourcesHelpers.PlantTag))
        {
            var pickable = MineResourcesHelpers.GetHandPickablePlant(_targetResource);
            if (pickable != null && (pickable.IsAttached || pickable.PickingTime > 0f))
            {
                float dist = Vector2.Distance(character.WorldPosition, _targetResource.WorldPosition);
                if (dist > PlantPickReach * 1.5f)
                {
                    TransitionTo(MineResourcesPhase.GoingToResource, "drifted_from_plant");
                    return;
                }

                character.AIController.SteeringManager.Reset();
                if (dist > PlantPickReach * 0.6f)
                {
                    Vector2 dir = _targetResource.WorldPosition - character.WorldPosition;
                    if (dir.LengthSquared() > 1f)
                    {
                        character.AIController.SteeringManager.SteeringManual(deltaTime, Vector2.Normalize(dir));
                    }
                }

                if (!_plantPickInitiated || character.PickingItem != _targetResource)
                {
                    pickable.Pick(character);
                    _plantPickInitiated = true;
                }
                return;
            }
        }

        // Case 3: Loose / detached ore or instant-pick plant — transfer directly into inventory/containers.
        float pickupReach = Math.Max(Character.MaxCharacterInteractionDistance, 140f);
        if (Vector2.DistanceSquared(character.WorldPosition, _targetResource.WorldPosition) > pickupReach * pickupReach)
        {
            TransitionTo(MineResourcesPhase.GoingToResource, "drifted_from_loose_resource");
            return;
        }

        if (MineResourcesHelpers.TryPickUpLooseResource(character, _targetResource))
        {
            OnResourceCollected(_targetResource);
            return;
        }

        // Inventory could not fit this item -> full.
        ReleaseCurrentResourceReservation();
        _targetResource = null;
        character.Speak(
            Localization.Get("improvedbots.mineresources.chat.inventoryfull", "Inventory full, returning to the sub."),
            identifier: "improvedbots.mineresources.inventoryfull".ToIdentifier(),
            minDurationBetweenSimilar: 5f);
        TransitionTo(MineResourcesPhase.ReturningToSub, "inventory_full");
    }

    private void ActCutAttachedOre(float deltaTime)
    {
        Item? cutter = MineResourcesHelpers.FindPlasmaCutterInInventory(character, requireFueled: true);
        if (cutter == null)
        {
            Item? unfueled = MineResourcesHelpers.FindPlasmaCutterInInventory(character, requireFueled: false);
            if (unfueled != null && MineResourcesHelpers.TryRefuelCutterFromInventory(character, unfueled))
            {
                cutter = unfueled;
            }
        }

        if (cutter == null)
        {
            _cutterUnavailable = true;
            ReleaseCurrentResourceReservation();
            _targetResource = null;
            TransitionTo(MineResourcesPhase.SelectingResource, "cutter_empty");
            return;
        }

        var repairTool = cutter.GetComponent<RepairTool>();
        if (repairTool == null)
        {
            _cutterUnavailable = true;
            ReleaseCurrentResourceReservation();
            _targetResource = null;
            TransitionTo(MineResourcesPhase.SelectingResource, "cutter_missing_repairtool");
            return;
        }

        Item? nonPocketableScooter = MineResourcesHelpers.FindEquippedNonPocketableScooter(character);
        if (nonPocketableScooter != null)
        {
            // Two-handed cargo scooters cannot fit in pocket slots; park neutrally buoyant beside the bot while cutting.
            nonPocketableScooter.Drop(character);
            _parkedScooter = nonPocketableScooter;
            _parkedScooterRecoverTimer = 0f;
            LogDiag("scooter_parked", $"scooter={nonPocketableScooter.Prefab.Identifier}(#{nonPocketableScooter.ID})");
        }

        if (!MineResourcesHelpers.TryEquipPlasmaCutter(character, cutter))
        {
            _skippedResourceIds.Add(_targetResource!.ID);
            ReleaseCurrentResourceReservation();
            _targetResource = null;
            TransitionTo(MineResourcesPhase.SelectingResource, "cutter_equip_failed");
            return;
        }

        // Keep full ragdoll/arm physics active while cutting (Barotrauma enables SimplePhysics on off-screen bots).
        character.AnimController.SimplePhysicsEnabled = false;
        character.SelectedItem = null;
        character.SelectedSecondaryItem = null;

        Vector2 targetWorldPos = _targetResource!.WorldPosition;
        Vector2 aimSource = character.AnimController.AimSourceWorldPos;
        Vector2 toTarget = targetWorldPos - aimSource;
        float dist = toTarget.Length();
        float toolRange = Math.Max(repairTool.Range, 120f);
        float maxReach = Math.Max(repairTool.CalculateReach(character), toolRange + 90f);

        // RepairTool raycasts forward from the cutter nozzle (cutter.WorldPosition + TransformedBarrelPos)
        // for `toolRange` (150 px). In Farseer/Box2D, a ray that starts inside or past the ore's fixture
        // does not register a hit — so the bot must hold back enough that the nozzle sits ~55-100 px
        // cleanly in front of the ore, just like a human player.
        Vector2 currentBarrelWorld = cutter.WorldPosition + repairTool.TransformedBarrelPos;
        float armAndBarrel = Math.Clamp(Vector2.Distance(aimSource, currentBarrelWorld), 70f, 125f);
        float minDist = armAndBarrel + 45f;                          // nozzle >= 45 px in front of ore
        float idealDist = armAndBarrel + Math.Clamp(toolRange * 0.50f, 65f, 85f); // nozzle ~75 px in front
        float maxIdealDist = armAndBarrel + toolRange * 0.78f;       // nozzle <= ~117 px from ore

        if (dist > maxReach * 1.8f && !_cutRepositionTarget.HasValue)
        {
            TransitionTo(MineResourcesPhase.GoingToResource, "drifted_from_ore");
            return;
        }

        character.AIController.SteeringManager.Reset();

        // If actively repositioning to a clearer vantage point around a rock lip, swim there first.
        if (_cutRepositionTarget.HasValue)
        {
            Vector2 toRepo = _cutRepositionTarget.Value - character.WorldPosition;
            float repoDist = toRepo.Length();
            _cutRepositionTimer -= deltaTime;
            if (_cutRepositionTimer > 0f && repoDist > 26f)
            {
                character.AIController.SteeringManager.SteeringManual(deltaTime, toRepo / repoDist);
                if (character.AnimController.InWater)
                {
                    character.AIController.SteeringManager.SteeringAvoid(deltaTime, 1.4f);
                }
                AimCutterAtTarget(deltaTime, cutter, repairTool, aimSource, targetWorldPos, applySweep: false);
                return;
            }
            _cutRepositionTarget = null;
        }

        bool stalled = _cutNoProgressTimer > 0.35f;
        var (barrelWorldPos, beamDir) = AimCutterAtTarget(deltaTime, cutter, repairTool, aimSource, targetWorldPos, applySweep: stalled);

        // Compute signed distance from the cutter nozzle along the beam to the ore so we never shove
        // the nozzle tip into or past the ore hitbox.
        Vector2 fromBarrel = targetWorldPos - barrelWorldPos;
        float alongBeam = Vector2.Dot(beamDir, fromBarrel);

        if (dist > 1f)
        {
            if (dist < minDist || alongBeam < 40f)
            {
                // Too close — back away so the beam starts cleanly outside the ore hitbox.
                character.AIController.SteeringManager.SteeringManual(deltaTime, -(toTarget / dist));
            }
            else if (dist > maxIdealDist || alongBeam > toolRange * 0.86f)
            {
                // Too far for the beam to reach comfortably — move closer.
                character.AIController.SteeringManager.SteeringManual(deltaTime, toTarget / dist);
            }
        }

        // Gently orient torso toward the ore while floating in water so downward/rear ores are easy to aim at.
        if (character.AnimController.InWater && dist > 1f)
        {
            Limb? torso = character.AnimController.GetLimb(LimbType.Torso);
            if (torso != null)
            {
                float targetRot = MathUtils.VectorToAngle((ConvertUnits.ToSimUnits(character.CursorPosition) - torso.SimPosition) * character.AnimController.Dir);
                character.AnimController.Collider.SmoothRotate(targetRot, 4f);
            }
        }

        float cosAngle = -1f;
        float barrelDist = fromBarrel.Length();
        if (dist <= maxReach && cutter.body != null && cutter.body.Enabled && alongBeam >= 20f && barrelDist <= toolRange * 1.05f)
        {
            float fromLenSq = fromBarrel.LengthSquared();
            if (fromLenSq > 0.0001f)
            {
                cosAngle = alongBeam / MathF.Sqrt(fromLenSq);
                if (cosAngle > 0.5f) // within 60 degrees
                {
                    bool friendlyInWay = Submarine.PickBodies(cutter.SimPosition, _targetResource.SimPosition, null, Category.Cat2)
                        .Any(hit => hit.UserData is Character c &&
                                    c != character &&
                                    (c.TeamID == character.TeamID || c.TeamID == CharacterTeamType.FriendlyNPC));

                    if (!friendlyInWay)
                    {
                        character.SetInput(InputType.Shoot, hit: false, held: true);
                        repairTool.Use(deltaTime, character);
                    }
                }
            }
        }

        float currentTimer = MineResourcesHelpers.GetDeattachTimer(_targetResource);
        if (currentTimer > _lastDeattachTimer + 0.001f || !MineResourcesHelpers.IsLevelResourceAttached(_targetResource))
        {
            _lastDeattachTimer = currentTimer;
            _cutNoProgressTimer = 0f;
            _cutRepositionTarget = null;
            return;
        }

        _cutNoProgressTimer += deltaTime;
        if (_cutNoProgressTimer >= CutStallBeforeRepositionSeconds)
        {
            _failedCutPositions.Add(character.WorldPosition);
            bool losBlocked = Submarine.PickBody(
                ConvertUnits.ToSimUnits(barrelWorldPos),
                ConvertUnits.ToSimUnits(targetWorldPos),
                null,
                Physics.CollisionLevel | Physics.CollisionWall) != null;

            if (_cutRepositionCount < MaxCutRepositions)
            {
                Vector2? nextSpot = FindClearCuttingPosition(targetWorldPos, idealDist);
                if (nextSpot.HasValue)
                {
                    _cutRepositionCount++;
                    _cutRepositionTarget = nextSpot.Value;
                    _cutRepositionTimer = CutRepositionTimeoutSeconds;
                    _cutNoProgressTimer = 0f;
                    _cutAimSweepPhase = 0f;
                    LogDiag("cut_reposition", $"attempt={_cutRepositionCount}/{MaxCutRepositions}; dist={dist:F0}; along={alongBeam:F0}; barrelDist={barrelDist:F0}; cos={cosAngle:F2}; losBlocked={losBlocked}; move={Vector2.Distance(character.WorldPosition, nextSpot.Value):F0}");
                    return;
                }
            }

            LogDiag("cut_abandoned", $"repos={_cutRepositionCount}; dist={dist:F0}; along={alongBeam:F0}; barrelDist={barrelDist:F0}; cos={cosAngle:F2}; losBlocked={losBlocked}; prog={currentTimer:F2}");
            _skippedResourceIds.Add(_targetResource.ID);
            ReleaseCurrentResourceReservation();
            _targetResource = null;
            TransitionTo(MineResourcesPhase.SelectingResource, "cut_no_progress");
        }
    }

    private (Vector2 BarrelWorldPos, Vector2 BeamDir) AimCutterAtTarget(
        float deltaTime,
        Item cutter,
        RepairTool repairTool,
        Vector2 aimSource,
        Vector2 targetWorldPos,
        bool applySweep)
    {
        Vector2 barrelWorldPos = cutter.WorldPosition + repairTool.TransformedBarrelPos;
        Vector2 beamDir = Vector2.UnitX;
        if (cutter.body != null)
        {
            float beamAngle = cutter.body.Rotation + MathHelper.ToRadians(repairTool.BarrelRotation);
            beamDir = new Vector2(MathF.Cos(beamAngle), MathF.Sin(beamAngle)) * cutter.body.Dir;
        }

        Vector2 aimPoint = targetWorldPos;
        Vector2 toTarget = targetWorldPos - aimSource;
        if (toTarget.LengthSquared() > 1f)
        {
            Vector2 perpTarget = Vector2.Normalize(new Vector2(-toTarget.Y, toTarget.X));
            Vector2 perpBeam = new Vector2(-beamDir.Y, beamDir.X);

            // Compensate for the plasma cutter's barrelpos perpendicular offset from AimSourceWorldPos.
            float rawOffset = Math.Clamp(Vector2.Dot(barrelWorldPos - aimSource, perpBeam), -26f, 26f);
            _cutBarrelOffsetSmoothed = MathHelper.Lerp(_cutBarrelOffsetSmoothed, rawOffset, Math.Min(1f, 6f * deltaTime));
            aimPoint -= perpTarget * _cutBarrelOffsetSmoothed;

            if (applySweep)
            {
                _cutAimSweepPhase += deltaTime * 3.6f;
                _cutAimSweepOffset = MathF.Sin(_cutAimSweepPhase) * 20f;
            }
            aimPoint += perpTarget * _cutAimSweepOffset;
        }

        character.CursorPosition = aimPoint;
        if (character.Submarine != null)
        {
            character.CursorPosition -= character.Submarine.Position;
        }

        if (cutter.RequireAimToUse)
        {
            character.SetInput(InputType.Aim, hit: false, held: true);
        }

        return (barrelWorldPos, beamDir);
    }

    private Vector2? FindClearCuttingPosition(Vector2 oreWorldPos, float idealDist)
    {
        Vector2 botPos = character.WorldPosition;
        Vector2 fromOre = botPos - oreWorldPos;
        Vector2 baseDir = fromOre.LengthSquared() > 1f ? Vector2.Normalize(fromOre) : Vector2.UnitY;

        ReadOnlySpan<float> angles = stackalloc float[]
        {
            0.0f, 0.55f, -0.55f, 1.05f, -1.05f, 1.57f, -1.57f, 2.25f, -2.25f, MathF.PI
        };
        ReadOnlySpan<float> distances = stackalloc float[]
        {
            idealDist,
            idealDist * 0.86f,
            idealDist * 1.12f
        };

        const Category obstacleMask = Physics.CollisionLevel | Physics.CollisionWall;
        Vector2 botSim = ConvertUnits.ToSimUnits(botPos);
        Vector2 oreSim = ConvertUnits.ToSimUnits(oreWorldPos);

        Vector2? bestCandidate = null;
        float bestDistSq = float.MaxValue;

        for (int i = 0; i < angles.Length; i++)
        {
            float c = MathF.Cos(angles[i]);
            float s = MathF.Sin(angles[i]);
            Vector2 dir = new Vector2(baseDir.X * c - baseDir.Y * s, baseDir.X * s + baseDir.Y * c);

            for (int j = 0; j < distances.Length; j++)
            {
                Vector2 candidate = oreWorldPos + dir * distances[j];
                float distToBotSq = Vector2.DistanceSquared(candidate, botPos);
                if (distToBotSq < 28f * 28f || distToBotSq >= bestDistSq)
                {
                    continue;
                }

                bool nearFailed = false;
                for (int k = 0; k < _failedCutPositions.Count; k++)
                {
                    if (Vector2.DistanceSquared(candidate, _failedCutPositions[k]) < 36f * 36f)
                    {
                        nearFailed = true;
                        break;
                    }
                }
                if (nearFailed) { continue; }

                // Must be in open water (not inside a submarine hull).
                if (Hull.FindHull(candidate, useWorldCoordinates: true) != null) { continue; }

                Vector2 candSim = ConvertUnits.ToSimUnits(candidate);
                // Clear swim line from bot to candidate, and clear beam line from candidate to ore.
                if (Submarine.PickBody(botSim, candSim, null, obstacleMask) != null) { continue; }
                if (Submarine.PickBody(candSim, oreSim, null, obstacleMask) != null) { continue; }

                bestDistSq = distToBotSq;
                bestCandidate = candidate;
            }
        }

        return bestCandidate;
    }

    private void OnResourceCollected(Item item)
    {
        _minedItemIds.Add(item.ID);
        MineResourcesCoordinator.RegisterTrackedMinedItem(item.ID);
        ReleaseCurrentResourceReservation();
        _targetResource = null;

        // If no empty slots left, check on SelectingResource whether any partial stacks remain in range.
        TransitionTo(MineResourcesPhase.SelectingResource, "resource_collected");
    }

    private float GetHarvestReach(Item target)
    {
        if (MineResourcesHelpers.RequiresPlasmaCutter(target))
        {
            Item? cutter = MineResourcesHelpers.FindPlasmaCutterInInventory(character, requireFueled: false);
            var rt = cutter?.GetComponent<RepairTool>();
            if (rt != null)
            {
                // Hand off to cutting ~165-185 px away so the outstretched cutter nozzle sits
                // ~60-85 px cleanly in front of the ore rather than jammed inside its hitbox.
                return Math.Clamp(rt.CalculateReach(character) * 0.65f, 155f, 190f);
            }
            return 170f;
        }

        return PlantPickReach;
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
            TransitionTo(MineResourcesPhase.StowingDivingSuit, "returned_to_sub");
            return;
        }

        if (_returnObjective == null)
        {
            // Outside in open water: use unified 2D A* to navigate around cave walls & our sub's hull
            // right up to the nearest exterior airlock waypoint, then hand off to AIObjectiveReturn to enter.
            if (character.CurrentHull == null && _homeSub != null)
            {
                WayPoint? homeExitWp = OutsideNavigationHelpers.FindNearestExteriorWaypoint(_homeSub, character.WorldPosition);
                if (homeExitWp != null && Vector2.Distance(character.WorldPosition, homeExitWp.WorldPosition) > 260f)
                {
                    bool canBreak = !_cutterUnavailable && MineResourcesHelpers.HasUsablePlasmaCutter(character);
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
                        Item? nonPocketableScooter = MineResourcesHelpers.FindEquippedNonPocketableScooter(character);
                        if (nonPocketableScooter != null)
                        {
                            nonPocketableScooter.Drop(character);
                            _parkedScooter = nonPocketableScooter;
                            _parkedScooterRecoverTimer = 0f;
                            LogDiag("scooter_parked_for_return_obstacle", $"scooter={nonPocketableScooter.Prefab.Identifier}(#{nonPocketableScooter.ID})");
                        }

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
                        TransitionTo(MineResourcesPhase.StowingDivingSuit, "returned_to_sub");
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
            TransitionTo(MineResourcesPhase.ReturningToSub, "left_sub_moving_to_dry");
            return;
        }

        if (LootCorpsesHelpers.IsDrySafeHull(character.CurrentHull, character))
        {
            RemoveSubObjective(ref _goToObjective);
            TransitionTo(MineResourcesPhase.DroppingLoot, "in_dry_hull");
            return;
        }

        if (_goToObjective == null)
        {
            Hull? dryHull = LootCorpsesHelpers.FindNearestDrySafeInteriorHull(character, character.Submarine);
            if (dryHull == null || dryHull == character.CurrentHull)
            {
                TransitionTo(MineResourcesPhase.DroppingLoot, "no_other_dry_hull");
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
                    TransitionTo(MineResourcesPhase.DroppingLoot, "arrived_dry_hull");
                },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref _goToObjective);
                    _dryHullAttempts++;
                    if (_dryHullAttempts >= MaxDryHullAttempts)
                    {
                        TransitionTo(MineResourcesPhase.DroppingLoot, "dry_hull_abandoned");
                    }
                });
        }
    }

    private void TransitionAfterStowingSuit(string reason)
    {
        if (_minedItemIds.Count > 0 && !LootCorpsesHelpers.IsDrySafeHull(character.CurrentHull, character))
        {
            _dryHullAttempts = 0;
            TransitionTo(MineResourcesPhase.MovingToDryHull, reason);
        }
        else
        {
            TransitionTo(MineResourcesPhase.DroppingLoot, reason);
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
            TransitionTo(MineResourcesPhase.ReturningToSub, "still_outside_sub");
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
        if (character.Inventory != null && _minedItemIds.Count > 0)
        {
            var toDrop = character.Inventory
                .FindAllItems(it => it != null && !it.Removed && _minedItemIds.Contains(it.ID), recursive: true)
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
                Localization.Get("improvedbots.mineresources.chat.done", "Dropped off mined resources from outside."),
                identifier: "improvedbots.mineresources.done".ToIdentifier(),
                minDurationBetweenSimilar: 5f);
        }

        if (_borrowedCutter != null &&
            !_borrowedCutter.Removed &&
            _borrowedScooter?.OwnInventory != null &&
            _borrowedCutter.ParentInventory == _borrowedScooter.OwnInventory)
        {
            // Move a borrowed plasma cutter out of the cargo scooter now that pockets are clear,
            // before returning the cargo scooter to its storage container.
            character.TryPutItemInAnySlot(_borrowedCutter);
        }

        if (HasBorrowedScooter())
        {
            _returnGearAttempts = 0;
            _gearPhaseTimer = ReturnGearTimeoutSeconds;
            TransitionTo(MineResourcesPhase.ReturningScooter, "returning_scooter");
        }
        else if (HasBorrowedCutter())
        {
            _returnGearAttempts = 0;
            _gearPhaseTimer = ReturnGearTimeoutSeconds;
            TransitionTo(MineResourcesPhase.ReturningCutter, "returning_cutter");
        }
        else
        {
            FinishMission(MineResourcesPhase.Completed);
        }
    }

    private void ActReturningScooter(float deltaTime)
    {
        ActReturnBorrowedGear(
            deltaTime,
            HasBorrowedScooter(),
            _borrowedScooter,
            _scooterOriginContainer,
            _scooterOriginSubmarine,
            _scooterOriginHull,
            _scooterOriginLocalPos,
            onDone: () =>
            {
                if (HasBorrowedCutter())
                {
                    _returnGearAttempts = 0;
                    _gearPhaseTimer = ReturnGearTimeoutSeconds;
                    TransitionTo(MineResourcesPhase.ReturningCutter, "returning_cutter");
                }
                else
                {
                    FinishMission(MineResourcesPhase.Completed);
                }
            });
    }

    private void ActReturningCutter(float deltaTime)
    {
        ActReturnBorrowedGear(
            deltaTime,
            HasBorrowedCutter(),
            _borrowedCutter,
            _cutterOriginContainer,
            _cutterOriginSubmarine,
            _cutterOriginHull,
            _cutterOriginLocalPos,
            onDone: () => FinishMission(MineResourcesPhase.Completed));
    }

    private void ActReturnBorrowedGear(
        float deltaTime,
        bool stillCarrying,
        Item? borrowedItem,
        Item? originContainer,
        Submarine? originSubmarine,
        Hull? originHull,
        Vector2 originLocalPos,
        Action onDone)
    {
        if (!stillCarrying || borrowedItem == null)
        {
            RemoveSubObjective(ref _returnGearMoveObjective);
            RemoveSubObjective(ref _returnGearGoToObjective);
            onDone();
            return;
        }

        _homeSub = LootCorpsesHelpers.ResolveHomeSub(character, out var allowedSubs);
        _gearPhaseTimer -= deltaTime;

        if (_gearPhaseTimer <= 0f || _returnGearAttempts >= MaxReturnGearAttempts)
        {
            if (character.CurrentHull != null)
            {
                borrowedItem.Drop(character);
            }
            RemoveSubObjective(ref _returnGearMoveObjective);
            RemoveSubObjective(ref _returnGearGoToObjective);
            onDone();
            return;
        }

        if (_returnGearMoveObjective != null || _returnGearGoToObjective != null)
        {
            return;
        }

        ItemContainer? targetContainer = null;
        if (originContainer != null &&
            !originContainer.Removed &&
            originContainer.Submarine != null &&
            allowedSubs.Contains(originContainer.Submarine) &&
            originContainer.HasAccess(character) &&
            originContainer.GetComponent<ItemContainer>() is { Inventory: not null } originCont &&
            originCont.CanBeContained(borrowedItem) &&
            originCont.Inventory.CanBePut(borrowedItem))
        {
            targetContainer = originCont;
        }
        else if (originContainer != null && !originContainer.Removed)
        {
            targetContainer = LootCorpsesHelpers.FindFallbackScooterContainer(character, borrowedItem, originHull, allowedSubs);
        }

        if (targetContainer != null)
        {
            TryAddSubObjective(
                ref _returnGearMoveObjective,
                () => new AIObjectiveMoveItem(character, borrowedItem, objectiveManager, targetContainer: targetContainer)
                {
                    DropIfFails = false,
                    AllowToFindDivingGear = false
                },
                onCompleted: () =>
                {
                    RemoveSubObjective(ref _returnGearMoveObjective);
                    onDone();
                },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref _returnGearMoveObjective);
                    _returnGearAttempts++;
                });
            return;
        }

        ISpatialEntity? goToTarget = null;
        if (originContainer != null &&
            !originContainer.Removed &&
            originContainer.Submarine != null &&
            allowedSubs.Contains(originContainer.Submarine))
        {
            goToTarget = originContainer;
        }
        else if (originHull != null &&
                 !originHull.Removed &&
                 originSubmarine != null &&
                 allowedSubs.Contains(originSubmarine))
        {
            goToTarget = new OrderTarget(originLocalPos, originHull, creatingFromExistingData: true);
        }

        if (goToTarget == null)
        {
            if (character.CurrentHull != null)
            {
                borrowedItem.Drop(character);
            }
            onDone();
            return;
        }

        TryAddSubObjective(
            ref _returnGearGoToObjective,
            () => new AIObjectiveGoTo(goToTarget, character, objectiveManager, getDivingGearIfNeeded: false, minimumCloseEnoughDistance: 140f)
            {
                AllowGoingOutside = false,
                AlwaysUseEuclideanDistance = false,
                SpeakIfFails = false,
                requiredCondition = originHull != null && !originHull.Removed
                    ? () => character.CurrentHull == originHull
                    : null
            },
            onCompleted: () =>
            {
                RemoveSubObjective(ref _returnGearGoToObjective);
                if (!borrowedItem.Removed && character.Inventory != null && character.Inventory.Contains(borrowedItem))
                {
                    borrowedItem.Drop(character);
                }
                onDone();
            },
            onAbandon: () =>
            {
                RemoveSubObjective(ref _returnGearGoToObjective);
                _returnGearAttempts++;
            });
    }

    private bool ShouldRecoverParkedScooterNow()
    {
        if (_parkedScooter == null) { return false; }

        if (_parkedScooter.Removed ||
            _parkedScooter.ParentInventory != null ||
            (character.Inventory != null && character.Inventory.Contains(_parkedScooter)))
        {
            return true;
        }

        // Only stay parted from the cargo scooter while actively cutting an attached ore vein within drift tolerance.
        if (Phase == MineResourcesPhase.HarvestingResource &&
            _targetResource != null &&
            !_targetResource.Removed &&
            _targetResource.ParentInventory == null &&
            MineResourcesHelpers.RequiresPlasmaCutter(_targetResource) &&
            !(character.CurrentHull == null && LootCorpsesHelpers.IsLowOxygenOrHealth(character)))
        {
            float distSq = Vector2.DistanceSquared(character.WorldPosition, _parkedScooter.WorldPosition);
            return distSq > ParkedScooterDriftThreshold * ParkedScooterDriftThreshold;
        }

        return true;
    }

    private bool ActRecoverParkedScooter(float deltaTime)
    {
        if (_parkedScooter == null) { return false; }

        if (character.Inventory != null && character.Inventory.Contains(_parkedScooter))
        {
            _parkedScooter = null;
            _parkedScooterRecoverTimer = 0f;
            return false;
        }

        if (_parkedScooter.Removed || _parkedScooter.ParentInventory != null)
        {
            if (_parkedScooter == _borrowedScooter)
            {
                ClearBorrowedScooterTracking();
            }
            _parkedScooter = null;
            _parkedScooterRecoverTimer = 0f;
            return false;
        }

        if (_parkedScooter == _borrowedScooter && _holdingScooterReservation)
        {
            LoadoutCoordinator.Reservations.TryReserve(_parkedScooter.ID, character.ID, Timing.TotalTimeUnpaused);
        }

        float dist = Vector2.Distance(character.WorldPosition, _parkedScooter.WorldPosition);
        if (dist > ParkedScooterAbandonDistance || _parkedScooterRecoverTimer >= ParkedScooterRecoverTimeoutSeconds)
        {
            if (_parkedScooter == _borrowedScooter)
            {
                ClearBorrowedScooterTracking();
            }
            _parkedScooter = null;
            _parkedScooterRecoverTimer = 0f;
            return false;
        }

        float pickupReach = Math.Max(Character.MaxCharacterInteractionDistance, 140f);
        if (dist <= pickupReach)
        {
            if (MineResourcesHelpers.TryReequipParkedScooter(character, _parkedScooter))
            {
                LogDiag("scooter_regrabbed", $"scooter={_parkedScooter.Prefab.Identifier}(#{_parkedScooter.ID})");
                _parkedScooter = null;
                _parkedScooterRecoverTimer = 0f;
                return false;
            }
        }

        _parkedScooterRecoverTimer += deltaTime;
        RemoveSubObjective(ref _goToObjective);
        RemoveSubObjective(ref _returnObjective);

        Vector2 toScooter = _parkedScooter.WorldPosition - character.WorldPosition;
        if (toScooter.LengthSquared() > 1f)
        {
            character.AIController.SteeringManager.SteeringManual(deltaTime, Vector2.Normalize(toScooter));
            if (character.AnimController.InWater)
            {
                character.AIController.SteeringManager.SteeringAvoid(deltaTime, 2f);
            }
        }

        return true;
    }

    private bool HasBorrowedCutter() =>
        _borrowedCutter != null &&
        !_borrowedCutter.Removed &&
        character.Inventory != null &&
        character.Inventory.FindItem(it => it == _borrowedCutter, recursive: true) != null;

    private bool HasBorrowedScooter() =>
        _borrowedScooter != null &&
        !_borrowedScooter.Removed &&
        character.Inventory != null &&
        character.Inventory.Contains(_borrowedScooter);

    private void ReleaseRefuelO2Reservation()
    {
        if (_holdingRefuelO2Reservation && _refuelO2Tank != null)
        {
            LoadoutCoordinator.Reservations.Release(_refuelO2Tank.ID, character.ID);
        }
        _holdingRefuelO2Reservation = false;
    }

    private void ReleaseCutterReservation()
    {
        if (_holdingCutterReservation && _borrowedCutter != null)
        {
            LoadoutCoordinator.Reservations.Release(_borrowedCutter.ID, character.ID);
        }
        _holdingCutterReservation = false;
    }

    private void ClearBorrowedCutterTracking()
    {
        ReleaseCutterReservation();
        ReleaseRefuelO2Reservation();
        _refuelO2Tank = null;
        _borrowedCutter = null;
        _cutterOriginContainer = null;
        _cutterOriginSubmarine = null;
        _cutterOriginHull = null;
        _cutterOriginLocalPos = Vector2.Zero;
    }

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

    private void ClearParkedScooterTracking()
    {
        _parkedScooter = null;
        _parkedScooterRecoverTimer = 0f;
    }

    private void ReleaseCurrentResourceReservation()
    {
        if (_targetResource != null)
        {
            MineResourcesCoordinator.Reservations.Release(_targetResource.ID, character.ID);
        }
        MineResourcesCoordinator.Reservations.ReleaseAllForBot(character.ID);
    }

    private static bool IsAwayTeamReturnOrStowPhase(MineResourcesPhase phase) =>
        phase is MineResourcesPhase.ReturningToSub or
        MineResourcesPhase.MovingToDryHull or
        MineResourcesPhase.StowingDivingSuit or
        MineResourcesPhase.DroppingLoot or
        MineResourcesPhase.ReturningScooter or
        MineResourcesPhase.ReturningCutter;

    private bool TryCompleteInPlaceForAwayTeam(MineResourcesPhase next, string reason)
    {
        if (!AwayTeamCoordinator.ShouldCompleteOutsideMissionInPlace(character) ||
            !IsAwayTeamReturnOrStowPhase(next))
        {
            return false;
        }

        ReleaseCurrentResourceReservation();
        ReleaseCutterReservation();
        ReleaseRefuelO2Reservation();
        if (_parkedScooter == null || _parkedScooter != _borrowedScooter)
        {
            ReleaseScooterReservation();
        }

        RemoveSubObjective(ref _getCutterObjective);
        RemoveSubObjective(ref _refuelCutterObjective);
        RemoveSubObjective(ref _getScooterObjective);
        RemoveSubObjective(ref _findDivingGearObjective);
        RemoveSubObjective(ref _goToObjective);
        RemoveSubObjective(ref _returnObjective);
        RemoveSubObjective(ref _stowSuitObjective);
        RemoveSubObjective(ref _returnGearMoveObjective);
        RemoveSubObjective(ref _returnGearGoToObjective);
        _targetResource = null;
        _openWaterNav.Reset();
        _exitingHomeSub = false;

        LastTransitionReason = reason;
        bool aborted = reason.Contains("low_o2", StringComparison.Ordinal) ||
                       reason.Contains("recalled", StringComparison.Ordinal);
        LogDiag("awayteam_complete_in_place", reason);
        FinishMission(aborted ? MineResourcesPhase.Aborted : MineResourcesPhase.Completed);
        AwayTeamCoordinator.EvaluateImmediate();
        return true;
    }

    private void FinishMission(MineResourcesPhase finalPhase)
    {
        Phase = finalPhase;
        IsCompleted = true;
        LogDiag("finish", $"reason={LastTransitionReason}");
        ReleaseCurrentResourceReservation();
        ClearBorrowedCutterTracking();
        ClearBorrowedScooterTracking();
        ClearParkedScooterTracking();
        MineResourcesCoordinator.OnMissionFinished(character, _minedItemIds);
        _minedItemIds.Clear();
    }

    protected override void OnCompleted()
    {
        ReleaseCurrentResourceReservation();
        ClearBorrowedCutterTracking();
        ClearBorrowedScooterTracking();
        ClearParkedScooterTracking();
        MineResourcesCoordinator.OnMissionFinished(character, _minedItemIds);
        base.OnCompleted();
    }

    protected override void OnAbandon()
    {
        ReleaseCurrentResourceReservation();
        ClearBorrowedCutterTracking();
        ClearBorrowedScooterTracking();
        ClearParkedScooterTracking();
        MineResourcesCoordinator.OnMissionFinished(character, _minedItemIds);
        base.OnAbandon();
    }

    public override void Reset()
    {
        base.Reset();
        ReleaseCurrentResourceReservation();
        ClearBorrowedCutterTracking();
        ClearBorrowedScooterTracking();
        ClearParkedScooterTracking();
        _getCutterObjective = null;
        _refuelCutterObjective = null;
        _refuelO2Tank = null;
        _cutterRefuelAttempted = false;
        _getScooterObjective = null;
        _findDivingGearObjective = null;
        _goToObjective = null;
        _returnObjective = null;
        _stowSuitObjective = null;
        _returnGearMoveObjective = null;
        _returnGearGoToObjective = null;
        _targetResource = null;
        _cutterAttempted = false;
        _scooterAttempted = false;
    }
}
