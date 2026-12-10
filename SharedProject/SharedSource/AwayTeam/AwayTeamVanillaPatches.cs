using System;
using System.Collections.Generic;
using System.Reflection;
using ImprovedBots.Core.AwayTeam;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ImprovedBots.AwayTeam;

/// <summary>
/// Harmony patches for Security combat engagement within AttackRange, manual vanilla order removal,
/// and character lifecycle cleanup.
/// </summary>
internal static class AwayTeamVanillaPatches
{
    private delegate void CombatEngageDelegate(AIObjectiveCombat instance, float deltaTime);

    private static readonly CombatEngageDelegate? EngageCaller = BuildEngageCaller();

    private static Harmony? _harmony;

    public static void Apply()
    {
        if (_harmony != null) { return; }

        _harmony = new Harmony("ImprovedBots.AwayTeam.VanillaPatches");

        var combatMove = AccessTools.Method(typeof(AIObjectiveCombat), "Move", new[] { typeof(float) });
        if (combatMove != null && EngageCaller != null)
        {
            _harmony.Patch(combatMove, prefix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(CombatMovePrefix)));
        }

        var findBestHull = AccessTools.Method(
            typeof(AIObjectiveFindSafety),
            nameof(AIObjectiveFindSafety.FindBestHull),
            new[] { typeof(Hull).MakeByRefType(), typeof(IEnumerable<Hull>), typeof(bool) });
        if (findBestHull != null)
        {
            _harmony.Patch(findBestHull, prefix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(FindBestHullPrefix)));
        }

        var rescueLoopPriority = AccessTools.Method(typeof(AIObjectiveLoop<Character>), "GetPriority");
        if (rescueLoopPriority != null)
        {
            _harmony.Patch(rescueLoopPriority, postfix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(RescueLoopGetPriorityPostfix)));
        }

        var goToCloseEnough = AccessTools.PropertyGetter(typeof(AIObjectiveGoTo), nameof(AIObjectiveGoTo.CloseEnough));
        if (goToCloseEnough != null)
        {
            _harmony.Patch(goToCloseEnough, postfix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(GoToCloseEnoughPostfix)));
        }

        var goToAct = AccessTools.Method(typeof(AIObjectiveGoTo), "Act", new[] { typeof(float) });
        if (goToAct != null)
        {
            _harmony.Patch(goToAct, postfix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(GoToActPostfix)));
        }

        var setOrder = AccessTools.Method(
            typeof(Character),
            nameof(Character.SetOrder),
            new[] { typeof(Order), typeof(bool), typeof(bool), typeof(bool) });
        if (setOrder != null)
        {
            _harmony.Patch(setOrder, prefix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(CharacterSetOrderPrefix)));
        }

        var killCharacter = AccessTools.Method(
            typeof(Character),
            nameof(Character.Kill),
            new[] { typeof(CauseOfDeathType), typeof(Affliction), typeof(bool), typeof(bool) });
        if (killCharacter != null)
        {
            _harmony.Patch(killCharacter, postfix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(CharacterKillPostfix)));
        }

        var removeCharacter = AccessTools.Method(typeof(Character), nameof(Character.Remove));
        if (removeCharacter != null)
        {
            _harmony.Patch(removeCharacter, prefix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(CharacterRemovePrefix)));
        }

        var removeCharInfo = AccessTools.Method(
            typeof(CrewManager),
            nameof(CrewManager.RemoveCharacterInfo),
            new[] { typeof(CharacterInfo) });
        if (removeCharInfo != null)
        {
            _harmony.Patch(removeCharInfo, postfix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(RemoveCharacterInfoPostfix)));
        }
    }

    public static void Remove()
    {
        _harmony?.UnpatchSelf();
        _harmony = null;
    }

    private static CombatEngageDelegate? BuildEngageCaller()
    {
        MethodInfo? engageMethod = AccessTools.Method(typeof(AIObjectiveCombat), "Engage", new[] { typeof(float) });
        if (engageMethod == null) { return null; }

        try
        {
            return (CombatEngageDelegate)Delegate.CreateDelegate(typeof(CombatEngageDelegate), engageMethod);
        }
        catch
        {
            return null;
        }
    }

    private static bool CombatMovePrefix(AIObjectiveCombat __instance, float deltaTime)
    {
        if (EngageCaller == null || __instance?.character is not { IsBot: true, Removed: false } bot)
        {
            return true;
        }

        if (!AwayTeamCoordinator.IsSecurityBot(bot.ID))
        {
            return true;
        }

        if (__instance.Mode == AIObjectiveCombat.CombatMode.Retreat)
        {
            return true;
        }

        Character? enemy = __instance.Enemy;
        if (enemy == null || enemy.Removed || enemy.IsDead)
        {
            return true;
        }

        if (!AwayTeamCoordinator.TryGetLiveAnchor(bot.ID, out Vector2 anchor))
        {
            return true;
        }

        float attackRange = AwayTeamSettings.AttackRangeDisplayUnits;
        if (!AwayTeamLeash.IsWithinAttackRange(
                anchor.X,
                anchor.Y,
                enemy.WorldPosition.X,
                enemy.WorldPosition.Y,
                attackRange))
        {
            // Beyond attack range: fall back to vanilla follow/hold-and-shoot so the bot returns toward its anchor.
            return true;
        }

        EngageCaller(__instance, deltaTime);
        return false;
    }

    private static void FindBestHullPrefix(AIObjectiveFindSafety __instance, ref bool allowChangingSubmarine)
    {
        if (!allowChangingSubmarine) { return; }

        Character? character = __instance?.character;
        if (character == null || character.Removed || !character.IsBot) { return; }
        if (!AwayTeamCoordinator.IsMemberId(character.ID)) { return; }

        // Vanilla FindBestHull checks (!allowChangingSubmarine && !potentialHull.OutpostModuleTags.Contains(Tags.Airlock))
        // when inside a hull, which zeroes hullSafety for every interior hull when allowChangingSubmarine is true
        // (the default for Team1). Force allowChangingSubmarine=false while inside a hull so away-team bots
        // can evacuate to adjacent safe hulls on the current submarine.
        if (character.CurrentHull != null && character.Submarine != null)
        {
            allowChangingSubmarine = false;
        }
    }

    private static void RescueLoopGetPriorityPostfix(AIObjectiveLoop<Character> __instance, ref float __result)
    {
        if (__result <= 0f || __instance is not AIObjectiveRescueAll rescueObjective) { return; }

        Character? bot = rescueObjective.character;
        if (bot == null || bot.Removed || !bot.IsBot || !bot.IsMedic) { return; }
        if (!AwayTeamCoordinator.IsMemberId(bot.ID)) { return; }
        if (rescueObjective.objectiveManager.IsOrder(rescueObjective)) { return; }
        if (rescueObjective.Targets.Contains(bot)) { return; }

        bool hasAwayTeamTarget = false;
        foreach (Character target in rescueObjective.Targets)
        {
            if (target != null && !target.Removed && AwayTeamCoordinator.IsMemberId(target.ID))
            {
                hasAwayTeamTarget = true;
                break;
            }
        }

        if (!hasAwayTeamTarget) { return; }

        // Vanilla AIObjectiveLoop caps non-order AIObjectiveRescueAll at LowestOrderPriority - 1 (59)
        // unless the medic themselves is injured, so follow/wait orders (70) would otherwise block
        // an away-team medic from treating injured teammates.
        float normalized = MathHelper.Clamp(__result / (AIObjectiveManager.LowestOrderPriority - 1f), 0f, 1f);
        float boosted = MathHelper.Lerp(
            AIObjectiveManager.HighestOrderPriority + 1f,
            AIObjectiveManager.EmergencyObjectivePriority,
            normalized);
        if (boosted > __result)
        {
            __result = boosted;
            rescueObjective.Priority = boosted;
        }
    }

    private static void GoToCloseEnoughPostfix(AIObjectiveGoTo __instance, ref float __result)
    {
        if (!__instance.IsFollowOrder) { return; }

        Character? bot = __instance.character;
        if (bot == null || bot.Removed || !bot.IsBot) { return; }
        if (!AwayTeamCoordinator.IsMemberId(bot.ID)) { return; }

        // Keep vanilla 50 px airlock transition when one character is inside and the other is outside.
        if (__instance.Target is Character target && (target.CurrentHull == null) != (bot.CurrentHull == null))
        {
            return;
        }

        float maxFollow = AwayTeamConfig.GetStaggeredFollowDistanceDisplayUnits(
            AwayTeamSettings.FollowDistanceMeters,
            AwayTeamCoordinator.GetFollowSlot(bot.ID));
        if (__result > maxFollow)
        {
            __result = maxFollow;
        }
    }

    private const float OpenWaterSeparationRadius = 110f;

    private static void GoToActPostfix(AIObjectiveGoTo __instance, float deltaTime)
    {
        if (!__instance.IsFollowOrder) { return; }

        Character? bot = __instance.character;
        if (bot == null || bot.Removed || bot.IsDead || !bot.IsBot || bot.CurrentHull != null) { return; }
        if (!AwayTeamCoordinator.IsMemberId(bot.ID)) { return; }

        Vector2 separation = Vector2.Zero;
        Vector2 myPos = bot.WorldPosition;
        int mySlot = AwayTeamCoordinator.GetFollowSlot(bot.ID);

        foreach (Character other in AwayTeamCoordinator.GetMemberCharacters())
        {
            if (other == null || other == bot || other.Removed || other.IsDead || other.CurrentHull != null)
            {
                continue;
            }

            Vector2 diff = myPos - other.WorldPosition;
            float distSq = diff.LengthSquared();
            if (distSq >= OpenWaterSeparationRadius * OpenWaterSeparationRadius)
            {
                continue;
            }

            Vector2 awayDir;
            float dist;
            if (distSq < 1f)
            {
                float angle = (mySlot % 4) * MathHelper.PiOver2 + 0.4f;
                awayDir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                dist = 0f;
            }
            else
            {
                dist = MathF.Sqrt(distSq);
                awayDir = diff / dist;
            }

            float strength = (1f - dist / OpenWaterSeparationRadius) * 0.65f;
            separation += awayDir * strength;
        }

        if (separation != Vector2.Zero)
        {
            bot.AIController.SteeringManager.SteeringManual(deltaTime, separation);
        }
    }

    private static void CharacterSetOrderPrefix(Character __instance, Order order)
    {
        if (AwayTeamOrders.IsIssuingInternalOrder || __instance == null || order == null)
        {
            return;
        }

        AwayTeamCoordinator.OnManualVanillaOrderIssued(__instance);
    }

    private static void CharacterKillPostfix(Character __instance)
    {
        if (__instance != null && __instance.IsDead)
        {
            AwayTeamCoordinator.OnCharacterKilled(__instance);
        }
    }

    private static void CharacterRemovePrefix(Character __instance)
    {
        if (__instance != null)
        {
            AwayTeamCoordinator.OnCharacterRemoved(__instance);
        }
    }

    private static void RemoveCharacterInfoPostfix(CharacterInfo characterInfo)
    {
        if (characterInfo != null)
        {
            AwayTeamCoordinator.OnCharacterInfoRemoved(characterInfo);
        }
    }
}
