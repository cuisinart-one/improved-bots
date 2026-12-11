using System;
using System.Collections.Generic;
using System.Reflection;
using ImprovedBots.Client.Commands;
using ImprovedBots.Commands;
using ImprovedBots.Diagnostics;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.UI;

/// <summary>
/// Visual + cancel callback for a glowing mission badge in the crew-list <c>objectiveicon</c> slot.
/// </summary>
internal readonly record struct CrewListMissionBadge(
    string Tag,
    ExtendedCommandIcon Icon,
    Color Color,
    LocalizedString ToolTip,
    Action<Character>? OnCancel = null);

/// <summary>
/// Provider registered with <see cref="CrewListMissionBadgeManager"/> for a single "bot is busy" feature.
/// Only the highest-priority active provider (lowest <see cref="Order"/>) is shown per bot.
/// </summary>
internal sealed class CrewListMissionBadgeProvider
{
    public required string Id { get; init; }
    public int Order { get; init; }
    public required Func<Character, CrewListMissionBadge?> Resolve { get; init; }
}

/// <summary>
/// Shared client HUD for ImprovedBots "bot is busy" missions: renders a glowing circular badge in
/// Barotrauma's native 4th crew-list objective slot (<c>extraicons/objectiveicon</c>) even when all
/// 3 vanilla order slots are filled. Features register providers with busy detection + cancel callbacks.
/// </summary>
internal static class CrewListMissionBadgeManager
{
    private static readonly FieldInfo? CrewListField =
        AccessTools.Field(typeof(CrewManager), "crewList");

    private static readonly MethodInfo? DisableOrderHighlightMethod =
        AccessTools.Method(typeof(CrewManager), "DisableOrderHighlight", new[] { typeof(GUIComponent) });

    private static readonly MethodInfo? GetObjectiveIconParentMethod =
        AccessTools.Method(typeof(CrewManager), "GetObjectiveIconParent", new[] { typeof(GUIComponent) });

    private static readonly List<CrewListMissionBadgeProvider> Providers = new();
    private static readonly HashSet<string> KnownTags = new(StringComparer.Ordinal);

    private static Harmony? _harmony;
    private static bool _loggedError;

    public static void Apply()
    {
        if (_harmony != null) { return; }

        _harmony = new Harmony("improvedbots.crewlist.missionbadge");
        _loggedError = false;

        var updateMethod = AccessTools.Method(typeof(CrewManager), "Update", new[] { typeof(float) });
        if (updateMethod != null)
        {
            _harmony.Patch(
                updateMethod,
                postfix: new HarmonyMethod(typeof(CrewListMissionBadgeManager), nameof(CrewManagerUpdatePostfix)));
        }

        var createObjIconMethod = AccessTools.Method(
            typeof(CrewManager),
            "CreateObjectiveIcon",
            new[] { typeof(GUIComponent), typeof(Sprite), typeof(LocalizedString) });
        if (createObjIconMethod != null)
        {
            _harmony.Patch(
                createObjIconMethod,
                prefix: new HarmonyMethod(typeof(CrewListMissionBadgeManager), nameof(SuppressVanillaObjectiveIconPrefix)));
        }

        var removeObjIconMethod = AccessTools.Method(
            typeof(CrewManager),
            "RemoveObjectiveIcon",
            new[] { typeof(GUIComponent) });
        if (removeObjIconMethod != null)
        {
            _harmony.Patch(
                removeObjIconMethod,
                prefix: new HarmonyMethod(typeof(CrewListMissionBadgeManager), nameof(SuppressVanillaObjectiveIconPrefix)));
        }

        MissionDiagnosticsLog.Write(
            null,
            null,
            "ui",
            "CrewListMissionBadge",
            "patch_applied",
            $"update={updateMethod != null}; createObj={createObjIconMethod != null}; removeObj={removeObjIconMethod != null}; crewListField={CrewListField != null}");
    }

    public static void Remove()
    {
        Providers.Clear();
        KnownTags.Clear();
        _harmony?.UnpatchSelf();
        _harmony = null;
    }

    public static void RegisterProvider(CrewListMissionBadgeProvider provider)
    {
        if (provider == null) { return; }

        Providers.RemoveAll(p => string.Equals(p.Id, provider.Id, StringComparison.Ordinal));
        Providers.Add(provider);
        Providers.Sort(static (a, b) =>
        {
            int orderCmp = a.Order.CompareTo(b.Order);
            return orderCmp != 0 ? orderCmp : string.CompareOrdinal(a.Id, b.Id);
        });
    }

    public static void UnregisterProvider(string providerId)
    {
        if (string.IsNullOrEmpty(providerId)) { return; }
        Providers.RemoveAll(p => string.Equals(p.Id, providerId, StringComparison.Ordinal));
    }

    public static bool IsBotBusy(Character? bot)
    {
        if (bot == null || bot.Removed || bot.IsDead || bot.IsPlayer) { return false; }
        return TryResolveBadge(bot, out _);
    }

    private static bool TryResolveBadge(Character bot, out CrewListMissionBadge badge)
    {
        for (int i = 0; i < Providers.Count; i++)
        {
            var resolved = Providers[i].Resolve(bot);
            if (resolved.HasValue)
            {
                badge = resolved.Value;
                return true;
            }
        }

        badge = default;
        return false;
    }

    private static bool SuppressVanillaObjectiveIconPrefix(GUIComponent? characterComponent)
    {
        if (characterComponent?.UserData is Character bot && IsBotBusy(bot))
        {
            // Keep our custom mission badge intact so vanilla doesn't wipe it every frame.
            return false;
        }

        return true;
    }

    private static void CrewManagerUpdatePostfix(CrewManager __instance)
    {
        try
        {
            if (__instance == null || CrewListField == null || Providers.Count == 0) { return; }

            var crewList = CrewListField.GetValue(__instance) as GUIListBox;
            if (crewList?.Content == null) { return; }

            foreach (GUIComponent row in crewList.Content.Children)
            {
                // On multiplayer clients bot.AIController is null, so bot.IsBot is false —
                // check !bot.IsPlayer instead (matching Barotrauma's CrewManager.CreateObjectiveIcon).
                if (row?.UserData is not Character bot || bot.IsPlayer) { continue; }

                bool alive = !bot.Removed && !bot.IsDead;
                if (!alive || !TryResolveBadge(bot, out var badge))
                {
                    var existingFrame = GetObjectiveFrame(__instance, row);
                    if (existingFrame != null)
                    {
                        ClearOurBadgeIfPresent(existingFrame);
                    }
                    continue;
                }

                KnownTags.Add(badge.Tag);

                var objectiveFrame = GetOrCreateObjectiveFrame(__instance, row);
                if (objectiveFrame == null) { continue; }

                // Dim vanilla order glows so it's immediately clear the bot is on an ImprovedBots mission.
                DisableOrderHighlightMethod?.Invoke(__instance, new object[] { row });

                GUIComponent? existing = objectiveFrame.GetChildByUserData(badge.Tag);
                if (existing != null && objectiveFrame.Visible)
                {
                    if (badge.OnCancel != null &&
                        GUI.MouseOn == existing &&
                        PlayerInput.PrimaryMouseButtonClicked())
                    {
                        badge.OnCancel(bot);
                    }
                    continue;
                }

                Sprite? sprite = ExtendedCommandIconCache.GetSprite(badge.Icon);
                if (sprite == null) { continue; }

                objectiveFrame.ClearChildren();

                Color badgeColor = badge.Color;
                Character capturedBot = bot;
                Action<Character>? onCancel = badge.OnCancel;

                // Match Barotrauma's native CrewManager.CreateObjectiveIcon structure directly inside objectiveFrame.
                var img = new GUIImage(new RectTransform(Vector2.One, objectiveFrame.RectTransform), sprite, scaleToFit: true)
                {
                    UserData = badge.Tag,
                    ToolTip = badge.ToolTip,
                    CanBeFocused = true,
                    HoverCursor = CursorState.Hand,
                    Color = badgeColor * 0.85f,
                    HoverColor = badgeColor,
                    PressedColor = badgeColor,
                    SelectedColor = badgeColor,
                    OnSecondaryClicked = onCancel == null
                        ? null
                        : (_, _) =>
                        {
                            onCancel(capturedBot);
                            return true;
                        }
                };

                new GUIFrame(new RectTransform(new Vector2(1.5f), img.RectTransform, Anchor.Center), "OuterGlowCircular")
                {
                    CanBeFocused = false,
                    Color = badgeColor
                };

                objectiveFrame.Visible = true;
                objectiveFrame.RectTransform.RecalculateChildren(true);

                MissionDiagnosticsLog.Write(
                    bot,
                    null,
                    "ui",
                    "MissionBadge",
                    "badge_shown",
                    $"tag={badge.Tag}; rowRect={row.Rect}; objRect={objectiveFrame.Rect}; imgRect={img.Rect}");
            }
        }
        catch (Exception ex)
        {
            if (!_loggedError)
            {
                _loggedError = true;
                MissionDiagnosticsLog.Write(null, null, "ui", "CrewListMissionBadge", "badge_error", ex.ToString());
            }
        }
    }

    private static GUIFrame? GetOrCreateObjectiveFrame(CrewManager crewManager, GUIComponent row)
    {
        GUIFrame? existing = GetObjectiveFrame(crewManager, row);
        if (existing != null)
        {
            return existing;
        }

        // On multiplayer clients, AddCharacterToCrewList skips creating "objectiveicon" when
        // character.IsBot is false (because AIController is server-only). Create it inside "extraicons".
        var extraIcons = row.GetChild<GUILayoutGroup>()?.GetChildByUserData("extraicons") as GUIFrame;
        if (extraIcons == null) { return null; }

        return new GUIFrame(
            new RectTransform(Vector2.One, extraIcons.RectTransform, Anchor.TopLeft, null, null, null, ScaleBasis.Smallest),
            style: null)
        {
            CanBeFocused = false,
            UserData = "objectiveicon",
            Visible = false
        };
    }

    private static GUIFrame? GetObjectiveFrame(CrewManager crewManager, GUIComponent row)
    {
        if (GetObjectiveIconParentMethod != null)
        {
            return GetObjectiveIconParentMethod.Invoke(crewManager, new object[] { row }) as GUIFrame;
        }

        return row.GetChild<GUILayoutGroup>()
            ?.GetChildByUserData("extraicons")
            ?.GetChildByUserData("objectiveicon") as GUIFrame;
    }

    private static void ClearOurBadgeIfPresent(GUIFrame objectiveFrame)
    {
        foreach (string tag in KnownTags)
        {
            if (objectiveFrame.GetChildByUserData(tag) != null)
            {
                objectiveFrame.ClearChildren();
                objectiveFrame.Visible = false;
                return;
            }
        }
    }
}
