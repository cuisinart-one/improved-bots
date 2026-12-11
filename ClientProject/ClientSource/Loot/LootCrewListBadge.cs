using ImprovedBots.Client.Commands;
using ImprovedBots.Client.UI;
using ImprovedBots.Commands;
using ImprovedBots.Loot;
using Barotrauma;

namespace ImprovedBots.Client.Loot;

/// <summary>
/// Registers the Looter crew-list badge with the shared <see cref="CrewListBadgeManager"/>.
/// Right-clicking the badge unassigns the bot (triggering drop-off of any carried loot first).
/// </summary>
internal static class LootCrewListBadge
{
    public const string ProviderId = "improvedbots.loot";
    public const string BadgeUserData = "improvedbots.loot.badge";

    private static bool _applied;

    public static void Apply()
    {
        if (_applied) { return; }
        _applied = true;

        CrewListBadgeManager.RegisterProvider(new CrewListBadgeProvider
        {
            Id = ProviderId,
            UserData = BadgeUserData,
            Order = 20,
            Resolve = ResolveBadge
        });

        LootCoordinator.RosterChanged += RefreshAllCrewEntries;
    }

    public static void Remove()
    {
        if (!_applied) { return; }
        _applied = false;

        LootCoordinator.RosterChanged -= RefreshAllCrewEntries;
        CrewListBadgeManager.UnregisterProvider(ProviderId);
    }

    public static void RefreshAllCrewEntries() => CrewListBadgeManager.RefreshAll();

    private static CrewListBadge? ResolveBadge(Character character)
    {
        if (!LootSettings.Enabled ||
            character == null ||
            character.Removed ||
            !LootCoordinator.IsLooter(character))
        {
            return null;
        }

        var sprite = ExtendedCommandIconCache.GetSprite(ExtendedCommandDefaults.LootIcon);
        if (sprite == null) { return null; }

        LocalizedString tooltip = Localization.Get(
            "improvedbots.loot.badge.tooltip",
            "Looter (right-click to unassign)");

        return new CrewListBadge(
            sprite,
            LootMenu.LootBadgeColor,
            tooltip,
            OnRightClick: static c =>
            {
                if (c.Removed || !LootCoordinator.IsLooter(c))
                {
                    return false;
                }

                LootNetworking.RequestSetLooter(c, Character.Controlled, assign: false);
                return true;
            });
    }
}
