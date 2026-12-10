using System;
using System.Collections.Generic;
using System.Linq;

namespace ImprovedBots.Core.Loadout;

public readonly record struct ItemSnapshot(
    ushort ItemId,
    string PrefabId,
    int Quality,
    float ConditionPercentage,
    LoadoutSlot? EquippedSlot,
    bool IsBatteryOrOxygen,
    bool IsProtectedFromDrop);

public readonly record struct SourceCandidate(
    ushort ItemId,
    string PrefabId,
    int Quality,
    float ConditionPercentage,
    float Distance,
    bool IsAvailable);

public enum LoadoutNeedKind
{
    WearableEquipOwned,
    WearableMissing,
    WearableUpgrade,
    GeneralMissing,
    GeneralUpgrade,
    DepletedConsumableSwap
}

public sealed record LoadoutTaskPlan(
    LoadoutNeedKind Kind,
    LoadoutSlot? TargetSlot,
    string PrefabId,
    ushort TargetSourceItemId,
    ushort? SwapOutItemId,
    int MissingCount);

public sealed class LoadoutPlanResult
{
    public LoadoutTaskPlan? NextTask { get; init; }
    public IReadOnlyList<(string PrefabId, int MissingCount)> MissingEntries { get; init; } =
        Array.Empty<(string PrefabId, int MissingCount)>();
    public IReadOnlyList<(string PrefabId, int Count)> PlannedItems { get; init; } =
        Array.Empty<(string PrefabId, int Count)>();
    public HashSet<ushort> DesiredOwnedItemIds { get; init; } = new();
    public List<string> SatisfiedEntryIds { get; init; } = new();
}

/// <summary>
/// Pure inventory diffing, source ranking, upgrade/depleted swap detection, and desired-item tracking.
/// </summary>
public static class LoadoutPlanner
{
    public const float DefaultDepletedThresholdPercent = 20f;
    private const float MinReplacementChargePercent = 50f;
    private const float MinChargeGainPercent = 20f;

    public static LoadoutPlanResult Plan(
        EffectiveLoadout effective,
        IReadOnlyList<ItemSnapshot> ownedItems,
        Func<string, IReadOnlyList<SourceCandidate>> getCandidates,
        Func<string, bool>? isInBackoff = null,
        float depletedThresholdPercent = DefaultDepletedThresholdPercent)
    {
        var resultDesiredIds = new HashSet<ushort>();
        var missingEntries = new List<(string PrefabId, int MissingCount)>();
        var satisfiedIds = new List<string>();

        if (effective == null || effective.IsEmpty)
        {
            return new LoadoutPlanResult
            {
                DesiredOwnedItemIds = resultDesiredIds,
                MissingEntries = missingEntries,
                SatisfiedEntryIds = satisfiedIds
            };
        }

        var claimedOwned = new HashSet<ushort>();
        var plannedItems = new List<(string PrefabId, int Count)>();
        LoadoutTaskPlan? nextWearableMissingOrEquip = null;
        LoadoutTaskPlan? nextGeneralMissing = null;
        LoadoutTaskPlan? nextDepletedSwap = null;
        LoadoutTaskPlan? nextWearableUpgrade = null;
        LoadoutTaskPlan? nextGeneralUpgrade = null;

        // 1. Evaluate wearable slots in FetchOrder (Backpack/Toolbelt first).
        for (int i = 0; i < LoadoutSlots.FetchOrder.Length; i++)
        {
            var slot = LoadoutSlots.FetchOrder[i];
            if (!effective.Slots.TryGetValue(slot, out var targetPrefab) || string.IsNullOrWhiteSpace(targetPrefab))
            {
                continue;
            }

            ItemSnapshot? wornMatch = FindWornMatch(ownedItems, claimedOwned, slot, targetPrefab);

            if (wornMatch != null)
            {
                claimedOwned.Add(wornMatch.Value.ItemId);
                resultDesiredIds.Add(wornMatch.Value.ItemId);
                satisfiedIds.Add(targetPrefab);

                if (nextWearableUpgrade == null)
                {
                    var upgrade = FindBestUpgrade(targetPrefab, wornMatch.Value.Quality, getCandidates);
                    if (upgrade != null)
                    {
                        AddPlannedItem(plannedItems, targetPrefab, 1);
                        nextWearableUpgrade = new LoadoutTaskPlan(
                            LoadoutNeedKind.WearableUpgrade,
                            slot,
                            targetPrefab,
                            upgrade.Value.ItemId,
                            wornMatch.Value.ItemId,
                            0);
                    }
                }
                continue;
            }

            // Check if the bot already carries a matching item elsewhere in inventory (equip locally!).
            ItemSnapshot? carriedMatch = FindBestOwnedMatch(ownedItems, claimedOwned, targetPrefab);
            if (carriedMatch != null)
            {
                claimedOwned.Add(carriedMatch.Value.ItemId);
                resultDesiredIds.Add(carriedMatch.Value.ItemId);
                nextWearableMissingOrEquip ??= new LoadoutTaskPlan(
                    LoadoutNeedKind.WearableEquipOwned,
                    slot,
                    targetPrefab,
                    carriedMatch.Value.ItemId,
                    null,
                    1);
                continue;
            }

            // Missing wearable slot: look for a source candidate if not on backoff.
            if (isInBackoff != null && isInBackoff(targetPrefab))
            {
                continue;
            }

            var bestSource = RankCandidates(
                    targetPrefab,
                    getCandidates(targetPrefab))
                .FirstOrDefault();

            if (bestSource.ItemId != 0)
            {
                AddPlannedItem(plannedItems, targetPrefab, 1);
                nextWearableMissingOrEquip ??= new LoadoutTaskPlan(
                    LoadoutNeedKind.WearableMissing,
                    slot,
                    targetPrefab,
                    bestSource.ItemId,
                    null,
                    1);
            }
            else
            {
                missingEntries.Add((targetPrefab, 1));
            }
        }

        // 2. Evaluate general items in list order.
        for (int i = 0; i < effective.Items.Count; i++)
        {
            var entry = effective.Items[i];
            if (entry == null || string.IsNullOrWhiteSpace(entry.PrefabId)) { continue; }

            var matchedOwned = ClaimOwnedMatches(ownedItems, claimedOwned, entry.PrefabId, entry.Count);

            foreach (var owned in matchedOwned)
            {
                resultDesiredIds.Add(owned.ItemId);
            }

            int missingCount = entry.Count - matchedOwned.Count;
            if (missingCount > 0)
            {
                if (isInBackoff == null || !isInBackoff(entry.PrefabId))
                {
                    var bestSource = RankCandidates(
                            entry.PrefabId,
                            getCandidates(entry.PrefabId))
                        .FirstOrDefault();

                    if (bestSource.ItemId != 0)
                    {
                        AddPlannedItem(plannedItems, entry.PrefabId, missingCount);
                        nextGeneralMissing ??= new LoadoutTaskPlan(
                            LoadoutNeedKind.GeneralMissing,
                            null,
                            entry.PrefabId,
                            bestSource.ItemId,
                            null,
                            missingCount);
                    }
                    else
                    {
                        missingEntries.Add((entry.PrefabId, missingCount));
                    }
                }
                continue;
            }

            satisfiedIds.Add(entry.PrefabId);

            // Check depleted battery cell or oxygen tank swap (< 20%).
            if (nextDepletedSwap == null)
            {
                foreach (var owned in matchedOwned)
                {
                    if (!owned.IsBatteryOrOxygen || owned.ConditionPercentage >= depletedThresholdPercent)
                    {
                        continue;
                    }

                    float minAcceptable = Math.Max(MinReplacementChargePercent, owned.ConditionPercentage + MinChargeGainPercent);
                    var replacement = RankCandidates(
                            entry.PrefabId,
                            getCandidates(entry.PrefabId),
                            minConditionExclusive: minAcceptable - 0.01f)
                        .FirstOrDefault();

                    if (replacement.ItemId != 0)
                    {
                        AddPlannedItem(plannedItems, entry.PrefabId, 1);
                        nextDepletedSwap = new LoadoutTaskPlan(
                            LoadoutNeedKind.DepletedConsumableSwap,
                            null,
                            entry.PrefabId,
                            replacement.ItemId,
                            owned.ItemId,
                            0);
                        break;
                    }
                }
            }

            // Check strictly higher-quality upgrade for any claimed owned item.
            if (nextGeneralUpgrade == null && matchedOwned.Count > 0)
            {
                var lowestOwned = matchedOwned
                    .OrderBy(o => o.Quality)
                    .ThenBy(o => o.ConditionPercentage)
                    .First();

                var upgrade = FindBestUpgrade(entry.PrefabId, lowestOwned.Quality, getCandidates);
                if (upgrade != null)
                {
                    AddPlannedItem(plannedItems, entry.PrefabId, 1);
                    nextGeneralUpgrade = new LoadoutTaskPlan(
                        LoadoutNeedKind.GeneralUpgrade,
                        null,
                        entry.PrefabId,
                        upgrade.Value.ItemId,
                        lowestOwned.ItemId,
                        0);
                }
            }
        }

        LoadoutTaskPlan? chosen =
            nextWearableMissingOrEquip ??
            nextGeneralMissing ??
            nextDepletedSwap ??
            nextWearableUpgrade ??
            nextGeneralUpgrade;

        return new LoadoutPlanResult
        {
            NextTask = chosen,
            MissingEntries = missingEntries,
            PlannedItems = plannedItems,
            DesiredOwnedItemIds = resultDesiredIds,
            SatisfiedEntryIds = satisfiedIds
        };
    }

    private static void AddPlannedItem(List<(string PrefabId, int Count)> plannedItems, string prefabId, int count)
    {
        if (count <= 0 || string.IsNullOrWhiteSpace(prefabId)) { return; }
        for (int i = 0; i < plannedItems.Count; i++)
        {
            if (string.Equals(plannedItems[i].PrefabId, prefabId, StringComparison.OrdinalIgnoreCase))
            {
                plannedItems[i] = (plannedItems[i].PrefabId, plannedItems[i].Count + count);
                return;
            }
        }
        plannedItems.Add((prefabId, count));
    }

    public static IEnumerable<SourceCandidate> RankCandidates(
        string targetPrefabId,
        IEnumerable<SourceCandidate> rawCandidates,
        float minConditionExclusive = 0f,
        int minQualityExclusive = int.MinValue)
    {
        if (rawCandidates == null) { return Enumerable.Empty<SourceCandidate>(); }

        return rawCandidates
            .Where(c => c.ItemId != 0
                        && c.IsAvailable
                        && c.ConditionPercentage > minConditionExclusive
                        && c.Quality > minQualityExclusive
                        && string.Equals(targetPrefabId, c.PrefabId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.Quality)
            .ThenByDescending(c => c.ConditionPercentage)
            .ThenBy(c => c.Distance);
    }

    /// <summary>
    /// Computes the set of owned item IDs currently satisfying the effective loadout (regardless of source availability).
    /// Useful for vanilla cleanup/drop protection checks.
    /// </summary>
    public static HashSet<ushort> GetDesiredOwnedItemIds(
        EffectiveLoadout effective,
        IReadOnlyList<ItemSnapshot> ownedItems)
    {
        var plan = Plan(
            effective,
            ownedItems,
            static _ => Array.Empty<SourceCandidate>());
        return plan.DesiredOwnedItemIds;
    }

    /// <summary>
    /// Computes which attributed loadout items are not yet satisfied by <paramref name="ownedItems"/>
    /// (for UI tooltips such as "Gear up").
    /// </summary>
    public static List<AttributedLoadoutItem> GetMissingItemsWithSources(
        IReadOnlyList<AttributedLoadoutItem> attributedItems,
        IReadOnlyList<ItemSnapshot> ownedItems)
    {
        var missing = new List<AttributedLoadoutItem>();
        if (attributedItems == null || attributedItems.Count == 0) { return missing; }

        var claimedOwned = new HashSet<ushort>();
        var plannedItems = new List<(string PrefabId, int Count)>();
        for (int i = 0; i < attributedItems.Count; i++)
        {
            var entry = attributedItems[i];
            if (entry == null || string.IsNullOrWhiteSpace(entry.PrefabId)) { continue; }

            if (entry.Slot.HasValue)
            {
                ItemSnapshot? worn = FindWornMatch(ownedItems, claimedOwned, entry.Slot.Value, entry.PrefabId);
                if (worn != null)
                {
                    claimedOwned.Add(worn.Value.ItemId);
                }
                else
                {
                    missing.Add(entry with { Count = 1 });
                }
                continue;
            }

            var matched = ClaimOwnedMatches(ownedItems, claimedOwned, entry.PrefabId, entry.Count);
            int remaining = entry.Count - matched.Count;
            if (remaining > 0)
            {
                missing.Add(entry with { Count = remaining });
            }
        }

        return missing;
    }

    private static SourceCandidate? FindBestUpgrade(
        string targetPrefabId,
        int currentQuality,
        Func<string, IReadOnlyList<SourceCandidate>> getCandidates)
    {
        var best = RankCandidates(
                targetPrefabId,
                getCandidates(targetPrefabId),
                minConditionExclusive: 0f,
                minQualityExclusive: currentQuality)
            .FirstOrDefault();

        return best.ItemId != 0 ? best : null;
    }

    private static ItemSnapshot? FindWornMatch(
        IReadOnlyList<ItemSnapshot> ownedItems,
        HashSet<ushort> claimedOwned,
        LoadoutSlot slot,
        string targetPrefab)
    {
        for (int i = 0; i < ownedItems.Count; i++)
        {
            var item = ownedItems[i];
            if (claimedOwned.Contains(item.ItemId)) { continue; }
            if (item.EquippedSlot != slot) { continue; }
            if (string.Equals(item.PrefabId, targetPrefab, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }
        return null;
    }

    private static ItemSnapshot? FindBestOwnedMatch(
        IReadOnlyList<ItemSnapshot> ownedItems,
        HashSet<ushort> claimedOwned,
        string targetPrefab)
    {
        ItemSnapshot? best = null;
        for (int i = 0; i < ownedItems.Count; i++)
        {
            var item = ownedItems[i];
            if (claimedOwned.Contains(item.ItemId)) { continue; }
            if (!string.Equals(item.PrefabId, targetPrefab, StringComparison.OrdinalIgnoreCase)) { continue; }

            if (best == null || CompareOwnedPriority(item, best.Value) < 0)
            {
                best = item;
            }
        }
        return best;
    }

    private static List<ItemSnapshot> ClaimOwnedMatches(
        IReadOnlyList<ItemSnapshot> ownedItems,
        HashSet<ushort> claimedOwned,
        string targetPrefab,
        int maxCount)
    {
        var matches = new List<ItemSnapshot>();
        for (int i = 0; i < ownedItems.Count; i++)
        {
            var item = ownedItems[i];
            if (claimedOwned.Contains(item.ItemId)) { continue; }
            if (string.Equals(item.PrefabId, targetPrefab, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(item);
            }
        }

        matches.Sort(CompareOwnedPriority);

        var claimed = new List<ItemSnapshot>(Math.Min(maxCount, matches.Count));
        for (int i = 0; i < matches.Count && claimed.Count < maxCount; i++)
        {
            claimedOwned.Add(matches[i].ItemId);
            claimed.Add(matches[i]);
        }
        return claimed;
    }

    private static int CompareOwnedPriority(ItemSnapshot a, ItemSnapshot b)
    {
        int q = b.Quality.CompareTo(a.Quality);
        if (q != 0) { return q; }

        return b.ConditionPercentage.CompareTo(a.ConditionPercentage);
    }
}
