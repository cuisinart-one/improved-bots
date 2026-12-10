using ImprovedBots.AutoBuild;
using ImprovedBots.AutoDeconstruct;
using ImprovedBots.AwayTeam;
using ImprovedBots.Commands;
using ImprovedBots.DivingScooter;
using ImprovedBots.Loadout;
using ImprovedBots.LootCorpses;
using ImprovedBots.Scheduling;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ImprovedBots;

public partial class Plugin : IBarotraumaPlugin
{
    public static readonly IDebugConsole DebugConsole = PluginServiceProvider.GetService<IDebugConsole>();
    public static readonly ISimpleHookService HookService = PluginServiceProvider.GetService<ISimpleHookService>();
    public static readonly IGameNetwork GameNetwork = PluginServiceProvider.GetService<IGameNetwork>();

#if DEBUG
    private DebugBridge? _debugBridge;
#endif

    public void Init()
    {
        DebugConsole.NewMessage("[ImprovedBots] Hello World! Plugin loaded.", Color.Lime);

        UpdateScheduler.Init();
        GameNetwork.RegisterNetworkHeaders<PluginNetHeader>();
        BuiltInCommands.RegisterAll();
        LoadoutRegistry.Init();
        LoadoutAssignments.Init();
        LoadoutNetworking.Init();
        LoadoutCoordinator.Init();
        AutoBuildRegistry.Init();
        AutoBuildNetworking.Init();
        AutoBuildCoordinator.Init();
        LootCorpsesSettings.Init();
        LootCorpsesNetworking.Init();
        LootCorpsesCoordinator.Init();
        DivingScooterSettings.Init();
        DivingScooterVanillaPatches.Apply();
        AutoDeconstructSettings.Init();
        AutoDeconstructCoordinator.Init();
        AwayTeamSettings.Init();
        AwayTeamCoordinator.Init();

#if DEBUG
        _debugBridge = new DebugBridge();
        _debugBridge.Start();
#endif

        InitProjectSpecific();
    }

    public static partial void InitProjectSpecific();
    public static partial void DisposeProjectSpecific();

    public void Dispose()
    {
        DisposeProjectSpecific();
        AwayTeamCoordinator.Dispose();
        AwayTeamSettings.Dispose();
        AutoDeconstructCoordinator.Dispose();
        AutoDeconstructSettings.Dispose();
        DivingScooterVanillaPatches.Remove();
        DivingScooterSettings.Dispose();
        LootCorpsesCoordinator.Dispose();
        LootCorpsesNetworking.Dispose();
        LootCorpsesSettings.Dispose();
        AutoBuildCoordinator.Dispose();
        AutoBuildNetworking.Dispose();
        AutoBuildRegistry.Dispose();
        LoadoutCoordinator.Dispose();
        LoadoutNetworking.Dispose();
        LoadoutAssignments.Dispose();
        LoadoutRegistry.Dispose();
        ExtendedCommandRegistry.Clear();

#if DEBUG
        _debugBridge?.Dispose();
        _debugBridge = null;
#endif

        ItemIndex.Clear();
        UpdateScheduler.Dispose();
        DebugConsole.NewMessage("[ImprovedBots] Plugin unloaded.", Color.Red);
        GC.SuppressFinalize(this);
    }

    public void OnContentLoaded()
    {
        
    }
}