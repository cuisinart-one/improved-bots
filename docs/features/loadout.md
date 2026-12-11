# Bot Loadouts (`loadout`)

Status: **Implemented** — Edge cases settled in a design review on 2026-11-30; Core & build verified (`test.ps1` + `build.ps1 -NoDeploy`), live scenarios ready in `LoadoutScenarios`.

A **loadout** is a named collection of items that a bot tries to gather into its inventory. Bots are assigned one or more loadouts from the radial command menu (see [command-menu.md](command-menu.md)).

## Overview

- Five default loadouts are created on first run: **Engineer, Security Officer, Mechanic, Medic, Captain**. Users can edit, rename, delete and add loadouts.
- A loadout has **dedicated wearable slots** plus a **general item list**:
  - Slots: **Headgear, Outer clothing/armor, Inner clothing, Headset, Backpack/Toolbelt**. There are no handheld slots, and ID cards are never allowed.
  - General items: entries of `(ItemPrefab identifier, count)`, stored in the backpack, toolbelt or pockets. Weapons and tools go here. Vanilla AI moves them to the bot's hands when it needs them.
- A bot may be assigned **multiple loadouts**. The effective loadout is the union of their items. If the same item is listed more than once, the **highest count** wins. For conflicting wearable slots, the **earliest-assigned** loadout wins.
- The bot keeps its loadout topped up. Checks run on the shared [Update Scheduler](scheduler.md).

## Decisions

| Topic | Decision |
| --- | --- |
| Multiplayer | The server is in control. It owns loadouts and assignments, and editing presets or assigning loadouts requires `ClientPermissions.ManageBotTalents` (or server owner). The `Gear up` order remains open to any alive crew member. |
| Storage | Loadout presets live in a global user file in the mod data folder. Assignments are saved with the campaign/save. |
| Unassignment | Collected items are **kept**. Nothing is returned or dropped. The same applies when an entry is removed from an assigned loadout. |
| Pre-owned items | Any matching item the bot already carries **counts** toward the loadout, wherever it came from. This includes items inside containers or tools it carries. |
| Matching | **Exact prefab** matching. |
| Priority | Background fetching is a normal **low-priority objective** that competes through vanilla's priority system. |
| "Gear up" command | A radial command that acts like a **player order**. It overrides idle and low-priority work, but combat and self-preservation still win. It ends when the loadout is complete or nothing more can be found. |
| Search range | **Own sub only**, plus docked shuttles/drones that belong to it. No outposts, wrecks or other subs. There is no distance cap. Nothing runs while the bot is **outside the sub**. |
| Allowed sources | Storage containers, loose items on the floor, racks/holders built for the item, and **chargers/refillers** (battery cells, oxygen tanks). Not allowed: fabricator/deconstructor outputs, bodies, other characters, items loaded in other devices. |
| Access | Vanilla rules apply. Restricted storage is used only if the bot's ID card grants access (`Item.HasAccess`). Containers tagged `DontTakeItemsUnlessEmergency` are never used, and the bot never steals. |
| Item choice | **Highest quality first, then condition/charge, then distance.** The bot will cross the sub for an Excellent item. Broken items and empty items are skipped. |
| Upgrades | If a strictly **higher-quality** match turns up, the bot swaps to it. The old item goes back where the new one came from, and the bot says in chat that it is getting a better item. |
| Depleted consumables | Only **battery cells and oxygen tanks** are swapped. Below a threshold (default 20%), the bot fetches a fuller one and puts the depleted one back at the source (charger/refiller). Other consumables are only fetched when missing. |
| Contents | A tool counts **as-is**, loaded or not. Ammo, cells and tanks are separate entries, and the bot loads them into its tools the way vanilla bots do. |
| Partial fill | The bot takes what is available and marks the entry **partial**. It retries the rest on a backoff (~30 s), or right away when the item index sees a new matching item. An active **Gear up** order stays active through partial fill so the bot resumes as soon as sources appear (backoff is ignored while gearing up). |
| Chat feedback | One short message per scan pass listing everything missing (e.g. "Couldn't find: SMG Magazine x2, Toolbelt"). Each item is reported **once per round** unless the situation changes. |
| Competition | **Reservations**: an item a bot is heading for is reserved, so other bots skip it. First come, first served. Bots never take from each other. |
| Vanilla conflicts | **The loadout wins.** Vanilla is patched so it never cleans up, returns or unequips an item the bot's loadout wants (e.g. a diving suit in the armor slot stays on). Vanilla may still swap gear temporarily in an emergency, and the loadout restores it afterwards. |
| Inventory full | Fetch order is wearable slots first (**backpack/toolbelt first**, since they add space), then general items in list order. To make room, the bot **drops non-loadout items on the floor where it stands**, except items needed by an order it is working on. |
| Lifecycle | Assignments are tied to the crew member (`CharacterInfo`). They **persist across rounds and respawns**, and are removed when the bot is fired or dies permanently. |
| State guards | No scanning or fetching while the bot is unconscious, stunned, ragdolled, handcuffed, player-controlled or outside the sub, or while **enemies are aboard**. "Gear up" ignores the enemies-aboard guard, but the bot still never paths through rooms with enemies or fights its way to an item. |
| Hazards | Items in flooded, burning, high-pressure or unreachable rooms are skipped, as are paths that need diving gear the bot isn't wearing. These count as "not found" and are retried on backoff. |
| Scan interval | Every 2 s, staggered per bot, via the [Update Scheduler](scheduler.md). Assignment changes, loadout edits, round start and inventory changes trigger an immediate check (`Wake`). |

## Default Loadouts

The defaults are **hardcoded** from vanilla PvE starting gear (`Content/Jobs.xml`). "Reset to default" restores them.

They leave out three kinds of vanilla starting gear:
- **ID cards**, which are never allowed in a loadout.
- **Uniforms and the captain's cap**, because each job has 2–3 cosmetic variants and bots already spawn wearing theirs.
- **PvP-only items.**

Items that vanilla loads inside a tool are separate entries.

| Loadout (job) | Headgear | Headset | Backpack/Toolbelt | General items |
| --- | --- | --- | --- | --- |
| Captain (`captain`) | – | `headset` | – | `revolver` ×1, `revolverround` ×6, `captainspipe` ×1, `pipetobacco` ×1 |
| Engineer (`engineer`) | – | `headset` | `toolbelt` | `wrench` ×1, `screwdriver` ×1, `fuelrod` ×1 |
| Mechanic (`mechanic`) | `baseballcap` | `headset` | `toolbelt` | `wrench` ×1, `screwdriver` ×1, `weldingtool` ×1, `weldingfueltank` ×1, `plasmacutter` ×1, `oxygentank` ×1 |
| Medic (`medicaldoctor`) | – | `headset` | – | `syringegun` ×1, `antibleeding1` ×1, `antidama1` ×1 |
| Security Officer (`securityofficer`) | – | `headset` | – | `divingknife` ×1, `handcuffs` ×1, `stunbaton` ×1, `batterycell` ×1 |

Outer and Inner clothing are empty in every default.

## Architecture

| Layer | File (proposed) | Responsibility |
| --- | --- | --- |
| Shared | `SharedSource/Loadout/Loadout.cs` | Model: Id, Name, wearable slots, item entries (`identifier`, `count`), XML (de)serialization. |
| Shared | `SharedSource/Loadout/LoadoutRegistry.cs` | Loads and saves presets, seeds the defaults, CRUD, change events. |
| Shared | `SharedSource/Loadout/LoadoutAssignments.cs` | Maps `CharacterInfo` to an ordered list of loadout ids. Save/load, and resolving the effective loadout (union, highest count, first-assigned slot wins). |
| Shared | `SharedSource/Loadout/LoadoutNetworking.cs` | Messages: sync loadouts to clients, edit loadout, assign/unassign, gear up. |
| Shared | `SharedSource/Loadout/LoadoutPlanner.cs` | Compares inventory with the effective loadout (missing, partial, upgrade and depleted lists), picks sources from the item index, manages reservations and backoff. |
| Shared | `SharedSource/Loadout/LoadoutObjective.cs` | Low-priority background objective, plus the high-priority "Gear up" order. Fetches, equips, swaps and drops items to make room. |
| Shared | `SharedSource/Loadout/LoadoutVanillaPatches.cs` | Harmony patches that stop vanilla cleanup, return and unequip logic from touching items the loadout wants. |
| Client | `ClientSource/Loadout/LoadoutAssignMenu.cs` | Radial "Loadouts" submenu (toggle assignment), plus the "Gear up" command. |
| Client | `ClientSource/Loadout/LoadoutEditor.cs` | `GUIMessageBox` editor: loadout list, name, wearable slots, searchable item picker, counts. |
| Content | `ContentPackageBuilder/Content/Texts/*/*ImprovedBots.xml` | All strings in all 13 official Barotrauma languages, including the bots' chat lines. |

## UI

- **Radial menu:**
  - "Loadouts" (`GetSubCommands`) lists each loadout, with a checkmark if it's assigned, plus "Edit loadouts…".
  - "Gear up" is a separate command. Hovering it on a bot shows the bot's assigned loadout(s) and lists each item it will pick up (with count when > 1) along with the loadout name(s) each item came from (or notes when all loadout items are already carried).
- **Crew-list mission badge:** While `LoadoutCoordinator.IsBotGearingUp` is true, the shared glowing `objectiveicon` badge (`CrewListMissionBadgeManager` + `MissionIcon.png`) appears; click/right-click calls `LoadoutCoordinator.CancelGearUp`.
- **Editor:**
  - **Left:** list of loadouts, with new, duplicate, delete and reset-to-default.
  - **Right:** wearable slot buttons (the picker filters by slot compatibility and excludes ID cards) and a general item list. Each entry has a count input. The "Add item" picker has a search box and an icon grid from `ItemPrefab.Prefabs`.

## AI Behavior

1. **Guards:** skip if any state guard applies (see Decisions).
2. **Resolve** the effective loadout.
3. **Compare** it with the inventory, including nested containers. The result is a list of missing slot items, missing or partial general items, available upgrades, and depleted cells or tanks.
4. **Order:** backpack/toolbelt first, then the other wearables, then general items in list order.
5. **Pick sources** from the item index:
   - Same sub, allowed source type, access OK, not reserved, not in a hazardous room, reachable.
   - Sort by quality, then condition, then distance.
6. **Reserve** the chosen item, fetch it, and equip or stash it. If the inventory is full, drop non-loadout items first.
7. **Swaps:** for upgrades and depleted cells or tanks, put the old item back at the new item's source.
8. **Failures:** mark entries partial or not found, back off, and send a single chat message listing what's missing.

## Test Cases

- [ ] First launch seeds the five default loadouts with the contents in the table above. Edits persist across restarts, and "Reset to default" restores the table.
- [ ] A freshly spawned vanilla bot assigned its matching job loadout fetches nothing. Its starting gear already satisfies the loadout.
- [ ] Assigning one loadout makes the bot collect all available items. Wearables go into the correct slots, backpack first.
- [ ] Two loadouts with conflicting headgear: the first assigned wins. A shared item uses the highest count.
- [ ] Unassigning keeps the collected items.
- [ ] Spawn gear that matches the loadout is counted, and no duplicate is fetched.
- [ ] Partial fill: 2 of 4 magazines are taken, one chat message is sent, and the bot picks up the rest when more appear.
- [ ] Highest quality is chosen even when it's farther away. A better item appearing later triggers a swap with a chat line.
- [ ] A depleted oxygen tank or battery cell is swapped, and the empty one goes back into the refiller/charger.
- [ ] An unprivileged bot (not Captain/Security; never the Controlled character) never takes from the armory. A Security Officer does.
- [ ] Two bots, one helmet: only one goes for it, and there is no tug-of-war.
- [ ] A diving suit in the armor slot is not removed by vanilla tidy-up. After a vanilla emergency swap, the loadout restores it.
- [ ] Inventory full: non-loadout items are dropped where the bot stands, but never a tool it's using for an order.
- [ ] No fetching outside the sub, with enemies aboard (except "Gear up"), or into flooded or burning rooms.
- [ ] "Gear up" overrides idle work but yields to combat and self-preservation.
- [ ] Hovering "Gear up" on a bot lists the missing items it will pick up and the loadout(s) each item came from.
- [ ] Assignments survive save/load and respawn, and are removed when the bot is fired.
- [ ] Multiplayer: a client edit reaches the server and all clients.
- [ ] All strings, including chat lines, are localized in all 13 official Barotrauma languages.
