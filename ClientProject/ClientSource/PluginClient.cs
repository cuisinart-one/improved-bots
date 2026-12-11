using ImprovedBots.Client.AutoBuild;
using ImprovedBots.Client.AwayTeam;
using ImprovedBots.Client.Commands;
using ImprovedBots.Client.Loadout;
using ImprovedBots.Client.Loot;
using ImprovedBots.Client.LootCorpses;
using ImprovedBots.Client.MineResources;
using ImprovedBots.Client.UI;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ImprovedBots;

public partial class Plugin
{
    public static partial void InitProjectSpecific()
    {
        ExtendedCommandMenuPatch.Apply();
        CrewListBadgeManager.Apply();
        CrewListMissionBadgeManager.Apply();
        CrewListMissionBadges.Apply();
        LoadoutAssignMenu.Register();
        AutoBuildMenu.Register();
        LootCorpsesMenu.Register();
        MineResourcesMenu.Register();
        LootMenu.Register();
        LootCrewListBadge.Apply();
        LootContextMenuPatch.Apply();
        AwayTeamMenu.Register();
        DebugConsole.NewMessage("[ImprovedBots] Client initialized.", Color.Cyan);
    }

    public static partial void DisposeProjectSpecific()
    {
        AutoBuildEditor.Close();
        AwayTeamMenu.Unregister();
        LootContextMenuPatch.Remove();
        LootCrewListBadge.Remove();
        LootMenu.Unregister();
        AutoBuildMenu.Unregister();
        MineResourcesMenu.Unregister();
        LootCorpsesMenu.Unregister();
        LoadoutEditor.Close();
        LoadoutAssignMenu.Unregister();
        CrewListMissionBadges.Remove();
        CrewListMissionBadgeManager.Remove();
        CrewListBadgeManager.Remove();
        ExtendedCommandMenuPatch.Remove();
    }
}