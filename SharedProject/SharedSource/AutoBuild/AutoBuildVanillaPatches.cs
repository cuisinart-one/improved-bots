using System;
using Barotrauma;
#if CLIENT
using Barotrauma.Networking;
#endif
using HarmonyLib;

namespace ImprovedBots.AutoBuild;

/// <summary>
/// Harmony patches protecting Auto-build reserved items and machine containers from vanilla cleanup,
/// cleaning up jobs on bot death/removal/firing, and resetting client state on disconnect.
/// </summary>
internal static class AutoBuildVanillaPatches
{
    private static Harmony? _harmony;

#if CLIENT
    public static event Action? ClientDisconnected;
#endif

    public static void Apply()
    {
        if (_harmony != null) { return; }

        _harmony = new Harmony("ImprovedBots.AutoBuild.VanillaPatches");

        var isValidTarget = AccessTools.Method(
            typeof(AIObjectiveCleanupItems),
            nameof(AIObjectiveCleanupItems.IsValidTarget),
            new[] { typeof(Item), typeof(Character), typeof(bool), typeof(bool), typeof(bool), typeof(bool) });
        if (isValidTarget != null)
        {
            _harmony.Patch(isValidTarget, postfix: new HarmonyMethod(typeof(AutoBuildVanillaPatches), nameof(IsValidCleanupTargetPostfix)));
        }

        var removeCharInfo = AccessTools.Method(typeof(CrewManager), nameof(CrewManager.RemoveCharacterInfo), new[] { typeof(CharacterInfo) });
        if (removeCharInfo != null)
        {
            _harmony.Patch(removeCharInfo, postfix: new HarmonyMethod(typeof(AutoBuildVanillaPatches), nameof(RemoveCharacterInfoPostfix)));
        }

        var killCharacter = AccessTools.Method(
            typeof(Character),
            nameof(Character.Kill),
            new[] { typeof(CauseOfDeathType), typeof(Affliction), typeof(bool), typeof(bool) });
        if (killCharacter != null)
        {
            _harmony.Patch(killCharacter, postfix: new HarmonyMethod(typeof(AutoBuildVanillaPatches), nameof(CharacterKillPostfix)));
        }

        var removeCharacter = AccessTools.Method(typeof(Character), nameof(Character.Remove));
        if (removeCharacter != null)
        {
            _harmony.Patch(removeCharacter, prefix: new HarmonyMethod(typeof(AutoBuildVanillaPatches), nameof(CharacterRemovePrefix)));
        }

#if CLIENT
        var clientQuit = AccessTools.Method(typeof(GameClient), nameof(GameClient.Quit));
        if (clientQuit != null)
        {
            _harmony.Patch(clientQuit, postfix: new HarmonyMethod(typeof(AutoBuildVanillaPatches), nameof(ClientQuitPostfix)));
        }
#endif
    }

    public static void Remove()
    {
        _harmony?.UnpatchSelf();
        _harmony = null;
    }

    private static void IsValidCleanupTargetPostfix(Item item, Character character, ref bool __result)
    {
        if (!AutoBuildSettings.Enabled || !__result || item == null || character == null || !character.IsBot)
        {
            return;
        }

        double now = Timing.TotalTimeUnpaused;
        if (AutoBuildCoordinator.IsItemReservedByOther(item.ID, character.ID, now))
        {
            __result = false;
            return;
        }

        if (item.Container != null && AutoBuildCoordinator.IsContainerReserved(item.Container.ID, now))
        {
            __result = false;
        }
    }

    private static void RemoveCharacterInfoPostfix(CharacterInfo characterInfo)
    {
        if (characterInfo == null) { return; }
        AutoBuildCoordinator.OnCharacterInfoRemoved(characterInfo.GetIdentifierUsingOriginalName());
    }

    private static void CharacterKillPostfix(Character __instance)
    {
        if (__instance != null && __instance.IsBot)
        {
            AutoBuildCoordinator.OnBotDiedOrRemoved(__instance);
        }
    }

    private static void CharacterRemovePrefix(Character __instance)
    {
        if (__instance != null && __instance.IsBot)
        {
            AutoBuildCoordinator.OnBotDiedOrRemoved(__instance);
        }
    }

#if CLIENT
    private static void ClientQuitPostfix()
    {
        ClientDisconnected?.Invoke();
        AutoBuildNetworking.ResetClientSession();
        AutoBuildRegistry.ResetActiveConfig();
        AutoBuildRegistry.ReloadPresetsFromDisk();
    }
#endif
}
