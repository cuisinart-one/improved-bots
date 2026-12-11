# Loot Corpses (`loot-corpses`)

Status: **Implemented** — Edge cases and architecture settled in a design review on 2026-12-06; unit tests (`71/71`), Client/Server builds, radial menu/icon visual check, and all `7/7` live `lootcorpses.*` scenarios on `Humpback` verified passing.

**Loot Corpses** lets a player order a bot from the extended radial command menu (see [command-menu.md](command-menu.md)) to suit up, swim outside, loot all corpses within a configurable radius of the submarine (default **100 m**, configured in Barotrauma's native **Settings → Mod Settings** menu), return to the sub when finished or out of space, change out of its diving suit, and drop the looted items on the floor inside the sub.

## Overview

- Issued via the **`Loot corpses`** command in the Extended Commands radial menu (both bot-targeted and general sub bot-picker; an active checkmark toggle lets the player recall a looting bot early).
- Performs an immediate pre-flight scan: if no lootable corpses are outside within the configured radius of the sub, the bot does **not** suit up and announces it in chat.
- Uses `OpenWaterNavigator` for exterior swimming (around hulls, caves, and hazards) with shared `OutsideNavigationHelpers` for airlock exit/entry/return, plus vanilla interior navigation (`AIObjectiveGoTo`, `AIObjectiveFindDivingGear`, `AIObjectiveReturn`, `AIObjectiveMoveItem`) and targeted Harmony patches so outside looting works alongside vanilla safety and diving systems.
- Visits outside corpses nearest-first, taking all lootable items from each corpse before moving on to the next.
- Stores loot in carried storage containers (backpacks, toolbelts, crates, bandoliers, cargo scooter cargo slots) as well as main inventory pockets (`InvSlotType.Any`), **preferring stackable items already carried in inventory** so existing partial stacks are topped off first.
- Aborts and returns to the submarine immediately if inventory and container space runs out (or on low oxygen/health).
- Upon returning to a dry, safe interior hull on the sub, changes out of / stows its diving suit first (respecting indoor-wearable suits such as PUCS and [Loadout](loadout.md)-assigned diving suits), then drops only the tracked looted items onto the floor.
- Search radius is configurable via Barotrauma's native **Settings → Mod Settings → ImprovedBots** menu (`ISettingsService`).

## Navigation

- **Interior / airlock:** Vanilla `AIObjectiveFindDivingGear` + `AIObjectiveGoTo` to the nearest exterior waypoint (`OutsideNavigationHelpers.FindNearestExteriorWaypoint`), with door-nudge recovery via `TryOpenNearbyExteriorDoor`. Hand off to `OpenWaterNavigator` the instant `CurrentHull == null`.
- **Open water:** `OpenWaterNavigator.Step` routes around submarine hulls, wrecks, cave walls, and hazard zones (optional scooter / plasma breakthrough). Corpse approach uses `FindBestApproachEntity` for limb-aware goals. Foreign subs/wrecks use `FindBestSubEntryTarget` then short-range vanilla enter.
- **Return:** A* toward the home exterior waypoint, then `OutsideNavigationHelpers.CreateAirlockOrReturnObjective` (vanilla `AIObjectiveReturn` with direct airlock GoTo fallback).
- **Stowing diving suit (`AIObjectiveMoveItem` + `HumanAIController.FindSuitableContainer`):** Reused after moving from the airlock into a dry interior hull.

### Verified Engine Pitfalls & Mitigations

| Pitfall | Root Cause in Barotrauma | Mitigation |
| --- | --- | --- |
| **`AIObjectiveFindSafety` forces bot back inside** | `AIObjectiveFindSafety.GetPriority()` (`AIObjectiveFindSafety.cs:53–69`) hardcodes which objectives are allowed outside (`AIObjectiveGoTo` order, `AIObjectiveReturn`, `AIObjectiveRescue`, `AIObjectiveCombat`, `AIObjectiveExploreOutside`). Any custom outside objective causes `FindSafety` to jump to priority `80` (`EmergencyObjectivePriority - 10`) and pull the bot back inside immediately. | Harmony postfix on `AIObjectiveFindSafety.GetPriority`: when `character.CurrentHull == null`, the bot has an active `LootCorpsesObjective` in an outside phase, AND `(!character.IsLowInOxygen && character.IsImmuneToPressure) || HumanAIController.HasDivingSuit(character)`, set `__result = 0f`. Emergency safety override still triggers immediately if the bot loses its suit or runs low on oxygen. |
| **Wet airlocks block suit removal** | `AIObjectiveReturn` completes as soon as `character.Submarine == Target` (inside the airlock), where `hull.IsWetRoom == true` and `HumanAIController.cs:723` keeps diving gear on. | Add an explicit `MovingToDryHull` phase after `ReturningToSub` that navigates to a dry, safe interior hull on `homeSub` before changing out of the suit and dropping loot. |
| **`RunPriority` suit-drop trap** | In `HumanAIController.cs:783`, when `ObjectiveManager.GetCurrentPriority() >= RunPriority (50)` and `KeepDivingGearOn == false`, vanilla drops the diving suit on the floor instead of stowing it in a locker. | Keep `KeepDivingGearOn => true` during `MovingToDryHull` and `StowingDivingSuit` while `LootCorpsesObjective` explicitly runs `AIObjectiveMoveItem(divingSuit -> locker)` (falling back to `divingSuit.Drop(character)` in the dry hull only if all lockers are full), then call `HumanAIController.ReequipUnequipped()` before entering `DroppingLoot` (`KeepDivingGearOn => false`). |
| **Large monster reach distance** | `AIObjectiveGoTo` uses `AIObjectiveGetItem.DefaultReach` (`AIObjectiveGoTo.cs:223`) for `Character` targets, which can stall outside interaction range on large creatures (Hammerheads, Molochs, Abyss monsters). | Pass `minimumCloseEnoughDistance = Math.Max(AIObjectiveGetItem.DefaultReach, ConvertUnits.ToDisplayUnits(corpse.AnimController.Collider.GetMaxExtent()) + 40f)` when constructing `AIObjectiveGoTo`. |

## Decisions

| Topic | Decision |
| --- | --- |
| Command & UI | Single radial entry **`Loot corpses`** inside Extended Commands (`Order = 13`, `RequiresTargetBot = true`, `RequireHearable = true`). Uses `IsChecked` to show an active checkmark while the bot is running a loot mission; clicking it again while active **recalls** the bot. Dynamic tooltip displays the configured range in meters (e.g., `"Order this bot to go outside and loot corpses within 100 m of the sub."`). Uses tile `(384, 128, 128, 128)` in `ExtendedCommandIcons.png`. While active, shows the shared crew-list mission badge (`CrewListMissionBadgeManager` + `MissionIcon.png`); click/right-click recalls. |
| Settings menu (range) | Registered on Barotrauma's native `ISettingsService` (**Settings → Mod Settings → ImprovedBots**) using `FloatSetting` with `UseSlider = true` (not `IntSetting`, as `IntSetting.CreateUI()` does not wire up `ToolTip`). Identifier: `"improvedbots.lootcorpses.range"`, `DefaultValue = 100f`, `Range = (10f, 300f)`, `StepValue = 5f`, `LabelFunc = x => $"{MathF.Round(x)} m"`, `SyncMode = SettingSyncMode.ServerAuthority`, `IsAllowedToSet = static (_, c) => c == null || BotPermissions.CanManageBots(c)` (requires `ClientPermissions.ManageBotTalents` or server owner in MP). Persistence (`Load`/`Save`) and MP sync are handled natively by Barotrauma's `SettingsService`. |
| Units & distance measurement | Barotrauma uses `Physics.DisplayToRealWorldRatio = 1f / 100f` (`1 m = 100 display units`, `100 m = 10,000 display units`). Distance is measured from `corpse.WorldPosition` to the **nearest point on `homeSub`'s world-space AABB** (`homeSub.GetDockedBorders(ignoreOutposts: true)`, adjusted for Barotrauma's Y-up `Borders` convention: `Location += WorldPosition.ToPoint() - new Point(0, Borders.Height)`), evaluated dynamically against the sub's current position so large subs are not penalized at bow/stern and bots do not chase corpses left behind a moving sub. |
| Corpse eligibility | `Character.CharacterList` entries where `!Removed && Enabled && IsDead`, **monsters and non-friendly humans only** (pirates, bandits, husks, wreck corpses) — explicitly **excluding fallen friendly crew** (`corpse.TeamID == bot.TeamID`) and **friendly outpost NPCs** (`corpse.TeamID == CharacterTeamType.FriendlyNPC`). Allowed locations: open water, caves, wrecks, ruins, enemy subs, and hostile corpses resting on/clipped into or inside the player sub (excluding friendly outposts: `Submarine.Info.IsOutpost` / `Submarine.TeamID == CharacterTeamType.FriendlyNPC`), within the configured radius of `homeSub`, `Inventory != null && corpse.IsInventoryAccessibleTo(bot)`, having at least one lootable item, not marked unreachable/skipped for this mission, and not reserved by another looting bot. |
| No corpses in range / starting full | Checked immediately when the command is issued. If no eligible unreserved lootable corpses exist within range, the bot does **not** suit up or leave the sub and speaks a localized chat line (`"No corpses to loot within [range] m of the sub."`). If the bot has 0 empty slots when ordered, still check if eligible corpses in range have items that fit into the bot's existing partial stacks; if not, stay aboard and speak `improvedbots.lootcorpses.chat.inventoryfullstart` (`"My inventory is full, can't go loot."`). |
| Corpse visit order | Greedy **nearest-first** from the bot's current `WorldPosition`, re-evaluated after each corpse finishes so newly drifting corpses entering the radius are picked up and corpses that drifted out of range are dropped. |
| Lootable items & nested containers | Collects pickable, interactable, non-hidden, non-stuck items from `corpse.Inventory` (excluding `HealthInterfaceSlots`). **Explicitly skips:**<br>• ID cards (`LoadoutHelpers.IsIdCard(item.Prefab)`)<br>• Broken / empty 0% items (`item.ConditionPercentage <= 0f`, e.g. empty oxygen tanks, depleted batteries, spent fuel rods)<br>• Un-storable wearables (e.g. `OuterClothes`-only diving suits)<br>• `BothHands`-only and `Bag`-only bulky items (crates, railgun shells, HMGs, artifacts, corpses' backpacks) — loot is stored only in carried storage containers and `InvSlotType.Any` slots so hands remain free for scooters and weapons.<br>For containers worn or carried by a corpse that cannot be stored whole (e.g., a dead human's worn diving suit holding an oxygen tank, or a corpse's backpack), recursively extracts their lootable contents (`DrawInventory == true`). Weapons and tools taken whole keep their loaded ammo/batteries intact. Skipped items never trigger a false "inventory full" abort. |
| Stacking preference | 3-tier item priority per corpse:<br>1. **Tier 0:** Stackable items (`GetMaxStackSize > 1`) that can merge onto an **existing partial stack** in the bot's carried storage containers or `InvSlotType.Any` slots (matching prefab, quality, and compatible condition — uses 0 new slots).<br>2. **Tier 1:** Stackable items whose prefab the bot already carries in inventory/containers (even if starting a new stack).<br>3. **Tier 2:** All remaining lootable items (ordered by quality descending, then deterministic prefab/ID tie-breaker). |
| Backpacks & storage containers | Discovers carried storage containers (`InvSlotType.Bag`, uniform/bandolier storage slots, handheld crates, `CargoScooter` non-battery cargo sub-slots) where `DrawInventory && AllowDragAndDrop && !AutoInject`, strictly excluding functional equipment containers (diving suits, diving masks, weapons, tools, headsets, sonars, scooter battery slots). |
| Placement order | For each loot item: (1) existing partial stack in carried storage containers or `InvSlotType.Any`, (2) empty slot in carried storage containers (keeping pockets free for vanilla scooter/weapon/tool swapping while diving), (3) empty `InvSlotType.Any` pocket slot. Never overwrites, swaps, or drops existing items, and never auto-equips loot into worn or hand slots. |
| Inventory full / abort | After processing all Tier 0 items (which may still stack when all slots are occupied) and checking specialized container slots, if remaining lootable items cannot fit anywhere (or the bot has 0 empty general slots in storage containers and `Any`), immediately abort visiting remaining corpses, optionally speak a brief chat line, and transition to `ReturningToSub`. |
| Tracked loot & dropping on return | Every transferred item's `Item.ID` is recorded in `_lootedItemIds` on the mission. After returning to a dry, safe interior hull on `homeSub` and stowing/removing the diving suit, the bot drops **only** items whose IDs are in `_lootedItemIds` right on the floor where it finished stowing its diving suit (or in the nearest dry, non-airlock interior hull if wearing PUCS or a Loadout-assigned diving suit), extracting them from carried storage containers and `Any` slots via `item.Drop(character)` and leaving all pre-existing gear, backpacks, and loadout items untouched. |
| Diving suit removal on return | Skipped if not wearing `Tags.HeavyDivingGear`, if wearing an indoor-wearable suit (`Tags.DivingGearWearableIndoors`, e.g. PUCS), if protected by Loadout (`LoadoutCoordinator.IsWearingLoadoutDivingGear(character)`), or if the interior hull itself requires diving gear. Otherwise moves to a dry safe hull, stows the suit into a suitable diving suit locker (`HumanAIController.FindSuitableContainer` + `AIObjectiveMoveItem`), or falls back to `divingSuit.Drop(character)` in the dry hull if all lockers are full, then calls `HumanAIController.ReequipUnequipped()`. |
| Priority & interruptions | Active looting and returning run at `AIObjectiveManager.HighestOrderPriority + 1f` (`71f`) — immediately overriding existing standing crew orders (`60–70f`, e.g. Operate Turret, Clean Up, Repair) while still yielding cleanly to `AIObjectiveCombat` (`~80–90f`) and `AIObjectiveFindSafety` (`80–100f`, including oxygen/pressure emergencies). Issuing a **new vanilla order** (`AIObjectiveManager.SetOrder`) to a looting bot cancels the loot mission cleanly so the new order takes over immediately; clicking **`Loot corpses`** again recalls the bot to the sub. |
| Oxygen & health safety abort | If remaining oxygen across equipped suit + spare tanks falls below a safety threshold (e.g., `< 25%` of one tank with no spares) or `HealthPercentage < 40%`, abort further looting and transition immediately to `ReturningToSub`. |
| Multi-bot coordination | `CorpseReservationManager` reserves the current target corpse `Character.ID` for the looting bot so multiple bots ordered to loot split up across different corpses. |
| Cross-feature integration | Vanilla `AIObjectiveCleanupItems.IsValidTarget` skips tracked `_lootedItemIds` while the mission is active; `LoadoutCoordinator` skips background loadout scans while `LootCorpsesCoordinator.IsBotLooting(bot)` is true so Loadout does not equip or swap looted items before drop-off. If the bot is on the [Away Team](away-team.md), inventory-full / nothing-left / outside recall keeps carried items, skips return / suit stow / floor drop-off, and resumes Follow/Hold in place (membership stays). |
| Multiplayer | Server-authoritative (`LootCorpsesClientCommand`, `LootCorpsesSyncActive` in `PluginNetHeader`); range setting synced natively via `ISettingsService` (`SettingSyncMode.ServerAuthority`). |

## Edge Cases & Failure Modes

| Edge case | Handling |
| --- | --- |
| **Bot dies / removed / fired / player takes over mid-mission** | `LootCorpsesVanillaPatches` hooks `Character.Kill`, `Character.Remove`, and `CrewManager.RemoveCharacterInfo`; `LootCorpsesCoordinator` immediately cancels the mission, releases corpse reservations, clears tracked loot IDs, and broadcasts updated active-bot state in MP. Player takeover (`bot.IsPlayer` / `Character.Controlled == bot`) cancels the AI mission cleanly without dropping player-held items. |
| **Round end & multiplayer client disconnect** | On `PluginRoundEndedDelegate`: clear all active missions, corpse reservations, and tracked loot IDs. On `GameClient.Quit`: clear client-side active-bot cache and reset session state (native `SettingsService` handles its own MP setting reset). |
| **Bot ordered while already outside the sub** | `LootCorpsesObjective` resolves `homeSub` via `LoadoutHelpers.GetAllowedSubmarines(bot)` (or `Submarine.MainSub` fallback), skips airlock exit, and swims directly to the nearest eligible corpse if protected; if lacking a suit, `AIObjectiveFindSafety` / `AIObjectiveGoTo` returns for gear first. |
| **No diving suit or oxygen tanks available on sub** | `AIObjectiveGoTo` / `AIObjectiveFindDivingGear` abandons; `LootCorpsesObjective` aborts the mission, speaks a localized unable-to-dive line (`improvedbots.lootcorpses.chat.nodivinggear`), and releases reservations. |
| **Sub moves while bot is outside** | Corpse distance is evaluated dynamically against `homeSub`'s current world-space AABB. Once committed to `GoingToCorpse`, apply a small hysteresis (`+15 m`) before abandoning a target that is actively being approached, so boundary drift does not cause thrashing. |
| **Corpse sinks / drifts out of range / despawns / looted by player** | `GoingToCorpse` polls target validity (`Removed`, `IsInventoryAccessibleTo`, dynamic range + hysteresis, remaining lootable items). If invalid or emptied by a player mid-swim, immediately release reservation and pick the next nearest corpse (or return if none remain). |
| **Unreachable corpse (wreck/cave/stuck)** | If `AIObjectiveGoTo` abandons or a stuck timeout triggers without reaching the corpse, add `corpse.ID` to `_skippedCorpseIds` for the duration of the mission, release reservation, and advance to the next nearest corpse (or return if none remain). |
| **Fallen friendly crew & docked outposts** | Corpses with `TeamID == bot.TeamID` or `CharacterTeamType.FriendlyNPC`, or located inside friendly outposts/stations (`Submarine.Info.IsOutpost`), are skipped so bots never strip dead teammates or loot friendly stations. |
| **Bot ordered with 0 empty slots** | Pre-flight checks if any eligible corpse in range carries items that fit onto existing partial stacks; if none fit, refuses cleanly in chat (`improvedbots.lootcorpses.chat.inventoryfullstart`) without suiting up. |
| **New vanilla order issued mid-mission** | Harmony postfix on `AIObjectiveManager.SetOrder` cancels the active `LootCorpsesObjective` (releasing corpse reservations and loot cleanup protection) so the newly issued vanilla order takes over immediately. |
| **Dead human junk (ID cards, empty tanks, bulky items)** | ID cards, 0% broken/empty items, un-storable `OuterClothes`-only wearables, and `BothHands`-only / `Bag`-only bulky items are skipped without triggering a false inventory-full abort; nested `DrawInventory` items (such as non-empty oxygen tanks) are extracted and looted normally. |
| **Bot wearing PUCS (`DivingGearWearableIndoors`) or Loadout-assigned suit** | `ShouldRemoveDivingSuit` checks `Tags.DivingGearWearableIndoors` and `LoadoutCoordinator.IsWearingLoadoutDivingGear(character)`; if true, skips `StowingDivingSuit` and proceeds directly to `DroppingLoot`. |
| **All diving suit lockers full on return** | `FindSuitableContainer` returns `null` (or `AIObjectiveMoveItem` abandons); bot falls back to `divingSuit.Drop(character)` inside the dry interior hull, calls `ReequipUnequipped()`, and proceeds to `DroppingLoot`. |
| **Sub is flooding / no dry safe hull on return** | `MovingToDryHull` selects the safest reachable hull on `homeSub`. If the best hull still requires diving gear (`NeedsDivingGear`), skip `StowingDivingSuit` so the bot does not suffocate, and still drop tracked loot on the floor once aboard. |
| **Specialized containers (Toolbelt, Cargo Scooter)** | Placement checks `container.CanBeContained(item)` and `Inventory.CanBePutInSlot(item, i)` per slot rather than assuming any empty slot accepts any item; e.g., large items bypass Toolbelts and `CargoScooter` battery slots are excluded. |
| **Monster attack while looting outside** | `AIObjectiveCombat` (`~80–90f`) preempts `LootCorpsesObjective` (`71f`). Once the threat is neutralized, `LootCorpsesObjective` resumes (`GoingToCorpse` or `SelectingCorpse`), and the newly killed monster becomes an eligible corpse within range if it has lootable items. |
| **Multiple bots ordered simultaneously** | `CorpseReservationManager` ensures each bot claims a distinct corpse `Character.ID`; if only one corpse is in range, the second bot sees no unreserved corpses and speaks the no-corpses-in-range chat line. |
| **`OnLootCharacter` talent bonus items** | Calling `character.SelectCharacter(corpse)` on arrival may spawn bonus loot into `corpse.Inventory` via talents. Re-scan `corpse.Inventory` after `SelectCharacter` before checking if the corpse is empty. |
| **Recall command issued mid-mission** | Clicking **`Loot corpses`** again while active (checked state): if outside or heading to a corpse, immediately transitions to `ReturningToSub`; if already inside dropping/stowing, lets suit-stow + floor-drop finish cleanly or cancels if idle. |
| **Sub undocking / shuttle separation** | `homeSub` is validated against `LoadoutHelpers.GetAllowedSubmarines(bot)`. If `homeSub` is no longer valid, fall back to `Submarine.MainSub`; `AIObjectiveReturn` handles returning to the main sub if a shuttle detaches. |

## Architecture

Following the two-layer pattern of [Loadout](loadout.md) and [Auto-build](auto-build.md):
- **`Core/LootCorpses`** contains **pure C# logic with zero Barotrauma or Harmony references**, unit-tested under `Tests/LootCorpses/`.
- **`SharedSource/LootCorpses`** adapts Barotrauma entities, registers the native `ISettingsService` range setting, manages `LootCorpsesObjective` and networking, and applies Harmony patches.
- **`ClientSource/LootCorpses`** registers the **`Loot corpses`** radial command.

### File Layout (Proposed)

| Layer | File | Responsibility |
| --- | --- | --- |
| Core | `SharedSource/Core/LootCorpses/LootCorpsesConfig.cs` | Constants (default `100f` m, min `10f` m, max `300f` m, `DisplayUnitsPerMeter = 100f`), `MetersToDisplayUnits`, and `DistanceToAabb` pure math. |
| Core | `SharedSource/Core/LootCorpses/CorpseTargetSelector.cs` | Pure corpse filtering & nearest-first ranking from `CorpseCandidateSnapshot`s against sub AABB, range, hysteresis, reservations, and skipped IDs. |
| Core | `SharedSource/Core/LootCorpses/LootItemSelector.cs` | Pure 3-tier item priority (partial stack top-off → matching carried prefab → remaining items) and placement planner (existing stack → storage containers → `Any` pockets) with specialized-slot compatibility checks. |
| Core | `SharedSource/Core/LootCorpses/CorpseReservationManager.cs` | TTL-backed reservation table keying corpse `Character.ID` to bot `Character.ID` so concurrent looters split targets. |
| Shared | `SharedSource/LootCorpses/LootCorpsesSettings.cs` | Registers `FloatSetting` (`improvedbots.lootcorpses.range`) on Barotrauma's `ISettingsService` (`Settings → Mod Settings → ImprovedBots`) with server authority & MP sync. |
| Shared | `SharedSource/LootCorpses/LootCorpsesNetworking.cs` | Server-authoritative networking (`LootCorpsesClientCommand`, `LootCorpsesSyncActive`) for issuing/recalling loot orders and syncing active checkmark state to clients. |
| Shared | `SharedSource/LootCorpses/LootCorpsesHelpers.cs` | Barotrauma adapters: sub world AABB extraction, storage container discovery (excluding equipment/battery slots), recursive corpse inventory snapshotting, dry-hull selection, and oxygen/health safety checks. |
| Shared | `SharedSource/LootCorpses/LootCorpsesObjective.cs` | `AIObjective` (`Priority = 71f`, `HighestOrderPriority + 1f`) state machine driving `AIObjectiveGoTo`, corpse looting, `AIObjectiveReturn`, dry-hull move, `AIObjectiveMoveItem` suit stowing, and tracked floor drop. |
| Shared | `SharedSource/LootCorpses/LootCorpsesCoordinator.cs` | Tracks active missions per bot, exposes `IsBotLooting` / `IsTrackedLootItem`, handles command/recall dispatch, and cleans up on death/firing/round end. |
| Shared | `SharedSource/LootCorpses/LootCorpsesVanillaPatches.cs` | Harmony patches: `AIObjectiveFindSafety.GetPriority` outside allowance (when suited + oxygenated), `AIObjectiveCleanupItems.IsValidTarget` loot protection, `AIObjectiveManager.SetOrder` new-order cancellation, and lifecycle hooks (`Character.Kill`, `Character.Remove`, `CrewManager.RemoveCharacterInfo`, `GameClient.Quit`). |
| Client | `ClientSource/LootCorpses/LootCorpsesMenu.cs` | Registers **`Loot corpses`** (`RequiresTargetBot = true`, `RequireHearable = true`, `IsChecked` toggle) in `ExtendedCommandRegistry`. |
| Content | `ContentPackageBuilder/Content/UI/ExtendedCommandIcons.png` | Adds loot-corpses icon in unused tile `(384, 128, 128, 128)`. |
| Content | `ContentPackageBuilder/Content/Texts/*/*ImprovedBots.xml` | All UI labels, settings text, tooltips, and bot chat lines across all 13 official Barotrauma languages. |
| Tests | `Tests/LootCorpses/*Tests.cs` | Unit tests for `LootCorpsesConfig`, `CorpseTargetSelector`, `LootItemSelector`, and `CorpseReservationManager`. |
| Tests | `SharedSource/Testing/Scenarios/LootCorpsesScenarios.cs` | Live in-game `GameTest` scenarios covering end-to-end looting, stacking, backpacks, full-abort, suit stowing, floor dropping, combat resume, multi-bot split, recall, and settings range. |

### Key Core Types (Rough Draft)

```csharp
namespace ImprovedBots.Core.LootCorpses;

public enum LootCorpsesPhase
{
    SelectingCorpse,
    GoingToCorpse,
    LootingCorpse,
    ReturningToSub,
    MovingToDryHull,
    StowingDivingSuit,
    DroppingLoot,
    Completed,
    Aborted
}

public readonly record struct CorpseCandidateSnapshot(
    ushort CharacterId,
    float WorldX,
    float WorldY,
    bool HasLootableItems);

public readonly record struct LootCandidateItem(
    ushort ItemId,
    string PrefabId,
    int Quality,
    float ConditionRatio,
    int MaxStackSize,
    bool CanFitInExistingStack,
    bool MatchesCarriedPrefab,
    bool CanBeStoredInBot);

public readonly record struct BotSlotSnapshot(
    ushort ContainerId,      // 0 = character InvSlotType.Any
    int SlotIndex,
    bool IsStorageContainer, // true = backpack/toolbelt/crate/cargo; false = InvSlotType.Any
    string? ExistingPrefabId,
    int ExistingCount,
    int MaxStackSize,
    int? ExistingQuality,
    float? ExistingConditionRatio);

public readonly record struct LootPlacementPlan(
    ushort ItemId,
    ushort TargetContainerId, // 0 = character InvSlotType.Any
    int TargetSlotIndex,
    bool StacksOntoExisting);
```

### State Machine

```mermaid
stateDiagram-v2
    [*] --> SelectingCorpse : "Pre-flight found corpses"
    SelectingCorpse --> GoingToCorpse : "Nearest unreserved corpse"
    SelectingCorpse --> ReturningToSub : "No more corpses in range"
    GoingToCorpse --> LootingCorpse : "Arrived & SelectCharacter"
    GoingToCorpse --> SelectingCorpse : "Target lost / unreachable"
    GoingToCorpse --> ReturningToSub : "Recalled / low O2 / low HP"
    LootingCorpse --> SelectingCorpse : "Corpse emptied"
    LootingCorpse --> ReturningToSub : "Inventory full / recalled"
    ReturningToSub --> MovingToDryHull : "Aboard homeSub"
    MovingToDryHull --> StowingDivingSuit : "In dry safe hull"
    MovingToDryHull --> DroppingLoot : "No suit to remove"
    StowingDivingSuit --> DroppingLoot : "Suit stowed or dropped"
    DroppingLoot --> Completed : "Tracked loot dropped"
    Completed --> [*]
```

### Cross-Feature Integration Points

- **`Plugin.cs` & `PluginClient.cs`**: Initialize and dispose `LootCorpsesSettings`, `LootCorpsesNetworking`, `LootCorpsesCoordinator` (Shared) and `LootCorpsesMenu` (Client).
- **`PluginNetHeader.cs`**: Add `LootCorpsesClientCommand` and `LootCorpsesSyncActive` to the unified `PluginNetHeader` enum.
- **`LoadoutCoordinator.cs`**: Skip background loadout evaluation while `LootCorpsesCoordinator.IsBotLooting(character)` is `true` so Loadout does not equip or swap looted items before drop-off.
- **`AIObjectiveFindSafety`, `AIObjectiveCleanupItems`, & `AIObjectiveManager`**: Patched in `LootCorpsesVanillaPatches` to allow suited outside looting, prevent cleanup bots from touching tracked `_lootedItemIds` mid-mission, and cancel active loot missions when a new vanilla order is issued via `SetOrder`.

## UI & Localization

### Radial Command (`LootCorpsesMenu`)
- Registered in `ExtendedCommandRegistry` (`Order = 13`, `RequiresTargetBot = true`, `RequireHearable = true`).
- `IsVisible`: `!bot.Removed && !bot.IsDead`.
- `IsChecked`: `LootCorpsesCoordinator.IsBotLooting(bot)` (displays active checkmark; clicking again recalls the bot).
- `GetDynamicDescription`: formats the active configured range from `LootCorpsesSettings.RangeMeters` (e.g., `"Order this bot to go outside and loot corpses within 100 m of the sub."`) or recall text when already active.

### Native Mod Settings (`LootCorpsesSettings`)
- Registered via `PluginServiceProvider.GetService<ISettingsService>()` during plugin initialization:
  - **Label:** `Corpse Loot Range` (`improvedbots.lootcorpses.settings.range`)
  - **Tooltip:** `Maximum distance from the submarine (in meters) that bots will swim to loot corpses.` (`improvedbots.lootcorpses.settings.range.tooltip`)
  - **Control:** `FloatSetting` slider, `10 m` – `300 m`, step `5 m`, default `100 m`, `ServerAuthority` (requires `ManageBotTalents` permission or server owner in MP).
- **Grab Diving Scooter (`improvedbots.lootcorpses.usescooter`):**
  - **Label:** `Grab Diving Scooter` (`improvedbots.lootcorpses.settings.usescooter`)
  - **Tooltip:** `If enabled, bots will grab an available charged diving scooter before swimming out to loot corpses (if they do not already carry one) and return it to its original location when done.` (`improvedbots.lootcorpses.settings.usescooter.tooltip`)
  - **Control:** `BooleanSetting` checkbox, default `true`, `ServerAuthority` (requires `ManageBotTalents` permission or server owner in MP).

### Localization Keys (All 13 Official Barotrauma Languages)

| Key | English Text |
| --- | --- |
| `improvedbots.command.lootcorpses` | `Loot corpses` |
| `improvedbots.command.lootcorpses.description` | `Order this bot to go outside and loot corpses within [range] m of the sub.` |
| `improvedbots.command.lootcorpses.active.description` | `Currently looting corpses. Click to recall this bot back to the sub.` |
| `improvedbots.lootcorpses.settings.range` | `Corpse Loot Range` |
| `improvedbots.lootcorpses.settings.range.tooltip` | `Maximum distance from the submarine (in meters) that bots will swim to loot corpses.` |
| `improvedbots.lootcorpses.settings.usescooter` | `Grab Diving Scooter` |
| `improvedbots.lootcorpses.settings.usescooter.tooltip` | `If enabled, bots will grab an available charged diving scooter before swimming out to loot corpses (if they do not already carry one) and return it to its original location when done.` |
| `improvedbots.lootcorpses.chat.order` | `[bot], go loot those corpses!` |
| `improvedbots.lootcorpses.chat.starting` | `Heading out to loot nearby corpses.` |
| `improvedbots.lootcorpses.chat.startingscooter` | `Heading out to loot nearby corpses, grabbing a scooter.` |
| `improvedbots.lootcorpses.chat.nocorpses` | `No corpses to loot within [range] m of the sub.` |
| `improvedbots.lootcorpses.chat.inventoryfullstart` | `My inventory is full, can't go loot.` |
| `improvedbots.lootcorpses.chat.inventoryfull` | `Inventory full, returning to the sub.` |
| `improvedbots.lootcorpses.chat.done` | `Dropped off loot from outside.` |
| `improvedbots.lootcorpses.chat.nodivinggear` | `Cannot go outside to loot without a diving suit and oxygen.` |
| `improvedbots.lootcorpses.chat.recalled` | `Returning to the sub.` |

## AI Behavior

1. **Command & Pre-flight Check:** When the player triggers **`Loot corpses`** for `bot`, authority checks `LootCorpsesHelpers.HasEligibleCorpsesInRange(bot, rangeDisplayUnits)` (filtering out empty, inaccessible, indoor, friendly-crew/outpost, or already-reserved corpses).
   - If none exist: bot stays aboard and speaks `improvedbots.lootcorpses.chat.nocorpses` with `[range]`.
   - If the bot has 0 empty slots in carried storage containers and `InvSlotType.Any`, check if any eligible corpse in range carries items matching the bot's existing partial stacks; if none fit, stay aboard and speak `improvedbots.lootcorpses.chat.inventoryfullstart`.
   - Otherwise: bot speaks `improvedbots.lootcorpses.chat.starting`, creates/adds `LootCorpsesObjective` (`Priority = 71f`), and enters `GrabbingScooter`.
2. **`GrabbingScooter`:** If `Grab Diving Scooter` is enabled, the bot is inside an allowed sub, and does not already carry a `Tags.Scooter` item, queries `ItemIndex` for accessible charged scooters (`BatteryConditionPercentage > 0`, preferring `>= 20%`, then nearest; skipping non-cargo scooters if `< 2` empty loot slots). Reserves the chosen scooter in `LoadoutCoordinator.Reservations`, records its origin container/hull/position, grabs it via `AIObjectiveGetItem`, then transitions to `SelectingCorpse`.
3. **`SelectingCorpse`:** Evaluates all eligible unreserved corpses within `rangeMeters` of `homeSub`'s current world AABB, picks the nearest to `bot.WorldPosition`, reserves it in `CorpseReservationManager`, and transitions to `GoingToCorpse`. If none remain, transitions to `ReturningToSub` (or `MovingToDryHull` if already inside a dry hull with loot, a removable suit, or a borrowed scooter).
4. **`GoingToCorpse`:** Exits via exterior airlock waypoint, then `OpenWaterNavigator` toward the best open-water/visible limb (`FindBestApproachEntity`). Foreign-sub corpses route to an entry gap/door first. Arrival checks `IsWithinCorpseLootReach` (matching side of hull + center or any non-severed limb within interaction range and line of sight); unreachable/cut-failed/stuck targets are skipped.
   - Monitors oxygen/health safety thresholds, target removal/emptying, and dynamic range + hysteresis.
   - On arrival, calls `bot.SelectCharacter(targetCorpse)` (triggering `OnLootCharacter` talents) and transitions to `LootingCorpse`.
5. **`LootingCorpse`:**
   - Snapshots lootable items on `targetCorpse` (skipping ID cards, 0% broken/empty items, un-storable wearables, and `BothHands`/`Bag`-only bulky items; recursing into un-storable worn/carried containers like diving suits or backpacks) and snapshots the bot's carried storage containers + `InvSlotType.Any` slots.
   - Plans and executes transfers in priority order: **Tier 0** (existing partial stacks) → **Tier 1** (stackable prefabs already carried) → **Tier 2** (other items), placing into **(1) existing partial stacks**, **(2) empty storage container slots**, **(3) empty `Any` slots**.
   - Records every transferred `Item.ID` in `_lootedItemIds`.
   - If any lootable item could not fit due to full inventory/containers, speaks `improvedbots.lootcorpses.chat.inventoryfull`, releases the corpse reservation, and transitions immediately to `ReturningToSub`.
   - Otherwise, once all lootable items on the corpse are taken (or only un-storable wearables remain), releases the corpse reservation and loops back to `SelectingCorpse`.
6. **`ReturningToSub`:** Open-water A* to the home exterior waypoint, then airlock/return objective. Once `bot.Submarine == homeSub` and `bot.CurrentHull != null`, transitions to `MovingToDryHull` / `StowingDivingSuit`.
7. **`MovingToDryHull`:** If the current hull is wet (`IsWetRoom`, `WaterPercentage > 10%`, or `NeedsDivingGear`), picks the nearest dry, safe interior hull on `homeSub` and navigates there via `AIObjectiveGoTo`. Transitions to `StowingDivingSuit`.
8. **`StowingDivingSuit`:** If wearing `Tags.HeavyDivingGear` and not `Tags.DivingGearWearableIndoors` and not Loadout-protected and the hull does not require diving gear, finds a suitable locker via `HumanAIController.FindSuitableContainer` and runs `AIObjectiveMoveItem` (falling back to `divingSuit.Drop(bot)` in the dry hull if lockers are full), then calls `HumanAIController.ReequipUnequipped()`. Transitions to `DroppingLoot`.
9. **`DroppingLoot`:** Sets `KeepDivingGearOn => false`. Right where the bot finished stowing its diving suit (or in the nearest dry, non-airlock interior hull if wearing PUCS / a Loadout suit), iterates `_lootedItemIds`, locates each still-carried item (in `Any` slots or inside carried storage containers), and calls `item.Drop(bot)` on the floor. Speaks `improvedbots.lootcorpses.chat.done`. If carrying a borrowed scooter, transitions to `ReturningScooter`; otherwise completes.
10. **`ReturningScooter`:** Returns the borrowed scooter to its original container (or fallback container in the same hull, or original floor position via `AIObjectiveGoTo` + `Drop`), then clears reservations/tracking and marks `IsCompleted = true`.

## Test Cases

### Unit Tests (`Tests/LootCorpses/`)
- [ ] `LootCorpsesConfigTests`: verifies meter-to-display-unit conversion (`100 m == 10,000`), clamping (`10..300`), and `DistanceToAabb` (inside AABB = `0`, orthogonal/diagonal outside distances).
- [ ] `CorpseTargetSelectorTests`: verifies filtering of out-of-range, empty, friendly-crew/outpost, reserved, and mission-skipped corpses, nearest-first ordering, and boundary hysteresis while `GoingToCorpse`.
- [ ] `LootItemSelectorTests`: verifies 3-tier stacking preference (partial stack top-off > carried stackable prefab > other items), storage-container-first placement before `Any` pockets, partial stack top-off succeeding even when all slots are occupied, pre-flight 0-empty-slot partial-stack check, specialized slot filtering, and skipping ID cards / 0% empty items / `BothHands`-only bulky items / un-storable wearables without triggering a false inventory-full abort.
- [ ] `CorpseReservationManagerTests`: verifies exclusive corpse claims across multiple bots, release on completion/abort, and TTL expiration.
- [ ] `ScooterSelectorTests`: verifies uncharged/reserved scooter filtering, 2-slot pocket check vs cargo scooters, `>= 20%` battery tier preference, nearest distance, and deterministic tie-breakers.

### Live In-Game Scenarios (`LootCorpsesScenarios`)
- [ ] **No corpses in range:** Issuing `Loot corpses` with no outside corpses within range keeps the bot inside without suiting up and produces the localized chat message.
- [ ] **Single & multi-corpse looting:** Spawn 2+ dead creatures outside within range holding items; bot equips diving gear, exits airlock, loots all items from nearest corpse first, then moves to the next, returns, stows diving suit, and drops all loot on the sub floor.
- [ ] **Stackable item preference:** With 1 empty slot left and already carrying a partial stack of e.g. `titaniumaluminiumalloy`, bot loots matching stackables from a corpse onto the existing stack before aborting when space runs out.
- [ ] **Backpack / toolbelt storage:** Bot wearing a `backpack` or `toolbelt` fills container slots with looted items and drops only those newly looted items on return while keeping the backpack and pre-existing gear.
- [ ] **Inventory full pre-flight & mid-mission abort:** Bot ordered with 0 empty slots and no matching partial stacks refuses in chat without leaving the sub; bot with 0 empty slots *with* matching partial stacks goes out to top them off, then aborts and returns; bot filling up mid-corpse aborts and returns immediately.
- [ ] **Diving suit stowing & PUCS/Loadout preservation:** Standard diving suit is stowed in a locker (or dropped in a dry hull if lockers are full) before dropping loot; PUCS (`DivingGearWearableIndoors`) and Loadout-assigned diving suits stay equipped and drop loot in the nearest dry non-airlock hull.
- [ ] **Dead human, friendly crew & outpost filtering:** Bot loots a dead pirate outside, skips an un-storable worn diving suit, ID card, 0% empty tank, and bulky `BothHands`-only crate without false-aborting, and extracts non-empty oxygen tanks inside; fallen friendly crew outside and dead NPCs in docked outposts are ignored.
- [ ] **Standing order override & new-order cancellation:** Issuing `Loot corpses` overrides an active standing order (e.g. Operate Turret / Clean Up); issuing a new vanilla order mid-mission cancels looting cleanly so the new order takes over immediately.
- [ ] **Combat interruption & resume:** Hostile creature attacks the bot outside; `AIObjectiveCombat` takes over, and after killing the attacker, the bot resumes looting.
- [ ] **Multi-bot splitting:** Two bots ordered simultaneously claim separate corpses outside.
- [ ] **Recall & custom range:** Re-clicking `Loot corpses` recalls the bot to the sub; lowering `improvedbots.lootcorpses.range` via `ISettingsService` excludes corpses beyond the new radius.
- [ ] **Lifecycle cleanup:** Killing, firing, or ending the round mid-mission clears reservations and tracked loot cleanly.
- [ ] **Scooter borrow & return (`lootcorpses.scooter_borrow_and_return`):** When `Grab Diving Scooter` is enabled, bot borrows a charged scooter from a cabinet, loots an outside corpse, drops loot on return, and returns the scooter to the same cabinet; when disabled, bot leaves without grabbing it.
- [ ] **Large corpse on sub (`lootcorpses.large_corpse_on_sub`):** Dead `hammerhead` resting on top of the submarine's exterior hull is approached via open-water limbs, looted, and its loot is dropped inside on the sub floor.
- [ ] **Localization:** All keys present and valid across all 13 official Barotrauma languages.
