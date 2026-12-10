using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ImprovedBots.Core.Loadout;
using ImprovedBots.Loadout;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ImprovedBots.Client.Loadout;

/// <summary>
/// Modal UI window for creating, editing, duplicating, deleting, and resetting bot loadouts.
/// </summary>
internal static class LoadoutEditor
{
    private static GUIMessageBox? _window;
    private static GUIMessageBox? _pickerModal;
    private static GUIMessageBox? _confirmModal;

    private static GUIListBox? _presetList;
    private static GUITextBox? _nameBox;
    private static GUILayoutGroup? _slotsContainer;
    private static GUIListBox? _itemsList;
    private static GUIButton? _deleteButton;

    private static Core.Loadout.Loadout? _editingCopy;
    private static string? _selectedId;
    private static bool _escapeHookRegistered;

    public static bool IsOpen => _window != null;

    public static void Open()
    {
        if (!BotPermissions.CanLocalClientManageBots()) { return; }

        if (_window != null)
        {
            RefreshFromRegistry();
            return;
        }

        _window = new GUIMessageBox(
            Localization.Get("improvedbots.loadout.editor.title", "Bot Loadouts"),
            string.Empty,
            Array.Empty<LocalizedString>(),
            relativeSize: new Vector2(0.72f, 0.78f),
            minSize: new Point(780, 520));

        _window.Content.RelativeSpacing = 0.015f;

        var mainSplit = new GUILayoutGroup(
            new RectTransform(new Vector2(1.0f, 0.90f), _window.Content.RectTransform),
            isHorizontal: true,
            childAnchor: Anchor.TopLeft)
        {
            Stretch = true,
            RelativeSpacing = 0.015f
        };

        BuildLeftPane(mainSplit);
        BuildRightPane(mainSplit);
        BuildFooter(_window.Content);

        LoadoutRegistry.Changed += OnRegistryChanged;
        LoadoutVanillaPatches.ClientDisconnected += Close;
        if (!_escapeHookRegistered)
        {
            _escapeHookRegistered = true;
            Plugin.HookService.RegisterHook<PluginHandleEscapeKeyDelegate>(OnEscapeKey);
            Plugin.HookService.RegisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
        }

        RefreshFromRegistry();
    }

    public static void Close()
    {
        ClosePicker();
        CloseConfirm();

        if (_window != null)
        {
            _window.Close();
            _window = null;
        }

        LoadoutRegistry.Changed -= OnRegistryChanged;
        LoadoutVanillaPatches.ClientDisconnected -= Close;
        if (_escapeHookRegistered)
        {
            _escapeHookRegistered = false;
            try
            {
                Plugin.HookService.DeregisterHook<PluginHandleEscapeKeyDelegate>(OnEscapeKey);
                Plugin.HookService.DeregisterHook<PluginRoundEndedDelegate>(OnRoundEnded);
            }
            catch
            {
                // Ignore during shutdown.
            }
        }

        _presetList = null;
        _nameBox = null;
        _slotsContainer = null;
        _itemsList = null;
        _deleteButton = null;
        _editingCopy = null;
    }

    private static void OnRoundEnded(GameSession _) => Close();

    private static bool OnEscapeKey()
    {
        if (_confirmModal != null)
        {
            CloseConfirm();
            return true;
        }
        if (_pickerModal != null)
        {
            ClosePicker();
            return true;
        }
        if (_window != null)
        {
            Close();
            return true;
        }
        return false;
    }

    private static void BuildLeftPane(GUILayoutGroup parent)
    {
        var leftCol = new GUILayoutGroup(
            new RectTransform(new Vector2(0.28f, 1.0f), parent.RectTransform))
        {
            Stretch = true,
            RelativeSpacing = 0.015f
        };

        _presetList = new GUIListBox(new RectTransform(new Vector2(1.0f, 0.80f), leftCol.RectTransform))
        {
            OnSelected = (_, data) =>
            {
                if (data is Core.Loadout.Loadout selected)
                {
                    SelectLoadout(selected.Id);
                }
                return true;
            }
        };

        var row1 = new GUILayoutGroup(
            new RectTransform(new Vector2(1.0f, 0.09f), leftCol.RectTransform),
            isHorizontal: true)
        {
            Stretch = true,
            RelativeSpacing = 0.02f
        };

        new GUIButton(
            new RectTransform(new Vector2(0.49f, 1.0f), row1.RectTransform),
            Localization.Get("improvedbots.loadout.editor.new", "New"))
        {
            OnClicked = (_, _) => { CreateNewLoadout(); return true; }
        };

        new GUIButton(
            new RectTransform(new Vector2(0.49f, 1.0f), row1.RectTransform),
            Localization.Get("improvedbots.loadout.editor.duplicate", "Duplicate"))
        {
            OnClicked = (_, _) => { DuplicateSelectedLoadout(); return true; }
        };

        var row2 = new GUILayoutGroup(
            new RectTransform(new Vector2(1.0f, 0.09f), leftCol.RectTransform),
            isHorizontal: true)
        {
            Stretch = true,
            RelativeSpacing = 0.02f
        };

        _deleteButton = new GUIButton(
            new RectTransform(new Vector2(0.42f, 1.0f), row2.RectTransform),
            Localization.Get("improvedbots.loadout.editor.delete", "Delete"))
        {
            OnClicked = (_, _) => { DeleteSelectedLoadout(); return true; }
        };

        new GUIButton(
            new RectTransform(new Vector2(0.56f, 1.0f), row2.RectTransform),
            Localization.Get("improvedbots.loadout.editor.resettodefault", "Reset defaults"))
        {
            OnClicked = (_, _) => { PromptResetDefaults(); return true; }
        };
    }

    private static void BuildRightPane(GUILayoutGroup parent)
    {
        var rightCol = new GUILayoutGroup(
            new RectTransform(new Vector2(0.70f, 1.0f), parent.RectTransform))
        {
            Stretch = true,
            RelativeSpacing = 0.015f
        };

        // Name row
        var nameRow = new GUILayoutGroup(
            new RectTransform(new Vector2(1.0f, 0.08f), rightCol.RectTransform),
            isHorizontal: true,
            childAnchor: Anchor.CenterLeft)
        {
            Stretch = true,
            RelativeSpacing = 0.02f
        };

        new GUITextBlock(
            new RectTransform(new Vector2(0.18f, 1.0f), nameRow.RectTransform),
            Localization.Get("improvedbots.loadout.editor.name", "Name"),
            textAlignment: Alignment.CenterLeft);

        _nameBox = new GUITextBox(new RectTransform(new Vector2(0.80f, 1.0f), nameRow.RectTransform));
        _nameBox.OnTextChanged += (_, text) =>
        {
            if (_editingCopy != null)
            {
                _editingCopy.Name = text;
            }
            return true;
        };

        // Wearable slots header + row
        new GUITextBlock(
            new RectTransform(new Vector2(1.0f, 0.055f), rightCol.RectTransform),
            Localization.Get("improvedbots.loadout.editor.wearableslots", "Wearable Slots"),
            font: GUIStyle.SubHeadingFont,
            textAlignment: Alignment.CenterLeft);

        _slotsContainer = new GUILayoutGroup(
            new RectTransform(new Vector2(1.0f, 0.21f), rightCol.RectTransform),
            isHorizontal: true)
        {
            Stretch = true,
            RelativeSpacing = 0.01f
        };

        // General items header + Add button
        var itemsHeaderRow = new GUILayoutGroup(
            new RectTransform(new Vector2(1.0f, 0.075f), rightCol.RectTransform),
            isHorizontal: true,
            childAnchor: Anchor.CenterLeft)
        {
            Stretch = true,
            RelativeSpacing = 0.02f
        };

        new GUITextBlock(
            new RectTransform(new Vector2(0.70f, 1.0f), itemsHeaderRow.RectTransform),
            Localization.Get("improvedbots.loadout.editor.generalitems", "General Items"),
            font: GUIStyle.SubHeadingFont,
            textAlignment: Alignment.CenterLeft);

        new GUIButton(
            new RectTransform(new Vector2(0.28f, 1.0f), itemsHeaderRow.RectTransform),
            Localization.Get("improvedbots.loadout.editor.additem", "Add item"))
        {
            OnClicked = (_, _) => { OpenItemPicker(slotFilter: null); return true; }
        };

        _itemsList = new GUIListBox(new RectTransform(new Vector2(1.0f, 0.54f), rightCol.RectTransform));
    }

    private static void BuildFooter(GUILayoutGroup parent)
    {
        var footer = new GUILayoutGroup(
            new RectTransform(new Vector2(1.0f, 0.08f), parent.RectTransform),
            isHorizontal: true,
            childAnchor: Anchor.CenterRight)
        {
            RelativeSpacing = 0.02f
        };

        new GUIButton(
            new RectTransform(new Vector2(0.18f, 0.9f), footer.RectTransform),
            Localization.Get("improvedbots.loadout.editor.close", "Close"))
        {
            OnClicked = (_, _) =>
            {
                Close();
                return true;
            }
        };

        new GUIButton(
            new RectTransform(new Vector2(0.18f, 0.9f), footer.RectTransform),
            Localization.Get("improvedbots.loadout.editor.save", "Save"))
        {
            OnClicked = (_, _) =>
            {
                CommitCurrentEdits();
                return true;
            }
        };
    }

    private static void OnRegistryChanged()
    {
        if (_window != null)
        {
            RefreshFromRegistry();
        }
    }

    private static void RefreshFromRegistry()
    {
        if (_presetList == null) { return; }

        var all = LoadoutRegistry.GetAll();
        _presetList.Content.ClearChildren();

        if (all.Count == 0)
        {
            _selectedId = null;
            _editingCopy = null;
            RebuildRightPaneContents();
            return;
        }

        if (string.IsNullOrEmpty(_selectedId) ||
            all.All(l => !string.Equals(l.Id, _selectedId, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedId = all[0].Id;
        }

        foreach (var preset in all)
        {
            var frame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.10f), _presetList.Content.RectTransform),
                style: "ListBoxElement")
            {
                UserData = preset
            };

            new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.9f), frame.RectTransform, Anchor.Center),
                preset.Name,
                textAlignment: Alignment.CenterLeft)
            {
                CanBeFocused = false
            };

            if (string.Equals(preset.Id, _selectedId, StringComparison.OrdinalIgnoreCase))
            {
                _presetList.Select(preset, GUIListBox.Force.Yes);
            }
        }

        if (_deleteButton != null)
        {
            _deleteButton.Enabled = all.Count > 1 && !DefaultLoadouts.IsProtectedLoadoutId(_editingCopy?.Id);
        }

        var selected = all.FirstOrDefault(l => string.Equals(l.Id, _selectedId, StringComparison.OrdinalIgnoreCase)) ?? all[0];
        _editingCopy = selected.Clone();
        RebuildRightPaneContents();
    }

    private static void SelectLoadout(string id)
    {
        if (string.Equals(_selectedId, id, StringComparison.OrdinalIgnoreCase) && _editingCopy != null)
        {
            return;
        }

        _selectedId = id;
        var found = LoadoutRegistry.GetById(id);
        _editingCopy = found?.Clone();
        RebuildRightPaneContents();
    }

    private static void RebuildRightPaneContents()
    {
        bool isProtected = DefaultLoadouts.IsProtectedLoadoutId(_editingCopy?.Id);
        if (_deleteButton != null)
        {
            _deleteButton.Enabled = LoadoutRegistry.GetAll().Count > 1 && !isProtected;
        }
        if (_nameBox != null)
        {
            _nameBox.Text = _editingCopy?.Name ?? string.Empty;
            _nameBox.Enabled = !isProtected;
        }

        RebuildWearableSlots();
        RebuildItemsList();
    }

    private static void RebuildWearableSlots()
    {
        if (_slotsContainer == null) { return; }
        _slotsContainer.ClearChildren();

        for (int i = 0; i < LoadoutSlots.DisplayOrder.Length; i++)
        {
            LoadoutSlot slot = LoadoutSlots.DisplayOrder[i];
            string? prefabId = _editingCopy?.GetSlot(slot);
            ItemPrefab? prefab = !string.IsNullOrEmpty(prefabId) && ItemPrefab.Prefabs.TryGet(prefabId.ToIdentifier(), out var p)
                ? p
                : null;

            var card = new GUIFrame(
                new RectTransform(new Vector2(0.19f, 1.0f), _slotsContainer.RectTransform),
                style: "InnerFrame");

            var inner = new GUILayoutGroup(
                new RectTransform(new Vector2(0.92f, 0.92f), card.RectTransform, Anchor.Center))
            {
                Stretch = true,
                RelativeSpacing = 0.08f
            };

            var headerRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, 0.30f), inner.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft);

            new GUITextBlock(
                new RectTransform(new Vector2(0.78f, 1.0f), headerRow.RectTransform),
                ToolBox.LimitString(GetSlotDisplayName(slot), GUIStyle.SmallFont, 92),
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.CenterLeft);

            if (!string.IsNullOrEmpty(prefabId))
            {
                new GUIButton(
                    new RectTransform(new Vector2(0.22f, 1.0f), headerRow.RectTransform),
                    "×")
                {
                    ToolTip = Localization.Get("improvedbots.loadout.editor.clear", "Clear"),
                    OnClicked = (_, _) =>
                    {
                        _editingCopy?.SetSlot(slot, null);
                        RebuildWearableSlots();
                        return true;
                    }
                };
            }

            var pickBtn = new GUIButton(
                new RectTransform(new Vector2(1.0f, 0.38f), inner.RectTransform))
            {
                OnClicked = (_, _) =>
                {
                    if (_editingCopy != null)
                    {
                        OpenItemPicker(slot);
                    }
                    return true;
                }
            };

            Sprite? icon = prefab?.InventoryIcon ?? prefab?.Sprite;
            if (icon != null)
            {
                new GUIImage(
                    new RectTransform(new Vector2(0.85f, 0.85f), pickBtn.RectTransform, Anchor.Center),
                    icon,
                    scaleToFit: true)
                {
                    CanBeFocused = false,
                    Color = prefab?.InventoryIconColor ?? Color.White
                };
            }
            else if (string.IsNullOrEmpty(prefabId))
            {
                new GUITextBlock(
                    new RectTransform(new Vector2(1.0f, 1.0f), pickBtn.RectTransform, Anchor.Center),
                    Localization.Get("improvedbots.loadout.editor.empty", "Empty"),
                    font: GUIStyle.SmallFont,
                    textAlignment: Alignment.Center,
                    textColor: Color.Gray)
                {
                    CanBeFocused = false
                };
            }

            string itemLabel = prefab != null
                ? ToolBox.LimitString(prefab.Name.Value, GUIStyle.SmallFont, 110).Value
                : (!string.IsNullOrEmpty(prefabId) ? ToolBox.LimitString(prefabId, GUIStyle.SmallFont, 110).Value : string.Empty);

            new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.24f), inner.RectTransform),
                itemLabel,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.TopCenter,
                textColor: prefab != null ? GUIStyle.TextColorNormal : Color.Gray)
            {
                Padding = new Vector4(0, 4, 0, 0),
                CanBeFocused = false
            };
        }
    }

    private static void RebuildItemsList()
    {
        if (_itemsList == null) { return; }
        _itemsList.Content.ClearChildren();

        if (_editingCopy == null) { return; }

        for (int i = 0; i < _editingCopy.Items.Count; i++)
        {
            var entry = _editingCopy.Items[i];
            int index = i;

            ItemPrefab? prefab = ItemPrefab.Prefabs.TryGet(entry.PrefabId.ToIdentifier(), out var p) ? p : null;

            var rowFrame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.14f), _itemsList.Content.RectTransform),
                style: "ListBoxElement");

            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(0.98f, 0.90f), rowFrame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                RelativeSpacing = 0.015f
            };

            Sprite? icon = prefab?.InventoryIcon ?? prefab?.Sprite;
            if (icon != null)
            {
                new GUIImage(
                    new RectTransform(new Vector2(0.90f, 0.90f), row.RectTransform, scaleBasis: ScaleBasis.BothHeight),
                    icon,
                    scaleToFit: true)
                {
                    CanBeFocused = false,
                    Color = prefab?.InventoryIconColor ?? Color.White
                };
            }

            new GUITextBlock(
                new RectTransform(new Vector2(0.62f, 1.0f), row.RectTransform),
                prefab != null ? prefab.Name.Value : entry.PrefabId,
                textAlignment: Alignment.CenterLeft);

            // - / count / +
            new GUIButton(
                new RectTransform(new Vector2(0.06f, 0.80f), row.RectTransform),
                "-")
            {
                OnClicked = (_, _) =>
                {
                    if (entry.Count > 1)
                    {
                        entry.Count--;
                        RebuildItemsList();
                    }
                    return true;
                }
            };

            new GUITextBlock(
                new RectTransform(new Vector2(0.07f, 1.0f), row.RectTransform),
                entry.Count.ToString(CultureInfo.InvariantCulture),
                textAlignment: Alignment.Center);

            new GUIButton(
                new RectTransform(new Vector2(0.06f, 0.80f), row.RectTransform),
                "+")
            {
                OnClicked = (_, _) =>
                {
                    entry.Count = Math.Min(99, entry.Count + 1);
                    RebuildItemsList();
                    return true;
                }
            };

            new GUIButton(
                new RectTransform(new Vector2(0.07f, 0.80f), row.RectTransform),
                "×")
            {
                OnClicked = (_, _) =>
                {
                    if (index >= 0 && index < _editingCopy.Items.Count)
                    {
                        _editingCopy.Items.RemoveAt(index);
                        RebuildItemsList();
                    }
                    return true;
                }
            };
        }
    }

    private static void CommitCurrentEdits()
    {
        if (_editingCopy == null) { return; }
        string trimmedName = (_nameBox?.Text ?? _editingCopy.Name).Trim();
        _editingCopy.Name = string.IsNullOrEmpty(trimmedName) ? _editingCopy.Id : trimmedName;
        LoadoutNetworking.RequestUpsert(_editingCopy.Clone());
    }

    private static void CreateNewLoadout()
    {
        string defaultName = Localization.Get("improvedbots.loadout.editor.newname", "New Loadout");
        string newId = LoadoutRegistry.CreateUniqueId("loadout");
        var created = new Core.Loadout.Loadout(newId, defaultName);
        _selectedId = newId;
        LoadoutNetworking.RequestUpsert(created);
    }

    private static void DuplicateSelectedLoadout()
    {
        if (_editingCopy == null) { return; }
        string newName = $"{_editingCopy.Name} Copy";
        string newId = LoadoutRegistry.CreateUniqueId(newName);
        var dup = _editingCopy.Clone();
        dup.Id = newId;
        dup.Name = newName;
        _selectedId = newId;
        LoadoutNetworking.RequestUpsert(dup);
    }

    private static void DeleteSelectedLoadout()
    {
        if (_editingCopy == null) { return; }
        if (DefaultLoadouts.IsProtectedLoadoutId(_editingCopy.Id)) { return; }
        if (LoadoutRegistry.GetAll().Count <= 1) { return; }
        string idToDelete = _editingCopy.Id;
        _selectedId = null;
        LoadoutNetworking.RequestDelete(idToDelete);
    }

    private static void PromptResetDefaults()
    {
        CloseConfirm();
        var confirm = new GUIMessageBox(
            Localization.Get("improvedbots.loadout.editor.resetconfirm.title", "Reset Loadouts?"),
            Localization.Get("improvedbots.loadout.editor.resetconfirm.body", "Restore all five default loadouts? Custom presets will be replaced."),
            new LocalizedString[]
            {
                TextManager.Get("yes").Fallback("Yes"),
                TextManager.Get("cancel").Fallback("Cancel")
            })
        {
            DrawOnTop = true
        };

        confirm.Buttons[0].OnClicked = (_, _) =>
        {
            _selectedId = null;
            LoadoutNetworking.RequestResetDefaults();
            CloseConfirm();
            return true;
        };
        confirm.Buttons[1].OnClicked = (_, _) =>
        {
            CloseConfirm();
            return true;
        };
        _confirmModal = confirm;
    }

    private static void OpenItemPicker(LoadoutSlot? slotFilter)
    {
        ClosePicker();
        if (_editingCopy == null) { return; }

        InvSlotType requiredSlot = slotFilter?.ToInvSlotType() ?? InvSlotType.None;
        var candidates = ItemPrefab.Prefabs
            .Where(p => LoadoutHelpers.IsPickableNonIdCardPrefab(p) &&
                        (requiredSlot == InvSlotType.None ||
                         (LoadoutHelpers.GetPrefabAllowedSlots(p) & requiredSlot) != InvSlotType.None))
            .OrderBy(p => p.Name.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string title = slotFilter.HasValue
            ? GetSlotDisplayName(slotFilter.Value)
            : Localization.Get("improvedbots.loadout.editor.additem", "Add item");

        var modal = new GUIMessageBox(
            title,
            string.Empty,
            new LocalizedString[] { Localization.Get("improvedbots.loadout.editor.close", "Close") },
            relativeSize: new Vector2(0.55f, 0.68f),
            minSize: new Point(560, 440))
        {
            DrawOnTop = true
        };
        modal.Content.RelativeSpacing = 0.015f;

        modal.Buttons[0].OnClicked = (_, _) =>
        {
            ClosePicker();
            return true;
        };

        var searchBox = new GUITextBox(
            new RectTransform(new Vector2(1.0f, 0.08f), modal.Content.RectTransform),
            createClearButton: true)
        {
            ToolTip = Localization.Get("improvedbots.loadout.editor.search", "Search items...")
        };

        var resultsList = new GUIListBox(
            new RectTransform(new Vector2(1.0f, 0.88f), modal.Content.RectTransform));

        void PopulateResults(string query)
        {
            resultsList.Content.ClearChildren();
            string q = (query ?? string.Empty).Trim();

            var filtered = string.IsNullOrEmpty(q)
                ? candidates.Take(120)
                : candidates.Where(p =>
                    p.Name.Value.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    p.Identifier.Value.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .Take(120);

            foreach (var prefab in filtered)
            {
                var btn = new GUIButton(
                    new RectTransform(new Vector2(1.0f, 0.10f), resultsList.Content.RectTransform),
                    style: "ListBoxElement")
                {
                    OnClicked = (_, _) =>
                    {
                        if (_editingCopy != null)
                        {
                            if (slotFilter.HasValue)
                            {
                                _editingCopy.SetSlot(slotFilter.Value, prefab.Identifier.Value);
                                RebuildWearableSlots();
                            }
                            else
                            {
                                _editingCopy.AddOrUpdateItem(prefab.Identifier.Value, 1);
                                RebuildItemsList();
                            }
                        }
                        ClosePicker();
                        return true;
                    }
                };

                var row = new GUILayoutGroup(
                    new RectTransform(new Vector2(0.96f, 0.88f), btn.RectTransform, Anchor.Center),
                    isHorizontal: true,
                    childAnchor: Anchor.CenterLeft)
                {
                    CanBeFocused = false,
                    RelativeSpacing = 0.02f
                };

                Sprite? icon = prefab.InventoryIcon ?? prefab.Sprite;
                if (icon != null)
                {
                    new GUIImage(
                        new RectTransform(new Vector2(0.90f, 0.90f), row.RectTransform, scaleBasis: ScaleBasis.BothHeight),
                        icon,
                        scaleToFit: true)
                    {
                        CanBeFocused = false,
                        Color = prefab.InventoryIconColor
                    };
                }

                new GUITextBlock(
                    new RectTransform(new Vector2(0.58f, 1.0f), row.RectTransform),
                    prefab.Name.Value,
                    textAlignment: Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };

                new GUITextBlock(
                    new RectTransform(new Vector2(0.28f, 1.0f), row.RectTransform),
                    prefab.Identifier.Value,
                    font: GUIStyle.SmallFont,
                    textColor: Color.Gray,
                    textAlignment: Alignment.CenterRight)
                {
                    CanBeFocused = false
                };
            }
        }

        searchBox.OnTextChanged += (_, text) =>
        {
            PopulateResults(text);
            return true;
        };

        PopulateResults(string.Empty);
        _pickerModal = modal;
    }

    private static void ClosePicker()
    {
        if (_pickerModal != null)
        {
            _pickerModal.Close();
            _pickerModal = null;
        }
    }

    private static void CloseConfirm()
    {
        if (_confirmModal != null)
        {
            _confirmModal.Close();
            _confirmModal = null;
        }
    }

    private static string GetSlotDisplayName(LoadoutSlot slot) => slot switch
    {
        LoadoutSlot.Headgear => Localization.Get("improvedbots.loadout.slot.headgear", "Headgear"),
        LoadoutSlot.Outer => Localization.Get("improvedbots.loadout.slot.outer", "Outer clothing"),
        LoadoutSlot.Inner => Localization.Get("improvedbots.loadout.slot.inner", "Inner clothing"),
        LoadoutSlot.Headset => Localization.Get("improvedbots.loadout.slot.headset", "Headset"),
        LoadoutSlot.Backpack => Localization.Get("improvedbots.loadout.slot.backpack", "Backpack / Toolbelt"),
        _ => slot.ToString()
    };
}
