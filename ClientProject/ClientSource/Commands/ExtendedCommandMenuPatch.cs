using System.Collections;
using System.Reflection;
using ImprovedBots.Commands;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace ImprovedBots.Client.Commands;

/// <summary>
/// Marker userdata placed on the Extended Command Menu category node (or a nested submenu node).
/// <see cref="TargetBot"/> is null when opened from the general (non-character-specific) command menu.
/// </summary>
internal sealed class ExtendedMenuNodeData
{
    public Character? TargetBot { get; }
    public ExtendedCommand? ParentCommand { get; }

    public ExtendedMenuNodeData(Character? targetBot, ExtendedCommand? parentCommand = null)
    {
        TargetBot = targetBot;
        ParentCommand = parentCommand;
    }
}

/// <summary>
/// Marker userdata placed on an individual extended subcommand node.
/// </summary>
internal sealed class ExtendedCommandNodeData
{
    public Character? TargetBot { get; }
    public ExtendedCommand Command { get; }

    public ExtendedCommandNodeData(Character? targetBot, ExtendedCommand command)
    {
        TargetBot = targetBot;
        Command = command;
    }
}

/// <summary>
/// Marker userdata used when navigating from an extended subcommand to the bot-selection ring
/// (when the menu was opened without a pre-selected character context).
/// </summary>
internal sealed class ExtendedBotAssignmentNodeData
{
    public ExtendedCommand Command { get; }

    public ExtendedBotAssignmentNodeData(ExtendedCommand command)
    {
        Command = command;
    }
}

/// <summary>
/// Integrates the extensible bot command menu into Barotrauma's radial <see cref="CrewManager"/> command UI.
/// </summary>
internal static class ExtendedCommandMenuPatch
{
    private const float CommandNodeAnimDuration = 0.2f;
    private const float NodeColorMultiplier = 0.75f;

    private static Harmony? _harmony;

    // Reflected private members of CrewManager
    private static readonly FieldInfo? CommandFrameField = AccessTools.Field(typeof(CrewManager), "commandFrame");
    private static readonly FieldInfo? CharacterContextField = AccessTools.Field(typeof(CrewManager), "characterContext");
    private static readonly FieldInfo? AvailableCategoriesField = AccessTools.Field(typeof(CrewManager), "availableCategories");
    private static readonly FieldInfo? NodeDistanceField = AccessTools.Field(typeof(CrewManager), "nodeDistance");
    private static readonly FieldInfo? NodeSizeField = AccessTools.Field(typeof(CrewManager), "nodeSize");
    private static readonly FieldInfo? AssignmentNodeSizeField = AccessTools.Field(typeof(CrewManager), "assignmentNodeSize");
    private static readonly FieldInfo? OptionNodesField = AccessTools.Field(typeof(CrewManager), "optionNodes");
    private static readonly FieldInfo? CharactersField = AccessTools.Field(typeof(CrewManager), "characters");

#pragma warning disable BHA0001 // CrewManager.OptionNode is a private nested class stripped from non-publicized reference assemblies.
    private static readonly Type? OptionNodeType = AccessTools.Inner(typeof(CrewManager), "OptionNode");
#pragma warning restore BHA0001
    private static readonly ConstructorInfo? OptionNodeCtor = OptionNodeType != null
        ? AccessTools.Constructor(OptionNodeType, new[] { typeof(GUIButton), typeof(Keys) })
        : null;

    private static readonly MethodInfo? CreateOrderCategoryNodeMethod = AccessTools.Method(
        typeof(CrewManager), "CreateOrderCategoryNode", new[] { typeof(OrderCategory), typeof(Point), typeof(int) });
    private static readonly MethodInfo? CreateNodeIconMethod = AccessTools.Method(
        typeof(CrewManager), "CreateNodeIcon", new[] { typeof(Vector2), typeof(RectTransform), typeof(Sprite), typeof(Color), typeof(LocalizedString) });
    private static readonly MethodInfo? CreateHotkeyIconMethod = AccessTools.Method(
        typeof(CrewManager), "CreateHotkeyIcon", new[] { typeof(RectTransform), typeof(int), typeof(bool) });
    private static readonly MethodInfo? CreateBlockIconMethod = AccessTools.Method(
        typeof(CrewManager), "CreateBlockIcon", new[] { typeof(RectTransform), typeof(LocalizedString) });
    private static readonly MethodInfo? NavigateForwardMethod = AccessTools.Method(
        typeof(CrewManager), "NavigateForward", new[] { typeof(GUIButton), typeof(object) });
    private static readonly MethodInfo? CanCharacterBeHeardMethod = AccessTools.Method(
        typeof(CrewManager), "CanCharacterBeHeard");
    private static readonly MethodInfo? GetCircumferencePointCountMethod = AccessTools.Method(
        typeof(CrewManager), "GetCircumferencePointCount", new[] { typeof(int) });
    private static readonly MethodInfo? GetFirstNodeAngleMethod = AccessTools.Method(
        typeof(CrewManager), "GetFirstNodeAngle", new[] { typeof(int) });
    private static readonly MethodInfo? GetAssignmentNodeOffsetsMethod = AccessTools.Method(
        typeof(CrewManager), "GetAssignmentNodeOffsets", new[] { typeof(int), typeof(bool) });
    private static readonly MethodInfo? GetOrderableFriendlyNPCsMethod = AccessTools.Method(
        typeof(CrewManager), "GetOrderableFriendlyNPCs");

    public static void Apply()
    {
        if (_harmony != null) { return; }

        _harmony = new Harmony("ImprovedBots.Client.ExtendedCommandMenu");

        var createCategoryNodes = AccessTools.Method(typeof(CrewManager), "CreateOrderCategoryNodes");
        var createNodes = AccessTools.Method(typeof(CrewManager), "CreateNodes", new[] { typeof(object) });

        if (createCategoryNodes == null || createNodes == null)
        {
            Plugin.DebugConsole.NewMessage("[ImprovedBots] Failed to locate CrewManager command menu methods for patching.", Color.Red);
            return;
        }

        _harmony.Patch(
            createCategoryNodes,
            prefix: new HarmonyMethod(typeof(ExtendedCommandMenuPatch), nameof(CreateOrderCategoryNodesPrefix)));

        _harmony.Patch(
            createNodes,
            prefix: new HarmonyMethod(typeof(ExtendedCommandMenuPatch), nameof(CreateNodesPrefix)));
    }

    public static void Remove()
    {
        _harmony?.UnpatchSelf();
        _harmony = null;
        ExtendedCommandIconCache.Clear();
    }

    private static bool CreateOrderCategoryNodesPrefix(CrewManager __instance)
    {
        var targetBot = CharacterContextField?.GetValue(__instance) as Character;
        if (targetBot != null)
        {
            if (targetBot.Removed || targetBot.IsDead || (!targetBot.IsBot && !GameMain.IsSingleplayer))
            {
                return true;
            }

            if (ExtendedCommandRegistry.GetVisibleCommands(targetBot, Character.Controlled).Count == 0)
            {
                return true;
            }
        }
        else
        {
            // Opened from the general command menu (e.g. middle-clicking on the sub):
            // show Extended Commands if there is at least one bot-independent command or assignable bot command.
            var bots = GetAssignableBots(__instance);
            bool hasGeneralCommands = ExtendedCommandRegistry.GetBotIndependentCommands(Character.Controlled).Count > 0;
            if (!hasGeneralCommands && (bots.Count == 0 || ExtendedCommandRegistry.GetVisibleCommandsForAnyBot(bots, Character.Controlled).Count == 0))
            {
                return true;
            }
        }

        var availableCategories = AvailableCategoriesField?.GetValue(__instance) as List<OrderCategory>;
        var commandFrame = CommandFrameField?.GetValue(__instance) as GUIFrame;
        if (availableCategories == null || commandFrame == null ||
            CreateOrderCategoryNodeMethod == null ||
            GetCircumferencePointCountMethod == null ||
            GetFirstNodeAngleMethod == null)
        {
            return true;
        }

        int nodeDistance = (int)(NodeDistanceField?.GetValue(__instance) ?? (int)(150 * GUI.Scale));
        int totalCount = availableCategories.Count + 1;

        int pointCount = (int)GetCircumferencePointCountMethod.Invoke(__instance, new object[] { totalCount })!;
        float firstAngle = (float)GetFirstNodeAngleMethod.Invoke(__instance, new object[] { totalCount })!;

        var offsets = MathUtils.GetPointsOnCircumference(Vector2.Zero, nodeDistance, pointCount, firstAngle);

        int offsetIndex = 0;
        foreach (var category in availableCategories)
        {
            CreateOrderCategoryNodeMethod.Invoke(__instance, new object[]
            {
                category,
                offsets[offsetIndex++].ToPoint(),
                offsetIndex
            });
        }

        CreateExtendedMenuCategoryNode(__instance, commandFrame, targetBot, offsets[offsetIndex++].ToPoint(), offsetIndex);
        return false;
    }

    private static bool CreateNodesPrefix(CrewManager __instance, object userData, ref bool __result)
    {
        if (userData is ExtendedMenuNodeData menuData)
        {
            CreateExtendedSubCommandNodes(__instance, menuData);
            __result = true;
            return false;
        }

        if (userData is ExtendedBotAssignmentNodeData assignmentData)
        {
            CreateExtendedBotAssignmentNodes(__instance, assignmentData);
            __result = true;
            return false;
        }

        return true;
    }

    private static void CreateExtendedMenuCategoryNode(
        CrewManager crewManager,
        GUIFrame commandFrame,
        Character? targetBot,
        Point offset,
        int hotkey)
    {
        var nodeSize = (Point)(NodeSizeField?.GetValue(crewManager) ?? new Point((int)(100 * GUI.Scale)));
        var menuData = new ExtendedMenuNodeData(targetBot);

        var node = new GUIButton(
            new RectTransform(nodeSize, parent: commandFrame.RectTransform, anchor: Anchor.Center),
            style: null)
        {
            UserData = menuData,
            OnClicked = (button, data) => InvokeNavigateForward(crewManager, button, data)
        };

        node.RectTransform.MoveOverTime(offset, CommandNodeAnimDuration);

        var sprite = ExtendedCommandIconCache.GetSprite(ExtendedCommandDefaults.MenuCategoryIcon);
        var title = Localization.Get("improvedbots.commandmenu.title", "Extended Commands");
        var description = TextManager.Get("improvedbots.commandmenu.description").Value;
        LocalizedString tooltip = string.IsNullOrWhiteSpace(description) ? title : $"{title}\n{description}";

        if (sprite != null && CreateNodeIconMethod != null)
        {
            CreateNodeIconMethod.Invoke(crewManager, new object[]
            {
                Vector2.One,
                node.RectTransform,
                sprite,
                ExtendedCommandDefaults.MenuColor,
                tooltip
            });
        }

        int keyDigit = hotkey % 10;
        CreateHotkeyIconMethod?.Invoke(crewManager, new object[] { node.RectTransform, keyDigit, false });
        AddOptionNode(crewManager, node, Keys.D0 + keyDigit);
    }

    private static void CreateExtendedSubCommandNodes(CrewManager crewManager, ExtendedMenuNodeData menuData)
    {
        var commandFrame = CommandFrameField?.GetValue(crewManager) as GUIFrame;
        if (commandFrame == null ||
            GetCircumferencePointCountMethod == null ||
            GetFirstNodeAngleMethod == null)
        {
            return;
        }

        var targetBot = menuData.TargetBot;
        var issuer = Character.Controlled;

        IReadOnlyList<ExtendedCommand> commands;
        if (targetBot != null)
        {
            commands = menuData.ParentCommand?.GetSubCommands != null
                ? menuData.ParentCommand.GetSubCommands(targetBot, issuer)
                : ExtendedCommandRegistry.GetVisibleCommands(targetBot, issuer);
        }
        else
        {
            var bots = GetAssignableBots(crewManager);
            commands = menuData.ParentCommand?.GetSubCommands != null
                ? bots.SelectMany(b => menuData.ParentCommand.GetSubCommands(b, issuer))
                    .DistinctBy(c => c.Id)
                    .OrderBy(c => c.Order)
                    .ThenBy(c => c.Id.Value, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : ExtendedCommandRegistry.GetVisibleCommandsForAnyBot(bots, issuer)
                    .Concat(ExtendedCommandRegistry.GetBotIndependentCommands(issuer))
                    .DistinctBy(c => c.Id)
                    .OrderBy(c => c.Order)
                    .ThenBy(c => c.Id.Value, StringComparer.OrdinalIgnoreCase)
                    .ToList();
        }

        if (commands.Count == 0) { return; }

        int nodeDistance = (int)(NodeDistanceField?.GetValue(crewManager) ?? (int)(150 * GUI.Scale));
        var nodeSize = (Point)(NodeSizeField?.GetValue(crewManager) ?? new Point((int)(100 * GUI.Scale)));

        int pointCount = (int)GetCircumferencePointCountMethod.Invoke(crewManager, new object[] { commands.Count })!;
        float firstAngle = (float)GetFirstNodeAngleMethod.Invoke(crewManager, new object[] { commands.Count })!;
        var offsets = MathUtils.GetPointsOnCircumference(Vector2.Zero, nodeDistance, pointCount, firstAngle);

        bool canBeHeard = CanCharacterBeHeardMethod == null || (bool)CanCharacterBeHeardMethod.Invoke(crewManager, null)!;

        for (int i = 0; i < commands.Count; i++)
        {
            var command = commands[i];
            int keyDigit = (i + 1) % 10;

            bool customDisabled = command.IsEnabled != null && !command.IsEnabled(targetBot, issuer);
            bool hearBlocked = command.RequireHearable && !canBeHeard;
            bool disableNode = customDisabled || hearBlocked;

            var node = CreateSubCommandNode(
                crewManager,
                commandFrame,
                nodeSize,
                offsets[i].ToPoint(),
                targetBot,
                command,
                keyDigit,
                disableNode,
                customDisabled);

            AddOptionNode(crewManager, node, !disableNode ? Keys.D0 + keyDigit : Keys.None);
        }
    }

    private static GUIButton CreateSubCommandNode(
        CrewManager crewManager,
        GUIFrame commandFrame,
        Point nodeSize,
        Point offset,
        Character? targetBot,
        ExtendedCommand command,
        int hotkey,
        bool disableNode,
        bool customDisabled)
    {
        var node = new GUIButton(
            new RectTransform(nodeSize, parent: commandFrame.RectTransform, anchor: Anchor.Center),
            style: null)
        {
            UserData = new ExtendedCommandNodeData(targetBot, command)
        };

        node.RectTransform.MoveOverTime(offset, CommandNodeAnimDuration);

        node.OnClicked = (button, _) =>
        {
            if (disableNode || !CrewManager.CanIssueOrders) { return false; }

            if (command.HasSubCommands)
            {
                return InvokeNavigateForward(crewManager, button, new ExtendedMenuNodeData(targetBot, command));
            }

            if (targetBot == null)
            {
                if (!command.RequiresTargetBot)
                {
                    ExecuteCommandForBot(crewManager, null, command);
                    return true;
                }
                return InvokeNavigateForward(crewManager, button, new ExtendedBotAssignmentNodeData(command));
            }

            ExecuteCommandForBot(crewManager, targetBot, command);
            return true;
        };

        bool isChecked = command.IsChecked?.Invoke(targetBot, Character.Controlled) == true;
        Color nodeColor = isChecked ? (command.CheckedColor ?? Color.LightGreen) : command.Color;
        var baseTitle = command.GetDisplayName();
        var title = isChecked ? $"✓ {baseTitle}" : baseTitle;
        var description = command.GetDescription(targetBot, Character.Controlled);
        LocalizedString tooltip = string.IsNullOrWhiteSpace(description) ? title : $"{title}\n{description}";

        GUIImage? icon = null;
        var resolvedIcon = command.GetDynamicIcon?.Invoke(targetBot, Character.Controlled)
            ?? (isChecked && command.CheckedIcon.HasValue ? command.CheckedIcon.Value : command.Icon);
        var sprite = ExtendedCommandIconCache.GetSprite(resolvedIcon);
        if (sprite != null && CreateNodeIconMethod != null)
        {
            icon = CreateNodeIconMethod.Invoke(crewManager, new object[]
            {
                Vector2.One,
                node.RectTransform,
                sprite,
                nodeColor,
                tooltip
            }) as GUIImage;
        }

        var labelWidth = (int)(1.6f * nodeSize.X);
        var font = GUIStyle.SmallFont;
        new GUITextBlock(
            new RectTransform(new Point(labelWidth, 0), parent: node.RectTransform, anchor: Anchor.TopCenter, pivot: Pivot.BottomCenter)
            {
                RelativeOffset = new Vector2(0f, -0.1f)
            },
            ToolBox.LimitString(title, font, labelWidth),
            textColor: nodeColor * NodeColorMultiplier,
            font: font,
            textAlignment: Alignment.Center,
            style: null)
        {
            CanBeFocused = false,
            HoverTextColor = nodeColor
        };

        if (disableNode)
        {
            node.CanBeFocused = false;
            if (icon != null) { icon.CanBeFocused = false; }

            LocalizedString reason;
            if (customDisabled)
            {
                var key = command.GetDisabledReasonKey?.Invoke(targetBot, Character.Controlled);
                reason = !string.IsNullOrWhiteSpace(key)
                    ? TextManager.Get(key)
                    : TextManager.Get("commandui.novalidtargets");
            }
            else
            {
                reason = TextManager.Get(targetBot == null ? "nocharactercanhear" : "thischaractercanthear");
            }

            CreateBlockIconMethod?.Invoke(crewManager, new object[] { node.RectTransform, reason });
        }
        else if (hotkey >= 0)
        {
            CreateHotkeyIconMethod?.Invoke(crewManager, new object[] { node.RectTransform, hotkey, false });
        }

        return node;
    }

    private static void CreateExtendedBotAssignmentNodes(CrewManager crewManager, ExtendedBotAssignmentNodeData assignmentData)
    {
        var commandFrame = CommandFrameField?.GetValue(crewManager) as GUIFrame;
        if (commandFrame == null) { return; }

        var issuer = Character.Controlled;
        var command = assignmentData.Command;
        var bots = GetAssignableBots(crewManager)
            .Where(b => command.IsVisible == null || command.IsVisible(b, issuer))
            .OrderBy(b => b.Info?.DisplayName ?? b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (bots.Count == 0) { return; }

        var assignmentSize = (Point)(AssignmentNodeSizeField?.GetValue(crewManager) ?? new Point((int)(64 * GUI.Scale)));
        int maxDirect = Math.Min(bots.Count, 9);

        Vector2[] offsets;
        if (GetAssignmentNodeOffsetsMethod != null && maxDirect <= 5)
        {
            offsets = (Vector2[])GetAssignmentNodeOffsetsMethod.Invoke(crewManager, new object[] { maxDirect, true })!;
        }
        else if (GetCircumferencePointCountMethod != null && GetFirstNodeAngleMethod != null)
        {
            int nodeDistance = (int)(NodeDistanceField?.GetValue(crewManager) ?? (int)(150 * GUI.Scale));
            int pointCount = (int)GetCircumferencePointCountMethod.Invoke(crewManager, new object[] { maxDirect })!;
            float firstAngle = (float)GetFirstNodeAngleMethod.Invoke(crewManager, new object[] { maxDirect })!;
            offsets = MathUtils.GetPointsOnCircumference(Vector2.Zero, (int)(1.25f * nodeDistance), pointCount, firstAngle);
        }
        else
        {
            return;
        }

        for (int i = 0; i < maxDirect; i++)
        {
            var bot = bots[i];
            int keyDigit = (i + 1) % 10;
            CreateBotAssignmentNode(crewManager, commandFrame, assignmentSize, offsets[i].ToPoint(), bot, command, keyDigit);
        }
    }

    private static void CreateBotAssignmentNode(
        CrewManager crewManager,
        GUIFrame commandFrame,
        Point assignmentNodeSize,
        Point offset,
        Character bot,
        ExtendedCommand command,
        int hotkey)
    {
        var issuer = Character.Controlled;
        bool canHear = issuer == null || bot.CanHearCharacter(issuer);
        bool customDisabled = command.IsEnabled != null && !command.IsEnabled(bot, issuer);
        bool disableNode = customDisabled || (command.RequireHearable && !canHear);

        var node = new GUIButton(
            new RectTransform(assignmentNodeSize, parent: commandFrame.RectTransform, anchor: Anchor.Center),
            style: null)
        {
            UserData = bot,
            OnClicked = (_, _) =>
            {
                if (disableNode || !CrewManager.CanIssueOrders) { return false; }
                ExecuteCommandForBot(crewManager, bot, command);
                return true;
            }
        };

        node.RectTransform.MoveOverTime(offset, CommandNodeAnimDuration);

        var jobColor = bot.Info?.Job?.Prefab?.UIColor ?? Color.White;
        var container = new GUIImage(
            new RectTransform(new Vector2(1.2f), node.RectTransform, anchor: Anchor.Center),
            "CommandIdleNode",
            scaleToFit: true)
        {
            Color = jobColor * NodeColorMultiplier,
            HoverColor = jobColor,
            PressedColor = jobColor,
            SelectedColor = jobColor,
            UserData = "colorsource"
        };

        var displayName = bot.Info?.DisplayName ?? bot.Name;
        var width = (int)(1.8f * assignmentNodeSize.X);
        var font = GUIStyle.SmallFont;
        new GUITextBlock(
            new RectTransform(new Point(width, 0), parent: node.RectTransform, anchor: Anchor.TopCenter, pivot: Pivot.BottomCenter)
            {
                RelativeOffset = new Vector2(0f, -0.25f)
            },
            ToolBox.LimitString(displayName, font, width),
            textColor: jobColor * NodeColorMultiplier,
            font: font,
            textAlignment: Alignment.Center,
            style: null)
        {
            CanBeFocused = false,
            ForceUpperCase = ForceUpperCase.Yes,
            HoverTextColor = jobColor
        };

        if (bot.Info?.Job?.Prefab?.IconSmall is Sprite smallJobIcon)
        {
            new GUIImage(
                new RectTransform(new Vector2(0.4f), node.RectTransform, anchor: Anchor.TopCenter, pivot: Pivot.Center)
                {
                    RelativeOffset = new Vector2(0.0f, -((container.RectTransform.RelativeSize.Y - 1) / 2))
                },
                smallJobIcon,
                scaleToFit: true)
            {
                CanBeFocused = false,
                Color = jobColor,
                HoverColor = jobColor
            };
        }

        if (command.GetAssignmentBadge?.Invoke(bot, issuer) is var badge && badge.HasValue)
        {
            var badgeSprite = ExtendedCommandIconCache.GetSprite(badge.Value.Icon);
            if (badgeSprite != null)
            {
                new GUIImage(
                    new RectTransform(new Vector2(0.45f), node.RectTransform, anchor: Anchor.BottomRight, pivot: Pivot.Center)
                    {
                        RelativeOffset = new Vector2(-0.08f, -0.08f)
                    },
                    badgeSprite,
                    scaleToFit: true)
                {
                    CanBeFocused = false,
                    Color = badge.Value.Color,
                    HoverColor = badge.Value.Color
                };
            }
        }

        if (disableNode)
        {
            node.CanBeFocused = container.CanBeFocused = false;
            LocalizedString reason = customDisabled
                ? TextManager.Get(command.GetDisabledReasonKey?.Invoke(bot, issuer) ?? "commandui.novalidtargets")
                : TextManager.Get("thischaractercanthear");
            CreateBlockIconMethod?.Invoke(crewManager, new object[] { node.RectTransform, reason });
        }
        else if (hotkey >= 0)
        {
            CreateHotkeyIconMethod?.Invoke(crewManager, new object[] { node.RectTransform, hotkey, false });
        }

        AddOptionNode(crewManager, node, !disableNode && hotkey >= 0 ? Keys.D0 + hotkey : Keys.None);
    }

    private static void ExecuteCommandForBot(CrewManager crewManager, Character? targetBot, ExtendedCommand command)
    {
        try
        {
            command.Execute?.Invoke(new ExtendedCommandContext(targetBot, Character.Controlled, crewManager));
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[ImprovedBots] Command '{command.Id}' failed: {ex.Message}", Color.Red);
        }

        crewManager.DisableCommandUI();
    }

    private static List<Character> GetAssignableBots(CrewManager crewManager)
    {
        var result = new List<Character>();

        if (CharactersField?.GetValue(crewManager) is IEnumerable<Character> crewChars)
        {
            foreach (var c in crewChars)
            {
                if (c != null && !c.Removed && !c.IsDead && (c.IsBot || GameMain.IsSingleplayer))
                {
                    result.Add(c);
                }
            }
        }

        if (GetOrderableFriendlyNPCsMethod?.Invoke(crewManager, null) is IEnumerable<Character> friendlyNpcs)
        {
            foreach (var c in friendlyNpcs)
            {
                if (c != null && !c.Removed && !c.IsDead && c.IsBot && !result.Contains(c))
                {
                    result.Add(c);
                }
            }
        }

        return result;
    }

    private static bool InvokeNavigateForward(CrewManager crewManager, GUIButton button, object userData)
    {
        if (NavigateForwardMethod == null) { return false; }
        return (bool)NavigateForwardMethod.Invoke(crewManager, new object[] { button, userData })!;
    }

    private static void AddOptionNode(CrewManager crewManager, GUIButton button, Keys key)
    {
        if (OptionNodesField?.GetValue(crewManager) is not IList optionNodes || OptionNodeCtor == null)
        {
            return;
        }

        var optionNode = OptionNodeCtor.Invoke(new object[] { button, key });
        optionNodes.Add(optionNode);
    }
}
