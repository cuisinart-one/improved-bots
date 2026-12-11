# Extended Bot Command Menu (`command-menu`)

An extensible radial command menu integrated side-by-side with Barotrauma's built-in `CrewManager` command UI for issuing ImprovedBots commands to bots.

## Overview

- Sits alongside Barotrauma's native order categories (Emergency, Movement, Maintenance, Operate, etc.) with a warm gold **lightbulb** category icon.
- Works in both entry flows:
  - **Bot-targeted** (middle-click a bot in the crew list or in the world): selecting a subcommand executes immediately on that bot.
  - **General sub menu** (middle-click elsewhere on the sub): selecting a subcommand opens a crew bot-selection ring before executing.
- Expands into subcommands with an **icon**, **hotkey**, **visible text label**, and **localized tooltip**, with full return-node navigation.
- Ships with an initial built-in **`Say Hello`** subcommand that makes the target bot greet the crew.

## Requirements

- [x] Integrates natively alongside existing bot command categories without overlapping the bottom shortcut branch.
- [x] Uses a lightbulb icon for the Extended Commands category.
- [x] Expands into subcommands, each with an icon, hotkey, and text.
- [x] Targets a specific bot (pre-selected or chosen via the bot-assignment ring).
- [x] Extensible registry API so future features can register commands or nested submenus.
- [x] All user-facing strings localized across English, Russian, Simplified Chinese, and Traditional Chinese.
- [x] Includes initial `Say Hello` subcommand.

## Architecture & Extensibility

| Layer | File | Responsibility |
| --- | --- | --- |
| Shared | `SharedProject/SharedSource/Commands/ExtendedCommand.cs` | Command model, icon descriptor, execution context, and defaults. |
| Shared | `SharedProject/SharedSource/Commands/ExtendedCommandRegistry.cs` | Central registry (`Register`, `Unregister`, `GetVisibleCommands`, `GetVisibleCommandsForAnyBot`). |
| Shared | `SharedProject/SharedSource/Commands/BuiltInCommands.cs` | Built-in command registrations (`improvedbots.sayhello`). |
| Client | `ClientProject/ClientSource/Commands/ExtendedCommandMenuPatch.cs` | Harmony patches on `CrewManager.CreateOrderCategoryNodes` and `CrewManager.CreateNodes`. |
| Client | `ClientProject/ClientSource/Commands/ExtendedCommandIconCache.cs` | Mod/vanilla `Sprite` resolution, caching, and cleanup on plugin unload. |
| Content | `ContentPackageBuilder/Content/UI/ExtendedCommandIcons.png` | Icon atlas for radial command tiles (lightbulb, speech bubble, loadout, gear up, auto-build, loot, etc.). |
| Content | `ContentPackageBuilder/Content/UI/MissionIcon.png` | Shared glowing crew-list mission badge for active "bot is busy" work (`CrewListMissionBadgeManager`). |
| Content | `ContentPackageBuilder/Content/Texts/*/*ImprovedBots.xml` | Localized titles, descriptions, and bot speech strings. |

### Registering a New Command

Other features can extend the menu during initialization by registering an `ExtendedCommand`:

```csharp
ExtendedCommandRegistry.Register(new ExtendedCommand
{
    Id = "improvedbots.mycommand".ToIdentifier(),
    NameKey = "improvedbots.command.mycommand",
    DescriptionKey = "improvedbots.command.mycommand.description",
    FallbackName = "My Command",
    Icon = new ExtendedCommandIcon("Content/UI/ExtendedCommandIcons.png", new Rectangle(128, 0, 128, 128)),
    Order = 10,
    IsVisible = (bot, issuer) => !bot.Removed && !bot.IsDead,
    Execute = ctx =>
    {
        // Act on ctx.TargetBot
    }
});
```

Set `GetSubCommands` instead of `Execute` to create a nested submenu.

## Test Cases

### Prerequisites

1. Build and deploy a `DEBUG` build:
   ```powershell
   pwsh -NoProfile -ExecutionPolicy Bypass -File build.ps1 -StopGame
   ```
2. Launch Barotrauma via `launch` and verify `GET http://127.0.0.1:17777/health` lists `/commandmenu`, `/commandmenu/open`, `/commandmenu/click`, `/commandmenu/close`, and `/chat`.
3. Start a `DevSandbox` round via `POST /quickstart` (`{"sub":"Dugong","fixedSeed":true,"difficulty":50}`), wait until `GET /status` reports `isRunning: true`, and confirm at least one alive bot via `GET /characters`.

### 1. Controlled character command menu works in singleplayer
- **Action:** `POST /commandmenu/open` with `{"character":"player"}`, inspect `GET /commandmenu`, then `POST /commandmenu/close`.
- **Expected:** In singleplayer, `ExtendedMenuNodeData` appears alongside vanilla categories (`optionCount` = vanilla + 1) and executing `Say Hello` makes the controlled character speak `"Hello!"`.

### 2. General sub command menu shows Extended Commands + bot picker
- **Action:**
  1. `POST /commandmenu/open` with `{"character":"none"}` (simulates middle-clicking elsewhere on the sub).
  2. Click Extended Commands (`POST /commandmenu/click` with `{"hotkey": 5}`).
  3. Click Say Hello (`POST /commandmenu/click` with `{"hotkey": 1}`) and capture a screenshot (~0.4s).
  4. Click one of the bot assignment nodes (`POST /commandmenu/click` with `{"hotkey": 1}`), wait ~1.5s, and inspect `GET /chat`.
- **Expected:**
  - Root menu includes `ExtendedMenuNodeData` alongside vanilla categories (`optionCount` = vanilla + 1).
  - Clicking Say Hello opens the bot-selection ring (`optionNodes` have `userDataType: "Character"` for each alive bot).
  - Clicking a bot closes the menu and makes that bot say `"Hello!"` in chat.

### 3. Bot-targeted command menu root displays Extended Commands node
- **Action:** `POST /commandmenu/open` with `{}` (targets the first alive bot), inspect `GET /commandmenu`, and capture a screenshot (~0.4s).
- **Expected:**
  - `isOpen` is `true` and `targetIsBot` is `true`.
  - Total `optionCount` equals vanilla category count + 1 (5 in Dugong `DevSandbox`).
  - One node has `userDataType: "ExtendedMenuNodeData"`, the next hotkey (`5`), and tooltip containing `"Extended Commands"`.
  - Visually, the gold lightbulb icon sits symmetrically alongside the vanilla category nodes without overlapping the bottom shortcut branch.

### 4. Expanding Extended Commands shows subcommands
- **Action:** `POST /commandmenu/click` with the Extended Commands hotkey (e.g. `{"hotkey": 5}`), inspect `menu`, and capture a screenshot (~0.4s).
- **Expected:**
  - `menu.isOpen` is `true`, `menu.optionCount` is `1`, and `menu.returnNodeHotkey` is `"D2"`.
  - `optionNodes[0]` has `userDataType: "ExtendedCommandNodeData"`, `hotkey: 1`, and `tooltip` containing `"Say Hello"`.
  - Visually, the lightbulb moves to the center, the bot portrait becomes the return node (`2`), and the subcommand renders with its speech-bubble icon, hotkey `1`, and visible `"Say Hello"` label above the icon.

### 5. Return navigation restores root categories
- **Action:** `POST /commandmenu/click` with `{"return": true}`.
- **Expected:** `menu.isOpen` is `true` and `menu.optionCount` returns to vanilla category count + 1 (including the `ExtendedMenuNodeData` node).

### 6. Executing "Say Hello" makes the target bot speak
- **Action:** Re-open Extended Commands (`POST /commandmenu/click` with the Extended Commands hotkey), then trigger Say Hello (`POST /commandmenu/click` with `{"hotkey": 1}`). Wait ~1.5s, check `GET /chat`, and capture a screenshot.
- **Expected:**
  - The command menu closes (`menu.isOpen: false`).
  - `GET /chat` contains a new message from the target bot with `"Hello!"` (or localized equivalent), and the message appears in the in-game chat box.
 