using System;
using System.Globalization;
using ImprovedBots.Commands;
using ImprovedBots.Loot;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.Loot;

/// <summary>
/// Registers the "Loot" toggle command in the extended radial command menu.
/// </summary>
internal static class LootMenu
{
    public static readonly Identifier LootCommandId = "improvedbots.loot".ToIdentifier();

    public static readonly Color LootBadgeColor = new(245, 200, 75, 255);

    public static void Register()
    {
        ExtendedCommandRegistry.Register(new ExtendedCommand
        {
            Id = LootCommandId,
            NameKey = "improvedbots.command.loot",
            DescriptionKey = "improvedbots.command.loot.description",
            FallbackName = "Loot",
            Icon = ExtendedCommandDefaults.LootIcon,
            Color = ExtendedCommandDefaults.MenuColor,
            CheckedColor = Color.LightGreen,
            Order = 15,
            RequireHearable = true,
            RequiresTargetBot = true,
            IsVisible = static (bot, _) => LootSettings.Enabled && LootCoordinator.IsEligibleLooter(bot),
            IsChecked = static (bot, _) => bot != null && LootCoordinator.IsLooter(bot),
            GetAssignmentBadge = ResolveBotBadge,
            GetDynamicDescription = BuildDescription,
            Execute = ExecuteToggleLooter
        });
    }

    public static void Unregister()
    {
        ExtendedCommandRegistry.Unregister(LootCommandId);
    }

    public static (ExtendedCommandIcon Icon, Color Color)? ResolveBotBadge(Character bot, Character? issuer)
    {
        if (bot == null || !LootCoordinator.IsLooter(bot))
        {
            return null;
        }

        return (ExtendedCommandDefaults.LootIcon, LootBadgeColor);
    }

    private static string? BuildDescription(Character? targetBot, Character? issuer)
    {
        if (targetBot != null && LootCoordinator.IsLooter(targetBot))
        {
            return Localization.Get(
                "improvedbots.command.loot.active.description",
                "Assigned as a looter. Click to unassign (will drop off any carried loot first).");
        }

        string range = ((int)MathF.Round(LootSettings.RangeMeters)).ToString(CultureInfo.InvariantCulture);
        string formatted = Localization.GetFormatted(
            "improvedbots.command.loot.description",
            ("[range]", range)).Value;

        return string.IsNullOrWhiteSpace(formatted)
            ? $"Assign this bot as a looter to gather tagged items within {range} m of the sub."
            : formatted;
    }

    private static void ExecuteToggleLooter(ExtendedCommandContext ctx)
    {
        if (ctx.TargetBot == null || ctx.TargetBot.Removed || ctx.TargetBot.IsDead)
        {
            return;
        }

        bool currentlyAssigned = LootCoordinator.IsLooter(ctx.TargetBot);
        LootNetworking.RequestSetLooter(ctx.TargetBot, ctx.Issuer, assign: !currentlyAssigned);
    }
}
