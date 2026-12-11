# Away Team (`away-team`)

Status: **In Progress** — Adapted for `0.4.x` (no roles; OpenWaterNav follow; mine/loot rejoin in place).

**Away Team** lets the player assign crew members to a single per-round away team from the extended radial command menu (see [command-menu.md](command-menu.md)). The team is for leaving the submarine together — mining, caves, wrecks, outposts. Whenever the player controls an away-team member, every other member follows that character. When the player switches to someone outside the team (or the controlled member dies), remaining members hold where they stood. Combat is pure vanilla follow/hold behavior.

## Overview

- **Singleplayer only** (`GameMain.IsSingleplayer`). Radial entry and Mod Settings are inactive in multiplayer.
- Exactly **one** per-round away team. Any number of player crew members (including the controlled character). Membership is binary: on the team or not — **no roles**.
- **Radial UI:** **`Away team`** one-click toggle (checkmark while a member; click again removes). Separate **`Disband away team`** entry when `≥ 1` member.
- **HUD:** Away-team members show the shared glowing crew-list **mission badge** (`CrewListMissionBadgeManager` / `objectiveicon` slot — same place as Mine / Loot Corpses / active Loot). Click or right-click leaves the team. Active mine/loot badges win over the away-team badge while those missions run.
- **Leader:** `Character.Controlled` iff it is a living away-team member. Otherwise, a living away-team member currently running **Mine resources** leads so the rest of the team follows them (player not controlling anyone on the team). No other persistent leader — switching control re-targets followers silently and always beats miner-lead.
- **Leaderless:** with no controlled member and no active away-team miner, each remaining member holds at an `OrderTarget` anchored to where they stood when leadership was lost.
- **Round-scoped:** joining snapshots the 3-slot `CurrentOrders` list; leaving, disbanding, death, or round end restores it.

## Follow, Hold & Combat

- **Follow / Hold:** vanilla `follow` / `wait` orders (`AIObjectiveGoTo`), including airlock tighten-up. `OrderGiver` may be any character so bots follow whichever member the player controls, or the active away-team miner when nobody on the team is controlled.
- **Miner lead:** ordering Mine resources on an away-team bot while the player is not controlling a team member makes that miner the temporary leader; escorts follow them for the duration of the mission. Jumping control onto any living team member immediately re-targets everyone (including the miner under the mining objective) to that character.
- **Combat:** unchanged vanilla under Follow/Wait — face and shoot from formation; retreat if unarmed; no custom chase, attack-range setting, or guard pass. Security officers escorting a miner fight nearby hostiles with stock AI.
- **Safety / medic:** keep away-team mitigations for interior `FindBestHull` evacuation and medic `RescueAll` priority boost so doctors can heal teammates then resume Follow/Hold.

## Anti-clumping

Vanilla multi-follower `CloseEnoughMultiplier` alone still stacks bots. Away Team adds:

- **Away Team Follow Distance** Mod Setting (`1–10 m`, default `2.5 m`): caps/staggers per-follower `AIObjectiveGoTo.CloseEnough` around that base.
- **Open-water separation:** gentle steering between nearby away-team members while following outside so they do not occupy the same swim point.

## Open-water navigation

Whenever an away-team member is outside (`CurrentHull == null`) and following or holding (and not mid mine/loot mission), movement uses **`OpenWaterNavigator`** + **`OutsideNavigationHelpers`** — the same stack as [Mine Resources](mine-resources.md), [Loot Corpses](loot-corpses.md), and [Loot](loot.md). Follow/hold routes around hulls, caves, hazards, and ice instead of vanilla straight-line swim.

- Interior and airlock exit still use vanilla GoTo / exterior waypoint helpers; hand off to OpenWaterNav the instant the bot is outside.
- Does **not** borrow scooters or cutters for follow. Scooter / plasma breakthrough only if the bot already carries that gear.

## Cross-feature integration

| Feature | Behavior |
| --- | --- |
| **Join** | Cancel active AutoBuild (and one-shot Mine / Loot Corpses if running). Snapshot orders. |
| **While on team** | AutoBuild excludes members from background jobs. No dedicated Away Team loadout or auto Gear up. |
| **Mine resources** | Ordered mine stays on the away team. While mining with no controlled team member, other members **follow the miner**. When inventory is full or nothing is left (or recall while outside), **keep carried items**, skip return / suit stow / floor drop-off, complete the mission, and **resume Follow/Hold in place** (or keep following the controlled member if the player has jumped in). Away Team internal Follow/Hold rewrites do not cancel the mine mission. |
| **Loot corpses** | Same as mine: stay on team; on full / nothing left / outside recall → keep items, skip return path, resume Follow/Hold. |
| **Looter** | Can be both looter and away-team member. While actively looting, LootObjective preempts Follow/Hold. When nothing fits or nothing is left, keep items, skip return/drop-off, yield (`Priority = 0`) so Follow/Hold resumes; wake again if new tagged loot appears. |
| **Manual vanilla order** | Removes the member from the away team so the new order takes effect. |

## Decisions

| Topic | Decision |
| --- | --- |
| Scope | Singleplayer only. |
| Membership | Binary roster keyed by `CharacterInfo.GetIdentifierUsingOriginalName()`. |
| Roles / Security | **None.** Vanilla combat only. |
| Follow spacing | Follow Distance setting + staggered CloseEnough + open-water separation. |
| Open water | `OpenWaterNavigator` for all outside follow/hold. |
| Badge | `CrewListMissionBadgeManager` (shared with mine/loot); cancel = leave team. |
| Mine / loot finish | Keep items; skip return-to-sub; resume Follow/Hold; stay on roster. |
| Miner lead | Uncontrolled active miner is temporary leader; controlled member always wins. |
| Loadout | None — no protected Away Team preset or join-time Gear up. |
| Persistence | Per-round only; clear on round end. |

## Architecture

- **`Core/AwayTeam`** — pure roster + planner (no Barotrauma refs), unit-tested under `Tests/AwayTeam/`.
- **`SharedSource/AwayTeam`** — settings, orders, coordinator, outside-nav adapter, Harmony patches.
- **`ClientSource/AwayTeam`** — radial menu.
- **`ClientSource/UI/CrewListMissionBadges`** — away-team mission-badge provider.

### Key types

```csharp
public enum AwayTeamDirective { None, FollowLeader, HoldPosition }

public readonly record struct AwayTeamMemberSnapshot(
    string Identifier, ushort CharacterId, bool IsAlive, bool IsControlled, bool IsActiveMiner,
    float WorldX, float WorldY, ushort HullId);

public readonly record struct AwayTeamMemberPlan(
    ushort CharacterId, AwayTeamDirective Directive, ushort LeaderId,
    float AnchorX, float AnchorY, ushort AnchorHullId, bool ReanchorHold);
```

### State machine (order layer)

```mermaid
stateDiagram-v2
    [*] --> Holding : Joined_no_member_controlled_no_miner
    [*] --> Following : Joined_another_member_controlled_or_miner
    [*] --> Leader : Joined_while_controlled_or_is_active_miner
    Holding --> Following : Player_controls_another_member_or_miner_starts
    Holding --> Leader : Player_controls_this_member_or_this_member_mines
    Following --> Holding : Switch_to_non_member_and_no_miner_or_leader_dies
    Following --> Following : Switch_to_different_member_or_miner
    Following --> Leader : Player_controls_this_member_or_this_member_mines
    Leader --> Following : Player_controls_another_member
    Leader --> Holding : Player_controls_non_member_and_not_mining
    Holding --> [*] : Leave_disband_manual_order_death_round_end
    Following --> [*] : Leave_disband_manual_order_death_round_end
    Leader --> [*] : Leave_disband_death_round_end
```

## UI & localization

- **`Away team`** (`RequireHearable = false`, `RequiresTargetBot = true`): toggles membership. **`Disband away team`** (`RequiresTargetBot = false`) when team non-empty.
- **Mod Settings:** Away Team Follow Distance only (`improvedbots.awayteam.followdistance`).
- Chat on explicit join / leave / disband only (silent on control switch and follow↔hold).

## Test cases

### Unit
- Roster add/toggle-off/clear; rename-safe keys.
- Planner: follow controlled member; active miner leads when uncontrolled; controlled beats miner; hold on switch-away; single-member hold/control.

### Live (`awayteam.*`)
- `awayteam.toggle_and_disband` — join/leave/disband roster.
- `awayteam.radial_menu_and_badges` — radial join/leave/disband + checked state (CLIENT).
- `awayteam.follow_and_switch_leader` — followers re-target on control switch (CLIENT).
- `awayteam.hold_on_switch_away_and_leader_death` — hold on non-member control; leader death (CLIENT).
- `awayteam.single_member` — hold / clear / re-anchor (CLIENT).
- `awayteam.order_snapshot_and_manual_override` — 3-slot snapshot restore; manual order removes member.
- `awayteam.hazard_flee_and_return` — flee fire then return to hold anchor.
- `awayteam.doctor_heals_member` — medic heals teammate while on team.
- `awayteam.lifecycle_and_round_reset` — fire/remove + `ResetAll`.
- `awayteam.mine_complete_in_place` — mining stays on team; in-place complete helper.
- `awayteam.lootcorpses_stays_member` — loot corpses does not remove from team.
- `awayteam.follow_active_miner` — escorts follow uncontrolled miner; jump-in re-targets to controlled member (CLIENT).
- `awayteam.miner_escort_combat_and_heal` — team exits, mines 3 ores ~10 m outside; handcannon escorts defend the miner from a crawler; medic heals an injured teammate (CLIENT).
