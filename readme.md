# Improved Bots

A Barotrauma C# plugin that expands crew bot commands, automated gear management, and submarine crafting logistics.

## Features

### Extended Command Menu

Adds an **Extended Commands** category (lightbulb icon) to the radial crew command menu with nested submenus, custom icons, hotkey support, and both bot-specific and submarine-wide actions.

![Extended Command Menu](docs/images/extended-command-menu.png)

### Loot

Tag individual items outside your submarine (wrecks, caves, ruins, enemy subs, outposts, open water) with **Shift + Middle Click** → **Loot this**, then assign one or more bots as **Looters** from Extended Commands. Looters gather only tagged items, fill bags/pockets then hands, run multi-trip routes within a configurable **Loot Range**, drop loot on the sub floor, and stay on standby until you tag more or unassign them.

![Loot assignment](docs/images/artie-loot.png)

![Tagged items in a container](docs/images/loot-container.png)

- Tag pickable items only — whole cabinets, crates, shelves, and corpses cannot be tagged; open them and mark the items inside.
- Works on loose world items and items inside open container or corpse inventories (stack-aware).
- Tagged inventory items show a side icon (click to untag); loose tagged world items show a floating indicator.
- Assign **Loot** from Extended Commands; assigned bots get a crew-list badge (right-click to unassign).
- Looters fill partial stacks → carried storage wearables → pockets → hands last (up to two one-handed bulky items, or one two-handed item).
- They keep looting until nothing tagged still fits, then return to drop off and head back out if more remains.
- Between trips they keep diving suits on; after the final trip they stow the suit, drop loot, and announce once when nothing is left.
- Range is measured from the sub hull AABB (**Loot Range**, default `100 m`, `10–300 m`) under **Settings → Mod Settings → ImprovedBots**.
- Mutually exclusive with **Away Team** and **Loot Corpses**.

### Bot Loadouts & Gear Up

Define reusable item loadouts with wearable slots and general inventory items—starting from five built-in job presets (Captain, Engineer, Mechanic, Medic, Security Officer) or custom presets—and toggle them per bot from the radial menu. Bots automatically resupply missing items and swap to higher-quality gear in the background, or can be ordered to immediately gather their kit with **Gear up**. Bots will also make room in their inventory if they do not have space.

![Bot Loadouts](docs/images/bot-loadouts.png)

### Auto-Build, Quality Builders, and Deconstruction

Configure submarine-wide `Min` and `Max` stock targets for craftable or deconstructable items, with optional quality re-crafting (`Q+`) and saveable presets. The highest-skilled available bot automatically operates Fabricators, Medical Fabricators, and Deconstructors to maintain stock, reports live progress in the Auto-build window, and pauses automatically when enemies are aboard.

![Auto-Build](docs/images/auto-build.png)

### Loot Corpses

Order a bot from the Extended Commands radial menu (**Loot corpses**) to suit up, optionally grab an available charged diving scooter (returning it when done), swim outside, and loot dead monsters and non-friendly humans within a configurable radius of the submarine (default `100 m`, adjustable from `10–300 m` under **Settings → Mod Settings → ImprovedBots**). Bots visit nearby corpses nearest-first, prefer stackable items already carried in their inventory, pack items into backpacks/toolbelts and pockets, abort early if space, oxygen, or health runs low, and return inside to stow their diving suit before dropping the loot on the floor. Clicking **Loot corpses** again recalls the bot early.

### Auto-Deconstruct Empty Ammo Boxes & Delivery Crates

Two optional checkboxes under **Settings → Mod Settings → ImprovedBots** (**Auto-Deconstruct Empty Ammo Boxes** and **Auto-Deconstruct Delivery Crates**) automatically mark eligible empty turret ammo boxes, store delivery crates (even if they still contain items; their contents are safely ejected by the Deconstructor), and empty delivery crates for deconstruction so bots with the deconstruct/cleanup order handle them. Regular non-empty storage crates and cargo mission crates are always left untouched.

![Config Screen](docs/images/config-screen.png)

## Localization

All 13 official Barotrauma languages are supported:

- English
- Brazilian Portuguese
- Castilian Spanish
- French
- German
- Japanese
- Korean
- Latin American Spanish
- Polish
- Russian
- Simplified Chinese
- Traditional Chinese
- Turkish

All translations are currently machine-translated and may contain errors. Improvements are welcome!

## Getting Started

Minimal requirements are .Net 8 SDK, but .Net 10 SDK is recommended, as well as Powershell 7 for scripts. The only tested development environment currently tested on Windows 11.

The .\Scripts\setup.ps1 script will check for and install all required tools using winget.

### Prerequisites

- Windows 10/11 (Build `>= 19041`, required for `BaroWindowHelper` WinRT OCR)
- Barotrauma on Steam
- WinGet, Git, [`mise`](https://mise.jdx.dev/), PowerShell 7+ (`pwsh`), and .NET SDK/Runtime `>= 8.0`

### 1. Bootstrap Dev Tools
Run [Scripts/setup.ps1](Scripts/setup.ps1) (compatible with both PowerShell 7 `pwsh` and built-in Windows PowerShell 5.1 `powershell`) to check all required tools and prompt to install any missing ones via `winget`:

```powershell

# PowerShell 7+
pwsh -NoProfile -ExecutionPolicy Bypass -File Scripts/setup.ps1

# Or built-in Windows PowerShell 5.1
powershell -NoProfile -ExecutionPolicy Bypass -File Scripts/setup.ps1
```

Options:
- `-CheckOnly` (or `mise run setup --check`) — report tool status without prompting or installing.
- `-Yes` (or `mise run setup --yes`) — auto-approve `winget` installations and `UserBuildData.props` creation.

### 2. Configure Local Deploy Path
If `setup.ps1` didn't already create it, copy [UserBuildData.props.example](UserBuildData.props.example) to `UserBuildData.props` (gitignored) and point `<ModDeployDir>` at Barotrauma's `LocalMods` folder:

```xml
<Project>
  <PropertyGroup>
    <ModDeployDir>C:\Program Files (x86)\Steam\steamapps\common\Barotrauma\LocalMods</ModDeployDir>
  </PropertyGroup>
</Project>
```

Optional VS Code templates are available in [.vscode/settings-example.json](.vscode/settings-example.json) and [.vscode/launch-example.json](.vscode/launch-example.json).

### 3. In-Game Prerequisites
In Barotrauma:
1. Enable **ImprovedBots** in **Settings -> Mods**.
2. Uncheck **Pause on Focus Lost** so background/automated tests continue ticking when the game window is unfocused.

## Development Workflow

All common tasks are defined in [mise.toml](mise.toml) (`mise tasks` lists everything):

1. **Compile-check while Barotrauma is running:**
   ```powershell
   mise run build:check
   ```
   Builds Client and Server to `bin\TempDeploy` without touching `LocalMods` or stopping the game.
2. **Run unit tests:**
   ```powershell
   mise run test
   mise run test --filter Localization
   ```
   Runs fast, game-independent tests in [Tests/ImprovedBots.Tests.csproj](Tests/ImprovedBots.Tests.csproj) via [Scripts/test.ps1](Scripts/test.ps1).
3. **Deploy to `LocalMods`:**
   ```powershell
   mise run build:stop
   ```
   Stops `Barotrauma.exe` if running, then builds and deploys Client and Server (`-c Debug` by default; pass `-c Release` for release builds). Use `mise run build` if the game is already closed, or `mise run build:client` / `mise run build:server` for a single target.
4. **Launch Barotrauma and wait for `DebugBridge`:**
   ```powershell
   mise run launch
   # or restart a running instance:
   mise run launch --restart
   ```
   Launches Barotrauma via Steam, advances past mod-approval and splash prompts, and waits until `DebugBridge` is ready.
5. **Inspect, screenshot, and clean:**
   - `mise run game:status` — check `DebugBridge` session status.
   - `mise run game:quickstart` — start a `DevSandbox` round on `Dugong`.
   - `mise run screenshot` — capture a PNG of the visible Barotrauma window.
   - `mise run clean` — clean `dotnet` outputs and `bin\TempDeploy`.

## In-Game Tests

### How They Work
- **HTTP `DebugBridge`:** In `#if DEBUG` builds, [SharedProject/SharedSource/DebugBridge.cs](SharedProject/SharedSource/DebugBridge.cs) hosts a loopback-only `HttpListener` (`http://127.0.0.1:17777/` on Client, `17778` on Server) drained every frame on the main thread via a `GameMain.Update` Harmony postfix.
- **Coroutine Runner:** [GameTestRunner](SharedProject/SharedSource/Testing/GameTestRunner.cs) executes registered [GameTest](SharedProject/SharedSource/Testing/GameTest.cs) scenarios (`SharedProject/SharedSource/Testing/Scenarios/`) one at a time on the main thread, yielding real-time `GameTestWait` conditions (`Seconds`, `Frames`, `Until`).
- **Auto-Sub & Stabilization:** Scenarios are grouped by `RequiredSub` (auto-restarting a fixed-seed `DevSandbox` round in singleplayer when needed), and [SandboxStabilizer](SharedProject/SharedSource/Testing/SandboxStabilizer.cs) stabilizes the submarine before each scenario (cheats enabled, main sub godmode, walls repaired, hulls drained).
- **Logging:** Live progress and failure traces stream to the in-game debug console and `ModData\ImprovedBots\test_run.log` (`test_run_server.log` on Server).

### Running In-Game Tests
[Scripts/run_game_tests.ps1](Scripts/run_game_tests.ps1) selects scenarios, `POST`s `/test`, and long-polls `GET /test?wait=N` until the run completes:

```powershell
mise run game:tests:list
mise run game:tests
mise run game:tests --prefix smoke.
mise run game:tests --name smoke.round.bot,loadout.quality.upgrade
```

See [TESTING.md](TESTING.md) for full scenario authoring guidelines.

