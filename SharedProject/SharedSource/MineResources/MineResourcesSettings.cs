using System;
using ImprovedBots.Core.MineResources;
using ImprovedBots.Core.Settings;
using ImprovedBots.Settings;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ImprovedBots.MineResources;

/// <summary>
/// Registers and exposes Mine Resources settings via Barotrauma's native Mod Settings menu.
/// Master-toggle changes take effect at the start of the next round.
/// </summary>
public static class MineResourcesSettings
{
    public const bool DefaultEnabled = true;

    public static readonly Identifier HeaderSettingId = "improvedbots.header.mineresources".ToIdentifier();
    public static readonly Identifier EnabledSettingId = "improvedbots.mineresources.enabled".ToIdentifier();
    public static readonly Identifier RangeSettingId = "improvedbots.mineresources.range".ToIdentifier();
    public static readonly Identifier UseScooterSettingId = "improvedbots.mineresources.usescooter".ToIdentifier();
    public static readonly Identifier IncludePlantsSettingId = "improvedbots.mineresources.includeplants".ToIdentifier();

    private static ISettingsService? _settingsService;
    private static BooleanSetting? _enabledSetting;
    private static FloatSetting? _rangeSetting;
    private static BooleanSetting? _useScooterSetting;
    private static BooleanSetting? _includePlantsSetting;
    private static FeatureEnableLatch? _enabledLatch;
    private static float? _testOverrideMeters;
    private static bool? _testOverrideUseScooter;
    private static bool? _testOverrideIncludePlants;
    private static bool _hooksRegistered;
    private static bool _initialized;

    public static bool Enabled => _enabledLatch?.Enabled ?? DefaultEnabled;

    public static bool PendingEnabled => _enabledLatch?.Pending ?? DefaultEnabled;

    /// <summary>
    /// Live Mod Settings checkbox state (including unapplied edits) used to grey out child controls.
    /// </summary>
    public static bool IsMasterUiEnabled => _enabledSetting?.PendingValue ?? DefaultEnabled;

    public static float RangeMeters =>
        MineResourcesConfig.ClampRangeMeters(_testOverrideMeters ?? _rangeSetting?.Value ?? MineResourcesConfig.DefaultRangeMeters);

    public static float RangeDisplayUnits =>
        MineResourcesConfig.MetersToDisplayUnits(RangeMeters);

    public static bool UseDivingScooter =>
        _testOverrideUseScooter ?? _useScooterSetting?.Value ?? MineResourcesConfig.DefaultUseDivingScooter;

    public static bool IncludePlants =>
        _testOverrideIncludePlants ?? _includePlantsSetting?.Value ?? MineResourcesConfig.DefaultIncludePlants;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        _settingsService = Plugin.GetPluginService<ISettingsService>();
        if (_settingsService == null) { return; }

        HeaderSetting.Register(
            _settingsService,
            HeaderSettingId,
            TextManager.Get("improvedbots.settings.header.mineresources"));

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
                TextManager.Get("improvedbots.mineresources.settings.enabled"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.mineresources.settings.enabled.tooltip"),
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

        var existingRange = _settingsService.RetrieveSetting<FloatSetting>(RangeSettingId);
        if (existingRange != null)
        {
            _rangeSetting = existingRange;
        }
        else
        {
            _rangeSetting = new FloatSetting(
                RangeSettingId,
                MineResourcesConfig.DefaultRangeMeters,
                TextManager.Get("improvedbots.mineresources.settings.range"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.mineresources.settings.range.tooltip"),
                Range = new Vector2(MineResourcesConfig.MinRangeMeters, MineResourcesConfig.MaxRangeMeters),
                StepValue = MineResourcesConfig.RangeStepMeters,
                UseSlider = true,
                LabelFunc = static x => $"{MathF.Round(x)} m",
                SyncMode = SettingSyncMode.ServerAuthority
            };

            _settingsService.RegisterSetting(_rangeSetting);
        }

        var existingUseScooter = _settingsService.RetrieveSetting<BooleanSetting>(UseScooterSettingId);
        if (existingUseScooter != null)
        {
            _useScooterSetting = existingUseScooter;
        }
        else
        {
            _useScooterSetting = new BooleanSetting(
                UseScooterSettingId,
                MineResourcesConfig.DefaultUseDivingScooter,
                TextManager.Get("improvedbots.mineresources.settings.usescooter"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.mineresources.settings.usescooter.tooltip"),
                SyncMode = SettingSyncMode.ServerAuthority
            };

            _settingsService.RegisterSetting(_useScooterSetting);
        }

        var existingIncludePlants = _settingsService.RetrieveSetting<BooleanSetting>(IncludePlantsSettingId);
        if (existingIncludePlants != null)
        {
            _includePlantsSetting = existingIncludePlants;
        }
        else
        {
            _includePlantsSetting = new BooleanSetting(
                IncludePlantsSettingId,
                MineResourcesConfig.DefaultIncludePlants,
                TextManager.Get("improvedbots.mineresources.settings.includeplants"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.mineresources.settings.includeplants.tooltip"),
                SyncMode = SettingSyncMode.ServerAuthority
            };

            _settingsService.RegisterSetting(_includePlantsSetting);
        }

        _rangeSetting.IsAllowedToSet = static (_, client) =>
            (client == null || BotPermissions.CanManageBots(client)) && IsMasterUiEnabled;
        _useScooterSetting.IsAllowedToSet = static (_, client) =>
            (client == null || BotPermissions.CanManageBots(client)) && IsMasterUiEnabled;
        _includePlantsSetting.IsAllowedToSet = static (_, client) =>
            (client == null || BotPermissions.CanManageBots(client)) && IsMasterUiEnabled;
    }

    public static void SetEnabledForTesting(bool? enabled) =>
        _enabledLatch?.SetOverrideForTesting(enabled);

    public static void SetRangeMetersForTesting(float? meters)
    {
        _testOverrideMeters = meters.HasValue ? MineResourcesConfig.ClampRangeMeters(meters.Value) : null;
    }

    public static void SetUseScooterForTesting(bool? enabled)
    {
        _testOverrideUseScooter = enabled;
    }

    public static void SetIncludePlantsForTesting(bool? enabled)
    {
        _testOverrideIncludePlants = enabled;
    }

    public static void Dispose()
    {
        DeregisterRoundHooks();
        _enabledLatch?.Reset();
        _enabledLatch = null;
        _initialized = false;
        _testOverrideMeters = null;
        _testOverrideUseScooter = null;
        _testOverrideIncludePlants = null;
        _enabledSetting = null;
        _rangeSetting = null;
        _useScooterSetting = null;
        _includePlantsSetting = null;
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
