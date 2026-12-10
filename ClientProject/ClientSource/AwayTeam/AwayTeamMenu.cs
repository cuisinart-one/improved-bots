using System;
using System.Collections.Generic;
using System.Globalization;
using ImprovedBots.AwayTeam;
using ImprovedBots.Commands;
using ImprovedBots.Core.AwayTeam;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.AwayTeam;

/// <summary>
/// Registers the singleplayer "Away team" submenu ("Security", "Support", "Disband away team")
/// in the extended radial command menu.
/// </summary>
internal static class AwayTeamMenu
{
    public static readonly Identifier AwayTeamCommandId = "improvedbots.awayteam".ToIdentifier();
    public static readonly Identifier AwayTeamSecurityCommandId = "improvedbots.awayteam.security".ToIdentifier();
    public static readonly Identifier AwayTeamSupportCommandId = "improvedbots.awayteam.support".ToIdentifier();
    public static readonly Identifier AwayTeamDisbandCommandId = "improvedbots.awayteam.disband".ToIdentifier();

    public static readonly Color SecurityBadgeColor = new(255, 160, 95, 255);
    public static readonly Color SupportBadgeColor = new(130, 230, 150, 255);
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
            GetDynamicIcon = ResolveParentIcon,
            GetDynamicDescription = BuildParentDescription,
            GetSubCommands = BuildSubCommands
        });
    }

    public static void Unregister()
    {
        ExtendedCommandRegistry.Unregister(AwayTeamCommandId);
    }

    public static string GetLocalizedRoleName(AwayTeamRole role) =>
        role == AwayTeamRole.Security
            ? Localization.Get("improvedbots.command.awayteam.security", "Security")
            : Localization.Get("improvedbots.command.awayteam.support", "Support");

    public static (ExtendedCommandIcon Icon, Color Color)? ResolveBotBadge(Character bot, Character? issuer)
    {
        if (!AwayTeamCoordinator.TryGetRole(bot, out var role))
        {
            return null;
        }

        return role == AwayTeamRole.Security
            ? (ExtendedCommandDefaults.AwayTeamSecurityIcon, SecurityBadgeColor)
            : (ExtendedCommandDefaults.AwayTeamSupportIcon, SupportBadgeColor);
    }

    private static ExtendedCommandIcon? ResolveParentIcon(Character? targetBot, Character? issuer)
    {
        if (targetBot != null && AwayTeamCoordinator.TryGetRole(targetBot, out var role))
        {
            return role == AwayTeamRole.Security
                ? ExtendedCommandDefaults.AwayTeamSecurityIcon
                : ExtendedCommandDefaults.AwayTeamSupportIcon;
        }

        return ExtendedCommandDefaults.AwayTeamIcon;
    }

    private static string? BuildParentDescription(Character? targetBot, Character? issuer)
    {
        if (targetBot != null && AwayTeamCoordinator.TryGetRole(targetBot, out var role))
        {
            string roleName = GetLocalizedRoleName(role);
            string formatted = Localization.GetFormatted(
                "improvedbots.command.awayteam.status.description",
                ("[role]", roleName)).Value;
            return string.IsNullOrWhiteSpace(formatted)
                ? $"Currently on the away team ({roleName}). Open to switch role, remove, or disband."
                : formatted;
        }

        return Localization.Get(
            "improvedbots.command.awayteam.description",
            "Assign this crew member to the away team. Members follow whichever away team member you control and hold position otherwise.");
    }

    private static List<ExtendedCommand> BuildSubCommands(Character bot, Character? issuer)
    {
        var list = new List<ExtendedCommand>(3)
        {
            new ExtendedCommand
            {
                Id = AwayTeamSecurityCommandId,
                NameKey = "improvedbots.command.awayteam.security",
                DescriptionKey = "improvedbots.command.awayteam.security.description",
                FallbackName = "Security",
                Icon = ExtendedCommandDefaults.AwayTeamSecurityIcon,
                Color = ExtendedCommandDefaults.MenuColor,
                CheckedColor = Color.LightGreen,
                Order = 1,
                RequireHearable = false,
                RequiresTargetBot = true,
                IsVisible = static (b, _) => GameMain.IsSingleplayer && AwayTeamCoordinator.IsEligibleCrewMember(b),
                IsChecked = static (b, _) => b != null && AwayTeamCoordinator.TryGetRole(b, out var r) && r == AwayTeamRole.Security,
                GetAssignmentBadge = ResolveBotBadge,
                GetDynamicDescription = BuildSecurityDescription,
                Execute = static ctx =>
                {
                    if (ctx.TargetBot != null)
                    {
                        AwayTeamCoordinator.AssignOrToggle(ctx.TargetBot, AwayTeamRole.Security);
                    }
                }
            },
            new ExtendedCommand
            {
                Id = AwayTeamSupportCommandId,
                NameKey = "improvedbots.command.awayteam.support",
                DescriptionKey = "improvedbots.command.awayteam.support.description",
                FallbackName = "Support",
                Icon = ExtendedCommandDefaults.AwayTeamSupportIcon,
                Color = ExtendedCommandDefaults.MenuColor,
                CheckedColor = Color.LightGreen,
                Order = 2,
                RequireHearable = false,
                RequiresTargetBot = true,
                IsVisible = static (b, _) => GameMain.IsSingleplayer && AwayTeamCoordinator.IsEligibleCrewMember(b),
                IsChecked = static (b, _) => b != null && AwayTeamCoordinator.TryGetRole(b, out var r) && r == AwayTeamRole.Support,
                GetAssignmentBadge = ResolveBotBadge,
                GetDynamicDescription = BuildSupportDescription,
                Execute = static ctx =>
                {
                    if (ctx.TargetBot != null)
                    {
                        AwayTeamCoordinator.AssignOrToggle(ctx.TargetBot, AwayTeamRole.Support);
                    }
                }
            }
        };

        if (AwayTeamCoordinator.MemberCount > 0)
        {
            list.Add(new ExtendedCommand
            {
                Id = AwayTeamDisbandCommandId,
                NameKey = "improvedbots.command.awayteam.disband",
                DescriptionKey = "improvedbots.command.awayteam.disband.description",
                FallbackName = "Disband away team",
                Icon = ExtendedCommandDefaults.AwayTeamDisbandIcon,
                Color = DisbandNodeColor,
                Order = 3,
                RequireHearable = false,
                RequiresTargetBot = false,
                GetDynamicDescription = BuildDisbandDescription,
                Execute = static ctx => AwayTeamCoordinator.Disband(ctx.TargetBot ?? ctx.Issuer)
            });
        }

        return list;
    }

    private static string? BuildSecurityDescription(Character? targetBot, Character? issuer)
    {
        if (targetBot != null &&
            AwayTeamCoordinator.TryGetRole(targetBot, out var role) &&
            role == AwayTeamRole.Security)
        {
            return Localization.Get(
                "improvedbots.command.awayteam.security.active.description",
                "Currently assigned as away team Security. Click to remove from the away team.");
        }

        string range = ((int)MathF.Round(AwayTeamSettings.AttackRangeMeters)).ToString(CultureInfo.InvariantCulture);
        string formatted = Localization.GetFormatted(
            "improvedbots.command.awayteam.security.description",
            ("[range]", range)).Value;

        return string.IsNullOrWhiteSpace(formatted)
            ? $"Assign to the away team as Security. Actively engages enemies within {range} m of the leader or hold position."
            : formatted;
    }

    private static string? BuildSupportDescription(Character? targetBot, Character? issuer)
    {
        if (targetBot != null &&
            AwayTeamCoordinator.TryGetRole(targetBot, out var role) &&
            role == AwayTeamRole.Support)
        {
            return Localization.Get(
                "improvedbots.command.awayteam.support.active.description",
                "Currently assigned as away team Support. Click to remove from the away team.");
        }

        return Localization.Get(
            "improvedbots.command.awayteam.support.description",
            "Assign to the away team as Support. Follows or holds position and fights back defensively when threatened.");
    }

    private static string? BuildDisbandDescription(Character? targetBot, Character? issuer)
    {
        string count = AwayTeamCoordinator.MemberCount.ToString(CultureInfo.InvariantCulture);
        string formatted = Localization.GetFormatted(
            "improvedbots.command.awayteam.disband.description",
            ("[count]", count)).Value;

        return string.IsNullOrWhiteSpace(formatted)
            ? $"Remove all crew members ({count}) from the away team and restore their previous orders."
            : formatted;
    }
}
