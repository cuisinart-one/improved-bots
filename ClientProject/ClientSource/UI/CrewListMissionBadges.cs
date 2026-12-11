using ImprovedBots.AutoBuild;
using ImprovedBots.AwayTeam;
using ImprovedBots.Commands;
using ImprovedBots.Loadout;
using ImprovedBots.Loot;
using ImprovedBots.LootCorpses;
using ImprovedBots.MineResources;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.UI;

/// <summary>
/// Registers all ImprovedBots "bot is busy" mission-badge providers with
/// <see cref="CrewListMissionBadgeManager"/> (shared glowing <c>objectiveicon</c> badge + cancel).
/// </summary>
internal static class CrewListMissionBadges
{
    private static readonly Color BusyColor = Color.LightGreen;
    private static readonly Color AwayTeamColor = new(130, 230, 150, 255);

    private static bool _applied;

    public static void Apply()
    {
        if (_applied) { return; }
        _applied = true;

        // Lower Order = higher priority. Active missions win over membership badge.
        CrewListMissionBadgeManager.RegisterProvider(new CrewListMissionBadgeProvider
        {
            Id = "improvedbots.mission.mine",
            Order = 10,
            Resolve = ResolveMine
        });

        CrewListMissionBadgeManager.RegisterProvider(new CrewListMissionBadgeProvider
        {
            Id = "improvedbots.mission.lootcorpses",
            Order = 20,
            Resolve = ResolveLootCorpses
        });

        CrewListMissionBadgeManager.RegisterProvider(new CrewListMissionBadgeProvider
        {
            Id = "improvedbots.mission.loot",
            Order = 30,
            Resolve = ResolveLoot
        });

        CrewListMissionBadgeManager.RegisterProvider(new CrewListMissionBadgeProvider
        {
            Id = "improvedbots.mission.gearup",
            Order = 40,
            Resolve = ResolveGearUp
        });

        CrewListMissionBadgeManager.RegisterProvider(new CrewListMissionBadgeProvider
        {
            Id = "improvedbots.mission.autobuild",
            Order = 50,
            Resolve = ResolveAutoBuild
        });

        CrewListMissionBadgeManager.RegisterProvider(new CrewListMissionBadgeProvider
        {
            Id = "improvedbots.mission.awayteam",
            Order = 60,
            Resolve = ResolveAwayTeam
        });
    }

    public static void Remove()
    {
        if (!_applied) { return; }
        _applied = false;

        CrewListMissionBadgeManager.UnregisterProvider("improvedbots.mission.mine");
        CrewListMissionBadgeManager.UnregisterProvider("improvedbots.mission.lootcorpses");
        CrewListMissionBadgeManager.UnregisterProvider("improvedbots.mission.loot");
        CrewListMissionBadgeManager.UnregisterProvider("improvedbots.mission.gearup");
        CrewListMissionBadgeManager.UnregisterProvider("improvedbots.mission.autobuild");
        CrewListMissionBadgeManager.UnregisterProvider("improvedbots.mission.awayteam");
    }

    private static CrewListMissionBadge? ResolveMine(Character bot)
    {
        if (!MineResourcesSettings.Enabled || !MineResourcesCoordinator.IsBotMining(bot)) { return null; }

        return new CrewListMissionBadge(
            Tag: "improvedbots.missionbadge.mine",
            Icon: ExtendedCommandDefaults.MissionIcon,
            Color: BusyColor,
            ToolTip: Localization.Get(
                "improvedbots.command.mineresources.active.description",
                "Currently mining resources. Click to recall this bot back to the sub."),
            OnCancel: static c =>
            {
                if (c.Removed || c.IsDead || !MineResourcesCoordinator.IsBotMining(c)) { return; }
                MineResourcesNetworking.RequestToggle(c, Character.Controlled, cancel: true);
            });
    }

    private static CrewListMissionBadge? ResolveLootCorpses(Character bot)
    {
        if (!LootCorpsesSettings.Enabled || !LootCorpsesCoordinator.IsBotLooting(bot)) { return null; }

        return new CrewListMissionBadge(
            Tag: "improvedbots.missionbadge.lootcorpses",
            Icon: ExtendedCommandDefaults.MissionIcon,
            Color: BusyColor,
            ToolTip: Localization.Get(
                "improvedbots.command.lootcorpses.active.description",
                "Currently looting corpses. Click to recall this bot back to the sub."),
            OnCancel: static c =>
            {
                if (c.Removed || c.IsDead || !LootCorpsesCoordinator.IsBotLooting(c)) { return; }
                LootCorpsesNetworking.RequestToggle(c, Character.Controlled, cancel: true);
            });
    }

    private static CrewListMissionBadge? ResolveLoot(Character bot)
    {
        if (!LootSettings.Enabled || !LootCoordinator.IsBotActivelyLooting(bot)) { return null; }

        return new CrewListMissionBadge(
            Tag: "improvedbots.missionbadge.loot",
            Icon: ExtendedCommandDefaults.MissionIcon,
            Color: BusyColor,
            ToolTip: Localization.Get(
                "improvedbots.missionbadge.loot.tooltip",
                "Currently looting. Click to unassign (will drop off any carried loot first)."),
            OnCancel: static c =>
            {
                if (c.Removed || c.IsDead || !LootCoordinator.IsLooter(c)) { return; }
                LootNetworking.RequestSetLooter(c, Character.Controlled, assign: false);
            });
    }

    private static CrewListMissionBadge? ResolveGearUp(Character bot)
    {
        if (!LoadoutSettings.Enabled || !LoadoutCoordinator.IsBotGearingUp(bot)) { return null; }

        return new CrewListMissionBadge(
            Tag: "improvedbots.missionbadge.gearup",
            Icon: ExtendedCommandDefaults.MissionIcon,
            Color: BusyColor,
            ToolTip: Localization.Get(
                "improvedbots.missionbadge.gearup.tooltip",
                "Currently gearing up. Click to cancel."),
            OnCancel: static c =>
            {
                if (c.Removed || c.IsDead || !LoadoutCoordinator.IsBotGearingUp(c)) { return; }
                LoadoutCoordinator.CancelGearUp(c);
            });
    }

    private static CrewListMissionBadge? ResolveAutoBuild(Character bot)
    {
        if (!AutoBuildSettings.Enabled || !AutoBuildCoordinator.IsBotBuilding(bot)) { return null; }

        return new CrewListMissionBadge(
            Tag: "improvedbots.missionbadge.autobuild",
            Icon: ExtendedCommandDefaults.MissionIcon,
            Color: BusyColor,
            ToolTip: Localization.Get(
                "improvedbots.missionbadge.autobuild.tooltip",
                "Currently auto-building. Click to cancel."),
            OnCancel: static c =>
            {
                if (c.Removed || c.IsDead) { return; }
                AutoBuildCoordinator.CancelJobForBot(c);
            });
    }

    private static CrewListMissionBadge? ResolveAwayTeam(Character bot)
    {
        if (!GameMain.IsSingleplayer || !AwayTeamCoordinator.IsMember(bot)) { return null; }

        return new CrewListMissionBadge(
            Tag: "improvedbots.missionbadge.awayteam",
            Icon: ExtendedCommandDefaults.AwayTeamIcon,
            Color: AwayTeamColor,
            ToolTip: Localization.Get(
                "improvedbots.awayteam.badge.tooltip",
                "Away team (click to leave)"),
            OnCancel: static c =>
            {
                if (c.Removed || c.IsDead || !AwayTeamCoordinator.IsMember(c)) { return; }
                AwayTeamCoordinator.RemoveMember(c, restoreOrders: true, speak: true);
            });
    }
}
