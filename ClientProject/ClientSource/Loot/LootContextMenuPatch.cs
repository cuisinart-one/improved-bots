using System;
using System.Collections;
using System.Reflection;
using ImprovedBots.Client.Commands;
using ImprovedBots.Commands;
using ImprovedBots.Loot;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace ImprovedBots.Client.Loot;

/// <summary>
/// Integrates "Loot this" / "Don't loot this" into Barotrauma's contextual item radial menu
/// (<c>Shift + Middle Click</c> on world items and inside open container/corpse inventories),
/// draws floating world indicators over tagged world items, and renders an inventory-slot side icon
/// (click to untag) on tagged items inside open inventories.
/// </summary>
internal static class LootContextMenuPatch
{
    public const string ContextNodeUserData = "improvedbots.loot.contextnode";

    private const float CommandNodeAnimDuration = 0.2f;
    private const float NodeColorMultiplier = 0.75f;
    private const float WorldIndicatorMaxDistance = 1000f;

    private static readonly Color TagNodeColor = new(245, 200, 75, 250);
    private static readonly Color UntagNodeColor = new(245, 130, 120, 250);

    private static readonly FieldInfo? CommandFrameField = AccessTools.Field(typeof(CrewManager), "commandFrame");
    private static readonly FieldInfo? ItemContextField = AccessTools.Field(typeof(CrewManager), "itemContext");
    private static readonly FieldInfo? NodeDistanceField = AccessTools.Field(typeof(CrewManager), "nodeDistance");
    private static readonly FieldInfo? NodeSizeField = AccessTools.Field(typeof(CrewManager), "nodeSize");
    private static readonly FieldInfo? OptionNodesField = AccessTools.Field(typeof(CrewManager), "optionNodes");
    private static readonly FieldInfo? SlotIconTooltipField = AccessTools.Field(typeof(Inventory), "slotIconTooltip");

#pragma warning disable BHA0001
    private static readonly Type? OptionNodeType = AccessTools.Inner(typeof(CrewManager), "OptionNode");
#pragma warning restore BHA0001
    private static readonly ConstructorInfo? OptionNodeCtor = OptionNodeType != null
        ? AccessTools.Constructor(OptionNodeType, new[] { typeof(GUIButton), typeof(Keys) })
        : null;
    private static readonly FieldInfo? OptionNodeButtonField = OptionNodeType != null
        ? AccessTools.Field(OptionNodeType, "Button")
        : null;

    private static readonly MethodInfo? CreateNodeIconMethod = AccessTools.Method(
        typeof(CrewManager), "CreateNodeIcon", new[] { typeof(Vector2), typeof(RectTransform), typeof(Sprite), typeof(Color), typeof(LocalizedString) });
    private static readonly MethodInfo? CreateHotkeyIconMethod = AccessTools.Method(
        typeof(CrewManager), "CreateHotkeyIcon", new[] { typeof(RectTransform), typeof(int), typeof(bool) });
    private static readonly MethodInfo? CreateBlockIconMethod = AccessTools.Method(
        typeof(CrewManager), "CreateBlockIcon", new[] { typeof(RectTransform), typeof(LocalizedString) });
    private static readonly MethodInfo? CanCharacterBeHeardMethod = AccessTools.Method(
        typeof(CrewManager), "CanCharacterBeHeard");

    private static Harmony? _harmony;
    private static bool _hookRegistered;

    public static void Apply()
    {
        if (_harmony != null) { return; }

        _harmony = new Harmony("ImprovedBots.Client.LootContextMenu");

        var createContextual = AccessTools.Method(typeof(CrewManager), "CreateContextualOrderNodes");
        if (createContextual != null)
        {
            _harmony.Patch(
                createContextual,
                postfix: new HarmonyMethod(typeof(LootContextMenuPatch), nameof(CreateContextualOrderNodesPostfix)));
        }

        var hudDraw = AccessTools.Method(
            typeof(CharacterHUD),
            nameof(CharacterHUD.Draw),
            new[] { typeof(SpriteBatch), typeof(Character), typeof(Camera) });
        if (hudDraw != null)
        {
            _harmony.Patch(
                hudDraw,
                postfix: new HarmonyMethod(typeof(LootContextMenuPatch), nameof(CharacterHudDrawPostfix)));
        }

        if (!_hookRegistered)
        {
            Plugin.HookService.RegisterHook<PluginDrawSlotForegroundDelegate>(OnDrawSlotForeground);
            _hookRegistered = true;
        }
    }

    public static void Remove()
    {
        if (_hookRegistered)
        {
            try
            {
                Plugin.HookService.DeregisterHook<PluginDrawSlotForegroundDelegate>(OnDrawSlotForeground);
            }
            catch
            {
                // Ignore during shutdown.
            }
            _hookRegistered = false;
        }

        _harmony?.UnpatchSelf();
        _harmony = null;
    }

    private static void CreateContextualOrderNodesPostfix(CrewManager __instance)
    {
        if (!LootSettings.Enabled || __instance == null) { return; }

        var itemContext = ItemContextField?.GetValue(__instance) as Item;
        if (itemContext != null && !itemContext.Removed && LootHelpers.CanTagForLooting(itemContext, Character.Controlled))
        {
            InjectLootContextNode(__instance, itemContext);
        }
    }

    private static void InjectLootContextNode(CrewManager crewManager, Item item)
    {
        if (item == null || item.Removed) { return; }

        var commandFrame = CommandFrameField?.GetValue(crewManager) as GUIFrame;
        if (commandFrame == null ||
            OptionNodesField?.GetValue(crewManager) is not IList optionNodes ||
            OptionNodeCtor == null ||
            OptionNodeButtonField == null)
        {
            return;
        }

        bool isTagged = TaggedLootRegistry.IsTagged(item.ID);
        bool canBeHeard = CanCharacterBeHeardMethod == null || (bool)CanCharacterBeHeardMethod.Invoke(crewManager, null)!;
        bool disableNode = !canBeHeard;

        int nodeDistance = (int)(NodeDistanceField?.GetValue(crewManager) ?? (int)(150 * GUI.Scale));
        var nodeSize = (Point)(NodeSizeField?.GetValue(crewManager) ?? new Point((int)(100 * GUI.Scale)));

        int newIndex = optionNodes.Count;
        int totalCount = newIndex + 1;
        var offsets = MathUtils.GetPointsOnCircumference(
            Vector2.Zero,
            nodeDistance,
            totalCount,
            MathHelper.ToRadians(90f + 180f / totalCount));

        // Reposition existing contextual nodes evenly around the expanded circle.
        for (int i = 0; i < optionNodes.Count; i++)
        {
            if (OptionNodeButtonField.GetValue(optionNodes[i]) is GUIButton existingBtn)
            {
                existingBtn.RectTransform.MoveOverTime(offsets[i].ToPoint(), CommandNodeAnimDuration);
            }
        }

        int hotkey = (newIndex + 1) % 10;
        var node = new GUIButton(
            new RectTransform(nodeSize, parent: commandFrame.RectTransform, anchor: Anchor.Center),
            style: null)
        {
            UserData = ContextNodeUserData,
            OnClicked = (_, _) =>
            {
                if (disableNode || !CrewManager.CanIssueOrders) { return false; }
                LootNetworking.RequestSetTag(item, Character.Controlled, tag: !isTagged, includeStack: true);
                crewManager.DisableCommandUI();
                return true;
            }
        };

        node.RectTransform.MoveOverTime(offsets[newIndex].ToPoint(), CommandNodeAnimDuration);

        Color nodeColor = isTagged ? UntagNodeColor : TagNodeColor;
        var title = isTagged
            ? Localization.Get("improvedbots.loot.context.untag", "Don't loot this")
            : Localization.Get("improvedbots.loot.context.tag", "Loot this");
        var desc = isTagged
            ? Localization.Get("improvedbots.loot.context.untag.description", "Remove the loot mark from this item.")
            : Localization.Get("improvedbots.loot.context.tag.description", "Mark this item for looters to bring back to the submarine.");
        LocalizedString tooltip = string.IsNullOrWhiteSpace(desc) ? title : $"{title}\n{desc}";

        var iconDesc = isTagged ? ExtendedCommandDefaults.DontLootIcon : ExtendedCommandDefaults.LootIcon;
        var sprite = ExtendedCommandIconCache.GetSprite(iconDesc);
        GUIImage? icon = null;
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
            CreateBlockIconMethod?.Invoke(crewManager, new object[] { node.RectTransform, TextManager.Get("nocharactercanhear") });
        }
        else
        {
            CreateHotkeyIconMethod?.Invoke(crewManager, new object[] { node.RectTransform, hotkey, false });
        }

        var optionNode = OptionNodeCtor.Invoke(new object[] { node, !disableNode ? Keys.D0 + hotkey : Keys.None });
        optionNodes.Add(optionNode);
    }

    private static void CharacterHudDrawPostfix(SpriteBatch spriteBatch, Character character, Camera cam)
    {
        if (!LootSettings.Enabled || character == null || character.Removed || cam == null) { return; }
        if (TaggedLootRegistry.Count == 0) { return; }

        var sprite = ExtendedCommandIconCache.GetSprite(ExtendedCommandDefaults.LootIcon);
        if (sprite == null) { return; }

        ushort[] taggedIds = TaggedLootRegistry.GetSnapshot();
        for (int i = 0; i < taggedIds.Length; i++)
        {
            Entity? entity = Entity.FindEntityByID(taggedIds[i]);
            if (entity is not Item item || item.Removed || item.ParentInventory != null)
            {
                continue;
            }

            if (!item.IsInteractable(character)) { continue; }

            float dist = Vector2.Distance(character.WorldPosition, item.WorldPosition);
            float alpha = Math.Min((WorldIndicatorMaxDistance - dist) / WorldIndicatorMaxDistance * 2.0f, 1.0f) * 0.85f;
            if (alpha <= 0.0f) { continue; }

            GUI.DrawIndicator(
                spriteBatch,
                item.DrawPosition,
                cam,
                100.0f,
                sprite,
                TagNodeColor,
                scaleMultiplier: 0.5f,
                overrideAlpha: alpha);
        }
    }

    private static void OnDrawSlotForeground(
        SpriteBatch spriteBatch,
        Inventory inventory,
        VisualSlot slot,
        Item item,
        int slotIndex,
        bool drawItem,
        InvSlotType type)
    {
        if (!LootSettings.Enabled || !drawItem || item == null || item.Removed || slot == null) { return; }
        if (TaggedLootRegistry.Count == 0 || !TaggedLootRegistry.IsTagged(item.ID)) { return; }

        var sprite = ExtendedCommandIconCache.GetSprite(ExtendedCommandDefaults.LootIcon);
        if (sprite == null) { return; }

        // Match vanilla Inventory.DrawSideIcon (center-origin sprite at bottom-right of InteractRect).
        Rectangle rect = slot.InteractRect;
        Vector2 iconSize = new Vector2(25f * GUI.Scale);
        float margin = 0.2f;
        bool hasVanillaRightSideIcon = item.OrderedToBeIgnored || Item.DeconstructItems.Contains(item);
        float yOffset = hasVanillaRightSideIcon ? iconSize.Y * 2.1f : iconSize.Y * 1.2f;
        Vector2 pos = new Vector2(rect.Right - iconSize.X * margin, rect.Bottom - yOffset);

        bool mouseOn = Vector2.Distance(PlayerInput.MousePosition, pos) < iconSize.X * 0.5f;
        Color color = TagNodeColor;
        if (mouseOn)
        {
            LocalizedString tooltip = Localization.Get("improvedbots.loot.tooltip.marked", "Marked for looting");
            SlotIconTooltipField?.SetValue(null, tooltip);
            color = Color.Lerp(color, Color.White, 0.5f);

            if (Inventory.DraggingItems.Count == 0 &&
                PlayerInput.PrimaryMouseButtonClicked() &&
                CrewManager.CanIssueOrders)
            {
                bool canBeHeard = GameMain.GameSession?.CrewManager is not { } cm ||
                                  CanCharacterBeHeardMethod == null ||
                                  (bool)CanCharacterBeHeardMethod.Invoke(cm, null)!;
                if (canBeHeard)
                {
                    LootNetworking.RequestSetTag(item, Character.Controlled, tag: false, includeStack: true);
                }
            }
        }

        // Pass center origin only here — matches vanilla DrawSideIcon without breaking radial CreateNodeIcon.
        Vector2 centerOrigin = sprite.size * 0.5f;
        sprite.Draw(spriteBatch, pos, color, centerOrigin, rotate: 0f, scale: iconSize.X / sprite.size.X);
    }
}
