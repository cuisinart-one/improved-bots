using ImprovedBots.AutoBuild;
using ImprovedBots.Commands;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.AutoBuild;

/// <summary>
/// Registers the "Auto-build..." command in the extended radial command menu.
/// </summary>
internal static class AutoBuildMenu
{
    public static readonly Identifier AutoBuildCommandId = "improvedbots.autobuild".ToIdentifier();

    public static void Register()
    {
        ExtendedCommandRegistry.Register(new ExtendedCommand
        {
            Id = AutoBuildCommandId,
            NameKey = "improvedbots.command.autobuild",
            DescriptionKey = "improvedbots.command.autobuild.description",
            FallbackName = "Auto-build...",
            Icon = ExtendedCommandDefaults.AutoBuildIcon,
            Color = new Color(140, 210, 255, 255),
            Order = 12,
            RequireHearable = false,
            RequiresTargetBot = false,
            IsVisible = (_, _) => AutoBuildSettings.Enabled,
            IsEnabled = (_, _) => BotPermissions.CanLocalClientManageBots(),
            GetDisabledReasonKey = (_, _) => BotPermissions.ManageBotsRequiredKey,
            Execute = _ => AutoBuildEditor.Open()
        });
    }

    public static void Unregister()
    {
        ExtendedCommandRegistry.Unregister(AutoBuildCommandId);
    }
}
