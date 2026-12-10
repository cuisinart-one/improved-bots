# ImprovedBots Development Workflow

`ImprovedBots` is a pure C# Barotrauma plugin built on the `BaseBaroPlugin` architecture for extending Barotrauma's AI.

## Repository & Reference Paths
- **Solution:** `WindowsSolution.sln` (`SharedProject`, `ClientProject`, `ServerProject`, `ContentPackageBuilder`, `PluginToolbox`)
- **Build Config:** `BuildData.props` (`ModName`, `UsePublicizedAssemblies`) and `UserBuildData.props` (`ModDeployDir`)
- **Reference Codebases:** `..\Barotrauma` (Barotrauma source), `..\LuaCsForBarotraumaPlugin` (LuaCs plugin reference)

## Build & Workflow
- **Dev Setup:** `pwsh -NoProfile -ExecutionPolicy Bypass -File Scripts/setup.ps1` (also works with `powershell` 5.1) or `mise run setup` (checks WinGet, Git, `mise`, PowerShell 7+, .NET SDK/Runtime >= 8.0, Windows Build >= 19041, and `UserBuildData.props`; supports `--check` / `-CheckOnly` and `--yes` / `-Yes` to install missing tools via `winget`).
- **Dev Setup:** `pwsh -NoProfile -ExecutionPolicy Bypass -File Scripts/setup.ps1` (also works with `powershell` 5.1) or `mise run setup` (checks WinGet, Git, `mise`, PowerShell 7+, .NET SDK/Runtime >= 8.0, Windows Build >= 19041, and `UserBuildData.props`; supports `--check` / `-CheckOnly` and `--yes` / `-Yes` to install missing tools via `winget`).
- **Build:** `pwsh -NoProfile -ExecutionPolicy Bypass -File build.ps1 [-StopGame] [-NoDeploy]` (`-StopGame` closes `Barotrauma.exe` before deploying to `LocalMods`; `-NoDeploy` compile-checks to `bin\TempDeploy` while the game is running).
- **Localization:** All user-facing text must be localized via Barotrauma `<infotexts>` XML files under `ContentPackageBuilder\Content\Texts\` for all 13 official Barotrauma languages (`English`, `BrazilianPortuguese`, `CastilianSpanish`, `French`, `German`, `Japanese`, `Korean`, `LatinamericanSpanish`, `Polish`, `Russian`, `SimplifiedChinese`, `TraditionalChinese`, `Turkish`), registered in `ContentPackageBuilder\filelist.xml` and retrieved through `Localization` / `TextManager`.
- **Performance (Hot Paths):** Never allocate, clone presets, run LINQ, or scan `Item.ItemList` / full inventories inside per-frame update loops or Harmony patches on frequently queried AI/inventory getters (`KeepDivingGearOn`, `AllowAutomaticItemUnequipping`, `IsValidTarget`, etc.). Schedule periodic work through `UpdateScheduler` (with per-character staggering), query `ItemIndex`, and use O(1) per-bot caches invalidated on state/inventory changes.
- **In-Game Prerequisites:** `LuaCsForBarotrauma` enabled with **Enable CSharp** on, **ImprovedBots** enabled in **Settings -> Mods**, and **Pause on Focus Lost** unchecked.

## Lifecycle & Edge Cases
All features must explicitly handle these runtime transitions:
- **Death, revive & entity removal:** Immediately release reservations, caches, and active objectives on `Character.Kill` / `Character.Remove`; resume cleanly on revive or respawn.
- **Crew firing & renames:** Clear live bot state immediately on `CrewManager.RemoveCharacterInfo` (before the bot despawns next round), broadcast removals in multiplayer, and key per-crew data by `CharacterInfo.GetIdentifierUsingOriginalName()`.
- **Leaving the sub / undocking / player takeover:** Clear sub-bound tasks and temporary orders when a bot exits its allowed sub(s) (open water, outposts, wrecks, undocked shuttles) or becomes player-controlled. Watch out for early-return guards (e.g. `ShouldSkipBot` on brief stun/ragdoll/player-control) that leave `allowedSubs` empty (`Count == 0`)—do not treat an empty `allowedSubs` as "off-sub" and clear active flags like `IsGearUp`.
- **Round transitions & campaign saves:** Persist via `PluginCampaignSaveDelegate` / `PluginCampaignLoadDelegate`, prune permanently dead or removed crew, and close open modal UIs on `PluginRoundEndedDelegate`.
- **Multiplayer disconnect & reconnect:** Re-sync full state on `PluginClientJoinedRoundDelegate`; on client disconnect (`GameClient.Quit`), close modals, clear server-synced session state, and reload local presets from disk so singleplayer data is never overwritten.

## In-Game Testing

Features are verified in a running game through `DebugBridge` (`POST /test`) on a `DevSandbox` sub (auto-stabilized before each scenario). Tests must clean up everything they spawn via `ctx.OnCleanup(...)`. Wait until `SpawnCrewBot` bots have non-null `Submarine` and `CurrentHull` before triggering AI/loadout evaluation, and remember `ItemIndex` rebuilds every `2 s` unless `ItemIndex.Rebuild()` is called explicitly. Read [TESTING.md](TESTING.md) before writing or running in-game tests for scenario setup, AI pitfalls, and diagnostics.

## Skills

Workspace skills under `.agents/skills/` cover the interactive game loop:
- `launch` — launch/restart Barotrauma visibly via Steam, advance past startup prompts, and wait for `DebugBridge`.
- `screenshot` — capture a PNG screenshot of the visible Barotrauma window.
- `debug-bridge` — `DebugBridge` endpoints (`http://127.0.0.1:17777/` Client, `17778` Server) and PowerShell test commands (`/quickstart`, `/command`, `/characters`, `/status`). Any time `DebugBridge` is modified, update `.agents/skills/debug-bridge/SKILL.md` to match.

## Feature Specifications

Feature specifications can be found in docs\featrures. When extending a feature or adding test scenarios, ensure that you update the file.