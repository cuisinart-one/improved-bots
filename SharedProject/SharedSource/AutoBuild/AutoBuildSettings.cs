using ImprovedBots.Core.Settings;
using ImprovedBots.Settings;
using Barotrauma;
using Barotrauma.Plugins;

namespace ImprovedBots.AutoBuild;

/// <summary>
/// Mod Settings master toggle for Auto-build.
/// Changes take effect at the start of the next round.
/// Sits above the in-window <c>AutoBuildConfig.Enabled</c> pause toggle.
/// </summary>
public static class AutoBuildSettings
{
    public const bool DefaultEnabled = true;

    public static readonly Identifier HeaderSettingId = "improvedbots.header.autobuild".ToIdentifier();
    public static readonly Identifier EnabledSettingId = "improvedbots.autobuild.enabled".ToIdentifier();

    private static ISettingsService? _settingsService;
    private static BooleanSetting? _enabledSetting;
    private static FeatureEnableLatch? _enabledLatch;
    private static bool _hooksRegistered;
    private static bool _initialized;

    public static bool Enabled => _enabledLatch?.Enabled ?? DefaultEnabled;

    public static bool PendingEnabled => _enabledLatch?.Pending ?? DefaultEnabled;

    public static void Init()
    {
        if (_initialized) { return; }
        _initialized = true;

        _settingsService = Plugin.GetPluginService<ISettingsService>();
        if (_settingsService == null) { return; }

        HeaderSetting.Register(
            _settingsService,
            HeaderSettingId,
            TextManager.Get("improvedbots.settings.header.autobuild"));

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
                TextManager.Get("improvedbots.autobuild.settings.enabled"))
            {
                ShowInUI = true,
                ToolTip = TextManager.Get("improvedbots.autobuild.settings.enabled.tooltip"),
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
    }

    public static void SetEnabledForTesting(bool? enabled) =>
        _enabledLatch?.SetOverrideForTesting(enabled);

    public static void Dispose()
    {
        DeregisterRoundHooks();
        _enabledLatch?.Reset();
        _enabledLatch = null;
        _initialized = false;
        _enabledSetting = null;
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
