using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;
using ImprovedBots.Core.AutoBuild;
using Barotrauma;
using Barotrauma.Networking;
using Microsoft.Xna.Framework;

namespace ImprovedBots.AutoBuild;

[NetworkSerialize]
public readonly record struct NetAutoBuildSyncAll(string ConfigXml, string PresetsXml) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct NetAutoBuildSyncStatus(string StatusXml) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct NetAutoBuildConfig(string ConfigXml) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct NetAutoBuildPreset(string PresetXml) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct NetAutoBuildId(string PresetId) : INetSerializableStruct;

public sealed record AutoBuildEntryStatusSnapshot(
    string PrefabId,
    int StorageCount,
    int EquippedCount,
    string? BestBuilderName,
    QualityDistribution? BestBuilderQuality,
    string? BestDeconstructorName,
    AutoBuildStatusCode Status,
    string? StatusArg,
    int BatchAmount,
    uint RecipeHash = 0)
{
    public string EntryKey => AutoBuildEntry.BuildEntryKey(PrefabId, RecipeHash);
}

/// <summary>
/// Server-authoritative networking for Auto-build active list, global presets, and live UI status snapshots.
/// </summary>
public static class AutoBuildNetworking
{
    private const int MaxXmlPayloadLength = 128 * 1024;

    private static readonly object StatusLock = new();
    private static readonly List<AutoBuildEntryStatusSnapshot> LatestStatuses = new();
    private static string _lastStatusXml = string.Empty;
    private static bool _initialized;

    public static event Action? AuthorityConfigChanged;
    public static event Action? StatusUpdated;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        var net = Plugin.GameNetwork;

#if CLIENT
        net.RegisterHandler<PluginNetHeader, NetAutoBuildSyncAll>(PluginNetHeader.AutoBuildSyncAll, OnClientReceiveSyncAll);
        net.RegisterHandler<PluginNetHeader, NetAutoBuildSyncStatus>(PluginNetHeader.AutoBuildSyncStatus, OnClientReceiveSyncStatus);
#elif SERVER
        net.RegisterHandler<PluginNetHeader, NetAutoBuildConfig>(PluginNetHeader.AutoBuildClientUpdateConfig, OnServerUpdateConfig);
        net.RegisterHandler<PluginNetHeader, NetAutoBuildPreset>(PluginNetHeader.AutoBuildClientUpsertPreset, OnServerUpsertPreset);
        net.RegisterHandler<PluginNetHeader, NetAutoBuildId>(PluginNetHeader.AutoBuildClientDeletePreset, OnServerDeletePreset);
        net.RegisterHandler<PluginNetHeader, NetAutoBuildId>(PluginNetHeader.AutoBuildClientLoadPreset, OnServerLoadPreset);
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

        lock (StatusLock)
        {
            LatestStatuses.Clear();
            _lastStatusXml = string.Empty;
        }

        AuthorityConfigChanged = null;
        StatusUpdated = null;
    }

    public static IReadOnlyList<AutoBuildEntryStatusSnapshot> GetLatestStatuses()
    {
        lock (StatusLock)
        {
            return LatestStatuses.ToArray();
        }
    }

    public static void ResetClientSession()
    {
        lock (StatusLock)
        {
            LatestStatuses.Clear();
            _lastStatusXml = string.Empty;
        }
        StatusUpdated?.Invoke();
    }

    public static void RequestUpdateConfig(AutoBuildConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (GameMain.IsSingleplayer)
        {
            AutoBuildRegistry.SetConfig(config);
            AuthorityConfigChanged?.Invoke();
            return;
        }

#if CLIENT
        if (!BotPermissions.CanLocalClientManageBots()) { return; }
        string xml = AutoBuildXmlSerializer.ConfigToXml(config).ToString(SaveOptions.DisableFormatting);
        Plugin.GameNetwork.Send(PluginNetHeader.AutoBuildClientUpdateConfig, new NetAutoBuildConfig(xml));
#elif SERVER
        AutoBuildRegistry.SetConfig(config);
        AuthorityConfigChanged?.Invoke();
        BroadcastSyncAll();
#endif
    }

    public static void RequestUpsertPreset(AutoBuildPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (GameMain.IsSingleplayer)
        {
            AutoBuildRegistry.UpsertPreset(preset, save: true);
            return;
        }

#if CLIENT
        if (!BotPermissions.CanLocalClientManageBots()) { return; }
        string xml = AutoBuildXmlSerializer.PresetToXml(preset).ToString(SaveOptions.DisableFormatting);
        Plugin.GameNetwork.Send(PluginNetHeader.AutoBuildClientUpsertPreset, new NetAutoBuildPreset(xml));
#elif SERVER
        AutoBuildRegistry.UpsertPreset(preset, save: true);
        BroadcastSyncAll();
#endif
    }

    public static void RequestDeletePreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId)) { return; }
        if (GameMain.IsSingleplayer)
        {
            AutoBuildRegistry.DeletePreset(presetId, save: true);
            return;
        }

#if CLIENT
        if (!BotPermissions.CanLocalClientManageBots()) { return; }
        Plugin.GameNetwork.Send(PluginNetHeader.AutoBuildClientDeletePreset, new NetAutoBuildId(presetId));
#elif SERVER
        if (AutoBuildRegistry.DeletePreset(presetId, save: true))
        {
            BroadcastSyncAll();
        }
#endif
    }

    public static void RequestLoadPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId)) { return; }
        if (GameMain.IsSingleplayer)
        {
            if (AutoBuildRegistry.LoadPresetIntoActive(presetId))
            {
                AuthorityConfigChanged?.Invoke();
            }
            return;
        }

#if CLIENT
        if (!BotPermissions.CanLocalClientManageBots()) { return; }
        Plugin.GameNetwork.Send(PluginNetHeader.AutoBuildClientLoadPreset, new NetAutoBuildId(presetId));
#elif SERVER
        if (AutoBuildRegistry.LoadPresetIntoActive(presetId))
        {
            AuthorityConfigChanged?.Invoke();
            BroadcastSyncAll();
        }
#endif
    }

    public static void PublishStatusSnapshots(IReadOnlyList<AutoBuildEntryStatus> statuses)
    {
        var converted = new List<AutoBuildEntryStatusSnapshot>(statuses.Count);
        for (int i = 0; i < statuses.Count; i++)
        {
            var s = statuses[i];
            converted.Add(new AutoBuildEntryStatusSnapshot(
                s.PrefabId,
                s.StorageCount,
                s.EquippedCount,
                s.BestBuilderName,
                s.BestBuilderQuality,
                s.BestDeconstructorName,
                s.Status,
                s.StatusArg,
                s.BatchAmount,
                s.RecipeHash));
        }

        string statusXml = SerializeStatusesToXml(converted);
        bool changed;
        lock (StatusLock)
        {
            LatestStatuses.Clear();
            LatestStatuses.AddRange(converted);
            changed = !string.Equals(_lastStatusXml, statusXml, StringComparison.Ordinal);
            _lastStatusXml = statusXml;
        }

        if (changed)
        {
            StatusUpdated?.Invoke();
#if SERVER
            if (GameMain.Server != null)
            {
                Plugin.GameNetwork.Broadcast(PluginNetHeader.AutoBuildSyncStatus, new NetAutoBuildSyncStatus(statusXml));
            }
#endif
        }
    }

#if CLIENT
    private static void OnClientReceiveSyncAll(NetAutoBuildSyncAll data)
    {
        if (GameMain.IsSingleplayer) { return; }
        try
        {
            if (!string.IsNullOrWhiteSpace(data.ConfigXml))
            {
                var config = AutoBuildXmlSerializer.ConfigFromXml(XElement.Parse(data.ConfigXml));
                AutoBuildRegistry.SetConfig(config);
            }

            if (!string.IsNullOrWhiteSpace(data.PresetsXml))
            {
                var presets = AutoBuildXmlSerializer.PresetsFromXml(XElement.Parse(data.PresetsXml));
                AutoBuildRegistry.ReplaceAllPresets(presets, save: false);
            }
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[ImprovedBots] Failed to read auto-build sync packet: {ex.Message}", Color.Red);
        }
    }

    private static void OnClientReceiveSyncStatus(NetAutoBuildSyncStatus data)
    {
        if (GameMain.IsSingleplayer || string.IsNullOrWhiteSpace(data.StatusXml)) { return; }
        try
        {
            var parsed = DeserializeStatusesFromXml(XElement.Parse(data.StatusXml));
            lock (StatusLock)
            {
                LatestStatuses.Clear();
                LatestStatuses.AddRange(parsed);
                _lastStatusXml = data.StatusXml;
            }
            StatusUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[ImprovedBots] Failed to read auto-build status packet: {ex.Message}", Color.Orange);
        }
    }
#elif SERVER
    public static void BroadcastSyncAll()
    {
        if (GameMain.Server == null) { return; }
        Plugin.GameNetwork.Broadcast(PluginNetHeader.AutoBuildSyncAll, BuildSyncPacket());
    }

    private static void OnClientJoinedRound(Client client)
    {
        if (client == null || GameMain.Server == null) { return; }
        Plugin.GameNetwork.SendToClient(client, PluginNetHeader.AutoBuildSyncAll, BuildSyncPacket());
        string statusXml;
        lock (StatusLock)
        {
            statusXml = _lastStatusXml;
        }
        if (!string.IsNullOrWhiteSpace(statusXml))
        {
            Plugin.GameNetwork.SendToClient(client, PluginNetHeader.AutoBuildSyncStatus, new NetAutoBuildSyncStatus(statusXml));
        }
    }

    private static NetAutoBuildSyncAll BuildSyncPacket() =>
        new(AutoBuildRegistry.SerializeConfigToXmlString(), AutoBuildRegistry.SerializePresetsToXmlString());

    private static bool CanEdit(Client client) => BotPermissions.CanManageBots(client);

    private static void OnServerUpdateConfig(NetAutoBuildConfig data, Client client)
    {
        if (!AutoBuildSettings.Enabled) { return; }
        if (!CanEdit(client)) { return; }
        if (string.IsNullOrWhiteSpace(data.ConfigXml) || data.ConfigXml.Length > MaxXmlPayloadLength) { return; }

        try
        {
            var config = AutoBuildXmlSerializer.ConfigFromXml(XElement.Parse(data.ConfigXml));
            AutoBuildRegistry.SetConfig(config);
            AuthorityConfigChanged?.Invoke();
            BroadcastSyncAll();
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[ImprovedBots] Invalid auto-build config XML from {client.Name}: {ex.Message}", Color.Orange);
        }
    }

    private static void OnServerUpsertPreset(NetAutoBuildPreset data, Client client)
    {
        if (!AutoBuildSettings.Enabled) { return; }
        if (!CanEdit(client)) { return; }
        if (string.IsNullOrWhiteSpace(data.PresetXml) || data.PresetXml.Length > MaxXmlPayloadLength) { return; }

        try
        {
            var preset = AutoBuildXmlSerializer.PresetFromXml(XElement.Parse(data.PresetXml));
            if (preset == null) { return; }
            AutoBuildRegistry.UpsertPreset(preset, save: true);
            BroadcastSyncAll();
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[ImprovedBots] Invalid auto-build preset XML from {client.Name}: {ex.Message}", Color.Orange);
        }
    }

    private static void OnServerDeletePreset(NetAutoBuildId data, Client client)
    {
        if (!AutoBuildSettings.Enabled) { return; }
        if (!CanEdit(client) || string.IsNullOrWhiteSpace(data.PresetId)) { return; }
        if (AutoBuildRegistry.DeletePreset(data.PresetId, save: true))
        {
            BroadcastSyncAll();
        }
    }

    private static void OnServerLoadPreset(NetAutoBuildId data, Client client)
    {
        if (!AutoBuildSettings.Enabled) { return; }
        if (!CanEdit(client) || string.IsNullOrWhiteSpace(data.PresetId)) { return; }
        if (AutoBuildRegistry.LoadPresetIntoActive(data.PresetId))
        {
            AuthorityConfigChanged?.Invoke();
            BroadcastSyncAll();
        }
    }
#endif

    private static string SerializeStatusesToXml(List<AutoBuildEntryStatusSnapshot> list)
    {
        var root = new XElement("Statuses");
        for (int i = 0; i < list.Count; i++)
        {
            var s = list[i];
            var el = new XElement("S",
                new XAttribute("p", s.PrefabId),
                new XAttribute("st", s.StorageCount.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("eq", s.EquippedCount.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("c", ((int)s.Status).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("b", s.BatchAmount.ToString(CultureInfo.InvariantCulture)));

            if (s.RecipeHash != 0)
            {
                el.Add(new XAttribute("rh", s.RecipeHash.ToString(CultureInfo.InvariantCulture)));
            }
            if (!string.IsNullOrEmpty(s.BestBuilderName))
            {
                el.Add(new XAttribute("bn", s.BestBuilderName));
            }
            if (!string.IsNullOrEmpty(s.BestDeconstructorName))
            {
                el.Add(new XAttribute("dn", s.BestDeconstructorName));
            }
            if (!string.IsNullOrEmpty(s.StatusArg))
            {
                el.Add(new XAttribute("a", s.StatusArg));
            }
            if (s.BestBuilderQuality.HasValue)
            {
                var q = s.BestBuilderQuality.Value;
                el.Add(new XAttribute("qs", q.SupportsQuality ? "1" : "0"));
                el.Add(new XAttribute("qd", q.IsDeterministic ? "1" : "0"));
                el.Add(new XAttribute("qmin", q.MinQuality.ToString(CultureInfo.InvariantCulture)));
                el.Add(new XAttribute("qmax", q.MaxQuality.ToString(CultureInfo.InvariantCulture)));
                el.Add(new XAttribute("q0", q.ProbQ0.ToString("G", CultureInfo.InvariantCulture)));
                el.Add(new XAttribute("q1", q.ProbQ1.ToString("G", CultureInfo.InvariantCulture)));
                el.Add(new XAttribute("q2", q.ProbQ2.ToString("G", CultureInfo.InvariantCulture)));
                el.Add(new XAttribute("q3", q.ProbQ3.ToString("G", CultureInfo.InvariantCulture)));
            }

            root.Add(el);
        }
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static int ParseIntOrDefault(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) ? result : 0;

    private static float ParseFloatOrDefault(string? value) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float result) ? result : 0f;

    private static List<AutoBuildEntryStatusSnapshot> DeserializeStatusesFromXml(XElement root)
    {
        var list = new List<AutoBuildEntryStatusSnapshot>();
        foreach (var el in root.Elements("S"))
        {
            string prefabId = el.Attribute("p")?.Value ?? string.Empty;
            int st = ParseIntOrDefault(el.Attribute("st")?.Value);
            int eq = ParseIntOrDefault(el.Attribute("eq")?.Value);
            int code = ParseIntOrDefault(el.Attribute("c")?.Value);
            int batch = ParseIntOrDefault(el.Attribute("b")?.Value);

            QualityDistribution? dist = null;
            if (el.Attribute("qs") != null)
            {
                bool qs = el.Attribute("qs")?.Value == "1";
                bool qd = el.Attribute("qd")?.Value == "1";
                int qmin = ParseIntOrDefault(el.Attribute("qmin")?.Value);
                int qmax = ParseIntOrDefault(el.Attribute("qmax")?.Value);
                float q0 = ParseFloatOrDefault(el.Attribute("q0")?.Value);
                float q1 = ParseFloatOrDefault(el.Attribute("q1")?.Value);
                float q2 = ParseFloatOrDefault(el.Attribute("q2")?.Value);
                float q3 = ParseFloatOrDefault(el.Attribute("q3")?.Value);
                dist = new QualityDistribution(qs, qd, qmin, qmax, q0, q1, q2, q3);
            }

            uint recipeHash = uint.TryParse(el.Attribute("rh")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint parsedRh)
                ? parsedRh
                : 0;

            list.Add(new AutoBuildEntryStatusSnapshot(
                prefabId,
                st,
                eq,
                el.Attribute("bn")?.Value,
                dist,
                el.Attribute("dn")?.Value,
                (AutoBuildStatusCode)code,
                el.Attribute("a")?.Value,
                Math.Max(1, batch),
                recipeHash));
        }
        return list;
    }
}
