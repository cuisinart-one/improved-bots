using System;
using System.Collections;
using System.Reflection;
using ImprovedBots.AutoBuild;
using ImprovedBots.AutoDeconstruct;
using ImprovedBots.AwayTeam;
using ImprovedBots.Commands;
using ImprovedBots.Loadout;
using ImprovedBots.Loot;
using ImprovedBots.LootCorpses;
using ImprovedBots.MineResources;
using ImprovedBots.RepairSafety;
using ImprovedBots.Scheduling;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ImprovedBots;

public partial class Plugin : IBarotraumaPlugin
{
    public static readonly IDebugConsole DebugConsole = GetPluginService<IDebugConsole>();
    public static readonly ISimpleHookService HookService = GetPluginService<ISimpleHookService>();
    public static readonly IGameNetwork GameNetwork = GetPluginService<IGameNetwork>();

    internal static T GetPluginService<T>() where T : IPluginService
    {
#if DEBUG
        try
        {
            return PluginServiceProvider.GetService<T>();
        }
        catch (InvalidOperationException)
        {
            // Running inside DevHotReloadHost's MemoryStream PayloadLoadContext:
            // resolve services against the host LoadedPlugin registered in Barotrauma's PluginLoader.
            var resolved = TryResolveServiceViaDevHost<T>();
            if (resolved != null)
            {
                return resolved;
            }
            throw;
        }
#else
        return PluginServiceProvider.GetService<T>();
#endif
    }

#if DEBUG
    private static T? TryResolveServiceViaDevHost<T>() where T : IPluginService
    {
        var gameAsm = typeof(GameMain).Assembly;
        var loaderType = gameAsm.GetType("Barotrauma.Plugins.PluginLoader");
        var loadedProp = loaderType?.GetProperty("LoadedPlugins", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (loadedProp?.GetValue(null) is not IEnumerable loadedPlugins) { return default; }

        object? hostData = null;
        Assembly? hostAsm = null;

        foreach (var entry in loadedPlugins)
        {
            if (entry == null) { continue; }
            var t = entry.GetType();
            var asm = t.GetProperty("Assembly")?.GetValue(entry) as Assembly;
            if (asm == null) { continue; }
            var mains = t.GetProperty("PluginMains")?.GetValue(entry) as IEnumerable;
            bool isDevHost = false;
            if (mains != null)
            {
                foreach (var m in mains)
                {
                    if (m?.GetType().FullName == "ImprovedBots.DevHost.DevHotReloadHost")
                    {
                        isDevHost = true;
                        break;
                    }
                }
            }
            if (isDevHost)
            {
                hostAsm = asm;
                hostData = t.GetProperty("Data")?.GetValue(entry);
                break;
            }
        }

        if (hostData == null || hostAsm == null) { return default; }

        var servicesField = typeof(PluginServiceProvider).GetField("Services", BindingFlags.Static | BindingFlags.NonPublic);
        var servicesInstance = servicesField?.GetValue(null);
        var getInternal = typeof(PluginServiceProvider).GetMethod("GetServiceInternal", BindingFlags.Instance | BindingFlags.NonPublic);
        if (servicesInstance == null || getInternal == null) { return default; }

        return (T?)getInternal.MakeGenericMethod(typeof(T)).Invoke(servicesInstance, new[] { hostData, hostAsm });
    }
#endif

#if DEBUG
    private DebugBridge? _debugBridge;
#endif

    public void Init()
    {
        DebugConsole.NewMessage("[ImprovedBots] Hello World! Plugin loaded.", Color.Lime);

        UpdateScheduler.Init();
        GameNetwork.RegisterNetworkHeaders<PluginNetHeader>();
        LoadoutSettings.Init();
        LoadoutRegistry.Init();
        LoadoutAssignments.Init();
        LoadoutNetworking.Init();
        LoadoutCoordinator.Init();
        AutoBuildSettings.Init();
        AutoBuildRegistry.Init();
        AutoBuildNetworking.Init();
        AutoBuildCoordinator.Init();
        LootSettings.Init();
        LootNetworking.Init();
        LootCoordinator.Init();
        LootCorpsesSettings.Init();
        LootCorpsesNetworking.Init();
        LootCorpsesCoordinator.Init();
        MineResourcesSettings.Init();
        MineResourcesNetworking.Init();
        MineResourcesCoordinator.Init();
        RepairSafetySettings.Init();
        RepairSafetyPatch.Apply();
        BotSpeechPacingPatch.Apply();
        AutoDeconstructSettings.Init();
        AutoDeconstructCoordinator.Init();
        AwayTeamSettings.Init();
        AwayTeamCoordinator.Init();

#if DEBUG
        _debugBridge = new DebugBridge();
        _debugBridge.Start();
#if CLIENT
        Testing.DebugConsolePausePatch.Apply();
#endif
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
        LootCoordinator.Dispose();
        LootNetworking.Dispose();
        LootSettings.Dispose();
        AutoDeconstructCoordinator.Dispose();
        AutoDeconstructSettings.Dispose();
        BotSpeechPacingPatch.Remove();
        RepairSafetyPatch.Remove();
        RepairSafetySettings.Dispose();
        MineResourcesCoordinator.Dispose();
        MineResourcesNetworking.Dispose();
        MineResourcesSettings.Dispose();
        LootCorpsesCoordinator.Dispose();
        LootCorpsesNetworking.Dispose();
        LootCorpsesSettings.Dispose();
        AutoBuildCoordinator.Dispose();
        AutoBuildNetworking.Dispose();
        AutoBuildRegistry.Dispose();
        AutoBuildSettings.Dispose();
        LoadoutCoordinator.Dispose();
        LoadoutNetworking.Dispose();
        LoadoutAssignments.Dispose();
        LoadoutRegistry.Dispose();
        LoadoutSettings.Dispose();
        ExtendedCommandRegistry.Clear();

#if DEBUG
#if CLIENT
        Testing.DebugConsolePausePatch.Remove();
#endif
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