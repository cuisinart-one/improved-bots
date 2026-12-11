using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;
using ImprovedBots.AutoBuild;
using ImprovedBots.Core.AwayTeam;
using ImprovedBots.LootCorpses;
using ImprovedBots.Scheduling;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.AwayTeam;

/// <summary>
/// Orchestrates singleplayer Away Team membership, leader resolution, and silent Follow / anchored Hold orders.
/// </summary>
public static class AwayTeamCoordinator
{
    public const string TickTaskId = "awayteam.tick";

    private static readonly AwayTeamRoster Roster = new();

    // O(1) hot-path sets & lookup tables (mutated only on main thread during commands/ticks/hooks)
    private static readonly HashSet<ushort> MemberBotIds = new();
    private static readonly Dictionary<ushort, Character> MemberCharactersById = new();
    private static readonly Dictionary<ushort, int> FollowSlotByBotId = new();
    private static readonly Dictionary<ushort, OrderTarget> HoldTargetsByBotId = new();
    private static readonly Dictionary<ushort, AwayTeamPreviousPlan> AppliedPlans = new();

    // Pre-allocated tick scratch buffers (zero per-tick allocations)
    private static readonly List<AwayTeamMemberSnapshot> SnapshotScratch = new(16);
    private static readonly List<AwayTeamMemberPlan> PlanScratch = new(16);
    private static readonly List<ushort> PruneScratch = new(16);
    private static readonly List<string> DisbandScratch = new(16);

    private static ushort _currentLeaderId;
    private static Character? _currentLeader;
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
    }

    public static void Dispose()
    {
        if (!_initialized) { return; }
        _initialized = false;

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

    /// <summary>
    /// Mine / loot corpses / looter missions finish where the bot stands (keep carried items, no return-to-sub).
    /// </summary>
    public static bool ShouldCompleteOutsideMissionInPlace(Character? bot) => IsMember(bot);

    /// <summary>
    /// True when the bot is mid mine / loot-corpses / active loot so away-team OpenWater follow should yield.
    /// </summary>
    public static bool IsBusyWithOutsideMission(Character? bot)
    {
        if (bot == null || bot.Removed) { return false; }
        return MineResources.MineResourcesCoordinator.IsBotMining(bot) ||
               LootCorpsesCoordinator.IsBotLooting(bot) ||
               Loot.LootCoordinator.IsBotActivelyLooting(bot);
    }

    public static bool IsMemberId(ushort characterId) => MemberBotIds.Contains(characterId);

    internal static int GetFollowSlot(ushort characterId) =>
        FollowSlotByBotId.TryGetValue(characterId, out int slot) ? slot : 0;

    internal static Dictionary<ushort, Character>.ValueCollection GetMemberCharacters() =>
        MemberCharactersById.Values;

    /// <summary>
    /// Fast O(1) live anchor lookup used by follow / hold movement and open-water navigation helpers.
    /// </summary>
    public static bool TryGetLiveAnchor(ushort botId, out Vector2 worldAnchor) =>
        TryGetFollowOrHoldGoal(botId, out worldAnchor);

    /// <summary>
    /// Resolves the current follow target (controlled leader world position) or hold anchor for a member.
    /// </summary>
    public static bool TryGetFollowOrHoldGoal(ushort botId, out Vector2 goal)
    {
        if (AppliedPlans.TryGetValue(botId, out var plan))
        {
            if (plan.Directive == AwayTeamDirective.FollowLeader &&
                _currentLeader is { Removed: false, IsDead: false })
            {
                goal = _currentLeader.WorldPosition;
                return true;
            }

            if (plan.Directive == AwayTeamDirective.HoldPosition)
            {
                if (HoldTargetsByBotId.TryGetValue(botId, out var holdTarget))
                {
                    goal = holdTarget.WorldPosition;
                    return true;
                }

                goal = new Vector2(plan.AnchorX, plan.AnchorY);
                return true;
            }
        }

        goal = Vector2.Zero;
        return false;
    }

    public static AwayTeamToggleAction ToggleMembership(Character? character, bool speak = true)
    {
        if (!IsEligibleCrewMember(character) || character == null)
        {
            return AwayTeamToggleAction.Removed;
        }

        string? crewKey = GetCrewKey(character);
        if (string.IsNullOrEmpty(crewKey))
        {
            return AwayTeamToggleAction.Removed;
        }

        bool wasMember = Roster.Contains(crewKey);
        if (!wasMember)
        {
            BeginJoin(crewKey, character);
        }

        var action = Roster.Toggle(crewKey);

        switch (action)
        {
            case AwayTeamToggleAction.Added:
                if (speak)
                {
                    SpeakChat(character, "improvedbots.awayteam.chat.joined", "Joining the away team.");
                }
                break;

            case AwayTeamToggleAction.Removed:
                CleanupMemberRuntime(crewKey, character, restoreOrders: true);
                if (speak && !character.Removed && !character.IsDead)
                {
                    SpeakChat(character, "improvedbots.awayteam.chat.left", "Leaving the away team.");
                }
                break;
        }

        EvaluateImmediate();
        RosterChanged?.Invoke();
        return action;
    }

    public static bool AddMember(Character? character, bool speak = true)
    {
        if (!IsEligibleCrewMember(character) || character == null)
        {
            return false;
        }

        string? crewKey = GetCrewKey(character);
        if (string.IsNullOrEmpty(crewKey) || !Roster.Add(crewKey))
        {
            return false;
        }

        BeginJoin(crewKey, character);

        if (speak)
        {
            SpeakChat(character, "improvedbots.awayteam.chat.joined", "Joining the away team.");
        }

        EvaluateImmediate();
        RosterChanged?.Invoke();
        return true;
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

    public static void Disband(bool speak = true) => Disband(speaker: null, speak: speak);

    public static void Disband(Character? speaker, bool speak = true)
    {
        if (Roster.Count == 0) { return; }

        Character? chosenSpeaker = speaker;

        DisbandScratch.Clear();
        foreach (string key in Roster.Members)
        {
            DisbandScratch.Add(key);
        }

        Roster.Clear();

        for (int i = 0; i < DisbandScratch.Count; i++)
        {
            string key = DisbandScratch[i];
            Character? member = FindCrewCharacterByKey(key);
            if (chosenSpeaker == null && member is { Removed: false, IsDead: false })
            {
                chosenSpeaker = member;
            }
            CleanupMemberRuntime(key, member, restoreOrders: true);
        }

        DisbandScratch.Clear();
        ClearFastCaches();

        if (speak && chosenSpeaker is { Removed: false, IsDead: false })
        {
            SpeakChat(chosenSpeaker, "improvedbots.awayteam.chat.disbanded", "Away team disbanded.");
        }

        RosterChanged?.Invoke();
    }

    public static void OnCharacterKilled(Character? character)
    {
        if (character == null) { return; }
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

        RemoveMember(character, restoreOrders: false, speak: false);
    }

    public static void EvaluateImmediate() => OnTick(0f);

    private static void OnTick(float _)
    {
        if (!IsSingleplayerActive || Roster.Count == 0)
        {
            if (MemberBotIds.Count > 0)
            {
                ClearFastCaches();
            }
            return;
        }

        Character? controlled = GetControlledCharacter();

        SnapshotScratch.Clear();
        MemberBotIds.Clear();
        MemberCharactersById.Clear();

        var chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (c == null || c.Removed || c.Info == null) { continue; }
            if (c.TeamID != CharacterTeamType.Team1 || c.IsEscorted) { continue; }

            string? key = GetCrewKey(c);
            if (key == null || !Roster.Contains(key)) { continue; }

            if (!c.IsDead)
            {
                MemberBotIds.Add(c.ID);
                MemberCharactersById[c.ID] = c;
            }

            SnapshotScratch.Add(new AwayTeamMemberSnapshot(
                key,
                c.ID,
                IsAlive: !c.IsDead,
                IsControlled: controlled == c,
                IsActiveMiner: MineResources.MineResourcesCoordinator.IsBotMining(c),
                c.WorldPosition.X,
                c.WorldPosition.Y,
                c.CurrentHull?.ID ?? 0));
        }

        ushort leaderId = AwayTeamPlanner.Plan(SnapshotScratch, AppliedPlans, PlanScratch);
        _currentLeaderId = leaderId;
        _currentLeader = leaderId != 0 && MemberCharactersById.TryGetValue(leaderId, out var ldr) ? ldr : null;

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
                        // Dismissing the last order recreates autonomous objectives and would wipe
                        // MineResourcesObjective / LootCorpsesObjective from the manager.
                        if (!IsBusyWithOutsideMission(member))
                        {
                            AwayTeamOrders.ClearMovementOrderOnLeader(member);
                        }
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
                        // Follow adds an order (HasOrders stays true) so autonomous objectives are not wiped.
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
    }

    private static void BeginJoin(string crewKey, Character character)
    {
        CancelConflictingFeaturesOnJoin(character);
        AwayTeamOrders.CaptureSnapshotIfAbsent(crewKey, character);
    }

    private static void CancelConflictingFeaturesOnJoin(Character character)
    {
        // Spec: cancel AutoBuild on join. Also abort one-shot outside missions that would fight Follow/Hold.
        if (LootCorpsesCoordinator.IsBotLooting(character))
        {
            LootCorpsesCoordinator.OnBotDiedOrRemoved(character);
        }

        if (MineResources.MineResourcesCoordinator.IsBotMining(character))
        {
            MineResources.MineResourcesCoordinator.OnBotDiedOrRemoved(character);
        }

        AutoBuildCoordinator.OnBotDiedOrRemoved(character);

        // Active LootCoordinator looter assignment may coexist; do not unassign here.
    }

    private static bool HasActiveMovementOrder(Character character, bool isFollow)
    {
        if (character.AIController is not HumanAIController hai) { return true; }
        if (hai.ObjectiveManager.CurrentOrder is not AIObjectiveGoTo goTo) { return false; }
        return isFollow ? goTo.IsFollowOrder : goTo.IsWaitOrder;
    }

    private static void CleanupMemberRuntime(string crewKey, Character? character, bool restoreOrders)
    {
        if (character != null)
        {
            MemberBotIds.Remove(character.ID);
            MemberCharactersById.Remove(character.ID);
            HoldTargetsByBotId.Remove(character.ID);
            AppliedPlans.Remove(character.ID);
            FollowSlotByBotId.Remove(character.ID);
            AwayTeamOutsideNavigation.Reset(character.ID);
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
        MemberBotIds.Clear();
        MemberCharactersById.Clear();
        FollowSlotByBotId.Clear();
        HoldTargetsByBotId.Clear();
        AppliedPlans.Clear();
        _currentLeaderId = 0;
        _currentLeader = null;
    }

    public static void ResetAll(bool restoreOrders)
    {
        if (Roster.Count > 0)
        {
            DisbandScratch.Clear();
            foreach (string key in Roster.Members)
            {
                DisbandScratch.Add(key);
            }

            Roster.Clear();
            for (int i = 0; i < DisbandScratch.Count; i++)
            {
                string key = DisbandScratch[i];
                Character? member = FindCrewCharacterByKey(key);
                CleanupMemberRuntime(key, member, restoreOrders);
            }

            DisbandScratch.Clear();
        }

        AwayTeamOrders.ClearAllSnapshots();
        ClearFastCaches();
        RosterChanged?.Invoke();
    }

    private static void OnRoundStarted(GameSession _) => ResetAll(restoreOrders: false);

    private static void OnRoundEnded(GameSession _) => ResetAll(restoreOrders: true);

    private static void OnCampaignSave(CampaignMode campaign, XElement save)
    {
        if (Roster.Count > 0)
        {
            ResetAll(restoreOrders: true);
        }
    }
}