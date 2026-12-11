using System;
using System.Collections.Generic;
using ImprovedBots.Core.AwayTeam;
using ImprovedBots.Navigation;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ImprovedBots.AwayTeam;

/// <summary>
/// Harmony patches for away-team follow spacing, open-water navigation, medic rescue,
/// interior safety evacuation, manual-order removal, and lifecycle cleanup.
/// </summary>
internal static class AwayTeamVanillaPatches
{
    private const float OpenWaterSeparationRadius = 110f;

    private static Harmony? _harmony;

    public static void Apply()
    {
        if (_harmony != null) { return; }

        _harmony = new Harmony("ImprovedBots.AwayTeam.VanillaPatches");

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
            _harmony.Patch(
                goToAct,
                prefix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(GoToActPrefix)),
                postfix: new HarmonyMethod(typeof(AwayTeamVanillaPatches), nameof(GoToActPostfix)));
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
        AwayTeamOutsideNavigation.ClearAll();
    }

    private static void FindBestHullPrefix(AIObjectiveFindSafety __instance, ref bool allowChangingSubmarine)
    {
        if (!allowChangingSubmarine) { return; }

        Character? character = __instance?.character;
        if (character == null || character.Removed || !character.IsBot) { return; }
        if (!AwayTeamCoordinator.IsMemberId(character.ID)) { return; }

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

    /// <summary>
    /// Outside away-team follow/hold: skip vanilla GoTo steering and use OpenWaterNavigator instead.
    /// </summary>
    private static bool GoToActPrefix(AIObjectiveGoTo __instance, float deltaTime)
    {
        if (!__instance.IsFollowOrder && !__instance.IsWaitOrder) { return true; }

        Character? bot = __instance.character;
        if (bot == null || bot.Removed || bot.IsDead || !bot.IsBot) { return true; }
        if (!AwayTeamCoordinator.IsMemberId(bot.ID)) { return true; }

        // Let mine/loot/loot-corpses own outside movement while those missions are active.
        if (AwayTeamCoordinator.IsBusyWithOutsideMission(bot))
        {
            AwayTeamOutsideNavigation.Reset(bot.ID);
            return true;
        }

        bool handled = AwayTeamOutsideNavigation.Steer(bot, __instance, deltaTime);
        if (handled)
        {
            ApplyOpenWaterSeparation(bot, deltaTime);
            return false;
        }

        return true;
    }

    private static void GoToActPostfix(AIObjectiveGoTo __instance, float deltaTime)
    {
        // Separation for outside follow is applied in the prefix when OpenWaterNav handles the frame.
        // No-op postfix kept so Harmony registration stays stable if we add interior tweaks later.
        _ = __instance;
        _ = deltaTime;
    }

    private static void ApplyOpenWaterSeparation(Character bot, float deltaTime)
    {
        if (bot.CurrentHull != null) { return; }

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
            AwayTeamOutsideNavigation.Reset(__instance.ID);
            AwayTeamCoordinator.OnCharacterKilled(__instance);
        }
    }

    private static void CharacterRemovePrefix(Character __instance)
    {
        if (__instance != null)
        {
            AwayTeamOutsideNavigation.Reset(__instance.ID);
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
