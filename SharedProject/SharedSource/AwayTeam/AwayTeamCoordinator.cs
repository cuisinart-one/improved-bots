using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;
using ImprovedBots.AutoBuild;
using ImprovedBots.Core.AwayTeam;
using ImprovedBots.Core.Loadout;
using ImprovedBots.Loadout;
using ImprovedBots.LootCorpses;
using ImprovedBots.Scheduling;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.AwayTeam;

/// <summary>
/// Orchestrates singleplayer Away Team membership, leader resolution, silent Follow / anchored Hold orders,
/// ForceOffensiveCombatBehavior management, and the 1 s Security guard & disengage pass.
/// </summary>
public static class AwayTeamCoordinator
{
    public const string TickTaskId = "awayteam.tick";

    private static readonly AwayTeamRoster Roster = new();

    // O(1) hot-path sets & lookup tables (mutated only on main thread during commands/ticks/hooks)
    private static readonly HashSet<ushort> MemberBotIds = new();
    private static readonly HashSet<ushort> SecurityBotIds = new();
    private static readonly Dictionary<ushort, Character> MemberCharactersById = new();
    private static readonly Dictionary<ushort, int> FollowSlotByBotId = new();
    private static readonly Dictionary<ushort, OrderTarget> HoldTargetsByBotId = new();
    private static readonly Dictionary<ushort, AwayTeamPreviousPlan> AppliedPlans = new();
    private static readonly Dictionary<string, bool> OriginalForceOffensiveByCrewId = new(StringComparer.Ordinal);
    private static readonly Dictionary<ushort, Character.OnAttackedHandler> AttackHandlersByBotId = new();
    private static readonly Dictionary<ushort, double> RecentEnemyAttacks = new();
    private static readonly Dictionary<ushort, float> StaleCombatTimers = new();

    // Pre-allocated tick scratch buffers (zero per-tick allocations)
    private static readonly List<AwayTeamMemberSnapshot> SnapshotScratch = new(16);
    private static readonly List<AwayTeamMemberPlan> PlanScratch = new(16);
    private static readonly List<ushort> PruneScratch = new(16);

    private static ushort _currentLeaderId;
    private static Character? _currentLeader;
    private static float _guardTimer;
    private static IDisposable? _tickHandle;
    private static bool _initialized;

    public static event Action? RosterChanged;

    public static int MemberCount => Roster.Count;

    public static bool HasActiveLeader => _currentLeaderId != 0 && _currentLeader is { Removed: false, IsDead: false };

    public static bool IsSingleplayerActive => !GameMain.IsMultiplayer;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        AwayTeamVanillaPatches.Apply();

        _tickHandle = UpdateScheduler.Register(new ScheduledTask
        {
            Id = TickTaskId,
            Interval = AwayTeamConfig.TickIntervalSeconds,
            Scope = TaskScope.InRound,
            Run = OnTick
        });

        Plugin.HookService.RegisterHook<PluginRoundStartedDelegate>(OnRoundStarted);
        Plugin.HookService.RegisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
        Plugin.HookService.RegisterHook<PluginCampaignSaveDelegate>(OnCampaignSave);
        LoadoutRegistry.Changed += OnLoadoutRegistryChanged;
    }

    public static void Dispose()
    {
        if (!_initialized) { return; }
        _initialized = false;

        LoadoutRegistry.Changed -= OnLoadoutRegistryChanged;
        _tickHandle?.Dispose();
        _tickHandle = null;

        try
        {
            Plugin.HookService.DeregisterHook<PluginRoundStartedDelegate>(OnRoundStarted);
            Plugin.HookService.DeregisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
            Plugin.HookService.DeregisterHook<PluginCampaignSaveDelegate>(OnCampaignSave);
        }
        catch
        {
            // Ignore during shutdown.
        }

        ResetAll(restoreOrders: false);
        AwayTeamVanillaPatches.Remove();
        RosterChanged = null;
    }

    public static string? GetCrewKey(CharacterInfo? info) =>
        info == null
            ? null
            : info.GetIdentifierUsingOriginalName().ToString(CultureInfo.InvariantCulture);

    public static string? GetCrewKey(Character? character) => GetCrewKey(character?.Info);

    public static bool IsEligibleCrewMember(Character? character)
    {
        if (!IsSingleplayerActive) { return false; }
        if (character == null || character.Removed || character.IsDead || character.Info == null) { return false; }
        if (character.TeamID != CharacterTeamType.Team1 || character.IsEscorted) { return false; }

#if CLIENT
        var crewManager = GameMain.GameSession?.CrewManager;
        if (crewManager != null)
        {
            foreach (var c in crewManager.GetCharacters())
            {
                if (c == character) { return true; }
            }
            return false;
        }
#endif
        return true;
    }

    public static bool IsMember(Character? character)
    {
        if (character == null) { return false; }
        if (MemberBotIds.Contains(character.ID)) { return true; }
        string? key = GetCrewKey(character);
        return key != null && Roster.Contains(key);
    }

    public static bool IsMemberId(ushort characterId) => MemberBotIds.Contains(characterId);

    public static bool IsSecurityBot(ushort characterId) => SecurityBotIds.Contains(characterId);

    internal static int GetFollowSlot(ushort characterId) =>
        FollowSlotByBotId.TryGetValue(characterId, out int slot) ? slot : 0;

    internal static Dictionary<ushort, Character>.ValueCollection GetMemberCharacters() =>
        MemberCharactersById.Values;

    public static bool TryGetRole(Character? character, out AwayTeamRole role)
    {
        string? key = GetCrewKey(character);
        if (key != null && Roster.TryGetRole(key, out role))
        {
            return true;
        }
        role = default;
        return false;
    }

    /// <summary>
    /// Fast O(1) live anchor lookup used by <see cref="AwayTeamVanillaPatches"/> during combat movement.
    /// </summary>
    public static bool TryGetLiveAnchor(ushort botId, out Vector2 worldAnchor)
    {
        if (AppliedPlans.TryGetValue(botId, out var plan))
        {
            if (plan.Directive == AwayTeamDirective.FollowLeader &&
                _currentLeader is { Removed: false, IsDead: false })
            {
                worldAnchor = _currentLeader.WorldPosition;
                return true;
            }

            if (plan.Directive == AwayTeamDirective.HoldPosition)
            {
                if (HoldTargetsByBotId.TryGetValue(botId, out var holdTarget))
                {
                    worldAnchor = holdTarget.WorldPosition;
                    return true;
                }

                worldAnchor = new Vector2(plan.AnchorX, plan.AnchorY);
                return true;
            }
        }

        worldAnchor = Vector2.Zero;
        return false;
    }

    public static AwayTeamRoleAction AssignOrToggle(Character? character, AwayTeamRole role, bool speak = true)
    {
        if (!IsEligibleCrewMember(character) || character == null)
        {
            return AwayTeamRoleAction.Removed;
        }

        string? crewKey = GetCrewKey(character);
        if (string.IsNullOrEmpty(crewKey))
        {
            return AwayTeamRoleAction.Removed;
        }

        // Snapshot standing orders BEFORE mutating if joining fresh.
        bool wasMember = Roster.Contains(crewKey);
        if (!wasMember)
        {
            CancelConflictingFeaturesOnJoin(character);
            AwayTeamOrders.CaptureSnapshotIfAbsent(crewKey, character);
            if (!OriginalForceOffensiveByCrewId.ContainsKey(crewKey))
            {
                OriginalForceOffensiveByCrewId[crewKey] = character.ForceOffensiveCombatBehavior;
            }
        }

        var action = Roster.ToggleOrSetRole(crewKey, role);

        switch (action)
        {
            case AwayTeamRoleAction.Added:
                ApplyRoleFlags(crewKey, character, role);
                AttachAttackListener(character);
                LoadoutAssignments.AssignFront(character.Info!, DefaultLoadouts.AwayTeamLoadoutId);
                if (speak)
                {
                    SpeakChat(character, role == AwayTeamRole.Security
                        ? "improvedbots.awayteam.chat.joinedsecurity"
                        : "improvedbots.awayteam.chat.joinedsupport",
                        role == AwayTeamRole.Security
                            ? "Joining the away team as security."
                            : "Joining the away team.");
                }
                break;

            case AwayTeamRoleAction.SwitchedRole:
                ApplyRoleFlags(crewKey, character, role);
                if (speak)
                {
                    SpeakChat(character, role == AwayTeamRole.Security
                        ? "improvedbots.awayteam.chat.switchedsecurity"
                        : "improvedbots.awayteam.chat.switchedsupport",
                        role == AwayTeamRole.Security
                            ? "Switching to away team security."
                            : "Switching to away team support.");
                }
                break;

            case AwayTeamRoleAction.Removed:
                CleanupMemberRuntime(crewKey, character, restoreOrders: true);
                if (speak)
                {
                    SpeakChat(character, "improvedbots.awayteam.chat.left", "Leaving the away team.");
                }
                break;
        }

        EvaluateImmediate();
        if (action == AwayTeamRoleAction.Added)
        {
            LoadoutCoordinator.TriggerGearUp(character);
        }
        RosterChanged?.Invoke();
        return action;
    }

    public static bool RemoveMember(Character? character, bool restoreOrders, bool speak = false)
    {
        if (character == null) { return false; }
        string? crewKey = GetCrewKey(character);
        if (string.IsNullOrEmpty(crewKey) || !Roster.Remove(crewKey))
        {
            return false;
        }

        CleanupMemberRuntime(crewKey, character, restoreOrders);
        if (speak && !character.Removed && !character.IsDead)
        {
            SpeakChat(character, "improvedbots.awayteam.chat.left", "Leaving the away team.");
        }

        EvaluateImmediate();
        RosterChanged?.Invoke();
        return true;
    }

    public static void Disband(Character? speaker = null, bool speak = true)
    {
        if (Roster.Count == 0) { return; }

        Character? chosenSpeaker = speaker;

        var keys = new List<string>(Roster.Entries.Keys);
        Roster.Clear();

        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            Character? member = FindCrewCharacterByKey(key);
            if (chosenSpeaker == null && member is { Removed: false, IsDead: false })
            {
                chosenSpeaker = member;
            }
            CleanupMemberRuntime(key, member, restoreOrders: true);
        }

        ClearFastCaches();
        LoadoutAssignments.UnassignAll(DefaultLoadouts.AwayTeamLoadoutId);

        if (speak && chosenSpeaker is { Removed: false, IsDead: false })
        {
            SpeakChat(chosenSpeaker, "improvedbots.awayteam.chat.disbanded", "Away team disbanded.");
        }

        RosterChanged?.Invoke();
    }

    public static void OnCharacterKilled(Character? character)
    {
        if (character == null) { return; }
        // Per Q12: auto-remove dead member and restore prior order snapshot in case of mid-round revival.
        RemoveMember(character, restoreOrders: true, speak: false);
    }

    public static void OnCharacterRemoved(Character? character)
    {
        if (character == null) { return; }
        RemoveMember(character, restoreOrders: false, speak: false);
    }

    public static void OnCharacterInfoRemoved(CharacterInfo? info)
    {
        if (info == null) { return; }
        string? crewKey = GetCrewKey(info);
        if (string.IsNullOrEmpty(crewKey) || !Roster.Remove(crewKey))
        {
            return;
        }

        Character? live = FindCrewCharacterByKey(crewKey);
        CleanupMemberRuntime(crewKey, live, restoreOrders: false);
        EvaluateImmediate();
        RosterChanged?.Invoke();
    }

    public static void OnManualVanillaOrderIssued(Character? character)
    {
        if (AwayTeamOrders.IsIssuingInternalOrder || character == null) { return; }
        if (!IsMember(character)) { return; }

        // Discard snapshot and drop away-team membership so the player's newly issued order / dismissal wins cleanly.
        RemoveMember(character, restoreOrders: false, speak: false);
    }

    public static void EvaluateImmediate() => OnTick(0f);

    private static void OnTick(float deltaTime)
    {
        if (!IsSingleplayerActive || Roster.Count == 0)
        {
            if (MemberBotIds.Count > 0 || SecurityBotIds.Count > 0)
            {
                ClearFastCaches();
            }
            return;
        }

        Character? controlled = GetControlledCharacter();

        SnapshotScratch.Clear();
        MemberBotIds.Clear();
        SecurityBotIds.Clear();
        MemberCharactersById.Clear();

        var chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (c == null || c.Removed || c.Info == null) { continue; }
            if (c.TeamID != CharacterTeamType.Team1 || c.IsEscorted) { continue; }

            string? key = GetCrewKey(c);
            if (key == null || !Roster.TryGetRole(key, out var role)) { continue; }

            if (!c.IsDead)
            {
                MemberBotIds.Add(c.ID);
                MemberCharactersById[c.ID] = c;
                if (role == AwayTeamRole.Security)
                {
                    SecurityBotIds.Add(c.ID);
                }
                AttachAttackListener(c);
                EnsureRoleFlagSynced(key, c, role);
            }

            SnapshotScratch.Add(new AwayTeamMemberSnapshot(
                key,
                c.ID,
                role,
                IsAlive: !c.IsDead,
                IsControlled: controlled == c,
                c.WorldPosition.X,
                c.WorldPosition.Y,
                c.CurrentHull?.ID ?? 0));
        }

        ushort leaderId = AwayTeamPlanner.Plan(SnapshotScratch, AppliedPlans, PlanScratch);
        _currentLeaderId = leaderId;
        _currentLeader = leaderId != 0 && MemberCharactersById.TryGetValue(leaderId, out var ldr) ? ldr : null;

        // Prune stale AppliedPlans entries for bots no longer in PlanScratch
        PruneScratch.Clear();
        foreach (ushort botId in AppliedPlans.Keys)
        {
            if (!MemberBotIds.Contains(botId))
            {
                PruneScratch.Add(botId);
            }
        }
        for (int i = 0; i < PruneScratch.Count; i++)
        {
            ushort deadId = PruneScratch[i];
            AppliedPlans.Remove(deadId);
            HoldTargetsByBotId.Remove(deadId);
            StaleCombatTimers.Remove(deadId);
        }

        FollowSlotByBotId.Clear();
        int followerSlot = 0;
        for (int i = 0; i < PlanScratch.Count; i++)
        {
            var plan = PlanScratch[i];
            if (plan.Directive == AwayTeamDirective.FollowLeader)
            {
                FollowSlotByBotId[plan.CharacterId] = followerSlot++;
            }
            if (!MemberCharactersById.TryGetValue(plan.CharacterId, out var member)) { continue; }

            bool hasPrev = AppliedPlans.TryGetValue(plan.CharacterId, out var prev);

            switch (plan.Directive)
            {
                case AwayTeamDirective.None:
                    if (!hasPrev || prev.Directive != AwayTeamDirective.None)
                    {
                        AwayTeamOrders.ClearMovementOrderOnLeader(member);
                        HoldTargetsByBotId.Remove(plan.CharacterId);
                    }
                    break;

                case AwayTeamDirective.FollowLeader:
                    if (_currentLeader != null &&
                        (!hasPrev ||
                         prev.Directive != AwayTeamDirective.FollowLeader ||
                         prev.LeaderId != plan.LeaderId ||
                         !HasActiveMovementOrder(member, isFollow: true)))
                    {
                        HoldTargetsByBotId.Remove(plan.CharacterId);
                        AwayTeamOrders.ApplyFollowOrder(member, _currentLeader);
                    }
                    break;

                case AwayTeamDirective.HoldPosition:
                    if (plan.ReanchorHold ||
                        !HoldTargetsByBotId.TryGetValue(plan.CharacterId, out var holdTarget) ||
                        !HasActiveMovementOrder(member, isFollow: false))
                    {
                        Hull? anchorHull = plan.AnchorHullId != 0
                            ? Entity.FindEntityByID(plan.AnchorHullId) as Hull
                            : member.CurrentHull;
                        holdTarget = new OrderTarget(new Vector2(plan.AnchorX, plan.AnchorY), anchorHull);
                        HoldTargetsByBotId[plan.CharacterId] = holdTarget;
                        AwayTeamOrders.ApplyHoldOrder(member, holdTarget);
                    }
                    break;
            }

            AppliedPlans[plan.CharacterId] = new AwayTeamPreviousPlan(
                plan.Directive,
                plan.LeaderId,
                plan.AnchorX,
                plan.AnchorY,
                plan.AnchorHullId);
        }

        if (SecurityBotIds.Count > 0)
        {
            _guardTimer += deltaTime > 0f ? deltaTime : AwayTeamConfig.TickIntervalSeconds;
            if (_guardTimer >= AwayTeamConfig.GuardIntervalSeconds)
            {
                float elapsed = _guardTimer;
                _guardTimer = 0f;
                RunSecurityGuardPass(elapsed);
            }
        }
        else
        {
            _guardTimer = 0f;
            StaleCombatTimers.Clear();
        }
    }

    private static void RunSecurityGuardPass(float elapsedSeconds)
    {
        double now = Timing.TotalTimeUnpaused;
        float attackRange = AwayTeamSettings.AttackRangeDisplayUnits;
        float attackRangeSq = attackRange * attackRange;

        // Prune expired recent attacks
        PruneScratch.Clear();
        foreach (var kv in RecentEnemyAttacks)
        {
            if (now - kv.Value > AwayTeamConfig.RecentAttackWindowSeconds)
            {
                PruneScratch.Add(kv.Key);
            }
        }
        for (int i = 0; i < PruneScratch.Count; i++)
        {
            RecentEnemyAttacks.Remove(PruneScratch[i]);
        }

        foreach (ushort secId in SecurityBotIds)
        {
            if (secId == _currentLeaderId) { continue; }
            if (!MemberCharactersById.TryGetValue(secId, out var secBot)) { continue; }
            if (secBot.Removed || secBot.IsDead || secBot.IsIncapacitated) { continue; }
            if (secBot.AIController is not HumanAIController hai) { continue; }
            if (!TryGetLiveAnchor(secId, out Vector2 anchor)) { continue; }

            var activeCombat = GetActiveCombatObjective(hai);
            if (activeCombat != null)
            {
                var enemy = activeCombat.Enemy;
                if (enemy == null || enemy.Removed || enemy.IsDead)
                {
                    StaleCombatTimers.Remove(secId);
                    continue;
                }

                if (AwayTeamLeash.IsBeyondDisengageRange(anchor.X, anchor.Y, enemy.WorldPosition.X, enemy.WorldPosition.Y, attackRange))
                {
                    float accumulated = (StaleCombatTimers.TryGetValue(secId, out float t) ? t : 0f) + elapsedSeconds;
                    StaleCombatTimers[secId] = accumulated;
                    if (AwayTeamLeash.ShouldAbandonStaleTarget(anchor.X, anchor.Y, enemy.WorldPosition.X, enemy.WorldPosition.Y, attackRange, accumulated))
                    {
                        activeCombat.Abandon = true;
                        StaleCombatTimers.Remove(secId);
                    }
                }
                else
                {
                    StaleCombatTimers.Remove(secId);
                }

                continue;
            }

            StaleCombatTimers.Remove(secId);

            // Idle Security member: look for highest-priority hostile within AttackRange of anchor
            Character? bestEnemy = null;
            float bestScoreSq = float.MaxValue;

            var allChars = Character.CharacterList;
            for (int i = 0; i < allChars.Count; i++)
            {
                var candidate = allChars[i];
                if (candidate == null || candidate == secBot || candidate.Removed || candidate.IsDead || candidate.IsIncapacitated)
                {
                    continue;
                }
                if (candidate.InDetectable || candidate.IsHandcuffed) { continue; }
                if (hai.IsFriendly(candidate)) { continue; }
                if (EnemyAIController.IsLatchedToSomeoneElse(candidate, secBot)) { continue; }

                float distToAnchorSq = Vector2.DistanceSquared(anchor, candidate.WorldPosition);
                if (distToAnchorSq > attackRangeSq) { continue; }

                bool recentlyAttackedTeam = RecentEnemyAttacks.ContainsKey(candidate.ID);
                if (!recentlyAttackedTeam && !IsThreatPerceptibleToTeam(secBot, hai, candidate))
                {
                    continue;
                }

                // Prefer enemies that actually struck the team before purely proximate enemies
                float effectiveScore = recentlyAttackedTeam ? distToAnchorSq * 0.25f : distToAnchorSq;
                if (effectiveScore < bestScoreSq)
                {
                    bestScoreSq = effectiveScore;
                    bestEnemy = candidate;
                }
            }

            if (bestEnemy != null)
            {
                hai.AddCombatObjective(AIObjectiveCombat.CombatMode.Offensive, bestEnemy);
            }
        }
    }

    private static bool IsThreatPerceptibleToTeam(Character secBot, HumanAIController secHai, Character enemy)
    {
        // Same sub / both outside requirement so bots don't try to aggro creatures outside through solid hull walls
        if (_currentLeader is { Removed: false, IsDead: false } leader)
        {
            if (enemy.Submarine == leader.Submarine)
            {
                if (leader.CurrentHull != null &&
                    (enemy.CurrentHull == leader.CurrentHull ||
                     (enemy.CurrentHull != null && leader.CurrentHull.linkedTo.Contains(enemy.CurrentHull))))
                {
                    return true;
                }

                if (leader.CanSeeTarget(enemy))
                {
                    return true;
                }
            }
        }

        if (enemy.Submarine == secBot.Submarine)
        {
            if (secBot.CurrentHull != null &&
                enemy.CurrentHull != null &&
                secHai.VisibleHulls.Contains(enemy.CurrentHull))
            {
                return true;
            }

            if (secBot.CanSeeTarget(enemy))
            {
                return true;
            }
        }

        return false;
    }

    private static AIObjectiveCombat? GetActiveCombatObjective(HumanAIController hai)
    {
        if (hai.ObjectiveManager.CurrentObjective is AIObjectiveCombat currentCombat)
        {
            return currentCombat;
        }

        var list = hai.ObjectiveManager.Objectives;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is AIObjectiveCombat c && !c.Abandon && !c.IsCompleted && c.Priority > 0f)
            {
                return c;
            }
        }

        return null;
    }

    private static bool HasActiveMovementOrder(Character character, bool isFollow)
    {
        if (character.AIController is not HumanAIController hai) { return true; }
        if (hai.ObjectiveManager.CurrentOrder is not AIObjectiveGoTo goTo) { return false; }
        return isFollow ? goTo.IsFollowOrder : goTo.IsWaitOrder;
    }

    private static void CancelConflictingFeaturesOnJoin(Character character)
    {
        if (LootCorpsesCoordinator.IsBotLooting(character))
        {
            LootCorpsesCoordinator.OnBotDiedOrRemoved(character);
        }

        AutoBuildCoordinator.OnBotDiedOrRemoved(character);
    }

    private static void ApplyRoleFlags(string crewKey, Character character, AwayTeamRole role)
    {
        if (!OriginalForceOffensiveByCrewId.TryGetValue(crewKey, out bool orig))
        {
            orig = character.ForceOffensiveCombatBehavior;
            OriginalForceOffensiveByCrewId[crewKey] = orig;
        }

        character.ForceOffensiveCombatBehavior = role == AwayTeamRole.Security || orig;
    }

    private static void EnsureRoleFlagSynced(string crewKey, Character character, AwayTeamRole role)
    {
        if (role == AwayTeamRole.Security && !character.ForceOffensiveCombatBehavior)
        {
            if (!OriginalForceOffensiveByCrewId.ContainsKey(crewKey))
            {
                OriginalForceOffensiveByCrewId[crewKey] = false;
            }
            character.ForceOffensiveCombatBehavior = true;
        }
    }

    private static void AttachAttackListener(Character character)
    {
        if (AttackHandlersByBotId.ContainsKey(character.ID)) { return; }

        Character.OnAttackedHandler handler = (attacker, attackResult) =>
        {
            if (attacker == null || attacker == character || attacker.Removed || attacker.IsDead) { return; }
            if (attackResult.Damage <= 0f) { return; }
            if (attacker.TeamID == character.TeamID) { return; }
            if (character.AIController is HumanAIController hai && hai.IsFriendly(attacker)) { return; }

            RecentEnemyAttacks[attacker.ID] = Timing.TotalTimeUnpaused;
        };

        character.OnAttacked += handler;
        AttackHandlersByBotId[character.ID] = handler;
    }

    private static void DetachAttackListener(Character? character)
    {
        if (character == null) { return; }
        if (AttackHandlersByBotId.Remove(character.ID, out var handler))
        {
            character.OnAttacked -= handler;
        }
    }

    private static void CleanupMemberRuntime(string crewKey, Character? character, bool restoreOrders)
    {
        if (OriginalForceOffensiveByCrewId.Remove(crewKey, out bool origOffensive) &&
            character is { Removed: false })
        {
            character.ForceOffensiveCombatBehavior = origOffensive;
        }

        if (character != null)
        {
            if (character.Info != null)
            {
                LoadoutAssignments.Unassign(character.Info, DefaultLoadouts.AwayTeamLoadoutId);
            }
            DetachAttackListener(character);
            MemberBotIds.Remove(character.ID);
            SecurityBotIds.Remove(character.ID);
            MemberCharactersById.Remove(character.ID);
            HoldTargetsByBotId.Remove(character.ID);
            AppliedPlans.Remove(character.ID);
            StaleCombatTimers.Remove(character.ID);
            if (_currentLeaderId == character.ID)
            {
                _currentLeaderId = 0;
                _currentLeader = null;
            }
        }

        if (restoreOrders)
        {
            AwayTeamOrders.RestoreAndRemoveSnapshot(crewKey, character);
        }
        else
        {
            AwayTeamOrders.DiscardSnapshot(crewKey);
        }
    }

    private static Character? FindCrewCharacterByKey(string crewKey)
    {
        var chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (c?.Info != null && GetCrewKey(c.Info) == crewKey)
            {
                return c;
            }
        }
        return null;
    }

    private static void OnLoadoutRegistryChanged()
    {
        if (!IsSingleplayerActive || MemberBotIds.Count == 0) { return; }

        foreach (Character member in MemberCharactersById.Values)
        {
            if (member is { Removed: false, IsDead: false, IsBot: true })
            {
                LoadoutCoordinator.TriggerGearUp(member);
            }
        }
    }

    private static Character? GetControlledCharacter()
    {
#if CLIENT
        return Character.Controlled;
#else
        return null;
#endif
    }

    private static void SpeakChat(Character speaker, string key, string fallback)
    {
        if (speaker.Removed || speaker.IsDead) { return; }
        string text = Localization.Get(key, fallback);
        if (!string.IsNullOrWhiteSpace(text))
        {
            speaker.Speak(text, identifier: key.ToIdentifier(), minDurationBetweenSimilar: 1.0f);
        }
    }

    private static void ClearFastCaches()
    {
        foreach (var kv in AttackHandlersByBotId)
        {
            if (Entity.FindEntityByID(kv.Key) is Character c)
            {
                c.OnAttacked -= kv.Value;
            }
        }
        AttackHandlersByBotId.Clear();
        MemberBotIds.Clear();
        SecurityBotIds.Clear();
        MemberCharactersById.Clear();
        FollowSlotByBotId.Clear();
        HoldTargetsByBotId.Clear();
        AppliedPlans.Clear();
        RecentEnemyAttacks.Clear();
        StaleCombatTimers.Clear();
        _currentLeaderId = 0;
        _currentLeader = null;
        _guardTimer = 0f;
    }

    public static void ResetAll(bool restoreOrders)
    {
        if (Roster.Count > 0)
        {
            var keys = new List<string>(Roster.Entries.Keys);
            Roster.Clear();
            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                Character? member = FindCrewCharacterByKey(key);
                CleanupMemberRuntime(key, member, restoreOrders);
            }
        }

        OriginalForceOffensiveByCrewId.Clear();
        AwayTeamOrders.ClearAllSnapshots();
        ClearFastCaches();
        LoadoutAssignments.UnassignAll(DefaultLoadouts.AwayTeamLoadoutId);
        RosterChanged?.Invoke();
    }

    private static void OnRoundStarted(GameSession _) => ResetAll(restoreOrders: false);

    private static void OnRoundEnded(GameSession _) => ResetAll(restoreOrders: true);

    private static void OnCampaignSave(CampaignMode campaign, XElement save)
    {
        // Away teams are per-round only; ensure any mid-round campaign save never persists temporary Follow/Wait orders.
        if (Roster.Count > 0)
        {
            ResetAll(restoreOrders: true);
        }
    }
}
