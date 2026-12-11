using System;
using ImprovedBots.Core.LootCorpses;
using ImprovedBots.Loot;
using ImprovedBots.Settings;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ImprovedBots.LootCorpses;

/// <summary>
/// Registers and exposes the configurable corpse loot radius via Barotrauma's native Mod Settings menu.
/// Master enablement is shared with Loot via <see cref="LootSettings.Enabled"/>.
/// </summary>
public static class LootCorpsesSettings
{
    /// <summary>Shared with Loot — round-latched master gate.</summary>
    public static bool Enabled => LootSettings.Enabled;

    public static readonly Identifier HeaderSettingId = "improvedbots.header.lootcorpses".ToIdentifier();
    public static readonly Identifier RangeSettingId = "improvedbots.lootcorpses.range".ToIdentifier();
    public static readonly Identifier UseScooterSettingId = "improvedbots.lootcorpses.usescooter".ToIdentifier();

    private static ISettingsService? _settingsService;
    private static FloatSetting? _rangeSetting;
    private static BooleanSetting? _useScooterSetting;
    private static float? _testOverrideMeters;
    private static bool? _testOverrideUseScooter;
    private static bool _initialized;

    public static float RangeMeters =>
        LootCorpsesConfig.ClampRangeMeters(_testOverrideMeters ?? _rangeSetting?.Value ?? LootCorpsesConfig.DefaultRangeMeters);

    public static float RangeDisplayUnits =>
        LootCorpsesConfig.MetersToDisplayUnits(RangeMeters);

    public static bool UseDivingScooter =>
        _testOverrideUseScooter ?? _useScooterSetting?.Value ?? LootCorpsesConfig.DefaultUseDivingScooter;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        _settingsService = Plugin.GetPluginService<ISettingsService>();
        if (_settingsService == null) { return; }

        HeaderSetting.Register(
            _settingsService,
            HeaderSettingId,
            TextManager.Get("improvedbots.settings.header.lootcorpses"));

        var existing = _settingsService.RetrieveSetting<FloatSetting>(RangeSettingId);
        if (existing != null)
        {
            _rangeSetting = existing;
        }
        else
        {
            _rangeSetting = new FloatSetting(
                RangeSettingId,
                LootCorpsesConfig.DefaultRangeMeters,
                TextManager.Get("improvedbots.lootcorpses.settings.range"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.lootcorpses.settings.range.tooltip"),
                Range = new Vector2(LootCorpsesConfig.MinRangeMeters, LootCorpsesConfig.MaxRangeMeters),
                StepValue = LootCorpsesConfig.RangeStepMeters,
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
                LootCorpsesConfig.DefaultUseDivingScooter,
                TextManager.Get("improvedbots.lootcorpses.settings.usescooter"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.lootcorpses.settings.usescooter.tooltip"),
                SyncMode = SettingSyncMode.ServerAuthority
            };

            _settingsService.RegisterSetting(_useScooterSetting);
        }

        // Shared with Loot master enable — greys out while that checkbox is unchecked in the UI.
        _rangeSetting.IsAllowedToSet = static (_, client) =>
            (client == null || BotPermissions.CanManageBots(client)) && LootSettings.IsMasterUiEnabled;
        _useScooterSetting.IsAllowedToSet = static (_, client) =>
            (client == null || BotPermissions.CanManageBots(client)) && LootSettings.IsMasterUiEnabled;
    }

    public static void SetRangeMetersForTesting(float? meters)
    {
        _testOverrideMeters = meters.HasValue ? LootCorpsesConfig.ClampRangeMeters(meters.Value) : null;
    }

    public static void SetUseScooterForTesting(bool? enabled)
    {
        _testOverrideUseScooter = enabled;
    }

    public static void Dispose()
    {
        _initialized = false;
        _testOverrideMeters = null;
        _testOverrideUseScooter = null;
        _rangeSetting = null;
        _useScooterSetting = null;
        _settingsService = null;
    }
}
