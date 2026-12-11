using System;
using ImprovedBots.Core.RepairSafety;
using ImprovedBots.Settings;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ImprovedBots.RepairSafety;

/// <summary>
/// Mod settings controlling bot repair self-preservation: prevents bots from attempting
/// repairs that could knock them unconscious or kill them on failure, automatically adapting
/// to campaign RepairFailMultiplier, item OnFailure effects, and armor/talent resistances.
/// </summary>
public static class RepairSafetySettings
{
    public static readonly Identifier HeaderSettingId = "improvedbots.header.repairsafety".ToIdentifier();
    public static readonly Identifier EnabledSettingId = "improvedbots.repairsafety.enabled".ToIdentifier();
    public static readonly Identifier MinHpMarginSettingId = "improvedbots.repairsafety.minhpmargin".ToIdentifier();

    private static ISettingsService? _settingsService;
    private static BooleanSetting? _enabledSetting;
    private static FloatSetting? _minHpMarginSetting;
    private static bool? _testOverrideEnabled;
    private static float? _testOverrideMinHpMargin;
    private static bool _initialized;

    public static bool Enabled => _testOverrideEnabled ?? _enabledSetting?.Value ?? RepairSafetyConfig.DefaultEnabled;

    /// <summary>
    /// Live Mod Settings checkbox state (including unapplied edits) used to grey out child controls.
    /// </summary>
    public static bool IsMasterUiEnabled =>
        _testOverrideEnabled ?? _enabledSetting?.PendingValue ?? RepairSafetyConfig.DefaultEnabled;

    public static float MinPostFailureHealthPercent =>
        RepairSafetyConfig.ClampMinPostFailureHealthPercent(
            _testOverrideMinHpMargin ?? _minHpMarginSetting?.Value ?? RepairSafetyConfig.DefaultMinPostFailureHealthPercent);

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        _settingsService = Plugin.GetPluginService<ISettingsService>();
        if (_settingsService == null) { return; }

        HeaderSetting.Register(
            _settingsService,
            HeaderSettingId,
            TextManager.Get("improvedbots.settings.header.repairsafety"));

        var existingEnabled = _settingsService.RetrieveSetting<BooleanSetting>(EnabledSettingId);
        if (existingEnabled != null)
        {
            _enabledSetting = existingEnabled;
        }
        else
        {
            _enabledSetting = new BooleanSetting(
                EnabledSettingId,
                RepairSafetyConfig.DefaultEnabled,
                TextManager.Get("improvedbots.repairsafety.settings.enabled"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.repairsafety.settings.enabled.tooltip"),
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = static (_, client) => client == null || BotPermissions.CanManageBots(client)
            };

            _settingsService.RegisterSetting(_enabledSetting);
        }

        var existingMargin = _settingsService.RetrieveSetting<FloatSetting>(MinHpMarginSettingId);
        if (existingMargin != null)
        {
            _minHpMarginSetting = existingMargin;
        }
        else
        {
            _minHpMarginSetting = new FloatSetting(
                MinHpMarginSettingId,
                RepairSafetyConfig.DefaultMinPostFailureHealthPercent,
                TextManager.Get("improvedbots.repairsafety.settings.minhpmargin"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.repairsafety.settings.minhpmargin.tooltip"),
                Range = new Vector2(
                    RepairSafetyConfig.MinPostFailureHealthPercentSlider,
                    RepairSafetyConfig.MaxPostFailureHealthPercentSlider),
                StepValue = RepairSafetyConfig.PostFailureHealthPercentStep,
                UseSlider = true,
                LabelFunc = static x => $"{MathF.Round(x)}%",
                SyncMode = SettingSyncMode.ServerAuthority
            };

            _settingsService.RegisterSetting(_minHpMarginSetting);
        }

        _minHpMarginSetting.IsAllowedToSet = static (_, client) =>
            (client == null || BotPermissions.CanManageBots(client)) && IsMasterUiEnabled;
    }

    public static void SetEnabledForTesting(bool? enabled)
    {
        _testOverrideEnabled = enabled;
    }

    public static void SetMinHpMarginForTesting(float? percent)
    {
        _testOverrideMinHpMargin = percent.HasValue
            ? RepairSafetyConfig.ClampMinPostFailureHealthPercent(percent.Value)
            : null;
    }

    public static void Dispose()
    {
        _initialized = false;
        _testOverrideEnabled = null;
        _testOverrideMinHpMargin = null;
        _enabledSetting = null;
        _minHpMarginSetting = null;
        _settingsService = null;
    }
}
