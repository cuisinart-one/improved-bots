using System;
using System.Linq;
using System.Xml.Linq;
using ImprovedBots.Core.Loadout;
using Barotrauma;
using Barotrauma.Networking;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Loadout;

[NetworkSerialize]
public readonly record struct NetLoadoutSyncAll(string LoadoutsXml, string AssignmentsXml) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct NetLoadoutUpsert(string LoadoutXml) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct NetLoadoutId(string LoadoutId) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct NetLoadoutEmpty(byte Unused) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct NetToggleAssignment(int CharacterInfoId, string LoadoutId, bool Assign) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct NetGearUp(ushort CharacterEntityId) : INetSerializableStruct;

/// <summary>
/// Server-authoritative networking for loadout presets, bot assignments, and the "Gear up" command.
/// Transparently handles singleplayer as well as multiplayer client/server flows.
/// </summary>
public static class LoadoutNetworking
{
    private const int MaxXmlPayloadLength = 128 * 1024;

    private static bool _initialized;

    /// <summary>Invoked on authority when a bot receives a "Gear up" request.</summary>
    public static event Action<Character>? GearUpRequested;

    /// <summary>Invoked on authority when presets or assignments change so bots wake up immediately.</summary>
    public static event Action<int?>? AuthorityStateChanged;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        var net = Plugin.GameNetwork;

#if CLIENT
        net.RegisterHandler<PluginNetHeader, NetLoadoutSyncAll>(PluginNetHeader.LoadoutSyncAll, OnClientReceiveSyncAll);
#elif SERVER
        net.RegisterHandler<PluginNetHeader, NetLoadoutUpsert>(PluginNetHeader.LoadoutClientUpsert, OnServerUpsertLoadout);
        net.RegisterHandler<PluginNetHeader, NetLoadoutId>(PluginNetHeader.LoadoutClientDelete, OnServerDeleteLoadout);
        net.RegisterHandler<PluginNetHeader, NetLoadoutEmpty>(PluginNetHeader.LoadoutClientResetDefaults, OnServerResetDefaults);
        net.RegisterHandler<PluginNetHeader, NetToggleAssignment>(PluginNetHeader.LoadoutClientToggleAssignment, OnServerToggleAssignment);
        net.RegisterHandler<PluginNetHeader, NetGearUp>(PluginNetHeader.LoadoutClientGearUp, OnServerGearUp);
        Plugin.HookService.RegisterHook<PluginClientJoinedRoundDelegate>(OnClientJoinedRound);
#endif
    }

    public static void Dispose()
    {
        if (!_initialized) { return; }
        _initialized = false;

#if SERVER
        try
        {
            Plugin.HookService.DeregisterHook<PluginClientJoinedRoundDelegate>(OnClientJoinedRound);
        }
        catch
        {
            // Ignore during shutdown.
        }
#endif

        GearUpRequested = null;
        AuthorityStateChanged = null;
    }

    public static void RequestUpsert(Core.Loadout.Loadout loadout)
    {
        ArgumentNullException.ThrowIfNull(loadout);
        if (GameMain.IsSingleplayer)
        {
            LoadoutRegistry.Upsert(loadout, save: true);
            AuthorityStateChanged?.Invoke(null);
            return;
        }

#if CLIENT
        if (!BotPermissions.CanLocalClientManageBots()) { return; }
        string xml = LoadoutXmlSerializer.ToXml(loadout).ToString(SaveOptions.DisableFormatting);
        Plugin.GameNetwork.Send(PluginNetHeader.LoadoutClientUpsert, new NetLoadoutUpsert(xml));
#elif SERVER
        LoadoutRegistry.Upsert(loadout, save: true);
        AuthorityStateChanged?.Invoke(null);
        BroadcastSyncAll();
#endif
    }

    public static void RequestDelete(string loadoutId)
    {
        if (string.IsNullOrWhiteSpace(loadoutId)) { return; }
        if (GameMain.IsSingleplayer)
        {
            if (LoadoutRegistry.Delete(loadoutId, save: true))
            {
                AuthorityStateChanged?.Invoke(null);
            }
            return;
        }

#if CLIENT
        if (!BotPermissions.CanLocalClientManageBots()) { return; }
        Plugin.GameNetwork.Send(PluginNetHeader.LoadoutClientDelete, new NetLoadoutId(loadoutId));
#elif SERVER
        if (LoadoutRegistry.Delete(loadoutId, save: true))
        {
            AuthorityStateChanged?.Invoke(null);
            BroadcastSyncAll();
        }
#endif
    }

    public static void RequestResetDefaults()
    {
        if (GameMain.IsSingleplayer)
        {
            LoadoutRegistry.ResetToDefaults(save: true);
            AuthorityStateChanged?.Invoke(null);
            return;
        }

#if CLIENT
        if (!BotPermissions.CanLocalClientManageBots()) { return; }
        Plugin.GameNetwork.Send(PluginNetHeader.LoadoutClientResetDefaults, new NetLoadoutEmpty(0));
#elif SERVER
        LoadoutRegistry.ResetToDefaults(save: true);
        AuthorityStateChanged?.Invoke(null);
        BroadcastSyncAll();
#endif
    }

    public static void RequestSetAssignment(CharacterInfo info, string loadoutId, bool assign)
    {
        if (info == null || string.IsNullOrWhiteSpace(loadoutId)) { return; }
        int charId = LoadoutAssignments.GetCharacterKey(info);

        if (GameMain.IsSingleplayer)
        {
            LoadoutAssignments.SetAssigned(charId, loadoutId, assign);
            AuthorityStateChanged?.Invoke(charId);
            return;
        }

#if CLIENT
        if (!BotPermissions.CanLocalClientManageBots()) { return; }
        Plugin.GameNetwork.Send(PluginNetHeader.LoadoutClientToggleAssignment, new NetToggleAssignment(charId, loadoutId, assign));
#elif SERVER
        LoadoutAssignments.SetAssigned(charId, loadoutId, assign);
        AuthorityStateChanged?.Invoke(charId);
        BroadcastSyncAll();
#endif
    }

    public static void RequestGearUp(Character bot)
    {
        if (bot == null || bot.Removed || bot.IsDead) { return; }
        if (GameMain.IsSingleplayer)
        {
            GearUpRequested?.Invoke(bot);
            return;
        }

#if CLIENT
        Plugin.GameNetwork.Send(PluginNetHeader.LoadoutClientGearUp, new NetGearUp(bot.ID));
#elif SERVER
        GearUpRequested?.Invoke(bot);
#endif
    }

#if CLIENT
    private static void OnClientReceiveSyncAll(NetLoadoutSyncAll data)
    {
        if (GameMain.IsSingleplayer) { return; }
        try
        {
            if (!string.IsNullOrWhiteSpace(data.LoadoutsXml))
            {
                var loadoutsDoc = XElement.Parse(data.LoadoutsXml);
                var parsed = LoadoutXmlSerializer.FromXml(loadoutsDoc);
                LoadoutRegistry.ReplaceAll(parsed, save: false);
            }

            if (!string.IsNullOrWhiteSpace(data.AssignmentsXml))
            {
                var assignDoc = XElement.Parse(data.AssignmentsXml);
                LoadoutAssignments.ReplaceAll(LoadoutXmlSerializer.AssignmentsFromXml(assignDoc));
            }
            else
            {
                LoadoutAssignments.ClearAll();
            }
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[ImprovedBots] Failed to read loadout sync packet: {ex.Message}", Color.Red);
        }
    }
#elif SERVER
    public static void BroadcastSyncAll()
    {
        if (GameMain.Server == null) { return; }
        Plugin.GameNetwork.Broadcast(PluginNetHeader.LoadoutSyncAll, BuildSyncPacket());
    }

    private static void OnClientJoinedRound(Client client)
    {
        if (client == null || GameMain.Server == null) { return; }
        Plugin.GameNetwork.SendToClient(client, PluginNetHeader.LoadoutSyncAll, BuildSyncPacket());
    }

    private static NetLoadoutSyncAll BuildSyncPacket() =>
        new(LoadoutRegistry.SerializeAllToXmlString(), LoadoutAssignments.SerializeToXmlString());

    private static void OnServerUpsertLoadout(NetLoadoutUpsert data, Client client)
    {
        if (!LoadoutSettings.Enabled) { return; }
        if (!BotPermissions.CanManageBots(client)) { return; }
        if (string.IsNullOrWhiteSpace(data.LoadoutXml) || data.LoadoutXml.Length > MaxXmlPayloadLength) { return; }

        try
        {
            var el = XElement.Parse(data.LoadoutXml);
            var loadout = LoadoutXmlSerializer.FromXmlSingle(el);
            if (loadout == null) { return; }

            LoadoutRegistry.Upsert(loadout, save: true);
            AuthorityStateChanged?.Invoke(null);
            BroadcastSyncAll();
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[ImprovedBots] Invalid loadout XML from {client.Name}: {ex.Message}", Color.Orange);
        }
    }

    private static void OnServerDeleteLoadout(NetLoadoutId data, Client client)
    {
        if (!LoadoutSettings.Enabled) { return; }
        if (!BotPermissions.CanManageBots(client)) { return; }
        if (string.IsNullOrWhiteSpace(data.LoadoutId)) { return; }

        if (LoadoutRegistry.Delete(data.LoadoutId, save: true))
        {
            AuthorityStateChanged?.Invoke(null);
            BroadcastSyncAll();
        }
    }

    private static void OnServerResetDefaults(NetLoadoutEmpty _, Client client)
    {
        if (!LoadoutSettings.Enabled) { return; }
        if (!BotPermissions.CanManageBots(client)) { return; }
        LoadoutRegistry.ResetToDefaults(save: true);
        AuthorityStateChanged?.Invoke(null);
        BroadcastSyncAll();
    }

    private static void OnServerToggleAssignment(NetToggleAssignment data, Client client)
    {
        if (!LoadoutSettings.Enabled) { return; }
        if (!BotPermissions.CanManageBots(client)) { return; }
        if (string.IsNullOrWhiteSpace(data.LoadoutId)) { return; }
        if (LoadoutRegistry.GetById(data.LoadoutId) == null) { return; }

        var crewManager = GameMain.GameSession?.CrewManager;
        if (crewManager != null &&
            !crewManager.GetCharacterInfos(includeReserveBench: true).Any(i => LoadoutAssignments.GetCharacterKey(i) == data.CharacterInfoId))
        {
            return;
        }

        LoadoutAssignments.SetAssigned(data.CharacterInfoId, data.LoadoutId, data.Assign);
        AuthorityStateChanged?.Invoke(data.CharacterInfoId);
        BroadcastSyncAll();
    }

    private static void OnServerGearUp(NetGearUp data, Client client)
    {
        if (!LoadoutSettings.Enabled) { return; }
        if (!BotPermissions.CanIssueBotOrder(client)) { return; }
        var bot = Entity.FindEntityByID(data.CharacterEntityId) as Character;
        if (bot == null || bot.Removed || bot.IsDead || !bot.IsBot) { return; }
        GearUpRequested?.Invoke(bot);
    }
#endif
}
