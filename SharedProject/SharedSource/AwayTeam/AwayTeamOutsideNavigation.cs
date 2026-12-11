using System.Collections.Generic;
using ImprovedBots.Common;
using ImprovedBots.MineResources;
using ImprovedBots.Navigation;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.AwayTeam;

/// <summary>
/// Per-bot <see cref="OpenWaterNavigator"/> for away-team follow/hold while outside.
/// Interior / airlock exit stay on vanilla GoTo; <see cref="OutsideNavigationHelpers.TryOpenNearbyExteriorDoor"/>
/// nudges stuck airlock exits. Does not borrow scooters or cutters.
/// </summary>
internal static class AwayTeamOutsideNavigation
{
    private static readonly Dictionary<ushort, OpenWaterNavigator> Navigators = new();

    public static void ClearAll() => Navigators.Clear();

    public static void Reset(ushort botId) => Navigators.Remove(botId);

    /// <summary>
    /// Returns true when this adapter fully handled the frame (caller should skip vanilla Act).
    /// </summary>
    public static bool Steer(Character bot, AIObjectiveGoTo goTo, float deltaTime)
    {
        if (bot == null || bot.Removed || bot.IsDead) { return false; }

        // Interior: keep vanilla GoTo (including airlock exit). Nudge exterior doors when chasing an outside goal.
        if (bot.CurrentHull != null)
        {
            bool chasingOutside =
                (goTo.Target is Character leader && leader.CurrentHull == null) ||
                (goTo.IsWaitOrder && goTo.Target != null && AIObjectiveGoTo.GetTargetHull(goTo.Target) == null);

            if (chasingOutside)
            {
                OutsideNavigationHelpers.TryOpenNearbyExteriorDoor(bot, out _);
            }

            Reset(bot.ID);
            return false;
        }

        if (!AwayTeamCoordinator.TryGetFollowOrHoldGoal(bot.ID, out Vector2 goal))
        {
            if (goTo.Target != null)
            {
                goal = goTo.Target.WorldPosition;
            }
            else
            {
                return false;
            }
        }

        if (!Navigators.TryGetValue(bot.ID, out var nav))
        {
            nav = new OpenWaterNavigator();
            Navigators[bot.ID] = nav;
        }

        bool hasScooter = MineResourcesHelpers.FindEquippedNonPocketableScooter(bot) != null;
        bool canBreak = MineResourcesHelpers.HasUsablePlasmaCutter(bot) && !hasScooter;
        float accept = goTo.CloseEnough > 0f ? goTo.CloseEnough : 150f;

        var status = nav.Step(
            bot,
            goal,
            goalAcceptanceRadius: accept,
            deltaTime,
            allowScooter: hasScooter,
            canBreakObstacles: canBreak);

        if (status == OpenWaterNavStatus.BreakObstacle)
        {
            nav.CutPendingObstacle(bot, deltaTime);
        }

        return true;
    }
}
