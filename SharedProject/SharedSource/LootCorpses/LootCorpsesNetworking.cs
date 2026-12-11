using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ImprovedBots.Core.Settings;
using Barotrauma;
using Barotrauma.Networking;
using Microsoft.Xna.Framework;

namespace ImprovedBots.LootCorpses;

[NetworkSerialize]
public readonly record struct NetLootCorpsesCommand(ushort CharacterEntityId, bool Cancel) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct NetLootCorpsesSyncActive(string ActiveBotIdsCsv) : INetSerializableStruct;

/// <summary>
/// Server-authoritative networking for issuing/recalling Loot Corpses commands
/// and syncing active looting bot IDs to multiplayer clients.
/// </summary>
public static class LootCorpsesNetworking
{
    private static readonly object ClientLock = new();
    private static readonly HashSet<ushort> ClientActiveBots = new();
    private static bool _initialized;

    public static event Action<Character, Character?, bool>? CommandRequested;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        var net = Plugin.GameNetwork;

#if CLIENT
        net.RegisterHandler<PluginNetHeader, NetLootCorpsesSyncActive>(PluginNetHeader.LootCorpsesSyncActive, OnClientReceiveSyncActive);
#elif SERVER
        net.RegisterHandler<PluginNetHeader, NetLootCorpsesCommand>(PluginNetHeader.LootCorpsesClientCommand, OnServerCommand);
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

        CommandRequested = null;
        ResetClientSession();
    }

    public static bool IsClientBotLooting(ushort botId)
    {
        lock (ClientLock)
        {
            return ClientActiveBots.Contains(botId);
        }
    }

    public static void ResetClientSession()
    {
        lock (ClientLock)
        {
            ClientActiveBots.Clear();
        }
    }

    public static void RequestToggle(Character bot, Character? issuer, bool cancel)
    {
        if (bot == null || bot.Removed || bot.IsDead) { return; }

        if (GameMain.IsSingleplayer)
        {
            CommandRequested?.Invoke(bot, issuer, cancel);
            return;
        }

#if CLIENT
        Plugin.GameNetwork.Send(PluginNetHeader.LootCorpsesClientCommand, new NetLootCorpsesCommand(bot.ID, cancel));
#elif SERVER
        CommandRequested?.Invoke(bot, issuer, cancel);
#endif
    }

#if CLIENT
    private static void OnClientReceiveSyncActive(NetLootCorpsesSyncActive data)
    {
        if (GameMain.IsSingleplayer) { return; }
        try
        {
            lock (ClientLock)
            {
                ClientActiveBots.Clear();
                if (string.IsNullOrWhiteSpace(data.ActiveBotIdsCsv)) { return; }

                foreach (string part in data.ActiveBotIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (ushort.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort id))
                    {
                        ClientActiveBots.Add(id);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[ImprovedBots] Failed to read loot-corpses sync packet: {ex.Message}", Color.Red);
        }
    }
#elif SERVER
    public static void BroadcastActiveBots(IReadOnlyCollection<ushort> activeBotIds)
    {
        if (GameMain.Server == null) { return; }
        Plugin.GameNetwork.Broadcast(PluginNetHeader.LootCorpsesSyncActive, BuildSyncPacket(activeBotIds));
    }

    private static void OnClientJoinedRound(Client client)
    {
        if (client == null || GameMain.Server == null) { return; }
        Plugin.GameNetwork.SendToClient(
            client,
            PluginNetHeader.LootCorpsesSyncActive,
            BuildSyncPacket(LootCorpsesCoordinator.GetActiveBotIdsSnapshot()));
    }

    private static NetLootCorpsesSyncActive BuildSyncPacket(IReadOnlyCollection<ushort> activeBotIds)
    {
        string csv = activeBotIds.Count == 0
            ? string.Empty
            : string.Join(",", activeBotIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        return new NetLootCorpsesSyncActive(csv);
    }

    private static void OnServerCommand(NetLootCorpsesCommand data, Client sender)
    {
        if (!CanIssueCrewOrder(sender)) { return; }
        if (!FeatureGateRules.ShouldAcceptMissionCommand(LootCorpsesSettings.Enabled, data.Cancel))
        {
            return;
        }

        if (Entity.FindEntityByID(data.CharacterEntityId) is not Character bot ||
            bot.Removed ||
            bot.IsDead ||
            !bot.IsBot)
        {
            return;
        }

        CommandRequested?.Invoke(bot, sender.Character, data.Cancel);
    }

    private static bool CanIssueCrewOrder(Client client) => BotPermissions.CanIssueBotOrder(client);
#endif
}
