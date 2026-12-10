using System.Reflection;
using ImprovedBots.AwayTeam;
using ImprovedBots.Client.Commands;
using ImprovedBots.Commands;
using ImprovedBots.Core.AwayTeam;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.AwayTeam;

/// <summary>
/// Renders a small Security / Support role badge on top-left CrewManager crew-list rows for away-team members
/// (including the currently controlled leader) with event-driven updates and zero per-frame allocations.
/// </summary>
internal static class AwayTeamCrewListHud
{
    public const string BadgeUserData = "improvedbots.awayteam.badge";

    private static readonly FieldInfo? CrewListField = AccessTools.Field(typeof(CrewManager), "crewList");

    private static Harmony? _harmony;

    public static void Apply()
    {
        if (_harmony != null) { return; }

        _harmony = new Harmony("ImprovedBots.Client.AwayTeamCrewListHud");

        var addCharacterMethod = AccessTools.Method(
            typeof(CrewManager),
            nameof(CrewManager.AddCharacterToCrewList),
            new[] { typeof(Character) });
        if (addCharacterMethod != null)
        {
            _harmony.Patch(
                addCharacterMethod,
                postfix: new HarmonyMethod(typeof(AwayTeamCrewListHud), nameof(AddCharacterToCrewListPostfix)));
        }

        AwayTeamCoordinator.RosterChanged += RefreshAllCrewEntries;
        RefreshAllCrewEntries();
    }

    public static void Remove()
    {
        AwayTeamCoordinator.RosterChanged -= RefreshAllCrewEntries;

        RemoveAllBadges();

        _harmony?.UnpatchSelf();
        _harmony = null;
    }

    public static void RefreshAllCrewEntries()
    {
        var crewManager = GameMain.GameSession?.CrewManager;
        if (crewManager == null) { return; }
        if (CrewListField?.GetValue(crewManager) is not GUIListBox crewList) { return; }

        foreach (var child in crewList.Content.Children)
        {
            if (child?.UserData is Character character)
            {
                EnsureAndSyncBadge(child, character);
            }
        }
    }

    private static void RemoveAllBadges()
    {
        var crewManager = GameMain.GameSession?.CrewManager;
        if (crewManager == null) { return; }
        if (CrewListField?.GetValue(crewManager) is not GUIListBox crewList) { return; }

        foreach (var child in crewList.Content.Children)
        {
            var extraIcons = FindExtraIconsFrame(child);
            var existing = extraIcons?.GetChildByUserData(BadgeUserData);
            if (existing != null && extraIcons != null)
            {
                extraIcons.RemoveChild(existing);
            }
        }
    }

    private static void AddCharacterToCrewListPostfix(Character character, GUIComponent __result)
    {
        if (__result == null || character == null) { return; }
        EnsureAndSyncBadge(__result, character);
    }

    private static void EnsureAndSyncBadge(GUIComponent rowComponent, Character character)
    {
        var extraIcons = FindExtraIconsFrame(rowComponent);
        if (extraIcons == null) { return; }

        var badgeImage = extraIcons.GetChildByUserData(BadgeUserData) as GUIImage;

        if (!GameMain.IsSingleplayer || !AwayTeamCoordinator.TryGetRole(character, out var role))
        {
            if (badgeImage != null)
            {
                badgeImage.Visible = false;
            }
            return;
        }

        var iconDesc = role == AwayTeamRole.Security
            ? ExtendedCommandDefaults.AwayTeamSecurityIcon
            : ExtendedCommandDefaults.AwayTeamSupportIcon;
        var sprite = ExtendedCommandIconCache.GetSprite(iconDesc);
        if (sprite == null) { return; }

        Color color = role == AwayTeamRole.Security
            ? AwayTeamMenu.SecurityBadgeColor
            : AwayTeamMenu.SupportBadgeColor;

        string roleName = AwayTeamMenu.GetLocalizedRoleName(role);
        string tooltipStr = Localization.GetFormatted(
            "improvedbots.awayteam.badge.tooltip",
            ("[role]", roleName)).Value;
        LocalizedString tooltip = string.IsNullOrWhiteSpace(tooltipStr)
            ? $"Away team: {roleName}"
            : tooltipStr;

        if (badgeImage == null)
        {
            badgeImage = new GUIImage(
                new RectTransform(new Vector2(0.85f), extraIcons.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.Smallest),
                sprite,
                scaleToFit: true)
            {
                CanBeFocused = true,
                UserData = BadgeUserData
            };
        }

        badgeImage.Sprite = sprite;
        badgeImage.Color = color;
        badgeImage.HoverColor = color;
        badgeImage.PressedColor = color;
        badgeImage.SelectedColor = color;
        badgeImage.ToolTip = tooltip;
        badgeImage.OnSecondaryClicked = (_, _) =>
        {
            if (!GameMain.IsSingleplayer || character.Removed || !AwayTeamCoordinator.IsMember(character))
            {
                return false;
            }

            return AwayTeamCoordinator.RemoveMember(character, restoreOrders: true, speak: true);
        };
        badgeImage.Visible = true;
    }

    private static GUIComponent? FindExtraIconsFrame(GUIComponent? rowComponent) =>
        rowComponent?
            .FindChild(static c => c is GUILayoutGroup)?
            .GetChildByUserData("extraicons");
}
