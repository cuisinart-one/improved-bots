using System;
using System.Globalization;
using ImprovedBots.Commands;
using ImprovedBots.MineResources;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.MineResources;

/// <summary>
/// Registers the "Mine resources" command in the extended radial command menu.
/// </summary>
internal static class MineResourcesMenu
{
    public static readonly Identifier MineResourcesCommandId = "improvedbots.mineresources".ToIdentifier();

    public static void Register()
    {
        ExtendedCommandRegistry.Register(new ExtendedCommand
        {
            Id = MineResourcesCommandId,
            NameKey = "improvedbots.command.mineresources",
            DescriptionKey = "improvedbots.command.mineresources.description",
            FallbackName = "Mine resources",
            Icon = ExtendedCommandDefaults.MissionIcon,
            Color = ExtendedCommandDefaults.MenuColor,
            CheckedColor = Color.LightGreen,
            Order = 14,
            RequireHearable = true,
            RequiresTargetBot = true,
            IsVisible = (bot, _) => MineResourcesSettings.Enabled && !bot.Removed && !bot.IsDead,
            IsChecked = (bot, _) => bot != null && MineResourcesCoordinator.IsBotMining(bot),
            GetDynamicDescription = BuildDescription,
            Execute = ExecuteMineResources
        });
    }

    public static void Unregister()
    {
        ExtendedCommandRegistry.Unregister(MineResourcesCommandId);
    }

    private static string? BuildDescription(Character? targetBot, Character? issuer)
    {
        if (targetBot != null && MineResourcesCoordinator.IsBotMining(targetBot))
        {
            return Localization.Get(
                "improvedbots.command.mineresources.active.description",
                "Currently mining resources. Click to recall this bot back to the sub.");
        }

        string range = ((int)MathF.Round(MineResourcesSettings.RangeMeters)).ToString(CultureInfo.InvariantCulture);
        string formatted = Localization.GetFormatted(
            "improvedbots.command.mineresources.description",
            ("[range]", range)).Value;

        return string.IsNullOrWhiteSpace(formatted)
            ? $"Order this bot to go outside and mine ores and plants within {range} m of the sub."
            : formatted;
    }

    private static void ExecuteMineResources(ExtendedCommandContext context)
    {
        if (context.TargetBot == null || context.TargetBot.Removed || context.TargetBot.IsDead) { return; }

        bool cancel = MineResourcesCoordinator.IsBotMining(context.TargetBot);
        MineResourcesNetworking.RequestToggle(context.TargetBot, context.Issuer, cancel);
    }
}
