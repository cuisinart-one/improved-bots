using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Commands;

/// <summary>
/// Shared defaults for the extended bot command menu.
/// </summary>
public static class ExtendedCommandDefaults
{
    public const string DefaultIconAtlasPath = "Content/UI/ExtendedCommandIcons.png";

    /// <summary>
    /// Warm gold accent color used by the extended command menu category and default subcommands.
    /// Distinct from Barotrauma's built-in category colors (red-orange, purple, orange, blue, mint).
    /// </summary>
    public static readonly Color MenuColor = new(245, 224, 96, 250);

    public static readonly ExtendedCommandIcon MenuCategoryIcon =
        new(DefaultIconAtlasPath, new Rectangle(0, 0, 128, 128));

    public static readonly ExtendedCommandIcon LoadoutsIcon =
        new(DefaultIconAtlasPath, new Rectangle(256, 0, 128, 128));

    public static readonly ExtendedCommandIcon GearUpIcon =
        new(DefaultIconAtlasPath, new Rectangle(384, 0, 128, 128));

    public static readonly ExtendedCommandIcon AutoBuildIcon =
        new(DefaultIconAtlasPath, new Rectangle(0, 128, 128, 128));

    public static readonly ExtendedCommandIcon EditIcon =
        new(DefaultIconAtlasPath, new Rectangle(128, 128, 128, 128));

    public static readonly ExtendedCommandIcon LoadoutPresetIcon =
        new(DefaultIconAtlasPath, new Rectangle(256, 128, 128, 128));

    public static readonly ExtendedCommandIcon LootCorpsesIcon =
        new(DefaultIconAtlasPath, new Rectangle(384, 128, 128, 128));

    public static readonly ExtendedCommandIcon LootIcon =
        new(DefaultIconAtlasPath, new Rectangle(0, 256, 128, 128));

    public static readonly ExtendedCommandIcon DontLootIcon =
        new(DefaultIconAtlasPath, new Rectangle(128, 256, 128, 128));

    public static readonly ExtendedCommandIcon AwayTeamIcon =
        new(DefaultIconAtlasPath, new Rectangle(0, 384, 128, 128));

    public static readonly ExtendedCommandIcon AwayTeamDisbandIcon =
        new(DefaultIconAtlasPath, new Rectangle(128, 384, 128, 128));

    /// <summary>
    /// Shared glowing crew-list mission badge icon for any ImprovedBots "bot is busy" activity
    /// (mine resources, loot, gear up, auto-build, etc.). Also used by the Mine resources radial command.
    /// </summary>
    public static readonly ExtendedCommandIcon MissionIcon =
        new("Content/UI/MissionIcon.png", new Rectangle(0, 0, 128, 128));
}

/// <summary>
/// Describes a sprite icon for an extended command menu entry.
/// </summary>
public readonly record struct ExtendedCommandIcon(
    string RelativePath,
    Rectangle? SourceRect = null,
    bool IsVanillaPath = false);

/// <summary>
/// Execution context passed to an <see cref="ExtendedCommand"/> when invoked for a specific bot (or null for bot-independent actions).
/// </summary>
public sealed class ExtendedCommandContext
{
    public Character? TargetBot { get; }
    public Character? Issuer { get; }
    public CrewManager? CrewManager { get; }

    public ExtendedCommandContext(Character? targetBot, Character? issuer, CrewManager? crewManager)
    {
        TargetBot = targetBot;
        Issuer = issuer;
        CrewManager = crewManager;
    }
}

/// <summary>
/// Defines a command (or nested submenu) inside the extended bot command menu.
/// </summary>
public sealed class ExtendedCommand
{
    public required Identifier Id { get; init; }
    public required string NameKey { get; init; }
    public string? LiteralDisplayName { get; init; }
    public string? DescriptionKey { get; init; }
    public string? FallbackName { get; init; }
    public required ExtendedCommandIcon Icon { get; init; }
    public ExtendedCommandIcon? CheckedIcon { get; init; }
    public Color Color { get; init; } = ExtendedCommandDefaults.MenuColor;
    public Color? CheckedColor { get; init; }

    /// <summary>
    /// Optional callback for dynamically choosing the command's radial icon for a given target bot.
    /// </summary>
    public Func<Character?, Character?, ExtendedCommandIcon?>? GetDynamicIcon { get; init; }

    /// <summary>
    /// Optional callback returning a small badge icon + tint color to render on bot-assignment ring nodes.
    /// </summary>
    public Func<Character, Character?, (ExtendedCommandIcon Icon, Color Color)?>? GetAssignmentBadge { get; init; }

    /// <summary>
    /// Lower values appear earlier in the radial menu. Ties are broken by <see cref="Id"/>.
    /// </summary>
    public int Order { get; init; }

    /// <summary>
    /// When true, the command is disabled if the target bot cannot currently hear the issuer.
    /// </summary>
    public bool RequireHearable { get; init; } = true;

    /// <summary>
    /// When false, invoking this command from the general command menu executes immediately without prompting for a bot.
    /// </summary>
    public bool RequiresTargetBot { get; init; } = true;

    /// <summary>
    /// Optional predicate controlling whether this command is shown for a given bot.
    /// </summary>
    public Func<Character, Character?, bool>? IsVisible { get; init; }

    /// <summary>
    /// Optional predicate controlling whether this command is enabled (clickable) for a given bot.
    /// </summary>
    public Func<Character?, Character?, bool>? IsEnabled { get; init; }

    /// <summary>
    /// Optional predicate controlling whether this command displays a checked state (e.g. an active toggle).
    /// </summary>
    public Func<Character?, Character?, bool>? IsChecked { get; init; }

    /// <summary>
    /// Optional localization key for the tooltip shown when <see cref="IsEnabled"/> returns false.
    /// </summary>
    public Func<Character?, Character?, string?>? GetDisabledReasonKey { get; init; }

    /// <summary>
    /// Optional callback for computing a dynamic description/tooltip for a given target bot.
    /// </summary>
    public Func<Character?, Character?, string?>? GetDynamicDescription { get; init; }

    /// <summary>
    /// Action executed when a leaf command is clicked or triggered via hotkey.
    /// </summary>
    public Action<ExtendedCommandContext>? Execute { get; init; }

    /// <summary>
    /// Optional provider for nested subcommands. When set, clicking this node expands its subcommands.
    /// </summary>
    public Func<Character, Character?, IReadOnlyList<ExtendedCommand>>? GetSubCommands { get; init; }

    public bool HasSubCommands => GetSubCommands != null;

    public string GetDisplayName() =>
        !string.IsNullOrWhiteSpace(LiteralDisplayName)
            ? LiteralDisplayName
            : Localization.Get(NameKey, FallbackName ?? Id.Value);

    public string? GetDescription()
    {
        if (string.IsNullOrWhiteSpace(DescriptionKey)) { return null; }
        var text = TextManager.Get(DescriptionKey).Value;
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public string? GetDescription(Character? targetBot, Character? issuer) =>
        GetDynamicDescription?.Invoke(targetBot, issuer) ?? GetDescription();
}
