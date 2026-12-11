using System;
using System.Reflection;
using ImprovedBots.Core.Settings;
using ImprovedBots.Scheduling;
using Barotrauma;
#if CLIENT
using Barotrauma.Networking;
#endif
using HarmonyLib;

namespace ImprovedBots.Loadout;

/// <summary>
/// Harmony patches protecting loadout-desired items from vanilla cleanup/unequip logic,
/// cleaning up assignments when crew members are removed, and waking loadout scans on inventory changes.
/// </summary>
internal static class LoadoutVanillaPatches
{
    private static Harmony? _harmony;

#if CLIENT
    public static event Action? ClientDisconnected;
#endif

    public static void Apply()
    {
        if (_harmony != null) { return; }

        _harmony = new Harmony("ImprovedBots.Loadout.VanillaPatches");

        var isValidTarget = AccessTools.Method(
            typeof(AIObjectiveCleanupItems),
            nameof(AIObjectiveCleanupItems.IsValidTarget),
            new[] { typeof(Item), typeof(Character), typeof(bool), typeof(bool), typeof(bool), typeof(bool) });
        if (isValidTarget != null)
        {
            _harmony.Patch(isValidTarget, postfix: new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(IsValidCleanupTargetPostfix)));
        }

        // Patch KeepDivingGearOn and AllowAutomaticItemUnequipping on AIObjective and all overriding subclasses.
        var aiObjectiveBase = typeof(AIObjective);
        var keepDivingMethod = new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(KeepDivingGearOnPostfix));
        var allowUnequipMethod = new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(AllowAutomaticUnequippingPostfix));

        foreach (var type in aiObjectiveBase.Assembly.GetTypes())
        {
            if (!aiObjectiveBase.IsAssignableFrom(type)) { continue; }

            var keepGetter = type.GetProperty(nameof(AIObjective.KeepDivingGearOn),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)?.GetGetMethod(true);
            if (keepGetter != null && !keepGetter.IsAbstract)
            {
                _harmony.Patch(keepGetter, postfix: keepDivingMethod);
            }

            var unequipGetter = type.GetProperty(nameof(AIObjective.AllowAutomaticItemUnequipping),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)?.GetGetMethod(true);
            if (unequipGetter != null && !unequipGetter.IsAbstract)
            {
                _harmony.Patch(unequipGetter, postfix: allowUnequipMethod);
            }
        }

        var removeCharInfo = AccessTools.Method(typeof(CrewManager), nameof(CrewManager.RemoveCharacterInfo), new[] { typeof(CharacterInfo) });
        if (removeCharInfo != null)
        {
            _harmony.Patch(removeCharInfo, postfix: new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(RemoveCharacterInfoPostfix)));
        }

        var killCharacter = AccessTools.Method(
            typeof(Character),
            nameof(Character.Kill),
            new[] { typeof(CauseOfDeathType), typeof(Affliction), typeof(bool), typeof(bool) });
        if (killCharacter != null)
        {
            _harmony.Patch(killCharacter, postfix: new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(CharacterKillPostfix)));
        }

        var removeCharacter = AccessTools.Method(typeof(Character), nameof(Character.Remove));
        if (removeCharacter != null)
        {
            _harmony.Patch(removeCharacter, prefix: new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(CharacterRemovePrefix)));
        }

        var putItem = AccessTools.Method(
            typeof(Inventory),
            "PutItem",
            new[] { typeof(Item), typeof(int), typeof(Character), typeof(bool), typeof(bool), typeof(bool) });
        if (putItem != null)
        {
            _harmony.Patch(putItem, postfix: new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(InventoryChangedPostfix)));
        }

        var charPutItem = AccessTools.Method(
            typeof(CharacterInventory),
            "PutItem",
            new[] { typeof(Item), typeof(int), typeof(Character), typeof(bool), typeof(bool), typeof(bool) });
        if (charPutItem != null)
        {
            _harmony.Patch(charPutItem, postfix: new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(InventoryChangedPostfix)));
        }

        var removeItem = AccessTools.Method(typeof(Inventory), nameof(Inventory.RemoveItem), new[] { typeof(Item) });
        if (removeItem != null)
        {
            _harmony.Patch(removeItem, postfix: new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(InventoryChangedPostfix)));
        }

        var charRemoveItem = AccessTools.Method(typeof(CharacterInventory), nameof(CharacterInventory.RemoveItem), new[] { typeof(Item) });
        if (charRemoveItem != null)
        {
            _harmony.Patch(charRemoveItem, postfix: new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(InventoryChangedPostfix)));
        }

#if CLIENT
        var clientQuit = AccessTools.Method(typeof(GameClient), nameof(GameClient.Quit));
        if (clientQuit != null)
        {
            _harmony.Patch(clientQuit, postfix: new HarmonyMethod(typeof(LoadoutVanillaPatches), nameof(ClientQuitPostfix)));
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
        if (!__result || item == null || character == null || !character.IsBot)
        {
            return;
        }

        bool reservedByOther = LoadoutCoordinator.Reservations.IsReservedByOther(
            item.ID,
            character.ID,
            Timing.TotalTimeUnpaused);
        bool protectedByLoadout =
            LoadoutAssignments.Has(character) &&
            LoadoutCoordinator.IsItemProtectedByLoadout(character, item);

        if (FeatureGateRules.ShouldBlockCleanupForLoadoutPath(
                LoadoutSettings.Enabled,
                reservedByOther,
                protectedByLoadout))
        {
            __result = false;
        }
    }

    private static void KeepDivingGearOnPostfix(AIObjective __instance, ref bool __result)
    {
        if (!FeatureGateRules.ShouldRunLoadoutBehavior(LoadoutSettings.Enabled) || __result) { return; }
        var character = __instance.character;
        if (character == null || !character.IsBot || !LoadoutAssignments.Has(character))
        {
            return;
        }

        if (LoadoutCoordinator.IsWearingLoadoutDivingGear(character))
        {
            __result = true;
        }
    }

    private static void AllowAutomaticUnequippingPostfix(AIObjective __instance, ref bool __result)
    {
        if (!FeatureGateRules.ShouldRunLoadoutBehavior(LoadoutSettings.Enabled) || !__result) { return; }
        var character = __instance.character;
        if (character == null || !character.IsBot || !LoadoutAssignments.Has(character))
        {
            return;
        }

        if (LoadoutCoordinator.IsHoldingLoadoutItem(character))
        {
            __result = false;
        }
    }

    private static void RemoveCharacterInfoPostfix(CharacterInfo characterInfo)
    {
        if (characterInfo == null) { return; }

        int key = LoadoutAssignments.GetCharacterKey(characterInfo);
        LoadoutAssignments.RemoveCharacter(key);
        LoadoutCoordinator.OnCharacterInfoRemoved(key);
#if SERVER
        LoadoutNetworking.BroadcastSyncAll();
#endif
    }

#if CLIENT
    private static void ClientQuitPostfix()
    {
        ClientDisconnected?.Invoke();
        LoadoutRegistry.ReloadFromDisk();
        LoadoutAssignments.ClearAll();
        LoadoutCoordinator.ClearDesiredCache();
    }
#endif

    private static void CharacterKillPostfix(Character __instance)
    {
        if (__instance != null && __instance.IsBot)
        {
            LoadoutCoordinator.OnBotDiedOrRemoved(__instance);
        }
    }

    private static void CharacterRemovePrefix(Character __instance)
    {
        if (__instance != null && __instance.IsBot)
        {
            LoadoutCoordinator.OnBotDiedOrRemoved(__instance);
        }
    }

    private static void InventoryChangedPostfix(Inventory __instance)
    {
        if (!FeatureGateRules.ShouldRunLoadoutBehavior(LoadoutSettings.Enabled)) { return; }
        if (!UpdateScheduler.IsScopeActive(TaskScope.InRound | TaskScope.Authority)) { return; }
        if (__instance is CharacterInventory ci && ci.Owner is Character c &&
            !c.Removed && c.IsBot && LoadoutAssignments.Has(c))
        {
            LoadoutCoordinator.InvalidateDesiredCache(c.ID);
            UpdateScheduler.Wake(LoadoutCoordinator.ScanTaskId, c);
        }
    }
}
