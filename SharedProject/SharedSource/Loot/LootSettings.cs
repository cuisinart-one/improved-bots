using System;
using ImprovedBots.Core.Loot;
using ImprovedBots.Core.Settings;
using ImprovedBots.Settings;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Loot;

/// <summary>
/// Registers Loot Mod Settings, including the shared master toggle for Loot + Loot Corpses.
/// Master-toggle changes take effect at the start of the next round.
/// </summary>
public static class LootSettings
{
    public const bool DefaultEnabled = true;

    public static readonly Identifier HeaderSettingId = "improvedbots.header.loot".ToIdentifier();
    public static readonly Identifier EnabledSettingId = "improvedbots.loot.enabled".ToIdentifier();
    public static readonly Identifier RangeSettingId = "improvedbots.loot.range".ToIdentifier();

    private static ISettingsService? _settingsService;
    private static BooleanSetting? _enabledSetting;
    private static FloatSetting? _rangeSetting;
    private static FeatureEnableLatch? _enabledLatch;
    private static float? _testOverrideMeters;
    private static bool _hooksRegistered;
    private static bool _initialized;

    /// <summary>
    /// Shared master gate for Loot and Loot Corpses (round-latched).
    /// </summary>
    public static bool Enabled => _enabledLatch?.Enabled ?? DefaultEnabled;

    public static bool PendingEnabled => _enabledLatch?.Pending ?? DefaultEnabled;

    /// <summary>
    /// Live Mod Settings checkbox state (including unapplied edits) used to grey out child controls.
    /// </summary>
    public static bool IsMasterUiEnabled => _enabledSetting?.PendingValue ?? DefaultEnabled;

    public static float RangeMeters =>
        LootConfig.ClampRangeMeters(_testOverrideMeters ?? _rangeSetting?.Value ?? LootConfig.DefaultRangeMeters);

    public static float RangeDisplayUnits =>
        LootConfig.MetersToDisplayUnits(RangeMeters);

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        _settingsService = Plugin.GetPluginService<ISettingsService>();
        if (_settingsService == null) { return; }

        HeaderSetting.Register(
            _settingsService,
            HeaderSettingId,
            TextManager.Get("improvedbots.settings.header.loot"));

        var existingEnabled = _settingsService.RetrieveSetting<BooleanSetting>(EnabledSettingId);
        if (existingEnabled != null)
        {
            _enabledSetting = existingEnabled;
        }
        else
        {
            _enabledSetting = new BooleanSetting(
                EnabledSettingId,
                DefaultEnabled,
                TextManager.Get("improvedbots.loot.settings.enabled"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.loot.settings.enabled.tooltip"),
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = static (_, client) => client == null || BotPermissions.CanManageBots(client)
            };

            _settingsService.RegisterSetting(_enabledSetting);
        }

        _enabledLatch = new FeatureEnableLatch(() => _enabledSetting?.Value ?? DefaultEnabled);
        RegisterRoundHooks();

        if (GameMain.GameSession?.IsRunning == true)
        {
            _enabledLatch.LatchForRound();
        }

        var existing = _settingsService.RetrieveSetting<FloatSetting>(RangeSettingId);
        if (existing != null)
        {
            _rangeSetting = existing;
        }
        else
        {
            _rangeSetting = new FloatSetting(
                RangeSettingId,
                LootConfig.DefaultRangeMeters,
                TextManager.Get("improvedbots.loot.settings.range"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.loot.settings.range.tooltip"),
                Range = new Vector2(LootConfig.MinRangeMeters, LootConfig.MaxRangeMeters),
                StepValue = LootConfig.RangeStepMeters,
                UseSlider = true,
                LabelFunc = static x => $"{MathF.Round(x)} m",
                SyncMode = SettingSyncMode.ServerAuthority
            };

            _settingsService.RegisterSetting(_rangeSetting);
        }

        _rangeSetting.IsAllowedToSet = static (_, client) =>
            (client == null || BotPermissions.CanManageBots(client)) && IsMasterUiEnabled;
    }

    public static void SetEnabledForTesting(bool? enabled) =>
        _enabledLatch?.SetOverrideForTesting(enabled);

    public static void SetRangeMetersForTesting(float? meters)
    {
        _testOverrideMeters = meters.HasValue ? LootConfig.ClampRangeMeters(meters.Value) : null;
    }

    public static void Dispose()
    {
        DeregisterRoundHooks();
        _enabledLatch?.Reset();
        _enabledLatch = null;
        _initialized = false;
        _testOverrideMeters = null;
        _enabledSetting = null;
        _rangeSetting = null;
        _settingsService = null;
    }

    private static void RegisterRoundHooks()
    {
        if (_hooksRegistered) { return; }
        _hooksRegistered = true;
        Plugin.HookService.RegisterHook<PluginRoundStartedDelegate>(OnRoundStarted);
        Plugin.HookService.RegisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
    }

    private static void DeregisterRoundHooks()
    {
        if (!_hooksRegistered) { return; }
        _hooksRegistered = false;
        try
        {
            Plugin.HookService.DeregisterHook<PluginRoundStartedDelegate>(OnRoundStarted);
            Plugin.HookService.DeregisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
        }
        catch
        {
            // Ignore during shutdown.
        }
    }

    private static void OnRoundStarted(GameSession _) => _enabledLatch?.LatchForRound();

    private static void OnRoundEnded(GameSession _) => _enabledLatch?.ClearRoundLatch();
}
