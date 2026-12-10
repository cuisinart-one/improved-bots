using System;
using ImprovedBots.Core.AwayTeam;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ImprovedBots.AwayTeam;

/// <summary>
/// Registers and exposes the configurable Away Team Security Attack Range via Barotrauma's native Mod Settings menu.
/// </summary>
public static class AwayTeamSettings
{
    public static readonly Identifier AttackRangeSettingId = "improvedbots.awayteam.attackrange".ToIdentifier();
    public static readonly Identifier FollowDistanceSettingId = "improvedbots.awayteam.followdistance".ToIdentifier();

    private static ISettingsService? _settingsService;
    private static FloatSetting? _attackRangeSetting;
    private static FloatSetting? _followDistanceSetting;
    private static float? _testOverrideMeters;
    private static float? _testOverrideFollowDistanceMeters;
    private static bool _initialized;

    public static float AttackRangeMeters =>
        AwayTeamConfig.ClampAttackRangeMeters(
            _testOverrideMeters ?? _attackRangeSetting?.Value ?? AwayTeamConfig.DefaultAttackRangeMeters);

    public static float AttackRangeDisplayUnits =>
        AwayTeamConfig.MetersToDisplayUnits(AttackRangeMeters);

    public static float FollowDistanceMeters =>
        AwayTeamConfig.ClampFollowDistanceMeters(
            _testOverrideFollowDistanceMeters ?? _followDistanceSetting?.Value ?? AwayTeamConfig.DefaultFollowDistanceMeters);

    public static float FollowDistanceDisplayUnits =>
        AwayTeamConfig.FollowDistanceMetersToDisplayUnits(FollowDistanceMeters);

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        _settingsService = PluginServiceProvider.GetService<ISettingsService>();
        if (_settingsService == null) { return; }

        var existingAttackRange = _settingsService.RetrieveSetting<FloatSetting>(AttackRangeSettingId);
        if (existingAttackRange != null)
        {
            _attackRangeSetting = existingAttackRange;
        }
        else
        {
            _attackRangeSetting = new FloatSetting(
                AttackRangeSettingId,
                AwayTeamConfig.DefaultAttackRangeMeters,
                TextManager.Get("improvedbots.awayteam.settings.attackrange"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.awayteam.settings.attackrange.tooltip"),
                Range = new Vector2(AwayTeamConfig.MinAttackRangeMeters, AwayTeamConfig.MaxAttackRangeMeters),
                StepValue = AwayTeamConfig.AttackRangeStepMeters,
                UseSlider = true,
                LabelFunc = static x => $"{MathF.Round(x)} m",
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = static (_, client) => client == null || BotPermissions.CanManageBots(client)
            };

            _settingsService.RegisterSetting(_attackRangeSetting);
        }

        var existingFollowDistance = _settingsService.RetrieveSetting<FloatSetting>(FollowDistanceSettingId);
        if (existingFollowDistance != null)
        {
            _followDistanceSetting = existingFollowDistance;
        }
        else
        {
            _followDistanceSetting = new FloatSetting(
                FollowDistanceSettingId,
                AwayTeamConfig.DefaultFollowDistanceMeters,
                TextManager.Get("improvedbots.awayteam.settings.followdistance"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.awayteam.settings.followdistance.tooltip"),
                Range = new Vector2(AwayTeamConfig.MinFollowDistanceMeters, AwayTeamConfig.MaxFollowDistanceMeters),
                StepValue = AwayTeamConfig.FollowDistanceStepMeters,
                UseSlider = true,
                LabelFunc = static x => $"{x:0.#} m",
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = static (_, client) => client == null || BotPermissions.CanManageBots(client)
            };

            _settingsService.RegisterSetting(_followDistanceSetting);
        }
    }

    public static void SetAttackRangeMetersForTesting(float? meters)
    {
        _testOverrideMeters = meters.HasValue ? AwayTeamConfig.ClampAttackRangeMeters(meters.Value) : null;
    }

    public static void SetFollowDistanceMetersForTesting(float? meters)
    {
        _testOverrideFollowDistanceMeters = meters.HasValue ? AwayTeamConfig.ClampFollowDistanceMeters(meters.Value) : null;
    }

    public static void Dispose()
    {
        _initialized = false;
        _testOverrideMeters = null;
        _testOverrideFollowDistanceMeters = null;
        _attackRangeSetting = null;
        _followDistanceSetting = null;
        _settingsService = null;
    }
}
