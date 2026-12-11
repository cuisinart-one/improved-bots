# In-Game Testing

Detailed guidance for writing and running in-game tests (`POST /test` via `DebugBridge`). Run them with `mise run game:tests [--name ...] [--prefix ...]` (list with `mise run game:tests:list`); the `debug-bridge` skill documents the long-poll loop and options. See also the `launch` and `screenshot` skills under `.agents/skills/`.

## Scenario setup

- Set `RequiredSub = "Dugong"` (a `SubmarineInfo.Name`) on a `GameTest` when it needs a specific sub. If a different sub (or no round) is loaded, the runner restarts a DevSandbox round with it first (via the vanilla `mainmenu` teardown + `QuickStart`, fixed seed) and waits a few frames. Singleplayer client only; on the server the scenario fails if the sub doesn't match. Scenarios in one run are grouped by sub to minimize restarts; scenarios with no `RequiredSub` run first on whatever is loaded.
- The runner calls `SandboxStabilizer.Stabilize()` before every scenario (cheats on, main sub godmode, walls repaired, hulls drained)
- Spawn scenario items inside an accessible `ItemContainer` (and spawn temp bots at that container) rather than loose on the floor, avoiding sub-drift, hatches, and vanilla `AIObjectiveCleanupItems`.
- Check both `Inventory.CanProbablyBePut(prefab)` and `EmptySlotCount >= needed` when picking a container; `securesteelcabinet` reports empty `mobilecontainer` slots even when main slots are full.
- Spawn world items sub-relative (`Hull.FindHull(pos)?.Submarine`) and wait until temp bots have non-null `Submarine` and `CurrentHull` before evaluating AI.
- Use `ctx.SpawnCrewBot(...)` for temporary crew bots so they spawn with an `idcard` in their Card slot (required by `Door.HasAccess` for `doorwbuttons`) and zero `WaitTimer`, with automatic cleanup.

## AI behavior pitfalls

- Don't test protected tools in hands during `AIObjectiveIdle` (vanilla `UnequipUnnecessaryItems` drops/unequips them); put them in pockets with a matching active order (e.g. `fixleaks` for `weldingtool`).
- Fill inventories with non-stackable items (e.g. `wrench`) when testing inventory-full drop logic.

## Outside navigation (`outsidenav.*`)

- Synthetic cave/ice geometry is spawned into `Level.Loaded.ExtraWalls` (`LevelWall` for permanent rock, `DestructibleLevelWall` for ice). Always `Dispose` + remove from `ExtraWalls` in `ctx.OnCleanup`.
- Ice walls mirror vanilla `Level.CreateIceChunk`: local (relative) vertices, then set `Body.Position` (sim units) and `Cell.Translation` (display units); keep `BodyType.Static` so slabs don't drift.
- Prefer Mine Resources for ice breakthrough (cutter borrow already proven); Loot for pure detours / unreachable sealed targets (`allowScooter: false`, no cutter).
- Run with `mise run game:tests --prefix outsidenav.`.

## Cleanup & diagnostics

- Prefer `ctx.SpawnCrewBot(...)` / `ctx.SpawnItem(...)` so removal is registered automatically; otherwise always register `ctx.OnCleanup(...)` for temp bots, items, presets, and assignments.
- Temp crew bots are removed from `CrewManager` (including the crew list) and despawned via `Entity.Spawner` at scenario end; the runner flushes the spawn/remove queue so they are gone before the next scenario.
- Inspect `ModData\ImprovedBots\test_run.log` for live failure traces.
