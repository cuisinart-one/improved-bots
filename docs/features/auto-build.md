# Auto-build (`auto-build`)

Status: **Designed** — Edge cases and architecture settled in a design review on 2026-12-01; ready for implementation.

**Auto-build** lets bots automatically maintain target stock levels of craftable and deconstructable items aboard the submarine. All bots share a single sub-wide auto-build list opened from the extended radial command menu (see [command-menu.md](command-menu.md)), evaluated periodically via the shared [Update Scheduler](scheduler.md) and `ItemIndex`.

## Overview

- A single **sub-wide active list** is shared across the crew. Users can also save, load, and delete **global named presets** (templates reusable across campaigns), following the same storage split as [Bot Loadouts](loadout.md).
- Each entry specifies an exact **`ItemPrefab`**, an optional **minimum count** (build when short), an optional **maximum count** (deconstruct excess in storage), an **"Include equipped"** toggle (count crew inventories toward minimum), and a **"Replace lower quality"** toggle (re-roll storage items when a bot can beat their quality).
- Entries are ordered **top-to-bottom by priority**, so higher entries get materials and fabricator time first.
- A **global Enabled/Paused toggle** and a **global quality-upgrade probability threshold** (default **50%**) live in the Auto-build window.
- When an item needs building, the **single best on-sub bot** for that item builds it on an onboard fabricator and moves the result to storage. Building is **very low priority**, except it can temporarily interrupt a bot manning an **idle turret** when no threats are nearby.
- When storage exceeds an item's maximum (or a quality-upgrade attempt rolls `<= old quality`), the best on-sub deconstructor bot moves the excess/failed item to an onboard deconstructor.

## Decisions

| Topic | Decision |
| --- | --- |
| Multiplayer | **Server-authoritative**, matching Loadout. Clients with `ClientPermissions.ManageBotTalents` (or server owner) can edit the active list, global settings, and presets; the server validates, persists, and syncs list, presets, and active job status to all clients. On disconnect (`GameClient.Quit`), clients close the modal, clear server session state, and reload local presets from disk. |
| Storage | **Campaign-saved active list + global presets.** Global named presets live in an XML file in the mod data folder. The active list, global Enabled/Paused state, and quality threshold persist with the campaign/save (`PluginCampaignSaveDelegate` / `PluginCampaignLoadDelegate`). Fresh campaigns start with an empty active list (users can load any preset in one click). |
| Matching | **Exact prefab only** (no "or equivalent" tag matching), avoiding ambiguity between ammo variants and excess deconstruction. |
| Item picker | Allows any pickable **craftable or deconstructable** prefab (excluding hidden/ID-card items). Deconstructable-only items lock `Min = 0` and allow `Max` so excess loot can be auto-deconstructed. When `Max` is enabled, UI and model enforce `Max >= Min`. |
| Available count (Min) | Counts **usable (`ConditionPercentage > 0`)** items aboard allowed sub(s) in storage containers, racks/holders, chargers/refillers, and loose on the sub floor (matching Loadout's allowed sources). **Excludes** 0% / broken items, items loaded inside tools/turrets/devices, items inside fabricator/deconstructor input containers, illegitimate items, and `Item.DeconstructItems`. |
| Include equipped | When enabled on an entry, **all living friendly crew (bots + players) anywhere in the level** (including outside the sub or in an outpost, plus their backpacks/toolbelts/loaded tools) count toward **Min** only. Dead crew do not count. |
| Max quantity (Deconstruct) | Counts **usable (`> 0%`) items in sub storage only** (never equipped). Picks **lowest quality first, then lowest condition** to deconstruct. Skips reserved items and refuses to deconstruct containers holding items when `RemoveContainedItemsOnDeconstruct == true`. |
| Recipes | **Direct ingredients only** (no recursive intermediate crafting; users can add intermediates like Steel Bar to the list). Excludes recipes with `RequiredMoney > 0`, `HideForNonTraitors`, or locked `RequiresRecipe` (no eligible crew member unlocked it). If multiple valid recipes exist for an item, picks the first craftable recipe supported by an onboard fabricator. |
| Ingredient sourcing | Bots may pull ingredients from accessible storage containers, linked cabinets, loose floor items, and `Deconstructor.OutputContainer` on allowed sub(s). **Consuming an ingredient is allowed even if it dips below another entry's Min** (that entry refills itself if raw materials exist), except an item is never consumed to build its own prefab. Preference order: (1) already in fabricator input or linked containers, (2) lowest quality, (3) lowest valid condition (respecting `MinCondition`/`MaxCondition`/`UseCondition`), (4) empty of contained items, (5) nearest. Always respects `Item.HasAccess`, `DontTakeItemsUnlessEmergency`, and cross-feature reservations. |
| Machines | **Onboard player-sub machines only** (`Fabricator`, `MedicalFabricator`, and normal `Deconstructor` with `!DeconstructItemsSimultaneously`, excluding Genetic Research Stations, outpost machines, and wreck machines). Skips broken (`Condition <= 0`), unpowered (before starting), hazardous/enemy hulls, and machines currently active or selected by a player. |
| Making room | If a reserved fabricator's `InputContainer` (or `OutputContainer` when full) lacks space, the bot drops unneeded items on the floor to make room. Never touches a machine currently selected by a player. |
| Waiting & interruption | After loading ingredients and starting fabrication, the bot **waits at the fabricator** until it finishes, then moves the output to storage (or deconstructor). If interrupted by combat/emergency/turret threat or killed mid-craft, **leave the fabricator running** (tracked by the coordinator); once complete, the same bot (when free) or another available bot collects and stores the output. |
| Live cancellation | If an item suddenly becomes available/free while under construction so the entry's need is satisfied (or the target old item for a quality replacement disappears), **immediately cancel fabrication** (`CancelFabricating`) and release reservations. |
| Post-build storage | Routed via Barotrauma's **`HumanAIController.FindSuitableContainer`** (respecting `PreferredContainers` — ammo to ammo shelves, meds to med cabinets, tools to tool/steel cabinets — then any accessible container with space). If all storage is completely full, drops the item on the floor next to the fabricator so output stays unblocked. |
| Deconstruction flow | **Fire-and-forget** (matching vanilla `AIObjectiveDeconstructItem`): load item into an onboard normal deconstructor (dropping unneeded input items if full) and call `SetActive(true, bot, createNetworkEvent: true)`. Vanilla auto-moves outputs to linked cabinets; unlinked outputs remain available as crafting ingredients or for vanilla cleanup. |
| Quality replacement | Enabled only for items with a `<Quality>` component that are deconstructable. Targets **storage items only** (Loadout then swaps bots to upgraded storage items, returning old items to storage). Triggers when the best on-sub bot has `P(newQ > oldQ) >= GlobalQualityThresholdPercent` (default `50%`). On `newQ > oldQ`: store new item, then deconstruct old item. On `newQ <= oldQ`: deconstruct new item and retry. **Guard:** after **5 consecutive failed rolls** on a target, back off for a cooldown (`120 s`, cleared on skill/talent/list change) to prevent draining all materials. |
| Best bot (build) | Among living, non-player bots currently on allowed sub(s), rank by: (1) highest expected quality / quality distribution, (2) fabrication output bonus talents (`OnItemFabricatedAmount`), (3) fastest fabrication speed (`GetRequiredTime`), (4) deterministic tie-breaker. **Always wait for the single best on-sub bot** — never delegate to a lower-skill bot while the best bot is busy. Re-select only if the best bot leaves the sub, dies, is fired, or becomes player-controlled. |
| Best bot (deconstruct) | Barotrauma skills do not affect deconstruction output; **talents do**. Rank living on-sub bots by deconstruction output talents (`OnItemDeconstructedMaterial`, `OnItemDeconstructedInventory`, `OnItemDeconstructed`), then `StatTypes.DeconstructorSpeedMultiplier`, then distance/availability. |
| Priority & turrets | Normal priority is **15** (below Loadout background `20`, vanilla repairs/cleanup/orders, combat, and emergencies; above Idle `~10`). If the bot's *only* higher-priority blocker is an `AIObjectiveOperateItem` on a `Turret` with **no target / not firing or charging** AND **no hostile creatures or enemy subs within turret range** (and no enemies aboard), Auto-build elevates to `turretOrderPriority + 1` (still below emergencies). The instant a threat enters turret range or boards the sub, priority drops immediately so the bot rushes back to the turret. |
| Cross-feature reservations | Shares a unified/cross-checked reservation layer with Loadout (`ItemReservationManager` + machine reservations). Loadout will not take ingredients, excess items, or output items reserved by Auto-build, and Auto-build will not consume or deconstruct items reserved by Loadout or protected by Loadout on a bot. |
| Concurrency | Multiple bots may work concurrently if the sub has multiple free fabricators (e.g. `Fabricator` + `MedicalFabricator`) and/or a `Deconstructor`, provided each job uses a distinct reserved machine, distinct bot, and non-overlapping reserved items. |
| UI & feedback | Single radial menu entry **`Auto-build...`** (`RequiresTargetBot = false`) opens the modal. Each row displays live counts (`Storage / Equipped`), best builder bot + min/max quality percentages, and live status badge (`Stocked`, `Building`, `Deconstructing`, `Waiting for bot`, `Missing: ...`, `No fabricator`, `Recipe locked`, `Retry cooldown`). While a bot is assigned to an in-flight job (`AutoBuildCoordinator.IsBotBuilding`), the shared crew-list mission badge (`CrewListMissionBadgeManager` + `MissionIcon.png`) appears; click/right-click calls `AutoBuildCoordinator.CancelJobForBot`. Keep chat quiet for missing materials; brief localized bot chat only when starting or finishing a build/upgrade. |
| State guards & hazards | Same as Loadout: no work while unconscious, stunned, ragdolled, handcuffed, player-controlled, outside allowed sub(s), or with enemies aboard. Skip machines and ingredients in flooded, burning, high-pressure, enemy-occupied, or unreachable rooms, or paths requiring diving gear the bot isn't wearing. |
| Scan intervals | `autobuild.scan` runs globally every **2 s** (`InRound | Authority`) right after `ItemIndex` rebuild, plus `Wake` on list/preset edits, fabrication completion, and round start. `autobuild.threat` runs every **0.5 s** (`InRound | Authority`) to cache per-turret external threat booleans so `GetPriority()` stays O(1). |

## Edge Cases & Failure Modes

| Edge case | Handling |
| --- | --- |
| **Bot dies / removed / fired / player takes over mid-hauling** | Immediately release all item reservations, abandon `AutoBuildObjective`, and drop/leave any unstarted partial job. Ingredients already placed inside `InputContainer` remain usable by the next attempt. |
| **Bot dies / interrupted after `StartFabricating`** | Do **not** cancel fabrication. `ActiveFabricatorJob` stays tracked by `AutoBuildCoordinator` (keyed by fabricator entity ID). Once `Fabricator.OnItemFabricated` fires (or `IsActive` turns false and output appears), the coordinator assigns an available bot (preferring the original bot) to collect and store (or deconstruct) the finished item. |
| **Item becomes available while crafting** | On every scan (and `ItemIndex` new-item detection), coordinator re-checks active jobs. If a Min-fill job's target count is now `>= Min`, or a Quality-replace job's target old item was removed/upgraded, call `CancelFabricating()` immediately, release machine reservation, and clear the bot's wait state. |
| **Player selects or starts using a fabricator/deconstructor** | Never cancel a player-started job or drop items from a machine a player has selected (`Character.SelectedItem == machine.Item`). If a player opens a machine while a bot is en route to load it, abort that machine reservation and wait/pick another machine. |
| **Two-handed items (ammo boxes, railgun shells, crates)** | `AutoBuildObjective` sets `RequireBothHandsAvailable = true` when carrying two-handed items (stowing non-essential held items and calling `HumanAIController.ReequipUnequipped()` after transfer, while never dropping Loadout-protected items). |
| **Multi-output recipes & talents (`Amount > 1`, `OnItemFabricatedAmount`)** | Crafting 1 batch may spawn multiple items into `OutputContainer` (or on the floor if `OutputContainer` overflows). Coordinator tracks all spawned items from `OnItemFabricated` (and scans `OutputContainer` for matching prefabs) so all produced units are stored (or evaluated for quality replacement). UI displays batch size when `> 1` and notes if `Max < Min + batchSize - 1`. |
| **Stackable items (`MaxStackSize > 1`) & non-Quality items** | Mirrors Barotrauma's `Fabricator.GetFabricatedItemQuality`: items without `<Quality>` always produce Q0 (Quality Replace disabled); stackable items produce deterministic quality (`+1` if `PlusOnePercentage > 0`, `+2` if `PlusTwoPercentage > 0`, no random roll). |
| **Condition-based ingredients (`UseCondition`)** | Ingredients like fuel/ethanol that consume partial condition (`MinCondition`) are checked using `requiredItem.IsConditionSuitable(item.ConditionPercentage)` and never assumed destroyed if remaining condition stays `> 0`. |
| **Power blackout during fabrication** | Before starting, unpowered fabricators (`!HasPower`) are skipped. If power drops mid-craft (`State == FabricatorState.Paused`), the waiting bot waits up to a short grace window (`10 s`), then releases itself for other work (e.g. repairing the reactor!) while `ActiveFabricatorJob` remains tracked until power returns or it is cancelled. |
| **Fabricator `OutputContainer` full before starting** | Vanilla `StartFabricating` silently aborts if `OutputContainer` cannot fit the result. Before starting, bot clears blocking items from `OutputContainer` (dropping on floor if needed, matching `InputContainer` rule). |
| **Vanilla cleanup bot stealing staged ingredients** | Harmony patch on vanilla `AIObjectiveCleanupItems` / `AIObjectiveCleanupItem` skips items and containers currently reserved by `AutoBuildCoordinator` so cleanup bots never pull ingredients out of a reserved fabricator before `StartFabricating` locks it. |
| **Turret threat while bot is building** | `autobuild.threat` (0.5 s) scans hostile characters/enemy subs against each onboard turret's position + effective firing range (and sub-wide `HasEnemiesAboard`). Cached booleans let `AutoBuildObjective.GetPriority()` drop to `0` in O(1) the moment a monster approaches, returning the bot to its turret immediately. |
| **Quality replacement infinite drain** | Per-target `ConsecutiveFailedRolls` counter caps re-rolls at **5**, then enters a `120 s` retry cooldown (shown as `Retry cooldown` in UI). Resets immediately if the best bot's skill/talents improve or the user edits the entry. |
| **Sub undocking / shuttle separation / outpost dock** | Only machines and storage on `allowedSubs` (main sub + docked player shuttles) are used. If a bot or reserved machine ends up on a detached shuttle or outpost, the job is immediately aborted and reservations released. |
| **Round end & campaign save/load** | On `PluginRoundEndedDelegate`: close open Auto-build modal, clear all active jobs, reservations, backoff/retry state, and threat caches. Active list + settings persist via `PluginCampaignSaveDelegate` / `PluginCampaignLoadDelegate`. |

## Architecture

Following the exact two-layer pattern of `Loadout`:
- **`Core/AutoBuild`** contains **pure C# logic with zero Barotrauma or Harmony references**, fully unit-tested under `Tests/AutoBuild/`.
- **`SharedSource/AutoBuild`** adapts Barotrauma entities (`Fabricator`, `Deconstructor`, `ItemIndex`, `Character`, `Turret`), manages the live state machine (`AutoBuildJob`), networking, persistence, and Harmony patches.
- **`ClientSource/AutoBuild`** provides the radial command registration and `GUIMessageBox` editor UI.

### File Layout (Proposed)

| Layer | File | Responsibility |
| --- | --- | --- |
| Core | `SharedSource/Core/AutoBuild/AutoBuildEntry.cs` | Model: `PrefabId`, `MinCount`, `MaxCount` (`int?`), `IncludeEquipped`, `ReplaceLowerQuality`, validation (`Max >= Min`), cloning. |
| Core | `SharedSource/Core/AutoBuild/AutoBuildConfig.cs` | Active list model (`Enabled`, `QualityThresholdPercent`, ordered `List<AutoBuildEntry>`), named `AutoBuildPreset` model, and `AutoBuildXmlSerializer` (XML round-trip for active config & global presets). |
| Core | `SharedSource/Core/AutoBuild/QualityCalculator.cs` | Pure port of Barotrauma's `Fabricator.GetFabricatedItemQuality` math: computes exact quality tier probabilities (`P(Q=0..3)`), `MinQuality`, `MaxQuality`, `ExpectedQuality`, `ProbabilityStrictlyAbove(int currentQuality)`, and `CompareBots`. |
| Core | `SharedSource/Core/AutoBuild/AutoBuildPlanner.cs` | Pure decision engine: takes `AutoBuildConfig`, item count snapshots, candidate storage/ingredient snapshots, bot capability snapshots, available machine snapshots, active jobs, and retry-cooldown state; outputs ranked `AutoBuildAction`s (`Build`, `QualityReplace`, `DeconstructExcess`, `CancelJob`) and per-entry `AutoBuildEntryStatus` (for UI). |
| Core | `SharedSource/Core/AutoBuild/QualityRetryTracker.cs` | Tracks consecutive failed quality-replace rolls per target/prefab (cap = 5) and `120 s` cooldown expiration; clears on skill/config changes or round reset. |
| Core | `SharedSource/Core/AutoBuild/MachineReservationManager.cs` | TTL-backed reservation table for machines (`Fabricator` / `Deconstructor` entity IDs) and item batches, cross-checkable with `ItemReservationManager`. |
| Shared | `SharedSource/AutoBuild/AutoBuildRegistry.cs` | Loads/saves global named presets XML in mod data folder, holds active campaign `AutoBuildConfig`, hooks `PluginCampaignSaveDelegate` / `PluginCampaignLoadDelegate`, fires change events. |
| Shared | `SharedSource/AutoBuild/AutoBuildNetworking.cs` | Server-authoritative networking (`AutoBuildNetHeader`: `SyncAll`, `SyncStatus`, `ClientUpdateConfig`, `ClientUpsertPreset`, `ClientDeletePreset`, `ClientLoadPreset`). Re-syncs on `PluginClientJoinedRoundDelegate`; resets client session state on `GameClient.Quit`. |
| Shared | `SharedSource/AutoBuild/AutoBuildHelpers.cs` | Barotrauma adapters: recipe discovery & filtering, `QualityCalculator` input extraction from `Character` (skills + `IncreaseFabricationQuality` stats + `OnItemFabricatedAmount`), deconstructor talent scoring (`OnItemDeconstructed*`, `DeconstructorSpeedMultiplier`), onboard machine discovery, linked-container inspection, allowed storage/equipped counting, and turret threat caching. |
| Shared | `SharedSource/AutoBuild/AutoBuildJob.cs` | Stateful job record owned by `AutoBuildCoordinator` tracking an in-flight `Build` / `QualityReplace` / `Deconstruct` job across phases (`GatheringIngredients` -> `ClearingMachine` -> `StartingFabricator` -> `WaitingForFabricator` -> `CollectingOutput` -> `StoringOutput` / `DeconstructingItem`), surviving bot interruption once fabrication starts. |
| Shared | `SharedSource/AutoBuild/AutoBuildCoordinator.cs` | Orchestrator: registers `autobuild.scan` (2 s) and `autobuild.threat` (0.5 s) on `UpdateScheduler`, subscribes to `Fabricator.OnItemFabricated` (or polls completion), evaluates `AutoBuildPlanner`, dispatches/updates `AutoBuildJob`s, handles live cancellation, cross-checks reservations with `LoadoutCoordinator`, and cleans up on death/firing/round end. |
| Shared | `SharedSource/AutoBuild/AutoBuildObjective.cs` | `AIObjective` (`Priority = 15f`, or `turretOrderPriority + 1f` when preempting an idle unthreatened turret) executing the bot-side steps of an assigned `AutoBuildJob` (pathing, hauling ingredients, clearing fabricator space, starting fabrication, waiting, moving output to `FindSuitableContainer`, loading deconstructor). |
| Shared | `SharedSource/AutoBuild/AutoBuildVanillaPatches.cs` | Harmony patches: prevent vanilla `AIObjectiveCleanupItems` / `AIObjectiveCleanupItem` from taking items reserved by Auto-build or staged in a reserved fabricator; hook `Character.Kill` / `Character.Remove` / `CrewManager.RemoveCharacterInfo` / `GameClient.Quit` (or share lifecycle dispatch with Loadout). |
| Client | `ClientSource/AutoBuild/AutoBuildMenu.cs` | Registers the **`Auto-build...`** command (`RequiresTargetBot = false`) in `ExtendedCommandRegistry`. |
| Client | `ClientSource/AutoBuild/AutoBuildEditor.cs` | `GUIMessageBox` modal window: header controls (Enabled/Paused toggle, Quality Threshold %, Preset dropdown + Save/Load/Delete), ordered entry list with live counts, best bot + quality %, status badge, reorder up/down, inline Min/Max/Equipped/Replace controls, and searchable item picker modal. |
| Content | `ContentPackageBuilder/Content/Texts/*/*ImprovedBots.xml` | All UI labels, status strings, tooltips, and bot chat lines in all 13 official Barotrauma languages. |
| Tests | `Tests/AutoBuild/*Tests.cs` | Unit tests for `AutoBuildXmlSerializer`, `QualityCalculator`, `AutoBuildPlanner`, `QualityRetryTracker`, `MachineReservationManager`. |
| Tests | `SharedSource/Testing/Scenarios/AutoBuildScenarios.cs` | Live in-game `GameTest` scenarios (basic build, linked container, live cancel, max deconstruct, quality replace + retry cap, idle turret interruption & threat return, death mid-craft recovery). |

### Key Core Types (Rough Draft)

```csharp
namespace ImprovedBots.Core.AutoBuild;

public sealed class AutoBuildEntry
{
    public string PrefabId { get; set; } = string.Empty;
    public int MinCount { get; set; }                  // >= 0; locked to 0 if not craftable
    public int? MaxCount { get; set; }                 // null = unlimited; when set, >= MinCount
    public bool IncludeEquipped { get; set; }
    public bool ReplaceLowerQuality { get; set; }
}

public sealed class AutoBuildConfig
{
    public bool Enabled { get; set; } = true;
    public int QualityThresholdPercent { get; set; } = 50; // 1..100
    public List<AutoBuildEntry> Entries { get; } = new();
}

public readonly record struct QualityDistribution(
    bool SupportsQuality,
    bool IsDeterministic,
    int MinQuality,
    int MaxQuality,
    float ProbQ0,
    float ProbQ1,
    float ProbQ2,
    float ProbQ3)
{
    public float ExpectedQuality => ProbQ1 + 2f * ProbQ2 + 3f * ProbQ3;
    public float ProbabilityStrictlyAbove(int currentQuality) => currentQuality switch
    {
        < 0 => 100f,
        0 => (ProbQ1 + ProbQ2 + ProbQ3) * 100f,
        1 => (ProbQ2 + ProbQ3) * 100f,
        2 => ProbQ3 * 100f,
        _ => 0f
    };
}

public enum AutoBuildActionKind { Build, QualityReplace, DeconstructExcess }

public enum AutoBuildJobPhase
{
    GatheringIngredients,
    ClearingMachine,
    StartingFabricator,
    WaitingForFabricator,
    CollectingOutput,
    StoringOutput,
    DeconstructingItem,
    Completed,
    Cancelled
}
```

### Cross-Feature Integration Points

- **`ItemIndex`**: Reuse `ItemIndex.Rebuild()` (already running every 2 s). Add a lightweight optional hook or run `autobuild.scan` right after `ItemIndex` rebuilds so both Loadout and Auto-build share a single scan of `Item.ItemList`.
- **Reservations**: `LoadoutCoordinator.GatherCandidates` checks `!AutoBuildCoordinator.IsItemReserved(item.ID, bot.ID, now)`, and `AutoBuildHelpers` checks `!LoadoutCoordinator.Reservations.IsReservedByOther(item.ID, bot.ID, now)` so Loadout and Auto-build never fight over the same world item.
- **Loadout protection**: When `AutoBuildObjective` needs hand/pocket space, it checks `LoadoutCoordinator.IsItemProtectedByLoadout(character, item)` before temporarily stowing/moving anything.

## UI

- **Radial menu:**
  - Single entry **`Auto-build...`** inside Extended Commands (`RequiresTargetBot = false`, `RequireHearable = false`), opening the shared Auto-build modal directly whether opened on a bot or anywhere on the sub.
- **Auto-build Modal (`GUIMessageBox`):**
  - **Top bar:**
    - Global **Enabled / Paused** toggle.
    - **Replace Quality Threshold** numeric input (`1–100%`, default `50%`).
    - **Presets** controls: dropdown of saved global presets + **Load**, **Save As…**, and **Delete** buttons.
    - **Add Item…** button (opens searchable icon grid matching `LoadoutEditor`, filtered to craftable or deconstructable prefabs).
  - **Entry list (scrollable, ordered by priority):**
    - Each row shows:
      - Up / Down priority buttons & Remove (`×`) button.
      - Item icon + localized name (with batch size badge e.g. `×2` if recipe produces > 1).
      - **Counts:** `Storage: X` and `Equipped: Y` (live-refreshed while open).
      - **Min** numeric input (`0+`, disabled for deconstructable-only items) and **Max** numeric input (blank/`∞` = unlimited, enforced `>= Min`).
      - **Include equipped** checkbox.
      - **Replace lower quality** checkbox (disabled with tooltip if item lacks `<Quality>` or cannot be deconstructed).
      - **Best bot & quality:** e.g. `Arthur — Good 20% .. Masterwork 24%` (hover tooltip shows full per-tier breakdown `Good 20% / Excellent 56% / Masterwork 24%` and best deconstructor bot when Max/Replace is set).
      - **Live status badge:** `Stocked`, `Building (Arthur)`, `Deconstructing (Bea)`, `Waiting for Arthur`, `Missing: Steel Bar x2`, `No fabricator`, `Recipe locked`, `Retry cooldown (95s)`, or `Paused`.

## AI Behavior

### 1. Coordinator Scan (`autobuild.scan`, every 2 s)
1. If `!Config.Enabled` or enemies aboard or no valid allowed sub(s), update UI status and exit (cancelling unstarted gathering jobs if enemies board).
2. **Validate active jobs:**
   - For each active `Build` job: if live count now satisfies `Min`, call `CancelFabricating()` (if running) and release reservations.
   - For each active `QualityReplace` job: if the target old storage item is gone or already `>= expected`, cancel and release.
   - For each `WaitingForFabricator` job whose fabricator has finished (output spawned / `!IsActive`): transition to `CollectingOutput` and assign the original bot (or next available on-sub bot if original died/left).
   - Prune jobs whose machine was broken/removed or selected by a player before starting.
3. **Evaluate entries in list order (top to bottom):**
   - Count usable storage items (and living crew equipped items if `IncludeEquipped`).
   - **Check Min (Build):** if `effectiveCount + inFlightBuildCount < Min`, find valid onboard fabricator, best on-sub builder bot, and required ingredients (subtracting ingredients already inside the fabricator or its accessible linked containers). If best bot is free (or idle on an unthreatened turret) and a fabricator is free, reserve machine + ingredients and assign `Build` job. If best bot is busy, wait (status: `Waiting for <Bot>`).
   - **Check Quality Replace:** if `ReplaceLowerQuality` is on, item supports Quality and is deconstructable, find lowest-quality unreserved storage item `oldItem` (`oldQ < 3`). Check best on-sub bot's `P(newQ > oldQ) >= QualityThresholdPercent` and `!QualityRetryTracker.IsOnCooldown(oldItem)`. If materials + fabricator + best bot are ready, reserve machine + ingredients + `oldItem` and assign `QualityReplace` job.
   - **Check Max (Deconstruct):** if `MaxCount.HasValue` and `storageCount - inFlightDeconstructCount > MaxCount`, pick lowest-quality, lowest-condition unreserved safe storage item, find best on-sub deconstructor bot and free onboard normal `Deconstructor`, reserve machine + item, and assign `DeconstructExcess` job.

### 2. Bot Execution (`AutoBuildObjective`)
- **Build / QualityReplace:**
  1. **Gather ingredients:** for each needed ingredient not already in the fabricator's `InputContainer` or accessible linked containers, walk to it, pick it up (handling two-handed items safely), carry it to the fabricator, and place it into `InputContainer` (dropping unneeded items from `InputContainer` on the floor if full).
  2. **Clear output if full:** if `OutputContainer` lacks room for the recipe result, drop blocking items on the floor (unless a player selected the fabricator).
  3. **Start fabrication:** interact with the fabricator and invoke `StartFabricating(recipe, bot)`. Speak brief build line.
  4. **Wait:** stay near the fabricator while `IsActive && HasPower` (if power is lost for `> 10 s`, yield without cancelling).
  5. **Collect & finish:**
     - **Normal Build:** pick up output item(s) and move each to `HumanAIController.FindSuitableContainer` (fallback: drop on floor next to fabricator).
     - **Quality Replace:**
       - If `newItem.Quality > oldItem.Quality`: reset retry counter, store `newItem` in a suitable container, then move `oldItem` into an onboard deconstructor and activate it (`SetActive(true, bot, true)`).
       - If `newItem.Quality <= oldItem.Quality`: increment retry counter (triggering cooldown at 5), move `newItem` into an onboard deconstructor and activate it; next scan retries if not on cooldown and materials remain.
- **DeconstructExcess:**
  1. Walk to the reserved excess storage item and pick it up (handling two-handed items safely).
  2. Walk to the reserved onboard normal `Deconstructor`. If `InputContainer` is full of unneeded items (and no player has it selected), drop unneeded items on the floor.
  3. Put the item in `InputContainer`, call `SetActive(true, bot, createNetworkEvent: true)`, release reservation, and complete.

## Test Cases

### Unit Tests (`Tests/AutoBuild/`)
- [ ] `AutoBuildXmlSerializer` round-trips active config (`Enabled`, `QualityThresholdPercent`, ordered entries, nullable `MaxCount`) and global presets cleanly.
- [ ] `QualityCalculator` matches Barotrauma's `Fabricator.GetFabricatedItemQuality` across skill thresholds (`< 50`, `50–74`, `>= 75`), multi-skill recipes (min roll wins), `IncreaseFabricationQuality` stats, stackable deterministic items, and non-Quality items.
- [ ] `AutoBuildPlanner` respects list priority order, enforces `Max >= Min`, counts equipped items for Min only (never Max), allows consuming ingredients below another entry's Min (never self-consuming), and picks lowest quality then lowest condition for excess deconstruction.
- [ ] `AutoBuildPlanner` always waits for the single best on-sub builder bot (never falls back to a weaker bot) and ranks deconstructor bots by deconstruction talents + speed multiplier.
- [ ] `QualityRetryTracker` caps consecutive failed rolls at 5, enforces cooldown, and clears on skill/config change or round reset.
- [ ] `MachineReservationManager` prevents concurrent machine conflicts and expires stale reservations on TTL.

### Live In-Game Scenarios (`AutoBuildScenarios`)
- [ ] **Basic build & storage:** Set Welding Tool `Min = 2` with 0 in storage and ingredients available; best-skill bot loads fabricator, crafts 2 tools, and moves them into preferred storage containers.
- [ ] **Linked cabinet optimization:** Ingredients already inside a cabinet linked to the fabricator are used directly without hauling.
- [ ] **Include equipped:** With `IncludeEquipped = true`, a crew member carrying a Welding Tool (even outside the sub) counts toward `Min`; when they die, a replacement is built.
- [ ] **Live cancellation:** While a bot is fabricating an item, spawning/placing a free copy in storage cancels fabrication immediately.
- [ ] **Max deconstruction:** With 4 Wrenches in storage (varying qualities) and `Max = 2`, the best deconstructor bot deconstructs the 2 lowest-quality wrenches using an onboard normal deconstructor (ignoring Genetic Research Stations).
- [ ] **Quality replacement:** With a Q0 Welding Tool in storage, `ReplaceLowerQuality = true`, and a high-skill Mechanic (`P(Q > 0) >= 50%`), bot builds a higher-quality tool, stores it, and deconstructs the old Q0 tool; failed rolls are deconstructed and stop after 5 retries.
- [ ] **Full fabricator space:** Unneeded junk filling the fabricator's input/output containers is dropped on the floor to make room, unless a player currently has the fabricator selected.
- [ ] **Idle turret interruption & threat return:** A bot ordered to man a turret steps off to build when no enemies are near, and immediately abandons building to return to the turret when a hostile creature approaches within turret range.
- [ ] **Death mid-craft recovery:** Killing the building bot after `StartFabricating` leaves the fabricator running; once complete, another on-sub bot collects and stores the output.
- [ ] **Loadout cross-reservation:** Loadout and Auto-build never fight over the same item, and Loadout auto-equips an upgraded item crafted by Auto-build.
- [ ] **Campaign save/load & global presets:** Active list persists across campaign save/load; presets persist across restarts; multiplayer client edits sync from server to all clients and disconnect reloads local presets.
- [ ] **Localization:** All UI strings, status labels, tooltips, and chat lines are present in all 13 official Barotrauma languages.
