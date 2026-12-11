using System;
using System.Globalization;
using ImprovedBots.Commands;
using ImprovedBots.LootCorpses;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.LootCorpses;

/// <summary>
/// Registers the "Loot corpses" command in the extended radial command menu.
/// </summary>
internal static class LootCorpsesMenu
{
    public static readonly Identifier LootCorpsesCommandId = "improvedbots.lootcorpses".ToIdentifier();

    public static void Register()
    {
        ExtendedCommandRegistry.Register(new ExtendedCommand
        {
            Id = LootCorpsesCommandId,
            NameKey = "improvedbots.command.lootcorpses",
            DescriptionKey = "improvedbots.command.lootcorpses.description",
            FallbackName = "Loot corpses",
            Icon = ExtendedCommandDefaults.LootCorpsesIcon,
            Color = ExtendedCommandDefaults.MenuColor,
            CheckedColor = Color.LightGreen,
            Order = 13,
            RequireHearable = true,
            RequiresTargetBot = true,
            IsVisible = (bot, _) => LootCorpsesSettings.Enabled && !bot.Removed && !bot.IsDead,
            IsChecked = (bot, _) => bot != null && LootCorpsesCoordinator.IsBotLooting(bot),
            GetDynamicDescription = BuildDescription,
            Execute = ExecuteLootCorpses
        });
    }

    public static void Unregister()
    {
        ExtendedCommandRegistry.Unregister(LootCorpsesCommandId);
    }

    private static string? BuildDescription(Character? targetBot, Character? issuer)
    {
        if (targetBot != null && LootCorpsesCoordinator.IsBotLooting(targetBot))
        {
            return Localization.Get(
                "improvedbots.command.lootcorpses.active.description",
                "Currently looting corpses. Click to recall this bot back to the sub.");
        }

        string range = ((int)MathF.Round(LootCorpsesSettings.RangeMeters)).ToString(CultureInfo.InvariantCulture);
        string formatted = Localization.GetFormatted(
            "improvedbots.command.lootcorpses.description",
            ("[range]", range)).Value;

        return string.IsNullOrWhiteSpace(formatted)
            ? $"Order this bot to go outside and loot corpses within {range} m of the sub."
            : formatted;
    }

    private static void ExecuteLootCorpses(ExtendedCommandContext context)
    {
        if (context.TargetBot == null || context.TargetBot.Removed || context.TargetBot.IsDead) { return; }

        bool cancel = LootCorpsesCoordinator.IsBotLooting(context.TargetBot);
        LootCorpsesNetworking.RequestToggle(context.TargetBot, context.Issuer, cancel);
    }
}
