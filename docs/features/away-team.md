# Away Team (`away-team`)

Status: **Implemented** — Design settled on 2026-12-08; unit & 13-language localization tests (`102/102`), Client/Server builds, radial submenu & crew-list badge visual check, and all `10/10` live `awayteam.*` scenarios on `Dugong` verified passing.

**Away Team** lets the player assign one or more crew members to a single per-round "away team" from the extended radial command menu (see [command-menu.md](command-menu.md)). The away team is built for leaving the submarine together — mining, cave exploration, wreck salvage, outpost invasion, etc. Whenever the player controls an away-team member, every other away-team member follows that character. When the player switches to someone outside the team (or the controlled member dies), the remaining members hold position where they stood. Members have one of two roles: **Security** (actively engages nearby enemies within a configurable attack range, then returns to following/holding) or **Support** (vanilla behavior: fights back from its follow/hold position and flees hazards per vanilla rules).

## Overview

- **Singleplayer only** (`GameMain.IsSingleplayer` / `!GameMain.IsMultiplayer`). The radial entry and Mod Settings control are hidden/inactive in multiplayer.
- Exactly **one** per-round away team exists. It may contain any number of player crew members (including a single member, or the currently controlled character).
- **Roles:**
  - **Security** — actively chases and engages enemies within **Away Team Security Attack Range** (default **15 m**, configurable `5–50 m` in **Settings → Mod Settings → ImprovedBots**), proactively defends the leader and teammates when attacked or approached, and returns to following/holding once threats are eliminated or move beyond the attack range.
  - **Support** — pure vanilla follow/hold combat and safety: shoots back from its follow/hold position, retreats if unarmed, and flees hazards on friendly subs/outposts before returning to its hold point once safe.
- **Radial UI:** **`Away team`** submenu in Extended Commands (`RequireHearable = false`) containing **`Security`**, **`Support`**, and (when `≥ 1` member is assigned) **`Disband away team`**.
  - The **`Away team`** submenu node icon dynamically reflects the target crew member's current state (not on team / Security / Support).
  - Clicking the other role switches roles in 1 click; clicking the currently checked role removes the crew member from the away team.
- **HUD & crew-picker indicators:** Away-team members display a small **Security / Support role badge** on their top-left crew-list row and on the general command menu's crew-picker ring.
- **Leader resolution:** the leader is `Character.Controlled` **iff** it is a living away-team member. There is no persistent leader — switching control between away-team members silently and instantly re-targets all followers.
  - Example: team = {Bot 1, Bot 2, Bot 3}, player controls Bot 3 → Bot 1 and Bot 2 follow Bot 3. Player switches to Bot 2 → Bot 1 and Bot 3 follow Bot 2.
- **Leaderless (player controls a non-member, or the controlled member dies):** each remaining member holds position anchored (`OrderTarget`) to where that member stood when leadership was lost. Threats are handled by vanilla combat/safety objectives, which preempt the hold order and hand control back to it once safe so the member walks/swims back to its anchor.
- **Single-member team:** the member holds position unless controlled by the player.
- **Round-scoped & order-preserving:** joining snapshots the crew member's full 3-slot `CurrentOrders` list; leaving, disbanding, death, or round end restores that snapshot cleanly.

## Built-in Game Behavior Assessment

### Follow & Hold Orders

- **Follow (`AIObjectiveManager.CreateObjective`, `"follow"` case, `AIObjectiveManager.cs:500`):** `new AIObjectiveGoTo(order.OrderGiver, ...) { repeat: true, IsFollowOrder = true, AllowGoingOutside = true, IgnoreIfTargetDead = true, Mimic = IsOnPlayerTeam, ExtraDistanceOutsideSub = 100, ExtraDistanceWhileSwimming = 100 }`. `CloseEnoughMultiplier` scales automatically with the number of bots following the same target (up to `4×`) and drops to `minDistance` when crossing an airlock boundary, so a multi-bot away team spreads out naturally and tightens up through airlocks. `OrderGiver` may be any `Character`, allowing bots to follow whichever bot the player currently controls.
- **Anchored Hold (`"wait"` case, `AIObjectiveManager.cs:515` + `OrderTarget`):** `new AIObjectiveGoTo(order.TargetSpatialEntity ?? character, ...) { repeat: true, IsWaitOrder = true, AllowGoingOutside = true, CloseEnough = 100 }`. Passing `new OrderTarget(bot.WorldPosition, bot.CurrentHull)` as `targetSpatialEntity` anchors the hold pointboth in open water (`Hull == null`, world coordinates) and inside moving submarines (`Hull != null`, sub-relative coordinates via `OrderTarget.WorldPosition`), so members return to their hold spot after chasing enemies or fleeing a hazardous hull.

### Vanilla Combat Behavior

Every combat trigger adds an `AIObjectiveCombat` (`Priority = 91–100`), outranking all orders (`≤ 70`) and `FindSafety` (`≤ 90`).

| Trigger | Where it runs | Range / condition | Mode chosen |
| --- | --- | --- | --- |
| `SpotEnemies` (`HumanAIController.cs:616`, every ~0.2 s) | Outside the sub, or inside a non-friendly sub (hostile outpost, wreck, enemy sub) (`:413`) | Same sub (or both outside), `≤ 8 m` outside / `10 m` inside, `70°` head cone, line of sight | `Offensive` if `ShouldActOffensivelyAgainstTarget` (weak target & `> 50%` vitality, `FightIntruders`, or `ForceOffensiveCombatBehavior`), else `Defensive` |
| `ReportProblems` (`:1137`, every `1 s`) | Inside any hull | Enemy in a visible hull on the player team's sub (`AIObjectiveFightIntruders.IsValidTarget`) | Same as above |
| `OnAttacked` → `RespondToAttack` (`:1480+`) | Anywhere (AI `Update` only — **does not run on `Character.Controlled`**) | Non-friendly attacker | Outside: `Defensive` vs. monsters / `Retreat` vs. attackers in a sub; inside: `Offensive` if `ForceOffensiveCombatBehavior` or `FightIntruders`, else `Defensive` |
| `InformOtherNPCs` (`:1615`) | Inside a sub connected to the attacker's sub | Witnessing or within report range | `DetermineCombatMode` for witness; non-witnesses with orders ignore it |

- **Behavior under `follow` / `wait` orders (`AIObjectiveCombat.Move`, `:395–518`):**
  - `Mode == Retreat` (unarmed, both hands disabled, or attacked from an unconnected sub): **retreats** for all bots.
  - Otherwise, player-team bots under an `AIObjectiveGoTo` order **do not chase** (except `wait` + melee weapon within `CloseDistance`): they keep executing `gotoObjective.ForceAct(deltaTime)` while facing and shooting the enemy.
- **Weapon/ammo seeking (`AIObjectiveCombat.TryArm`, `:538–542`):** disabled whenever `CurrentOrder is AIObjectiveGoTo`. Away-team members fight strictly with carried weapons and ammo (managed beforehand via [Loadout](loadout.md)) and retreat if unarmed.
- **Job defaults:** Captain and Security Officer jobs have an autonomous `fightintruders` objective in vanilla `Jobs.xml`, so even in the **Support** role their combat mode resolves to `Offensive` (no cooldown timer, though they still do not chase under Follow/Wait orders). All other jobs resolve to `Defensive`. This vanilla distinction is preserved.

### Vanilla Safety Behavior (Fleeing)

- **Outside (`AIObjectiveFindSafety.cs:53–69`):** any `CurrentOrder is AIObjectiveGoTo` counts as a legitimate outside objective, keeping `FindSafety = 0` while protected (`(!IsLowInOxygen && IsImmuneToPressure) || HasDivingSuit`). Losing protection raises `FindSafety` to `EmergencyObjectivePriority - 10` (`80`), pulling the bot to safety.
- **Inside, suffocation / missing diving gear (`:72–93`):** `MaxObjectivePriority` (`100`) overrides every order.
- **Inside, `follow` order (`:94–98`):** `FindSafety = 0` (followers stay with the leader through fire/enemies unless suffocating).
- **Inside a hostile sub/outpost/wreck, `follow` or `wait` (`:99–105`):** `FindSafety = 0` unless diving gear is needed.
- **Inside a friendly sub/outpost, `wait`:** normal hull-safety fleeing (fire, water, enemies, dangerous items). Once the hull recovers or the hazard is cleared, `FindSafety` drops to `0` and the anchored `wait` order walks the bot back to its hold spot.

### Verified Engine Pitfalls & Mitigations

| Pitfall | Root Cause in Barotrauma | Mitigation |
| --- | --- | --- |
| **Security won't chase under `follow`/`wait`** | `AIObjectiveCombat.Move` (`:401–428`) forces player-team bots with an `AIObjectiveGoTo` order to keep following/holding instead of calling `Engage`. | Harmony prefix on `AIObjectiveCombat.Move`: if the bot is an away-team **Security** member, `Mode != Retreat`, and `Enemy` is within `AttackRange` of the member's anchor (leader position when following, `OrderTarget.WorldPosition` when holding), invoke private `Engage(deltaTime)` via cached `AccessTools` delegate and skip original. Beyond `AttackRange`, fall through to vanilla follow/hold-and-shoot. |
| **Player-team `Offensive` combat never cools down** | `AllowCoolDown` is `false` when `initialMode == Offensive`, and the `20 m` escape check is skipped for `IsOnPlayerTeam` (`:267`). | Movement is bounded immediately by the `AttackRange` check in `Move`. Additionally, the `1 s` guard pass abandons a Security member's `AIObjectiveCombat` if its target has remained beyond `1.5 × AttackRange` from the anchor for `5 s`, so the bot cleanly lowers its weapon and returns to normal movement. |
| **Followers don't notice the controlled leader being attacked** | `HumanAIController.Update` does not run on `Character.Controlled`, so `RespondToAttack` / `InformOtherNPCs` never fire when the player is hit, and `InformOtherNPCs` never runs outside subs. | Throttled (`1.0 s`) **Security guard pass** in `AwayTeamCoordinator`: checks if the leader or any team member was recently attacked (tracked via a lightweight `Character.OnAttacked` subscription recording `(attackerId, timestamp)` for away-team members) or if an active hostile is within `AttackRange` of the leader (with line of sight / same hull or both outside), and calls `AddCombatObjective(Offensive, enemy)` on idle Security members within `AttackRange` of their anchor. |
| **Non-security jobs default to `Defensive` combat mode** | `ShouldActOffensivelyAgainstTarget` / `DetermineCombatMode` return `Defensive` without `FightIntruders` or `ForceOffensiveCombatBehavior`. | Set `Character.ForceOffensiveCombatBehavior = true` for **Security** members (recording the prior boolean value per bot) and restore it on role switch to Support, leave, death, removal, or round end. |
| **`SetOrder` pushes a 3rd standing order off the stack** | `CharacterInfo.MaxCurrentOrders == 3`; adding a new priority-3 order decrements existing priorities and drops any order reaching `0` (`Character.cs:4567–4576`), and `OrderCategory.Movement` auto-dismisses any existing Movement order (`:4493–4510`). | Snapshot the member's full `CurrentOrders` list (cloned `Order` entries + manual priorities) before issuing the first away-team order. On leave/disband/death/round end, suppress manual-order detection, clear current orders, and replay the snapshot in priority order (`speak: false`, `force: true`). |
| **No `Character.Controlled` changed event** | `Character.Controlled` is a client-side static property without an event (`BarotraumaClient/.../Character.cs:52`). | Poll `Character.Controlled` in O(1) inside `awayteam.tick` (`0.25 s`, `TaskScope.InRound`) and issue orders only when directives change. |
| **Stale order on newly controlled leader** | Taking control of member B leaves B's old `follow(A)` or `wait` order in `CurrentOrders`. | When a member becomes leader, dismiss its away-team order (preserving its pre-join order snapshot) so no stale order icon or objective lingers while player-controlled. |
| **Right-clicking the order icon in the crew list** | Crew-list order icons call `SetCharacterOrder(character, order.GetDismissal())` on right-click (`CrewManager.cs:1041–1048`). | Treated identically to any manual vanilla order issued by the player: removes that bot from the away team and restores any remaining non-dismissed prior orders. |
| **`Gear up` priority vs. away-team `Follow`/`Wait`** | `LoadoutObjective` in `IsGearUp` mode runs at `LowestOrderPriority` (`60`), whereas `CurrentOrder` (`Follow`/`Wait` at manual priority 3) runs up to `HighestOrderPriority` (`70`). | When `AwayTeamCoordinator.IsMember(character)` and `IsGearUp` is active while on an allowed sub, elevate `LoadoutObjective` priority to `HighestOrderPriority + 1f` (`71f`, matching `LootCorpsesObjective`) until `Gear up` finishes, then automatically drop back so `Follow`/`Wait` resumes. |
| **Interior `FindBestHull` zeroes hull safety for player crew** | `AIObjectiveFindSafety.Act` (`:241`) passes `allowChangingSubmarine: character.TeamID != CharacterTeamType.FriendlyNPC` (`true` for `Team1`), while `FindBestHull` (`:508`) gates interior pathing on `if (!allowChangingSubmarine && !potentialHull.OutpostModuleTags.Contains(Tags.Airlock))`, setting `hullSafety = 0` for every interior hull when `allowChangingSubmarine` is `true`. | Harmony prefix on `AIObjectiveFindSafety.FindBestHull`: for away-team bots currently inside a submarine hull (`CurrentHull != null && Submarine != null`), force `allowChangingSubmarine = false` so `FindBestHull` evaluates adjacent safe hulls on the current sub and evacuates cross-hull properly. |
| **Autonomous `RescueAll` capped below `Follow`/`Wait` orders** | `AIObjectiveLoop<T>.GetPriority` (`:178`) caps non-order objectives at `LowestOrderPriority - 1` (`59`) unless `Targets.Contains(character)`, so a doctor following or holding (`Priority = 70`) never heals injured teammates. | Harmony postfix on `AIObjectiveLoop<Character>.GetPriority`: when an away-team medic (`IsMedic`) has an away-team teammate in `AIObjectiveRescueAll.Targets`, elevate priority into `71–90` (`HighestOrderPriority + 1` to `EmergencyObjectivePriority`) so the doctor treats the teammate and then resumes `Follow`/`Wait`. |

## Decisions

| Topic | Decision |
| --- | --- |
| Scope | Singleplayer only (`!GameMain.IsMultiplayer`). Radial command, crew-list badges, and coordinator are inactive in multiplayer. |
| Team cardinality & eligibility | Single per-round away team. Eligible targets: living, non-removed player crew (`CrewManager.GetCharacters()`, `bot.TeamID == CharacterTeamType.Team1` and not temporary escorted friendly NPCs), including `Character.Controlled`. Keyed by `CharacterInfo.GetIdentifierUsingOriginalName()`. |
| Roles | **`Security`** and **`Support`**. Support = pure vanilla follow/hold combat and safety (preserving Captain/Security-job vanilla `Offensive` mode). Security = `ForceOffensiveCombatBehavior = true` + `AIObjectiveCombat.Move` `Engage` override within `AttackRange` + `1 s` guard pass. |
| Settings menu (attack range) | Registered on Barotrauma's native `ISettingsService` (**Settings → Mod Settings → ImprovedBots**) using `FloatSetting` (`UseSlider = true`). Identifier: `"improvedbots.awayteam.attackrange"`, `DefaultValue = 15f`, `Range = (5f, 50f)`, `StepValue = 1f` (or `5f`), `LabelFunc = x => $"{MathF.Round(x)} m"`. (`1 m = 100` display units → default `1500` display units.) |
| Weapon & ammo seeking | Keep vanilla rule: neither Security nor Support leaves formation to seek weapons or ammo from lockers during combat (`TryArm` unchanged). Armed beforehand via Loadout; unarmed bots retreat per vanilla. |
| Follow spacing | Keep vanilla `follow` spacing (`CloseEnough = 80–100`, `ExtraDistanceOutsideSub = 100`, `ExtraDistanceWhileSwimming = 100`, automatic multi-follower `CloseEnoughMultiplier` up to `4×`, tight airlock crossing). |
| Hold anchor & hazard fleeing | When leaderless, each member receives a vanilla `wait` order targeting `new OrderTarget(member.WorldPosition, member.CurrentHull)` — holding where each member stood when leadership was lost. Keep vanilla `FindSafety` rules: outside and in hostile subs/outposts/wrecks, members hold ground unless needing oxygen/suit; on friendly subs/outposts, holding members flee fire/flooding/enemies and walk back to their anchor once safe. |
| Radial UI | **`Away team`** submenu (`Order = 14`, `RequireHearable = false`, `RequiresTargetBot = true`) with dynamic icon (`GetDynamicIcon`: default away-team icon when not a member, Security icon when Security, Support icon when Support). Subcommands:<br>1. **`Security`** (`Order = 1`, `IsChecked = role == Security`) — assigns Security, switches from Support, or removes if already Security.<br>2. **`Support`** (`Order = 2`, `IsChecked = role == Support`) — assigns Support, switches from Security, or removes if already Support.<br>3. **`Disband away team`** (`Order = 3`, `RequiresTargetBot = false`, visible when team count `≥ 1`) — removes all members and restores their prior orders. |
| HUD & crew-picker badges | Small role icon badge (Security shield/crosshair or Support icon) rendered on away-team members' rows in the top-left `CrewManager` crew list (visible on the controlled leader as well as followers) and on the general radial menu's bot-assignment ring. |
| Chat feedback | Speak localized chat lines **only** on explicit join (`Security` / `Support`), role switch, leave, or disband. Switching controlled characters or transitioning between follow and hold is completely silent (`speak: false`). |
| Prior orders | Snapshot full 3-slot `CurrentOrders` on join (before applying away-team order). Restore snapshot on leave, disband, member death, or round end. |
| Manual vanilla orders | Issuing any manual vanilla order (including right-click dismissal in the crew list) to an away-team member removes that member from the away team (ignoring orders issued internally by `AwayTeamOrders`) so the new order takes effect immediately. |
| Cross-feature integration | • **On join:** cancel active `LootCorpses` mission (`Recall`/abort) and detach/cancel active `AutoBuild` job for that bot.<br>• **While on away team:** `AutoBuildCoordinator` excludes away-team members from background fabrication jobs; Loadout's passive item-retention protection stays active; background Loadout pickups run only when idle on an allowed sub, and explicit **`Gear up`** runs at priority `71f` while on an allowed sub so the player can gear up the team before departing, then resumes Follow/Hold.<br>• **Ordering `Loot corpses`** on an away-team member removes that bot from the away team so the loot mission takes over cleanly. |
| Persistence & lifecycle | **Per-round only** (no campaign save/load persistence). On `PluginRoundEndedDelegate`, restore prior orders (or clear away-team orders) and reset the roster so campaign saves never capture temporary away-team `Follow`/`Wait` orders. On `Character.Kill`, `Character.Remove`, or `CrewManager.RemoveCharacterInfo`, auto-remove the member, restore `ForceOffensiveCombatBehavior`, and (on death) restore prior order snapshot in case of mid-round revival. |
| Icons | Expand `ContentPackageBuilder/Content/UI/ExtendedCommandIcons.png` from `512×256` to **`512×384`** (preserving all 8 existing tiles) and add:<br>• `(0, 256, 128, 128)` — Away team (default / unassigned)<br>• `(128, 256, 128, 128)` — Away team: Security<br>• `(256, 256, 128, 128)` — Away team: Support<br>• `(384, 256, 128, 128)` — Disband away team |
| Performance | `awayteam.tick` scheduled every `0.25 s` via `UpdateScheduler` (`TaskScope.InRound`); Security guard pass throttled to `1.0 s` and skipped entirely when `0` Security members exist. `AIObjectiveCombat.Move` prefix does an O(1) `HashSet<ushort>` lookup on Security character IDs — zero allocations, zero LINQ on hot paths. |

## Edge Cases & Failure Modes

| Edge case | Handling |
| --- | --- |
| **Player switches from member A to member B** | B's away-team order is dismissed; A and all other living members receive `follow(B)` (`speak: false`, `force: true`). |
| **Player switches to a non-member** | Every living member (including the former leader) receives an anchored `wait` order at its own current `(WorldPosition, CurrentHull)`. |
| **Controlled leader dies** | `Character.Kill` removes the leader from the roster (restoring its prior orders/flags); next tick (or immediate callback) transitions all remaining members to anchored `wait` at their current positions. |
| **Non-leader member dies / removed / fired** | Immediately removed from roster, `ForceOffensiveCombatBehavior` restored, attack-tracking state cleared, and (on death) prior orders restored so mid-round revival starts clean. |
| **Crew member renamed mid-round** | Roster keyed by `CharacterInfo.GetIdentifierUsingOriginalName()`, surviving renames seamlessly. |
| **Single-member away team** | Holds at its anchor while not controlled; when controlled by the player, its away-team order is cleared and it acts as leader with 0 followers; switching away re-anchors hold at its new position. |
| **Adding `Character.Controlled` to the away team** | Allowed in singleplayer. Immediately becomes the active leader; any existing holding members switch to `follow(Character.Controlled)` on the spot. |
| **Controlled leader attacked while Security members follow** | `OnAttacked` records `(attacker, time)` on the leader; the `1 s` guard pass spots the attacker within `AttackRange` and dispatches idle Security members with `AddCombatObjective(Offensive, attacker)`. Support members react only per vanilla (if hit or spotting the enemy themselves). |
| **Enemy flees beyond `AttackRange`** | `AIObjectiveCombat.Move` prefix sees `distSq > attackRangeSq` from the member's anchor and falls back to vanilla follow/hold movement; if still beyond `1.5 × AttackRange` after `5 s`, the guard pass abandons the stale combat objective. |
| **Member unarmed or hands disabled** | `Mode == Retreat`; prefix checks `Mode != Retreat` and lets vanilla retreat run unimpeded for both Security and Support. |
| **Holding member on a friendly sub in fire / flooding / monster breach** | Vanilla `FindSafety` preempts `wait` and moves the bot to a safe hull; once hull safety recovers, `FindSafety` drops to `0` and the `OrderTarget` anchor brings the bot back. |
| **Leader exits airlock while follower lacks a diving suit** | Vanilla `follow` (`AllowGoingOutside = true`) triggers `AIObjectiveFindDivingGear`. If no diving gear exists on the sub, vanilla aborts going outside and keeps the follower aboard safely. |
| **Leaving the sub / caves / wrecks / hostile outposts / undocked shuttles** | Away-team membership and orders are intentionally **not** sub-bound and remain active everywhere. `OrderTarget` handles both hull-relative and open-water world coordinates. |
| **`Gear up` ordered on an away-team member before departure** | `LoadoutObjective` runs at `71f` while on an allowed sub, gathers the assigned loadout, and completes — without removing the bot from the away team — after which `Follow`/`Wait` resumes automatically. |
| **`Loot corpses` or manual vanilla order issued to a member** | Member is removed from the away team (restoring `ForceOffensiveCombatBehavior` and discarding the away-team order) so the newly requested order runs without conflict. |
| **Round end / campaign save** | `PluginRoundEndedDelegate` (and pre-save safeguard if save runs mid-round) restores all members' snapshotted orders before serialization or clears the team on round end so temporary away-team orders never leak into the next round. |
| **Multiplayer session** | `AwayTeamMenu` `IsVisible` returns `false`, crew-list badge hook no-ops, and `AwayTeamCoordinator` does not run. |

## Architecture

Following the two-layer pattern of [Loadout](loadout.md), [Auto-build](auto-build.md), and [Loot Corpses](loot-corpses.md):
- **`Core/AwayTeam`** — **pure C# logic with zero Barotrauma or Harmony references**, unit-tested under `Tests/AwayTeam/`.
- **`SharedSource/AwayTeam`** — Barotrauma adapters: settings, coordinator, order snapshotting/issuing, combat & lifecycle Harmony patches, and Security guard pass.
- **`ClientSource/AwayTeam`** — radial submenu, dynamic icons, crew-list & crew-picker role badges, and `Character.Controlled` bridge.

### File Layout

| Layer | File | Responsibility |
| --- | --- | --- |
| Core | `SharedSource/Core/AwayTeam/AwayTeamConfig.cs` | Pure constants (`DefaultAttackRangeMeters = 15f`, `MinAttackRangeMeters = 5f`, `MaxAttackRangeMeters = 50f`, `TickIntervalSeconds = 0.25f`, `GuardIntervalSeconds = 1.0f`, `RecentAttackWindowSeconds = 4.0f`, `DisengageMultiplier = 1.5f`, `DisengageTimeoutSeconds = 5.0f`) and unit conversion math. |
| Core | `SharedSource/Core/AwayTeam/AwayTeamRoster.cs` | Pure `identifier → AwayTeamRole` roster with `ToggleOrSetRole`, `Remove`, `Clear`, `TryGetRole`, and count queries. |
| Core | `SharedSource/Core/AwayTeam/AwayTeamPlanner.cs` | Pure planner: given member snapshots, controlled character ID, and previous member directives/anchors → resolves `LeaderId` and per-member `AwayTeamMemberPlan` (preserving hold anchors across ticks while holding, and capturing fresh anchors on transition into `HoldPosition`). |
| Core | `SharedSource/Core/AwayTeam/AwayTeamLeash.cs` | Pure 2D distance checks (`IsWithinAttackRange`, `ShouldAbandonStaleTarget`) for anchor-to-enemy leash evaluation. |
| Shared | `SharedSource/AwayTeam/AwayTeamSettings.cs` | Registers `FloatSetting` sliders (`improvedbots.awayteam.attackrange`, `5–50 m`, default `15 m`; and `improvedbots.awayteam.followdistance`, `1–10 m`, default `2.5 m`) on `ISettingsService` + test override helpers. |
| Shared | `SharedSource/AwayTeam/AwayTeamOrders.cs` | Snapshots & restores 3-slot `CharacterInfo.CurrentOrders`, issues `follow` and `OrderTarget`-anchored `wait` orders (`speak: false`, `force: true`), and suppresses re-entrant `SetOrder` detection via an `IsIssuingInternalOrder` guard. |
| Shared | `SharedSource/AwayTeam/AwayTeamCoordinator.cs` | Owns `AwayTeamRoster` and O(1) active caches (`MemberIds`, `SecurityIds`, `AnchorsByBotId`), runs `awayteam.tick` (`0.25 s`) and the `1.0 s` Security guard pass, manages `ForceOffensiveCombatBehavior` restoration and `OnAttacked` tracking, cancels conflicting tasks on join, and cleans up on death/removal/round end. |
| Shared | `SharedSource/AwayTeam/AwayTeamVanillaPatches.cs` | Harmony patches: `AIObjectiveCombat.Move` prefix (Security `Engage` within attack range), `AIObjectiveFindSafety.FindBestHull` prefix (interior cross-hull hazard evacuation), `AIObjectiveLoop<Character>.GetPriority` postfix (away-team medic rescue priority), `AIObjectiveGoTo.CloseEnough` postfix (caps & staggers away-team follow distance per follower slot around `FollowDistance`), `AIObjectiveGoTo.Act` postfix (gentle open-water separation steering between nearby away-team members), `Character.SetOrder` manual-order removal hook, and lifecycle hooks (`Character.Kill`, `Character.Remove`, `CrewManager.RemoveCharacterInfo`). |
| Shared | `SharedSource/Commands/ExtendedCommand.cs` | Adds optional `CheckedIcon` (`ExtendedCommandIcon?`), `GetDynamicIcon` (`Func<Character?, Character?, ExtendedCommandIcon?>?`), and the 4 away-team `ExtendedCommandDefaults` icons. |
| Client | `ClientSource/Commands/ExtendedCommandMenuPatch.cs` | Resolves `GetDynamicIcon` / `CheckedIcon` when building command nodes and renders role badge overlays on bot-assignment nodes when applicable. |
| Client | `ClientSource/AwayTeam/AwayTeamMenu.cs` | Registers **`Away team`** submenu (`Security`, `Support`, `Disband away team`) in `ExtendedCommandRegistry`. |
| Client | `ClientSource/AwayTeam/AwayTeamCrewListHud.cs` | Lightweight client UI helper / patch on `CrewManager` crew-list character entries maintaining the small Security / Support role badge next to away-team crew rows. |
| Content | `ContentPackageBuilder/Content/UI/ExtendedCommandIcons.png` | Expanded `512×384` atlas adding Away team, Security, Support, and Disband tiles on row 2 (`y = 256`). |
| Content | `ContentPackageBuilder/Content/Texts/*/*ImprovedBots.xml` | Localized menu labels, tooltips, Mod Settings strings, and chat lines across all 13 official Barotrauma languages. |
| Tests | `Tests/AwayTeam/*Tests.cs` | Unit tests for `AwayTeamConfig`, `AwayTeamRoster`, `AwayTeamPlanner`, and `AwayTeamLeash`. |
| Tests | `SharedSource/Testing/Scenarios/AwayTeamScenarios.cs` | Live in-game `GameTest` scenarios (`awayteam.*`). |

### Key Core Types

```csharp
namespace ImprovedBots.Core.AwayTeam;

public enum AwayTeamRole
{
    Support,
    Security,
}

public enum AwayTeamRoleAction
{
    Added,
    SwitchedRole,
    Removed,
}

public enum AwayTeamDirective
{
    None,          // Not on team, dead, or currently player-controlled leader
    FollowLeader,  // Follow LeaderId; leash anchor = leader's live position
    HoldPosition,  // Wait at (AnchorX, AnchorY, AnchorHullId)
}

public readonly record struct AwayTeamMemberSnapshot(
    string Identifier,
    ushort CharacterId,
    AwayTeamRole Role,
    bool IsAlive,
    bool IsControlled,
    float WorldX,
    float WorldY,
    ushort HullId); // 0 when outside (CurrentHull == null)

public readonly record struct AwayTeamMemberPlan(
    ushort CharacterId,
    AwayTeamRole Role,
    AwayTeamDirective Directive,
    ushort LeaderId,
    float AnchorX,
    float AnchorY,
    ushort AnchorHullId,
    bool ReanchorHold);
```

### State Machine (Per Member — Order Layer)

Vanilla `AIObjectiveCombat` (`91–100`) and `AIObjectiveFindSafety` (`80–100`) layer above these states automatically without changing the member's away-team state.

```mermaid
stateDiagram-v2
    [*] --> Holding : "Joined (no member controlled)"
    [*] --> Following : "Joined (another member controlled)"
    [*] --> Leader : "Joined while controlled"
    Holding --> Following : "Player controls another member"
    Holding --> Leader : "Player controls this member"
    Following --> Holding : "Player switches to non-member / leader dies (anchor captured)"
    Following --> Following : "Player switches to a different member (re-target follow)"
    Following --> Leader : "Player controls this member"
    Leader --> Following : "Player controls another member"
    Leader --> Holding : "Player controls non-member (anchor captured)"
    Holding --> [*] : "Leave / disband / manual order / death / round end"
    Following --> [*] : "Leave / disband / manual order / death / round end"
    Leader --> [*] : "Leave / disband / death / round end"
```

### Combat Layering

```mermaid
flowchart TD
    A["Threat detected (vanilla spot / attacked / 1s Security guard pass)"] --> B["Vanilla AIObjectiveCombat (prio 91-100) preempts Follow/Wait"]
    B --> C{"Mode == Retreat?"}
    C -- "Yes (unarmed / hands disabled)" --> R["Vanilla retreat (both roles)"]
    C -- No --> D{"Role == Security AND enemy within AttackRange of anchor?"}
    D -- Yes --> E["Move prefix calls Engage: chase & attack"]
    D -- No --> F["Vanilla order combat: keep following/holding, face & shoot"]
    E --> G["Enemy eliminated or beyond AttackRange"]
    F --> G
    G --> H["Follow leader or return to Hold anchor"]
```

### Cross-Feature Integration Points

- **`Plugin.cs` & `PluginClient.cs`**: Initialize and dispose `AwayTeamSettings`, `AwayTeamCoordinator` (Shared), `AwayTeamMenu`, and `AwayTeamCrewListHud` (Client).
- **`ExtendedCommand.cs` & `ExtendedCommandMenuPatch.cs`**: Support `GetDynamicIcon` and `CheckedIcon` on radial nodes, plus optional badge overlay on bot-assignment nodes.
- **`AutoBuildCoordinator.cs`**: Skip bots where `AwayTeamCoordinator.IsMember(bot)` when selecting idle bots for fabrication jobs, and cancel/detach any active job when a bot joins the away team.
- **`LoadoutObjective.cs` & `LoadoutCoordinator.cs`**: Keep passive item-retention active; skip pickups when the away-team member is outside (`ShouldSkipBot`); while aboard an allowed sub, allow both explicit `IsGearUp` and background loadout scans to run at priority `71f` so away-team members automatically gear up / restock aboard the sub and then resume `Follow`/`Wait`.
- **Protected `Away Team` Loadout (`DefaultLoadouts.AwayTeamLoadoutId = "awayteam"`):** Seeded automatically in `LoadoutRegistry`, cannot be deleted (or renamed in `LoadoutEditor`), and hidden from manual toggling in the `Loadouts` radial submenu. Joining the away team assigns `"awayteam"` at index `0` (winning wearable slot conflicts over regular loadouts) and automatically triggers `Gear up` aboard the sub; leaving, disbanding, firing, death, or round end unassigns `"awayteam"` while preserving regular loadouts.
- **`LootCorpsesCoordinator.cs`**: Cancel active `LootCorpsesObjective` if the bot joins the away team; conversely, starting `Loot corpses` on an away-team member removes that bot from the away team.

## UI & Localization

### Radial Submenu (`AwayTeamMenu`)
- **`Away team`** parent submenu node (`Order = 14`, `RequireHearable = false`, `RequiresTargetBot = true`):
  - `IsVisible`: `GameMain.IsSingleplayer && !bot.Removed && !bot.IsDead && IsPlayerCrew(bot)`.
  - `GetDynamicIcon`: returns `AwayTeamSecurityIcon` if assigned as Security, `AwayTeamSupportIcon` if assigned as Support, else `AwayTeamIcon`.
  - `CheckedColor` / node tint: `Color.LightGreen` when `AwayTeamCoordinator.IsMember(bot)`, else `ExtendedCommandDefaults.MenuColor`.
- **Subcommands:**
  1. **`Security`** (`Icon = AwayTeamSecurityIcon`, `IsChecked = role == Security`)
  2. **`Support`** (`Icon = AwayTeamSupportIcon`, `IsChecked = role == Support`)
  3. **`Disband away team`** (`Icon = AwayTeamDisbandIcon`, `RequiresTargetBot = false`, visible when `AwayTeamCoordinator.MemberCount > 0`)

### Native Mod Settings (`AwayTeamSettings`)
- Registered via `PluginServiceProvider.GetService<ISettingsService>()`:
  - **Label:** `Away Team Security Attack Range` (`improvedbots.awayteam.settings.attackrange`)
  - **Tooltip:** `Maximum distance (in meters) from the leader or hold position that away team Security members will chase enemies.` (`improvedbots.awayteam.settings.attackrange.tooltip`)
  - **Control:** `FloatSetting` slider, `5 m` – `50 m`, step `1 m`, default `15 m`.
  - **Label:** `Away Team Follow Distance` (`improvedbots.awayteam.settings.followdistance`)
  - **Tooltip:** `Maximum distance (in meters) that away team members stay behind the leader while following.` (`improvedbots.awayteam.settings.followdistance.tooltip`)
  - **Control:** `FloatSetting` slider, `1 m` – `10 m`, step `0.5 m`, default `2.5 m`.

### Localization Keys (All 13 Official Barotrauma Languages)

| Key | English Text |
| --- | --- |
| `improvedbots.command.awayteam` | `Away team` |
| `improvedbots.command.awayteam.description` | `Assign this crew member to the away team. Members follow whichever away team member you control and hold position otherwise.` |
| `improvedbots.command.awayteam.status.description` | `Currently on the away team ([role]). Open to switch role, remove, or disband.` |
| `improvedbots.command.awayteam.security` | `Security` |
| `improvedbots.command.awayteam.security.description` | `Assign to the away team as Security. Actively engages enemies within [range] m of the leader or hold position.` |
| `improvedbots.command.awayteam.security.active.description` | `Currently assigned as away team Security. Click to remove from the away team.` |
| `improvedbots.command.awayteam.support` | `Support` |
| `improvedbots.command.awayteam.support.description` | `Assign to the away team as Support. Follows or holds position and fights back defensively when threatened.` |
| `improvedbots.command.awayteam.support.active.description` | `Currently assigned as away team Support. Click to remove from the away team.` |
| `improvedbots.command.awayteam.disband` | `Disband away team` |
| `improvedbots.command.awayteam.disband.description` | `Remove all crew members ([count]) from the away team and restore their previous orders.` |
| `improvedbots.awayteam.badge.tooltip` | `Away team: [role]` |
| `improvedbots.awayteam.settings.attackrange` | `Away Team Security Attack Range` |
| `improvedbots.awayteam.settings.attackrange.tooltip` | `Maximum distance (in meters) from the leader or hold position that away team Security members will chase enemies.` |
| `improvedbots.awayteam.chat.joinedsecurity` | `Joining the away team as security.` |
| `improvedbots.awayteam.chat.joinedsupport` | `Joining the away team.` |
| `improvedbots.awayteam.chat.switchedsecurity` | `Switching to away team security.` |
| `improvedbots.awayteam.chat.switchedsupport` | `Switching to away team support.` |
| `improvedbots.awayteam.chat.left` | `Leaving the away team.` |
| `improvedbots.awayteam.chat.disbanded` | `Away team disbanded.` |

## AI Behavior

1. **Join / Role Switch / Leave / Disband:**
   - **Join:** Cancel active `LootCorpses` / `AutoBuild` jobs on the character, snapshot its 3-slot `CurrentOrders`, add `(identifier, role)` to `AwayTeamRoster`, cache `ForceOffensiveCombatBehavior` and set `true` if `Security`, attach `OnAttacked` listener, speak join chat line, and trigger an immediate re-plan.
   - **Role Switch:** Update role in `AwayTeamRoster`, set/restore `ForceOffensiveCombatBehavior`, speak role-switch chat line, update caches/HUD badge.
   - **Leave / Disband:** Remove from `AwayTeamRoster` and caches, detach `OnAttacked` listener, restore `ForceOffensiveCombatBehavior`, restore snapshotted `CurrentOrders` (`speak: false`, `force: true`), and speak leave/disband chat line.
2. **Coordinator Tick (`awayteam.tick`, every `0.25 s`):**
   - No-op if `!GameMain.IsSingleplayer` or `AwayTeamRoster.Count == 0`.
   - Gather `AwayTeamMemberSnapshot`s for living crew members matching the roster and identify `Character.Controlled?.ID`.
   - `AwayTeamPlanner.Plan(...)` resolves:
     - **Leader** (`Character.Controlled` if living member): `Directive = None` (dismiss any active away-team order on the leader without touching its pre-join order snapshot).
     - **Followers** (when a leader exists): `Directive = FollowLeader` targeting `Leader`.
     - **Holders** (when no leader exists): `Directive = HoldPosition`. On the transition tick into `HoldPosition`, capture `(WorldPosition, CurrentHull)` as the member's hold anchor and construct `OrderTarget`; on subsequent holding ticks, keep the existing `OrderTarget`.
   - Apply orders via `AwayTeamOrders` **only** for members whose `(Directive, LeaderId, ReanchorHold)` changed since last tick.
3. **Security Guard Pass (every `1.0 s` when `SecurityIds.Count > 0`):**
   - Prune expired `OnAttacked` records older than `4.0 s`.
   - For each living non-controlled Security member:
     - If currently in `AIObjectiveCombat`: check distance from its anchor (leader position if following, hold `OrderTarget.WorldPosition` if holding) to `combat.Enemy`. If beyond `1.5 × AttackRange` continuously for `5.0 s`, set `combat.Abandon = true`.
     - If not in `AIObjectiveCombat`: look for the closest valid hostile enemy within `AttackRange` of the anchor that either (a) attacked the leader or any away-team member within the last `4.0 s`, or (b) is in the same/linked visible hull or has line of sight to the leader or Security member. If found, call `hai.AddCombatObjective(AIObjectiveCombat.CombatMode.Offensive, enemy)`.
4. **Combat Movement (`AIObjectiveCombat.Move` Prefix):**
   - Fast check: `if (!AwayTeamCoordinator.IsSecurityBot(character.ID)) return true;`
   - If `Mode == CombatMode.Retreat` or `Enemy == null`: `return true;` (let vanilla retreat run).
   - Look up the bot's live anchor (`leader.WorldPosition` if following, `anchorTarget.WorldPosition` if holding). If `Vector2.DistanceSquared(anchor, Enemy.WorldPosition) <= attackRangeSq`, call `Engage(deltaTime)` and `return false;`.
   - Otherwise `return true;` so vanilla's follow/hold-and-shoot logic brings the Security member back within leash range while still firing if able.

## Test Cases

### Unit Tests (`Tests/AwayTeam/`)
- [x] `AwayTeamConfigTests`: verifies default `15 m == 1500` display units and `5–50 m` clamping.
- [x] `AwayTeamRosterTests`: add as `Security`/`Support`, 1-click role switch, re-click active role removes, `Clear` disbands all, and rename-safe string identifier keying.
- [x] `AwayTeamPlannerTests`:
  - Team of 3 with member C controlled → C gets `None` (leader), A & B get `FollowLeader(C)`.
  - Control switches C → B → B gets `None`, A & C get `FollowLeader(B)`.
  - Control switches to non-member D → A, B, C transition to `HoldPosition` with `ReanchorHold = true` at each member's own position; next tick keeps `ReanchorHold = false` and preserves anchors.
  - Controlled leader dies/removed → remaining members transition to `HoldPosition` at their own positions.
  - Single-member team holds when uncontrolled, `None` when controlled, re-anchors at new position when uncontrolled again.
- [x] `AwayTeamLeashTests`: verifies `IsWithinAttackRange` for follow (moving leader anchor) and hold (fixed anchor), boundary conditions, and `1.5 ×` stale-combat disengage timeout math.

### Live In-Game Scenarios (`AwayTeamScenarios`)
- [x] **`awayteam.radial_menu_and_badges`:** Verifies `Away team` submenu (`Security`, `Support`, `Disband away team`), dynamic parent icon swap, role switching, toggle-off on re-click, general-menu bot picker, and crew-list role badges.
- [x] **`awayteam.follow_and_switch_leader`:** Assigns bots 1, 2, 3; controls bot 3 and verifies 1 & 2 follow 3; switches control to bot 2 and verifies 1 & 3 re-target to follow 2 without chat spam.
- [x] **`awayteam.hold_on_switch_away_and_leader_death`:** Moves team away from spawn, switches control to non-member bot 4, verifies 1–3 receive anchored `wait` orders at their respective positions; repeats by killing the controlled leader and verifies remaining members hold and dead leader is auto-removed from the team.
- [x] **`awayteam.single_member`:** Assigns 1 bot; verifies it holds position while uncontrolled, clears order when controlled, and holds at its new position when switching off.
- [x] **`awayteam.order_snapshot_and_manual_override`:** Gives a bot 3 stacked vanilla orders, adds to away team, removes/disbands, and asserts all 3 original orders and priorities are restored; also verifies issuing a manual vanilla order removes the bot from the away team.
- [x] **`awayteam.support_vs_security_combat`:** Spawns a hostile within `12 m`: verifies armed **Support** holds its anchor and shoots without chasing, unarmed **Support** retreats, and **Security** actively chases (`Engage`), kills the hostile, and returns to its anchor/leader.
- [x] **`awayteam.security_attack_range_and_guard`:** Lowers `AwayTeamSettings` attack range (e.g. `8 m`), verifies Security does not chase an enemy at `14 m`, then raises range to `20 m` and verifies Security engages; also verifies Security engages an attacker hitting the player-controlled leader.
- [x] **`awayteam.hazard_flee_and_return`:** Starts a fire / breach in a friendly hull where a Support member is holding; verifies vanilla `FindSafety` evacuates the bot and, once extinguished, the bot walks back to its hold anchor.
- [x] **`awayteam.doctor_heals_member`:** Assigns a `medicaldoctor` bot to the away team following an injured teammate; verifies the doctor pauses `Follow` to heal the teammate and resumes `Follow` afterward.
- [x] **`awayteam.away_team_loadout`:** Verifies the protected `awayteam` loadout cannot be deleted, is auto-assigned at index `0` and geared up when a bot joins the away team, and is dropped on leave while preserving regular loadouts.
- [x] **`awayteam.away_team_loadout_dynamic`:** Assigns two bots to the away team first, then adds a diving scooter and oxygen tank to the `awayteam` loadout (`LoadoutRegistry.Upsert`); verifies both bots dynamically gear up both items aboard the sub.
- [x] **`awayteam.gearup_failure_does_not_block_follow`:** Fills a bot's inventory with protected items so `Gear up` cannot store the loadout item; verifies `LoadoutObjective` backs off instead of looping and resumes `Follow`.
- [x] **`awayteam.auto_gearup_when_entering_sub`:** Assigns a bot to the away team while outside the sub, then teleports it inside; verifies it automatically gears up its Away Team loadout once aboard the sub.
- [x] **`awayteam.outside_airlock_and_gearup`:** Orders `Gear up` on an away-team member aboard the sub (verifies it gears up while staying on the team), then walks the controlled leader out the airlock and verifies suited followers exit and hold outside when switching control away.
- [x] **`awayteam.lifecycle_and_round_reset`:** Verifies firing/removing a bot and ending the round clears the away team, restores `ForceOffensiveCombatBehavior`, and leaves no temporary away-team orders.
- [x] **Localization:** Verifies all `improvedbots.command.awayteam.*` and `improvedbots.awayteam.*` keys exist across all 13 official Barotrauma languages.
