using System;
using ImprovedBots.Core.AwayTeam;
using ImprovedBots.Core.Settings;
using ImprovedBots.Settings;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ImprovedBots.AwayTeam;

/// <summary>
/// Registers and exposes the configurable Away Team follow distance via Barotrauma's native Mod Settings menu.
/// </summary>
public static class AwayTeamSettings
{
    public static readonly Identifier HeaderSettingId = "improvedbots.header.awayteam".ToIdentifier();
    public static readonly Identifier FollowDistanceSettingId = "improvedbots.awayteam.followdistance".ToIdentifier();

    private static ISettingsService? _settingsService;
    private static FloatSetting? _followDistanceSetting;
    private static float? _testOverrideFollowDistanceMeters;
    private static bool _initialized;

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

        HeaderSetting.Register(
            _settingsService,
            HeaderSettingId,
            TextManager.Get("improvedbots.settings.header.awayteam"));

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
                // Away Team is singleplayer-only; hide the slider in multiplayer sessions.
                ShowInUI = !GameMain.IsMultiplayer,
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

    public static void SetFollowDistanceMetersForTesting(float? meters)
    {
        _testOverrideFollowDistanceMeters = meters.HasValue ? AwayTeamConfig.ClampFollowDistanceMeters(meters.Value) : null;
    }

    public static void Dispose()
    {
        _initialized = false;
        _testOverrideFollowDistanceMeters = null;
        _followDistanceSetting = null;
        _settingsService = null;
    }
}
