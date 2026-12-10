using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using ImprovedBots.Commands;
using ImprovedBots.Core.Loadout;
using ImprovedBots.Loadout;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.Loadout;

/// <summary>
/// Registers the "Loadouts" submenu and "Gear up" command in the extended bot command radial menu.
/// </summary>
internal static class LoadoutAssignMenu
{
    public static readonly Identifier LoadoutsCommandId = "improvedbots.loadouts".ToIdentifier();
    public static readonly Identifier EditLoadoutsCommandId = "improvedbots.loadouts.edit".ToIdentifier();
    public static readonly Identifier GearUpCommandId = "improvedbots.loadouts.gearup".ToIdentifier();

    public static void Register()
    {
        ExtendedCommandRegistry.Register(new ExtendedCommand
        {
            Id = LoadoutsCommandId,
            NameKey = "improvedbots.command.loadouts",
            DescriptionKey = "improvedbots.command.loadouts.description",
            FallbackName = "Loadouts",
            Icon = ExtendedCommandDefaults.LoadoutsIcon,
            Color = ExtendedCommandDefaults.MenuColor,
            Order = 10,
            RequireHearable = false,
            IsVisible = (bot, _) => !bot.Removed && !bot.IsDead,
            IsEnabled = (_, _) => BotPermissions.CanLocalClientManageBots(),
            GetDisabledReasonKey = (_, _) => BotPermissions.ManageBotsRequiredKey,
            GetSubCommands = BuildLoadoutSubCommands
        });

        ExtendedCommandRegistry.Register(new ExtendedCommand
        {
            Id = GearUpCommandId,
            NameKey = "improvedbots.command.gearup",
            DescriptionKey = "improvedbots.command.gearup.description",
            FallbackName = "Gear up",
            Icon = ExtendedCommandDefaults.GearUpIcon,
            Color = ExtendedCommandDefaults.MenuColor,
            Order = 11,
            RequireHearable = true,
            IsVisible = (bot, _) => !bot.Removed && !bot.IsDead,
            IsEnabled = (bot, _) => bot == null || LoadoutAssignments.Has(bot),
            GetDisabledReasonKey = (_, _) => "improvedbots.loadout.command.gearup.noloadout",
            GetDynamicDescription = BuildGearUpDescription,
            Execute = ExecuteGearUp
        });
    }

    public static void Unregister()
    {
        ExtendedCommandRegistry.Unregister(LoadoutsCommandId);
        ExtendedCommandRegistry.Unregister(GearUpCommandId);
    }

    private static List<ExtendedCommand> BuildLoadoutSubCommands(Character bot, Character? issuer)
    {
        var presets = LoadoutRegistry.GetAll();
        var commands = new List<ExtendedCommand>(presets.Count + 1);

        for (int i = 0; i < presets.Count; i++)
        {
            var preset = presets[i];
            if (DefaultLoadouts.IsProtectedLoadoutId(preset.Id)) { continue; }
            string presetId = preset.Id;
            string presetName = preset.Name;

            commands.Add(new ExtendedCommand
            {
                Id = $"improvedbots.loadouts.assign.{presetId}".ToIdentifier(),
                NameKey = "improvedbots.command.loadouts",
                LiteralDisplayName = presetName,
                DescriptionKey = "improvedbots.command.loadouts.assign.description",
                FallbackName = presetName,
                Icon = ExtendedCommandDefaults.LoadoutPresetIcon,
                Color = ExtendedCommandDefaults.MenuColor,
                CheckedColor = Color.LightGreen,
                Order = i,
                RequireHearable = false,
                RequiresTargetBot = true,
                IsEnabled = (_, _) => BotPermissions.CanLocalClientManageBots(),
                GetDisabledReasonKey = (_, _) => BotPermissions.ManageBotsRequiredKey,
                IsChecked = (targetBot, _) => targetBot?.Info != null && LoadoutAssignments.IsAssigned(targetBot.Info, presetId),
                Execute = ctx =>
                {
                    if (ctx.TargetBot?.Info == null) { return; }
                    bool assigned = LoadoutAssignments.IsAssigned(ctx.TargetBot.Info, presetId);
                    LoadoutNetworking.RequestSetAssignment(ctx.TargetBot.Info, presetId, !assigned);
                }
            });
        }

        commands.Add(new ExtendedCommand
        {
            Id = EditLoadoutsCommandId,
            NameKey = "improvedbots.command.loadouts.edit",
            DescriptionKey = "improvedbots.command.loadouts.edit.description",
            FallbackName = "Edit loadouts...",
            Icon = ExtendedCommandDefaults.EditIcon,
            Color = new Color(140, 210, 255, 255),
            Order = 10000,
            RequireHearable = false,
            RequiresTargetBot = false,
            IsEnabled = (_, _) => BotPermissions.CanLocalClientManageBots(),
            GetDisabledReasonKey = (_, _) => BotPermissions.ManageBotsRequiredKey,
            Execute = _ => LoadoutEditor.Open()
        });

        return commands;
    }

    private static string? BuildGearUpDescription(Character? targetBot, Character? issuer)
    {
        string baseDesc = Localization.Get(
            "improvedbots.command.gearup.description",
            "Order this bot to immediately gather its assigned loadout items.");

        if (targetBot?.Info == null) { return baseDesc; }

        var assignedIds = LoadoutAssignments.GetAssignedIds(targetBot.Info);
        if (assignedIds.Count == 0) { return baseDesc; }

        var presets = new List<Core.Loadout.Loadout>(assignedIds.Count);
        foreach (var id in assignedIds)
        {
            var preset = LoadoutRegistry.GetById(id);
            if (preset != null) { presets.Add(preset); }
        }
        if (presets.Count == 0) { return baseDesc; }

        var sb = new StringBuilder(baseDesc);
        sb.AppendLine();
        string loadoutNames = string.Join(", ", presets.Select(p => string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name));
        sb.Append(Localization.GetFormatted("improvedbots.loadout.tooltip.loadouts", ("[loadouts]", loadoutNames)).Value);

        var attributed = LoadoutResolver.ResolveWithSources(presets);
        var owned = LoadoutHelpers.BuildInventorySnapshots(targetBot);
        var missing = LoadoutPlanner.GetMissingItemsWithSources(attributed, owned);

        sb.AppendLine();
        if (missing.Count == 0)
        {
            sb.Append(Localization.Get("improvedbots.loadout.tooltip.complete", "All loadout items already carried."));
            return sb.ToString();
        }

        sb.Append(Localization.Get("improvedbots.loadout.tooltip.willpickup", "Will pick up:"));
        const int maxLines = 15;
        int shown = Math.Min(missing.Count, maxLines);
        for (int i = 0; i < shown; i++)
        {
            var entry = missing[i];
            string itemName = ItemPrefab.Prefabs.TryGet(entry.PrefabId.ToIdentifier(), out var prefab)
                ? prefab.Name.Value
                : entry.PrefabId;
            string countSuffix = entry.Count > 1 ? $" x{entry.Count}" : string.Empty;
            string sources = string.Join(", ", entry.SourceLoadoutNames);
            sb.AppendLine();
            sb.Append(CultureInfo.InvariantCulture, $"• {itemName}{countSuffix} ({sources})");
        }

        if (missing.Count > maxLines)
        {
            sb.AppendLine();
            sb.Append(Localization.GetFormatted(
                "improvedbots.loadout.tooltip.more",
                ("[count]", (missing.Count - maxLines).ToString(CultureInfo.InvariantCulture))).Value);
        }

        return sb.ToString();
    }

    private static void ExecuteGearUp(ExtendedCommandContext context)
    {
        if (context.TargetBot == null || context.TargetBot.Removed || context.TargetBot.IsDead) { return; }
        LoadoutNetworking.RequestGearUp(context.TargetBot);
    }
}
