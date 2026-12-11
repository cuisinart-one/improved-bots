using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using ImprovedBots.Core.Loadout;
using Barotrauma;

namespace ImprovedBots.Loadout;

/// <summary>
/// Maps crew members (<see cref="CharacterInfo.GetIdentifier"/>) to ordered loadout IDs
/// and persists assignments alongside campaign saves.
/// </summary>
public static class LoadoutAssignments
{
    private const string SaveElementName = "ImprovedBotsLoadoutAssignments";

    private static readonly object SyncRoot = new();
    private static readonly Dictionary<int, List<string>> Map = new();
    private static bool _hooksRegistered;

    public static event Action<int?>? Changed;

    public static void Init()
    {
        if (_hooksRegistered) { return; }
        _hooksRegistered = true;

        Plugin.HookService.RegisterHook<PluginCampaignLoadDelegate>(OnCampaignLoad);
        Plugin.HookService.RegisterHook<PluginCampaignSaveDelegate>(OnCampaignSave);
        Plugin.HookService.RegisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
    }

    public static void Dispose()
    {
        if (_hooksRegistered)
        {
            _hooksRegistered = false;
            try
            {
                Plugin.HookService.DeregisterHook<PluginCampaignLoadDelegate>(OnCampaignLoad);
                Plugin.HookService.DeregisterHook<PluginCampaignSaveDelegate>(OnCampaignSave);
                Plugin.HookService.DeregisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
            }
            catch
            {
                // Ignore during shutdown.
            }
        }

        lock (SyncRoot)
        {
            Map.Clear();
        }
        Changed = null;
    }

    /// <summary>
    /// Returns a stable key for <paramref name="info"/> that survives crew member renames.
    /// </summary>
    public static int GetCharacterKey(CharacterInfo info) => info.GetIdentifierUsingOriginalName();

    public static bool Has(Character? character)
    {
        if (character?.Info == null) { return false; }
        return GetAssignedIds(character.Info).Count > 0;
    }

    public static IReadOnlyList<string> GetAssignedIds(Character? character) =>
        GetAssignedIds(character?.Info);

    public static IReadOnlyList<string> GetAssignedIds(CharacterInfo? info)
    {
        if (info == null) { return Array.Empty<string>(); }
        int charId = GetCharacterKey(info);
        lock (SyncRoot)
        {
            return Map.TryGetValue(charId, out var list)
                ? list.ToArray()
                : Array.Empty<string>();
        }
    }

    public static bool IsAssigned(CharacterInfo? info, string? loadoutId)
    {
        if (info == null || string.IsNullOrWhiteSpace(loadoutId)) { return false; }
        int charId = GetCharacterKey(info);
        lock (SyncRoot)
        {
            return Map.TryGetValue(charId, out var list) &&
                   list.Any(id => string.Equals(id, loadoutId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static EffectiveLoadout ResolveFor(Character? character) =>
        ResolveFor(character?.Info);

    public static EffectiveLoadout ResolveFor(CharacterInfo? info)
    {
        if (info == null) { return EffectiveLoadout.Empty; }
        var ids = GetAssignedIds(info);
        if (ids.Count == 0) { return EffectiveLoadout.Empty; }

        var presets = new List<Core.Loadout.Loadout>(ids.Count);
        foreach (var id in ids)
        {
            var preset = LoadoutRegistry.GetById(id);
            if (preset != null)
            {
                presets.Add(preset);
            }
        }
        return LoadoutResolver.Resolve(presets);
    }

    public static void Assign(CharacterInfo info, string loadoutId) =>
        SetAssigned(GetCharacterKey(info), loadoutId, assign: true);

    /// <summary>
    /// Assigns <paramref name="loadoutId"/> at index 0 so it takes slot precedence over other assigned loadouts.
    /// </summary>
    public static void AssignFront(CharacterInfo info, string loadoutId)
    {
        if (info == null || string.IsNullOrWhiteSpace(loadoutId)) { return; }
        int charId = GetCharacterKey(info);
        bool changed = false;
        lock (SyncRoot)
        {
            if (!Map.TryGetValue(charId, out var list))
            {
                list = new List<string>();
                Map[charId] = list;
            }

            int existingIdx = list.FindIndex(id => string.Equals(id, loadoutId, StringComparison.OrdinalIgnoreCase));
            if (existingIdx > 0)
            {
                list.RemoveAt(existingIdx);
                list.Insert(0, loadoutId);
                changed = true;
            }
            else if (existingIdx < 0)
            {
                list.Insert(0, loadoutId);
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke(charId);
        }
    }

    public static void Unassign(CharacterInfo info, string loadoutId) =>
        SetAssigned(GetCharacterKey(info), loadoutId, assign: false);

    public static void UnassignAll(string loadoutId) => OnLoadoutDeleted(loadoutId);

    public static void SetAssigned(int charInfoId, string loadoutId, bool assign)
    {
        if (string.IsNullOrWhiteSpace(loadoutId)) { return; }

        bool changed = false;
        lock (SyncRoot)
        {
            if (assign)
            {
                if (!Map.TryGetValue(charInfoId, out var list))
                {
                    list = new List<string>();
                    Map[charInfoId] = list;
                }
                if (!list.Any(id => string.Equals(id, loadoutId, StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add(loadoutId);
                    changed = true;
                }
            }
            else if (Map.TryGetValue(charInfoId, out var list))
            {
                int removed = list.RemoveAll(id => string.Equals(id, loadoutId, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    changed = true;
                    if (list.Count == 0)
                    {
                        Map.Remove(charInfoId);
                    }
                }
            }
        }

        if (changed)
        {
            Changed?.Invoke(charInfoId);
        }
    }

    public static void RemoveCharacter(int charInfoId)
    {
        bool removed;
        lock (SyncRoot)
        {
            removed = Map.Remove(charInfoId);
        }
        if (removed)
        {
            Changed?.Invoke(charInfoId);
        }
    }

    public static void OnLoadoutDeleted(string loadoutId)
    {
        if (string.IsNullOrWhiteSpace(loadoutId)) { return; }

        bool anyRemoved = false;
        lock (SyncRoot)
        {
            var emptyKeys = new List<int>();
            foreach (var kvp in Map)
            {
                if (kvp.Value.RemoveAll(id => string.Equals(id, loadoutId, StringComparison.OrdinalIgnoreCase)) > 0)
                {
                    anyRemoved = true;
                    if (kvp.Value.Count == 0)
                    {
                        emptyKeys.Add(kvp.Key);
                    }
                }
            }
            foreach (int key in emptyKeys)
            {
                Map.Remove(key);
            }
        }

        if (anyRemoved)
        {
            Changed?.Invoke(null);
        }
    }

    public static void ReplaceAll(Dictionary<int, List<string>> newMap)
    {
        lock (SyncRoot)
        {
            Map.Clear();
            if (newMap != null)
            {
                foreach (var kvp in newMap)
                {
                    if (kvp.Value != null && kvp.Value.Count > 0)
                    {
                        Map[kvp.Key] = new List<string>(kvp.Value);
                    }
                }
            }
        }
        Changed?.Invoke(null);
    }

    public static void ClearAll()
    {
        lock (SyncRoot)
        {
            Map.Clear();
        }
        Changed?.Invoke(null);
    }

    public static string SerializeToXmlString()
    {
        lock (SyncRoot)
        {
            return LoadoutXmlSerializer.AssignmentsToXml(Map).ToString(SaveOptions.DisableFormatting);
        }
    }

    public static void PruneDeadOrRemovedCrew()
    {
        var crewManager = GameMain.GameSession?.CrewManager;
        if (crewManager == null) { return; }

        var aliveCrewIds = new HashSet<int>();
        foreach (var info in crewManager.GetCharacterInfos(includeReserveBench: true))
        {
            if (info != null && !info.PermanentlyDead)
            {
                aliveCrewIds.Add(GetCharacterKey(info));
            }
        }

        bool anyRemoved = false;
        lock (SyncRoot)
        {
            var toRemove = Map.Keys.Where(id => !aliveCrewIds.Contains(id)).ToList();
            foreach (int id in toRemove)
            {
                Map.Remove(id);
                anyRemoved = true;
            }
        }

        if (anyRemoved)
        {
            Changed?.Invoke(null);
#if SERVER
            LoadoutNetworking.BroadcastSyncAll();
#endif
        }
    }

    private static void OnCampaignLoad(CampaignMode mode, Option<XElement> loadElement, CampaignSettings settings)
    {
        XElement? root = loadElement.TryUnwrap(out var el) ? el : null;
        var assignmentsEl = root?.Element(SaveElementName);
        if (assignmentsEl != null)
        {
            ReplaceAll(LoadoutXmlSerializer.AssignmentsFromXml(assignmentsEl));
        }
        else
        {
            ClearAll();
        }
    }

    private static void OnCampaignSave(CampaignMode mode, XElement save)
    {
        PruneDeadOrRemovedCrew();
        save.Elements(SaveElementName).Remove();
        lock (SyncRoot)
        {
            if (Map.Count > 0)
            {
                save.Add(LoadoutXmlSerializer.AssignmentsToXml(Map));
            }
        }
    }

    private static void OnRoundEnded(GameSession session)
    {
        PruneDeadOrRemovedCrew();
    }
}
