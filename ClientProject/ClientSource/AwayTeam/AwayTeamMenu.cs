using ImprovedBots.AwayTeam;
using ImprovedBots.Commands;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.AwayTeam;

/// <summary>
/// Registers singleplayer Away Team radial commands: membership toggle + disband.
/// </summary>
internal static class AwayTeamMenu
{
    public static readonly Identifier AwayTeamCommandId = "improvedbots.awayteam".ToIdentifier();
    public static readonly Identifier AwayTeamDisbandCommandId = "improvedbots.awayteam.disband".ToIdentifier();

    public static readonly Color MemberBadgeColor = new(130, 230, 150, 255);
    public static readonly Color DisbandNodeColor = new(245, 130, 120, 255);

    public static void Register()
    {
        ExtendedCommandRegistry.Register(new ExtendedCommand
        {
            Id = AwayTeamCommandId,
            NameKey = "improvedbots.command.awayteam",
            DescriptionKey = "improvedbots.command.awayteam.description",
            FallbackName = "Away team",
            Icon = ExtendedCommandDefaults.AwayTeamIcon,
            Color = ExtendedCommandDefaults.MenuColor,
            CheckedColor = Color.LightGreen,
            Order = 14,
            RequireHearable = false,
            RequiresTargetBot = true,
            IsVisible = static (bot, _) => GameMain.IsSingleplayer && AwayTeamCoordinator.IsEligibleCrewMember(bot),
            IsChecked = static (bot, _) => bot != null && AwayTeamCoordinator.IsMember(bot),
            GetDynamicDescription = BuildParentDescription,
            GetAssignmentBadge = ResolveBotBadge,
            Execute = static ctx =>
            {
                if (ctx.TargetBot == null) { return; }
                AwayTeamCoordinator.ToggleMembership(ctx.TargetBot, speak: true);
            }
        });

        ExtendedCommandRegistry.Register(new ExtendedCommand
        {
            Id = AwayTeamDisbandCommandId,
            NameKey = "improvedbots.command.awayteam.disband",
            DescriptionKey = "improvedbots.command.awayteam.disband.description",
            FallbackName = "Disband away team",
            Icon = ExtendedCommandDefaults.AwayTeamDisbandIcon,
            Color = DisbandNodeColor,
            Order = 15,
            RequireHearable = false,
            RequiresTargetBot = false,
            IsVisible = static (_, _) => GameMain.IsSingleplayer && AwayTeamCoordinator.MemberCount > 0,
            Execute = static ctx => AwayTeamCoordinator.Disband(ctx.Issuer ?? ctx.TargetBot, speak: true)
        });
    }

    public static void Unregister()
    {
        ExtendedCommandRegistry.Unregister(AwayTeamDisbandCommandId);
        ExtendedCommandRegistry.Unregister(AwayTeamCommandId);
    }

    public static (ExtendedCommandIcon Icon, Color Color)? ResolveBotBadge(Character bot, Character? issuer)
    {
        if (!AwayTeamCoordinator.IsMember(bot))
        {
            return null;
        }

        return (ExtendedCommandDefaults.AwayTeamIcon, MemberBadgeColor);
    }

    private static string? BuildParentDescription(Character? targetBot, Character? issuer)
    {
        if (targetBot != null && AwayTeamCoordinator.IsMember(targetBot))
        {
            return Localization.Get(
                "improvedbots.command.awayteam.active.description",
                "Currently on the away team. Click to remove.");
        }

        return Localization.Get(
            "improvedbots.command.awayteam.description",
            "Assign this crew member to the away team. Members follow whichever away team member you control and hold position otherwise.");
    }
}
