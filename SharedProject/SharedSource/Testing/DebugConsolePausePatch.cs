#if DEBUG && CLIENT
using System.Reflection;
using HarmonyLib;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Testing;

/// <summary>
/// Vanilla sets <see cref="GameMain.Paused"/> from <c>DebugConsole.IsOpen</c> mid-<see cref="GameMain.Update"/>,
/// then skips <c>Screen.Selected.Update</c> for that fixed step. A postfix on <see cref="GameMain.Update"/>
/// is too late — the frame's simulation already ran (or didn't). Instead, clear the pause flag in a
/// postfix on <c>DebugConsole.Update</c>, which vanilla calls immediately before the
/// <c>if (!Paused) Screen.Selected.Update</c> check.
/// Explicit pause (P / <c>pause</c> command / pause menu / settings) still works.
/// </summary>
internal static class DebugConsolePausePatch
{
    private static Harmony? _harmony;
    private static AccessTools.FieldRef<GameMain, bool>? _pausedRef;
    private static PropertyInfo? _consoleIsOpen;
    private static FieldInfo? _consolePaused;

    public static void Apply()
    {
        if (_harmony != null) { return; }

        var consoleType = typeof(GameMain).Assembly.GetType("Barotrauma.DebugConsole");
        if (consoleType == null)
        {
            Plugin.DebugConsole.NewMessage(
                "[ImprovedBots] DebugConsolePausePatch: DebugConsole type not found.",
                Color.Orange);
            return;
        }

        _consoleIsOpen = consoleType.GetProperty("IsOpen", BindingFlags.Public | BindingFlags.Static);
        _consolePaused = consoleType.GetField("Paused", BindingFlags.Public | BindingFlags.Static);
        _pausedRef = AccessTools.FieldRefAccess<GameMain, bool>("<Paused>k__BackingField");

        var consoleUpdate = AccessTools.Method(consoleType, "Update", new[] { typeof(float) });
        if (consoleUpdate == null)
        {
            Plugin.DebugConsole.NewMessage(
                "[ImprovedBots] DebugConsolePausePatch: DebugConsole.Update(float) not found.",
                Color.Orange);
            return;
        }

        _harmony = new Harmony("ImprovedBots.Testing.DebugConsolePausePatch");
        _harmony.Patch(consoleUpdate, postfix: new HarmonyMethod(typeof(DebugConsolePausePatch), nameof(DebugConsoleUpdatePostfix)));

        Plugin.DebugConsole.NewMessage(
            "[ImprovedBots] Debug console will no longer pause singleplayer (DEBUG). Use P or the pause menu to pause.",
            Color.Cyan);
    }

    public static void Remove()
    {
        _harmony?.UnpatchSelf();
        _harmony = null;
        _pausedRef = null;
        _consoleIsOpen = null;
        _consolePaused = null;
    }

    private static void DebugConsoleUpdatePostfix()
    {
        if (_pausedRef == null || _consoleIsOpen == null) { return; }

        var game = GameMain.Instance;
        if (game == null) { return; }

        // Only override the "console is open" auto-pause.
        if (_consoleIsOpen.GetValue(null) is not true) { return; }

        // Respect intentional pauses (P key / `pause` command).
        if (_consolePaused?.GetValue(null) is true) { return; }
        if (GUI.PauseMenuOpen || GUI.SettingsMenuOpen) { return; }
        if (GameMain.NetworkMember != null) { return; }

        if (game.Paused)
        {
            _pausedRef(game) = false;
        }
    }
}
#endif
