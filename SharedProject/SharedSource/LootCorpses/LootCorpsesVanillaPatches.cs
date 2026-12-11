using System.Reflection;
using Barotrauma;
#if CLIENT
using Barotrauma.Networking;
#endif
using HarmonyLib;

namespace ImprovedBots.LootCorpses;

/// <summary>
/// Harmony patches allowing suited bots to loot outside without AIObjectiveFindSafety pulling them back inside,
/// protecting tracked loot from vanilla cleanup, cancelling on new vanilla orders, and cleaning up on lifecycle events.
/// </summary>
internal static class LootCorpsesVanillaPatches
{
    private static readonly AccessTools.FieldRef<AIObjectiveManager, Character>? ObjectiveManagerCharacterRef =
        AccessTools.FieldRefAccess<AIObjectiveManager, Character>("character");

    private static Harmony? _harmony;

    public static void Apply()
    {
        if (_harmony != null) { return; }

        _harmony = new Harmony("ImprovedBots.LootCorpses.VanillaPatches");

        var findSafetyGetPriority = AccessTools.Method(typeof(AIObjectiveFindSafety), "GetPriority");
        if (findSafetyGetPriority != null)
        {
            _harmony.Patch(findSafetyGetPriority, postfix: new HarmonyMethod(typeof(LootCorpsesVanillaPatches), nameof(FindSafetyGetPriorityPostfix)));
        }

        var isValidTarget = AccessTools.Method(
            typeof(AIObjectiveCleanupItems),
            nameof(AIObjectiveCleanupItems.IsValidTarget),
            new[] { typeof(Item), typeof(Character), typeof(bool), typeof(bool), typeof(bool), typeof(bool) });
        if (isValidTarget != null)
        {
            _harmony.Patch(isValidTarget, postfix: new HarmonyMethod(typeof(LootCorpsesVanillaPatches), nameof(IsValidCleanupTargetPostfix)));
        }

        var setOrder = AccessTools.Method(typeof(AIObjectiveManager), nameof(AIObjectiveManager.SetOrder), new[] { typeof(Order), typeof(bool) });
        if (setOrder != null)
        {
            _harmony.Patch(setOrder, postfix: new HarmonyMethod(typeof(LootCorpsesVanillaPatches), nameof(SetOrderPostfix)));
        }

        var removeCharInfo = AccessTools.Method(typeof(CrewManager), nameof(CrewManager.RemoveCharacterInfo), new[] { typeof(CharacterInfo) });
        if (removeCharInfo != null)
        {
            _harmony.Patch(removeCharInfo, postfix: new HarmonyMethod(typeof(LootCorpsesVanillaPatches), nameof(RemoveCharacterInfoPostfix)));
        }

        var killCharacter = AccessTools.Method(
            typeof(Character),
            nameof(Character.Kill),
            new[] { typeof(CauseOfDeathType), typeof(Affliction), typeof(bool), typeof(bool) });
        if (killCharacter != null)
        {
            _harmony.Patch(killCharacter, postfix: new HarmonyMethod(typeof(LootCorpsesVanillaPatches), nameof(CharacterKillPostfix)));
        }

        var removeCharacter = AccessTools.Method(typeof(Character), nameof(Character.Remove));
        if (removeCharacter != null)
        {
            _harmony.Patch(removeCharacter, prefix: new HarmonyMethod(typeof(LootCorpsesVanillaPatches), nameof(CharacterRemovePrefix)));
        }

#if CLIENT
        var clientQuit = AccessTools.Method(typeof(GameClient), nameof(GameClient.Quit));
        if (clientQuit != null)
        {
            _harmony.Patch(clientQuit, postfix: new HarmonyMethod(typeof(LootCorpsesVanillaPatches), nameof(ClientQuitPostfix)));
        }
#endif
    }

    public static void Remove()
    {
        _harmony?.UnpatchSelf();
        _harmony = null;
    }

    private static void FindSafetyGetPriorityPostfix(AIObjectiveFindSafety __instance, ref float __result)
    {
        if (!LootCorpsesSettings.Enabled || __result <= 0f || __instance?.character == null) { return; }

        var character = __instance.character;
        if (character.CurrentHull != null || !character.IsBot) { return; }
        if (!LootCorpsesCoordinator.IsBotLootingOutside(character)) { return; }

        bool hasProperProtection = (!character.IsLowInOxygen && character.IsImmuneToPressure) ||
                                   HumanAIController.HasDivingSuit(character);
        if (hasProperProtection)
        {
            __result = 0f;
        }
    }

    private static void IsValidCleanupTargetPostfix(Item item, Character character, ref bool __result)
    {
        if (!LootCorpsesSettings.Enabled || !__result || item == null || character == null || !character.IsBot) { return; }

        if (LootCorpsesCoordinator.IsTrackedLootItem(item.ID))
        {
            __result = false;
        }
    }

    private static void SetOrderPostfix(AIObjectiveManager __instance, Order order)
    {
        if (!LootCorpsesSettings.Enabled || order == null || __instance == null || ObjectiveManagerCharacterRef == null) { return; }

        var character = ObjectiveManagerCharacterRef(__instance);
        if (character == null || !character.IsBot) { return; }

        if (LootCorpsesCoordinator.IsBotLooting(character))
        {
            LootCorpsesCoordinator.OnNewVanillaOrderIssued(character, order);
        }
    }

    private static void RemoveCharacterInfoPostfix(CharacterInfo characterInfo)
    {
        if (characterInfo == null) { return; }
        LootCorpsesCoordinator.OnCharacterInfoRemoved(characterInfo.GetIdentifierUsingOriginalName());
    }

    private static void CharacterKillPostfix(Character __instance)
    {
        if (__instance != null && __instance.IsBot)
        {
            LootCorpsesCoordinator.OnBotDiedOrRemoved(__instance);
        }
    }

    private static void CharacterRemovePrefix(Character __instance)
    {
        if (__instance != null && __instance.IsBot)
        {
            LootCorpsesCoordinator.OnBotDiedOrRemoved(__instance);
        }
    }

#if CLIENT
    private static void ClientQuitPostfix()
    {
        LootCorpsesNetworking.ResetClientSession();
    }
#endif
}
