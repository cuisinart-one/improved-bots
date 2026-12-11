# Loot (`loot`)

Status: **In Progress** — Design settled on 2026-12-09.

**Loot** lets players tag individual items (loose in the world, or inside open containers/corpse inventories) outside the submarine via Barotrauma's contextual radial menu (`Shift + Middle Click`), and assign one or more bots as **Looters** from the extended radial command menu (see [command-menu.md](command-menu.md)). Whole storage containers and corpses cannot be tagged — open them and mark the items inside. Assigned looters display a small crew-list badge next to their vanilla order icons (right-click to unassign), run back and forth gathering tagged loot using all carried storage wearables, `Any` pockets, and both hands (including carrying up to two one-handed bulky items like ammo boxes or one two-handed item like a railgun shell), drop all looted items on the submarine floor without drop-off race conditions, announce in chat when nothing is left to loot, and remain on standby until new items are tagged or unassigned.

## Overview

- **Singleplayer & Multiplayer** — server-authoritative tagged item set, looter roster, and configurable loot range slider (`ISettingsService`, `SettingSyncMode.ServerAuthority`).
- **Contextual Tagging UX (`Shift + Middle Click`):**
  - Works on **loose world items** and **inside open container / corpse inventories** (`Shift + Middle Click` individual items or stacks). Whole cabinets, crates, shelves, ammo racks, and corpses are **not** taggable.
  - Respects radio/voice hearability (`CanCharacterBeHeard()`), showing Barotrauma's standard block icon when out of radio range (same for assigning a Looter via `RequireHearable = true`).
  - Tagged loose world items display a floating world indicator (`CharacterHUD`); tagged items inside inventories display a side icon (`PluginDrawSlotForegroundDelegate`) that can be clicked to untag.
  - Tagging an item in an inventory stack tags/untags the whole stack in that slot.
- **Tagging Eligibility & Item Rules:**
  - Allowed anywhere **off the player's own allowed submarines** (including friendly outposts, wrecks, caves, ruins, enemy submarines, abandoned/hostile outposts, beacon stations, and open water). Docked outposts are not treated as part of the player's allowed sub set.
  - **Items inside open containers:** bots navigate to the parent container, extract **only** the tagged item(s) (regardless of condition, since explicitly tagged), and untag each atomically on pickup. Storage containers themselves are never tagged or carried whole.
  - **Items inside corpse inventories:** open the corpse inventory and tag specific items/stacks; bots approach the corpse and extract only those tagged items (untagging on pickup). Whole corpses cannot be tagged.
  - **Loose non-storage items** (ammo boxes, railgun shells, depth charges, artifacts, weapons, tools, ores, medical items, etc.): bots pick up **that item directly** (always taken regardless of condition since explicitly tagged) and untag it atomically on pickup.
- **Looter Assignment & Reusable Crew-List Badge:**
  - Assigned/unassigned via the **`Loot`** toggle command in Extended Commands (both per-bot and general bot-picker, showing a checkmark and assignment badge).
  - Assigned bots display a small **Loot** badge on their top-left `CrewManager` crew-list row via the shared `CrewListBadgeManager` (extracted from [Away Team](away-team.md) to support multiple side-by-side badges cleanly). **Right-clicking the badge unassigns the bot.**
  - **Per-round assignment** (clears on round end), keyed by `CharacterInfo.GetIdentifierUsingOriginalName()`.
  - **Coexists with vanilla standing orders:** runs at priority `HighestOrderPriority + 1f` (`71f`) while tagged targets exist or returning/dropping off, and returns `0f` when idle so standing orders resume seamlessly. Mutually exclusive with [Loot Corpses](loot-corpses.md). Compatible with [Away Team](away-team.md): an away-team looter keeps carried items and resumes Follow/Hold in place when nothing fits or nothing is left (skips return/drop-off).
- **Inventory, Wearables & Both Hands:**
  - 4-tier placement fill order: **(1) existing partial stacks** → **(2) carried storage wearables** (backpacks, toolbelts, bandoliers, utility vests/uniforms with storage containers, excluding functional weapons/tools/diving gear) → **(3) `InvSlotType.Any` pockets** → **(4) `LeftHand` / `RightHand` last** (carrying up to **2 one-handed** bulky items like two ammo boxes, **1 two-handed** `BothHands` item like a railgun shell/artifact, or regular items in hands when bags and pockets are full).
  - Does **not** borrow a diving scooter (keeping both hands free for carry items). Exterior swimming uses `OpenWaterNavigator` with `allowScooter: false`.
- **Multi-Trip Loop, Suit Handling & Drop-Off:**
  - Distance measured from each target's world position to `homeSub`'s world-space AABB (configured via **Loot Range** slider in **Settings → Mod Settings → ImprovedBots**, default **100 m**, `10–300 m`, step `5 m`).
  - **Between trips:** return to `homeSub` → move to nearest dry safe interior hull → **keep diving suit ON** while dropping all tracked looted items on the floor → confirm drop completion + short settle tick → check oxygen (refill/swap tank on sub if low) → immediately head back out for the next trip.
  - **Final trip (nothing left in range):** move to dry safe hull → stow removable diving suit (preserving PUCS and [Loadout](loadout.md)-assigned suits) → drop final tracked loot on the floor → announce once in chat that nothing is left to loot → stay assigned on standby (re-arming automatically when new items are tagged).
  - **Unassigned mid-mission:** badge removed immediately; bot enters draining mode, aborts seeking further loot, returns to `homeSub`, stows removable diving suit, drops any carried tracked loot on the floor, and resumes normal duties.

## Built-in Game Behavior & Common Code Extractions

### Common Code Shared Across Features

To avoid duplication and drift across [Away Team](away-team.md), [Loot Corpses](loot-corpses.md), and **Loot**, five reusable components are extracted:

| Common Component | Layer & Location | Shared By | Responsibility |
| --- | --- | --- | --- |
| **`CrewListBadgeManager`** | Client (`ClientSource/UI/CrewListBadgeManager.cs`) | Loot | Single Harmony postfix on `CrewManager.AddCharacterToCrewList` hosting an ordered right-anchored horizontal `GUILayoutGroup` inside each crew row's `extraicons` frame. Providers supply `(Sprite, Color, ToolTip, OnSecondaryClicked)` with event-driven `RefreshAll()` / `RefreshCharacter(Character)` and zero per-frame allocations. |
| **`CrewListMissionBadgeManager`** | Client (`ClientSource/UI/CrewListMissionBadgeManager.cs`) | Mine Resources, Loot Corpses, Loot, Gear Up, Auto-build, Away Team | Shared glowing badge in Barotrauma's native `extraicons/objectiveicon` slot for active "bot is busy" / membership work. Providers supply `(Tag, Icon, Color, ToolTip, OnCancel)`; highest-priority active provider wins; left/right-click runs the cancel/recall callback. Shared art: `Content/UI/MissionIcon.png`. |
| **`WorldBounds`** | Core (`SharedSource/Core/Spatial/`) | Loot Corpses, Loot, Mine Resources | Pure 2D sub-border AABB distance math (`DisplayUnitsPerMeter = 100f`, `DistanceSquaredToBounds`, `IsWithinRange`). |
| **`OpenWaterNavigator` / `OutsideNavigationHelpers`** | Shared (`SharedSource/Navigation/`, `SharedSource/Common/`) | Loot, Loot Corpses, Mine Resources, Away Team | Exterior A* swimming around hulls/caves/hazards, plus shared airlock exit/entry/return helpers (`FindNearestExteriorWaypoint`, `FindBestSubEntryTarget`, `TryOpenNearbyExteriorDoor`, `CreateAirlockOrReturnObjective`). |
| **`EntityReservationManager`** | Core (`SharedSource/Core/Common/EntityReservationManager.cs`) | Loot Corpses, Loot | Generic TTL-backed `ushort entityId → (ushort botId, double expiresAt)` reservation table so concurrent bots split targets cleanly. |
| **`LootItemSelector`** | Core (`SharedSource/Core/Looting/LootItemSelector.cs`) | Loot Corpses, Loot | Pure 3-tier stacking & placement planner (`StorageContainer` → `AnyPocket` → optional `LeftHand`/`RightHand`/`BothHands`, plus per-item `AllowZeroCondition` for explicit player tags). |
| **`BotLootAndReturnHelpers`** | Shared (`SharedSource/Common/BotLootAndReturnHelpers.cs`) | Loot Corpses, Loot | Shared Barotrauma adapters: `ResolveHomeSub`, `GetSubWorldBounds`, `IsStorageContainerItem`, `GetBotStorageContainers`, `BuildBotSlotSnapshots` (with optional hand slots), `TryExecuteTransfer` (containers, pockets, single-hand, both-hands), `GetTotalOxygenRatio`, `IsLowOxygenOrHealth`, `HasRemovableDivingSuit`, `ShouldRemoveDivingSuit`, `IsDrySafeHull`, `FindNearestDrySafeInteriorHull`, `IsSafeToStowSuitHull`, and `FindDivingSuitLocker`. |

### Verified Engine Pitfalls & Mitigations

| Pitfall | Root Cause in Barotrauma | Mitigation |
| --- | --- | --- |
| **Drop-off race condition when immediately heading back out** | Calling `item.Drop(character)` and transitioning straight back to `GoingToTarget` on the same frame can collide with vanilla cleanup, Loadout re-equipping, or partially-failed drops from nested wearables/hands, causing the bot to run back out still holding loot or re-targeting dropped items. | Five-layer invariant: (1) atomic untag on pickup for tagged items; (2) hard off-sub invariant rejecting any target on `allowedSubs`; (3) drop verification barrier removing IDs from `_lootedItemIds` **only** after verifying `item.ParentInventory == null` (or no longer owned by the bot); (4) `AIObjectiveCleanupItems` & `LoadoutCoordinator` protection held until drop verification succeeds, then immediately released; (5) brief post-drop settle delay (`0.25 s`) before transitioning back to `SelectingTarget`. |
| **Contextual menu node layout & radio hearability** | `CrewManager.CreateContextualOrderNodes()` lays out vanilla orders on a fixed circumference and disables nodes when out of radio range (`!CanCharacterBeHeard()`). | Harmony postfix on `CreateContextualOrderNodes` injects the **Loot this** / **Don't loot this** node into `commandFrame` and `optionNodes`, disabled with vanilla's block icon when `!CanCharacterBeHeard()`, and recalculates circular `MoveOverTime` offsets evenly for all nodes. |
| **Inventory-slot untagging** | `Inventory.DrawSlot` draws `DeconstructItems` / `OrderedToBeIgnored` side icons via internal `availableContextualOrder`, then invokes `PluginDrawSlotForegroundDelegate`. | Hook `PluginDrawSlotForegroundDelegate` to draw the Loot side icon on tagged items in open inventories and handle left-click on that icon rect to toggle untagging via `LootNetworking`. |
| **`AIObjectiveFindSafety` pulls suited outside looters back inside** | `AIObjectiveFindSafety.GetPriority()` hardcodes allowed outside objectives; custom outside objectives trigger priority `80`. | Harmony postfix on `AIObjectiveFindSafety.GetPriority`: when `character.CurrentHull == null`, `LootCoordinator.IsBotLootingOutside(character)` is `true`, and `(!IsLowInOxygen && IsImmuneToPressure) || HasDivingSuit`, set `__result = 0f`. |
| **Low oxygen on trip #2+ when keeping diving suit on** | Keeping the diving suit equipped between trips saves time, but starting a new outside trip with `< 50%` oxygen causes immediate mid-swim abort. | Before starting a subsequent outbound trip while aboard `homeSub` in a diving suit, check `GetTotalOxygenRatio(bot)`; if `< MinOxygenOutboundRatio` (`0.50`), run `AIObjectiveFindDivingGear` / oxygen-tank swap on the sub before leaving. |
| **Two-handed vs. one-handed carry items** | Ammo boxes (`AllowedSlots = RightHand, LeftHand`) occupy 1 hand each (allowing 2); railgun shells / depth charges / artifacts (`AllowedSlots = BothHands`) require both hands to be empty. | `LootItemSelector` models `LeftHand` and `RightHand` slots explicitly and checks both hands empty before placing a `RequiresBothHands` item; `TryExecuteTransfer` uses `CharacterInventory.TryPutItem(..., allowSwapping: false)` targeting exact hand slots or `BothHands`. |
| **Holding items in hands while filling wearables/pockets** | Filling hands before bags/pockets would leave fewer hands free for bulky items and reduce movement/interaction ergonomics. | Fill order strictly places into **(1) existing partial stacks → (2) carried storage wearables → (3) `Any` pockets → (4) `LeftHand` / `RightHand` last**. |

## Decisions

| Topic | Decision |
| --- | --- |
| Scope & networking | **Singleplayer + Multiplayer**, server-authoritative (`LootClientTagItem`, `LootSyncTaggedItems`, `LootClientToggleLooter`, `LootSyncLooters` in `PluginNetHeader`; full sync on `PluginClientJoinedRoundDelegate`; client reset on `GameClient.Quit`). Tagging and toggling looters require `BotPermissions.CanIssueBotOrder(client)` in MP; range slider requires `BotPermissions.CanManageBots(client)`. |
| Tagging UX | Vanilla contextual radial menu (`Shift + Middle Click` on world items and inside open container inventories) with **Loot this** / **Don't loot this** (respecting radio range via `CanCharacterBeHeard()`), floating world indicator (`CharacterHUD`), and inventory-slot side icon (`PluginDrawSlotForegroundDelegate`, click to untag). Stack-aware in container inventories. |
| Eligible tag locations | Anywhere **off the player's own allowed subs** (`!allowedSubs.Contains(rootSub)`). Includes friendly outposts (docked outposts are excluded from `allowedSubs`), wrecks, caves, ruins, enemy subs, abandoned/hostile outposts, beacon stations, and open water. |
| Item-only tagging semantics | **Only pickable non-storage items can be tagged** (loose in the world or inside open containers/corpse inventories). Whole storage containers and corpses are rejected by `CanTagForLooting` / `CanTagCorpseForLooting`. Opening a container or corpse inventory and tagging individual item(s)/stack(s) loots only those explicitly tagged items (regardless of condition). Tagging a loose non-storage item picks up that item directly and untags atomically on pickup. Stale whole-container/corpse tags from older saves are pruned. |
| Looter assignment & badge | **`Loot`** toggle in Extended Commands (`Order = 15`, `RequiresTargetBot = true`, `RequireHearable = true`, checkmark + assignment badge). Displays a small Loot badge on the top-left crew list via reusable `CrewListBadgeManager`; **right-click unassigns**. While `LootCoordinator.IsBotActivelyLooting`, also shows the shared glowing mission badge (`CrewListMissionBadgeManager` + `MissionIcon.png`); click/right-click unassigns. Per-round roster keyed by `CharacterInfo.GetIdentifierUsingOriginalName()`. |
| Idle standby & chat | After clearing all tagged loot in range and completing drop-off, the bot speaks **once** in chat (`"Nothing left to loot."`), keeps its Looter badge, yields back to normal standing orders (`Priority = 0f`), and automatically re-arms and resumes when new tagged items enter range. No chat spam while idle or when assigned with nothing tagged yet. |
| Unassign mid-mission | Badge disappears immediately; if carrying `_lootedItemIds` or currently outside, bot enters `DrainingOnUnassign` mode, aborts looting, returns to `homeSub`, stows removable diving suit, drops all carried tracked loot on the floor, and resumes normal duties. |
| Range setting | Native Mod Settings `FloatSetting` slider (`improvedbots.loot.range`): **default `100 m`**, range **`10–300 m`**, step **`5 m`**, `ServerAuthority`, measured against `homeSub`'s world AABB. |
| Inventory & hands | Fills partial stacks → carried storage wearables (backpacks, toolbelts, bandoliers, uniform/vest storage) → `Any` pockets → `LeftHand` / `RightHand` last (up to 2 one-handed or 1 two-handed carry item). Does not borrow diving scooters. |
| Multi-trip diving suit handling | Between trips: keep diving suit ON while dropping loot in a dry safe interior hull (refilling oxygen if `< 50%` before heading back out). On final trip or unassign: stow removable diving suit (preserving PUCS and Loadout-assigned suits) before final floor drop. |
| Coexistence & cross-feature | Coexists with vanilla standing orders (`Priority = 71f` while active, `0f` when idle). Mutually exclusive with **Loot Corpses**. Compatible with **Away Team** (keep items + resume Follow/Hold in place when full/done). `AutoBuild` skips actively looting bots; `Loadout` skips background scans while actively looting/carrying loot; `AIObjectiveCleanupItems` ignores tracked `_lootedItemIds` until dropped. |
| Icons | Expand `ContentPackageBuilder/Content/UI/ExtendedCommandIcons.png` from `512×256` to **`512×384`** (preserving rows 0–1) and add row 2 (`y = 256`): `(0, 256, 128, 128)` — **Loot**, `(128, 256, 128, 128)` — **Don't loot**. |

## Edge Cases & Failure Modes

| Edge case | Handling |
| --- | --- |
| **Bot drops loot and immediately heads out for trip #2** | Loose/specific items untagged atomically on pickup; off-sub filter rejects all items on `allowedSubs`; drop barrier confirms `item.ParentInventory == null` (or no longer owned by bot) before removing from `_lootedItemIds`; cleanup & Loadout protection held until drop finishes; `0.25 s` post-drop settle tick before re-selecting targets. |
| **Player tries to tag a whole cabinet/crate/corpse** | `CanTagForLooting` / `CanTagCorpseForLooting` reject it; contextual menu only appears for eligible pickable items. Registry prune drops any stale whole-entity tags. |
| **Player opens container/corpse and tags a specific 0% empty ammo box or fuel rod** | Explicitly tagged non-storage items set `AllowZeroCondition = true`, so they are looted as requested; untagged items left in the container/corpse are ignored. |
| **Tagged item picked up by player, destroyed, or moved onto player sub** | `TaggedLootRegistry` prunes removed/on-sub/player-held items automatically on coordinator ticks and target selection; bot skips invalid target and advances to the next target or returns. |
| **Two bots assigned as Looters** | `EntityReservationManager` reserves loose items and containers exclusively across looters so bots split targets (if only one large container with multiple items remains and no other unreserved target exists, a second bot can assist while per-item transfer verification prevents double-pickups). |
| **Bot fills bags/pockets, still has free hands (or vice versa)** | `LootTargetSelector` checks whether a candidate target contains any item that can fit in the bot's remaining slots (including empty hands for bulky items or remaining pockets for small items). Bot keeps looting until no reachable tagged item can fit anywhere, then returns. |
| **Unreachable item/container (blocked hull, stuck outside)** | `OpenWaterNavigator` returns `Unreachable`, obstacle cuts fail, or stuck/timeout / interior GoTo abandons (`3` attempts) — target ID is added to `_skippedTargetIds` for the current run (cleared when new items are tagged or after a drop-off cycle) so the bot advances to remaining targets instead of looping forever. |
| **Sub moves while bot is outside** | Target range evaluated dynamically against `homeSub`'s current world AABB with `+15 m` hysteresis on the currently approached target. |
| **Low oxygen / low health / monster attack outside** | `AIObjectiveCombat` (`91–100`) preempts `LootObjective` (`71f`); oxygen `< 25%` or health `< 40%` aborts the current trip and transitions to `ReturningToSub`. |
| **Bot dies / removed / fired / player takes over** | Lifecycle hooks (`Character.Kill`, `Character.Remove`, `CrewManager.RemoveCharacterInfo`) immediately remove the bot from the Looter roster, release reservations, clear tracked loot IDs, and broadcast updated roster in MP. Player takeover pauses/cancels the active objective cleanly without dropping player-held items. |
| **Round end / multiplayer client disconnect** | `PluginRoundEndedDelegate` clears `TaggedLootRegistry`, `LootRoster`, reservations, and active objectives. `GameClient.Quit` clears client-synced tagged items and looter roster caches. |
| **Away Team + Looter** | Bot may be both. Active looting preempts Follow/Hold; when nothing fits or nothing is left, keep items, skip return/drop-off, and resume away-team Follow/Hold. Ordering Loot Corpses still cancels Looter cleanly. |

## Architecture

Following the two-layer pattern of [Loadout](loadout.md), [Loot Corpses](loot-corpses.md), and [Away Team](away-team.md):
- **`Core/Spatial`**, **`Core/Common`**, **`Core/Looting`**, **`Core/Loot`** — pure C# logic with zero Barotrauma or Harmony references, unit-tested under `Tests/`.
- **`SharedSource/Common`** & **`SharedSource/Loot`** — Barotrauma adapters, settings, registry, server-authoritative networking, multi-trip `LootObjective`, `LootCoordinator`, and Harmony patches.
- **`ClientSource/UI`** & **`ClientSource/Loot`** — reusable `CrewListBadgeManager`, `LootMenu`, `LootCrewListBadge`, and `LootContextMenuPatch` (contextual radial, world HUD indicator, and inventory side icon).

### State Machine (`LootObjective`)

```mermaid
stateDiagram-v2
    [*] --> Idle : "Assigned as Looter"
    Idle --> SelectingTarget : "Tagged items in range"
    SelectingTarget --> PreparingOxygen : "In suit on sub & O2 < 50%"
    PreparingOxygen --> SelectingTarget : "Oxygen refilled"
    SelectingTarget --> GoingToTarget : "Nearest fitting target reserved"
    SelectingTarget --> ReturningToSub : "No more fitting targets & (outside or has loot)"
    SelectingTarget --> StowingDivingSuit : "Inside sub, no loot, removable suit"
    SelectingTarget --> Idle : "Inside sub, no loot, no removable suit (announce once)"
    GoingToTarget --> LootingTarget : "Arrived within reach"
    GoingToTarget --> SelectingTarget : "Target lost / unreachable"
    GoingToTarget --> ReturningToSub : "Unassigned / low O2 / low HP"
    LootingTarget --> SelectingTarget : "Target emptied & space remains"
    LootingTarget --> ReturningToSub : "Full / no more fit / unassigned"
    ReturningToSub --> MovingToDryHull : "Aboard homeSub"
    MovingToDryHull --> DroppingLoot : "More trips remain (keep suit on)"
    MovingToDryHull --> StowingDivingSuit : "Final trip or unassigned & removable suit"
    MovingToDryHull --> DroppingLoot : "Final trip or unassigned & no removable suit"
    StowingDivingSuit --> DroppingLoot : "Suit stowed or dropped"
    DroppingLoot --> PostDropSettle : "All tracked loot verified dropped"
    PostDropSettle --> SelectingTarget : "More tagged targets remain & still assigned"
    PostDropSettle --> Idle : "Nothing left (announce once)"
    PostDropSettle --> Completed : "DrainingOnUnassign finished"
```

## UI & Localization

### Contextual Item Menu (`LootContextMenuPatch`)
- Injected into `CrewManager.CreateContextualOrderNodes()` when `itemContext != null` and `LootHelpers.CanTagForLooting(itemContext)`:
  - Untags if already tagged (**`Don't loot this`**), else tags (**`Loot this`**).
  - Respects radio hearability (`CanCharacterBeHeard()`); disabled with Barotrauma's standard block icon when no crew member can hear.
- World indicator drawn via `CharacterHUD.Draw` postfix (`LootIcon`, amber-gold tint, distance-faded up to `1000` display units).
- Inventory-slot side icon drawn via `PluginDrawSlotForegroundDelegate` (`LootIcon`, right side of slot, tooltip `"Marked for looting"`, left-click untags).

### Extended Commands & Crew-List Badge (`LootMenu` & `LootCrewListBadge`)
- **`Loot`** radial node (`Order = 15`, `RequiresTargetBot = true`, `RequireHearable = true`, `IsChecked = LootCoordinator.IsLooter(bot)`, `GetAssignmentBadge` showing Loot badge on bot-picker ring).
- Registered with `CrewListBadgeManager` (`Order = 20`, amber-gold `LootIcon`, right-click unassigns).

### Native Mod Settings (`LootSettings`)
- Identifier: `"improvedbots.loot.range"`
- Label: `Loot Range` (`improvedbots.loot.settings.range`)
- Tooltip: `Maximum distance from the submarine (in meters) that looters will travel to gather tagged items.` (`improvedbots.loot.settings.range.tooltip`)
- Control: `FloatSetting` slider, `10 m` – `300 m`, step `5 m`, default `100 m`, `ServerAuthority`.

### Localization Keys (All 13 Official Barotrauma Languages)

| Key | English Text |
| --- | --- |
| `improvedbots.command.loot` | `Loot` |
| `improvedbots.command.loot.description` | `Assign this bot as a looter to gather tagged items within [range] m of the sub.` |
| `improvedbots.command.loot.active.description` | `Assigned as a looter. Click to unassign (will drop off any carried loot first).` |
| `improvedbots.loot.context.tag` | `Loot this` |
| `improvedbots.loot.context.tag.description` | `Mark this item for looters to bring back to the submarine.` |
| `improvedbots.loot.context.untag` | `Don't loot this` |
| `improvedbots.loot.context.untag.description` | `Remove the loot mark from this item.` |
| `improvedbots.loot.tooltip.marked` | `Marked for looting` |
| `improvedbots.loot.badge.tooltip` | `Looter (right-click to unassign)` |
| `improvedbots.loot.settings.range` | `Loot Range` |
| `improvedbots.loot.settings.range.tooltip` | `Maximum distance from the submarine (in meters) that looters will travel to gather tagged items.` |
| `improvedbots.loot.chat.assigned` | `Assigned to looting duty.` |
| `improvedbots.loot.chat.unassigned` | `Finishing loot drop-off, then resuming normal duties.` |
| `improvedbots.loot.chat.nothingleft` | `Nothing left to loot.` |
| `improvedbots.loot.chat.nodivinggear` | `Cannot go outside to loot without a diving suit and oxygen.` |

## Test Cases

### Unit Tests (`Tests/Common/` & `Tests/Loot/`)
- [ ] `EntityReservationManagerTests`: exclusive claim, expiration, release, and bot-scoped release.
- [ ] `LootItemSelectorTests` (shared): 3-tier stacking, wearables → `Any` pockets → `LeftHand`/`RightHand` fill order, 2x one-handed bulky items, 1x `BothHands` item requiring both hands empty, `allowHandSlots: false` preserving `LootCorpses` behavior, and `AllowZeroCondition` allowing explicitly tagged 0% items while skipping untagged 0% container junk.
- [ ] `LootConfigTests`: default `100 m == 10,000` display units, `10–300 m` clamping, and shared `WorldBounds` distance math.
- [ ] `LootRosterTests`: assign, unassign, toggle, clear, and rename-safe string identifier keying.
- [ ] `LootTargetSelectorTests`: off-sub invariant, range + hysteresis, reservations, skipped IDs, nearest-first ordering, and pocket-vs-hand fit filtering.
- [ ] Localization tests: all `improvedbots.loot.*` and `improvedbots.command.loot*` keys present across all 13 official Barotrauma languages.

### Live In-Game Scenarios (`LootScenarios`)
- [ ] **`loot.tag_eligibility_and_untag`:** Verifies on-sub items and whole containers/corpses are rejected; items inside off-sub containers can be tagged/untagged.
- [ ] **`loot.container_and_loose_item_single_trip`:** Tags specific items inside an off-sub crate plus a loose item; verifies only tagged items are brought back, untagged empties/ID cards stay in the crate, and the crate itself is never carried.
- [ ] **`loot.corpse_inventory_extraction`:** Tags an item inside an outside corpse inventory (whole corpse tagging rejected); verifies the looter extracts that item and leaves untagged empties/ID cards on the corpse.
- [ ] **`loot.wearables_pockets_and_both_hands`:** Equips a bot with a backpack/toolbelt and spawns regular items + 2 ammo boxes + a 2-handed railgun shell outside; verifies wearables, pockets, and both hands are filled across trips without race conditions.
- [ ] **`loot.multi_trip_and_nothing_left_chat`:** Spawns more tagged items than a single bot can carry in one trip; verifies the bot runs multiple back-and-forth trips keeping its diving suit on between trips, drops every item cleanly without re-looting or carrying loot back out, stows its suit after the final trip, announces `"Nothing left to loot."`, stays assigned (badge intact), and automatically resumes when a new item is tagged.
- [ ] **`loot.unassign_drops_off_and_resumes`:** Unassigns a looter mid-trip while carrying looted items (via right-click badge / unassign API); verifies the badge disappears immediately, the bot returns to the sub, stows its suit, drops all carried loot on the floor, and resumes normal duties.
- [ ] **`loot.range_slider_filtering`:** Lowers `improvedbots.loot.range` via `LootSettings` so a distant tagged item is out of range, verifies the bot ignores it, then raises range and verifies the bot retrieves it.
- [ ] **`loot.openwater_detour_past_hull`:** Tags loot under the keel midships so a straight line through the sub AABB would clip the hull; verifies the looter retrieves it via `OpenWaterNavigator` detour and returns through the airlock.
- [ ] **`outsidenav.cavewall_detour`:** Synthetic permanent rock slab between airlock exit and tagged loot; looter detours around it and retrieves the item (wall stays intact).
- [ ] **`outsidenav.walled_off_unreachable`:** Tagged loot sealed in a permanent rock box; looter skips as unreachable and returns idle without retrieving it.
- [ ] **`loot.reusable_crew_badges`:** Verifies `CrewListBadgeManager` renders Away Team and Loot badges cleanly without overlap and right-click unassign works on both.
- [ ] **`loot.multi_looter_and_lifecycle`:** Two looters split multiple tagged targets without racing; killing/firing/ending round cleans up roster, reservations, and tagged items cleanly.
