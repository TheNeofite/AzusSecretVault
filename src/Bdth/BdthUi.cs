using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using System;
using System.Globalization;
using System.Numerics;

namespace AzusSecretVault.Bdth;

/// <summary>Renders the complete BDTH controls directly inside the vault module card.</summary>
internal sealed unsafe class BdthUi
{
    private static readonly Vector4 ErrorColor = new(1f, 0.35f, 0.35f, 1f);

    private readonly ModuleContext _context;
    private readonly BdthSettings _settings;
    private readonly BdthMemory _memory;
    private readonly BdthAtkManager _atk;
    private readonly BdthPlacementPatches _patches;
    private readonly BdthGizmo _gizmo;
    private readonly BdthFurnishingCatalog _catalog;
    private readonly BdthItemControls _itemControls;
    private readonly BdthWindows _windows;
    private bool _showFurnishingList;
    private bool _showDebug;
    private string? _actionError;
    private string? _saveError;
    private ulong? _lastActiveItem;
    private byte _renderCount;

    public BdthUi(
        ModuleContext context,
        BdthSettings settings,
        BdthMemory memory,
        BdthAtkManager atk,
        BdthPlacementPatches patches,
        BdthGizmo gizmo,
        BdthFurnishingCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(atk);
        ArgumentNullException.ThrowIfNull(patches);
        ArgumentNullException.ThrowIfNull(gizmo);
        ArgumentNullException.ThrowIfNull(catalog);

        _context = context;
        _settings = settings;
        _memory = memory;
        _atk = atk;
        _patches = patches;
        _gizmo = gizmo;
        _catalog = catalog;
        _itemControls = new BdthItemControls(memory, settings);
        _windows = new BdthWindows(this);
    }

    public string? PlaceAnywhereError { get; set; }

    public void Draw()
    {
        _settings.Normalize();

        // Match the original furniture window: it only stays open while the housing menu is
        // open indoors.
        if (_showFurnishingList && (!_memory.IsHousingOpen() || _memory.IsOutdoors()))
            _showFurnishingList = false;

        DrawSettingsRows();
        DrawPlacementError();

        ImGui.Separator();
        ImGui.Spacing();
        DrawItemControlsSection();

        ImGui.Separator();
        ImGui.Spacing();
        DrawPanelButtons();

        if (_showFurnishingList)
            DrawFurnishingListPanel();

        if (_showDebug)
            DrawDebugPanel();
    }

    public bool TryToggleFurnishingList(out string? error)
    {
        error = null;
        if (!_memory.IsHousingOpen())
        {
            _showFurnishingList = false;
            error = "Cannot open furnishing list unless housing menu is open.";
            _actionError = error;
            return false;
        }

        if (_memory.IsOutdoors())
        {
            _showFurnishingList = false;
            error = "Cannot open furnishing list outdoors currently.";
            _actionError = error;
            return false;
        }

        _showFurnishingList = !_showFurnishingList;
        if (_showFurnishingList)
        {
            _lastActiveItem = null;
            _renderCount = 0;
        }

        _actionError = null;
        return true;
    }

    public void ToggleDebug() => _showDebug = !_showDebug;

    public void ToggleMainWindow() => _windows.MainOpen = !_windows.MainOpen;

    public void SetMainWindowOpen(bool open) => _windows.MainOpen = open;

    public void ToggleDebugWindow() => _windows.DebugOpen = !_windows.DebugOpen;

    public void RequestResetMainWindow() => _windows.RequestResetMainWindow();

    public void DrawWindows() => _windows.Draw();

    public bool CanShowFurnishingListWindow()
        => _memory.IsHousingOpen() && !_memory.IsOutdoors();

    public bool TryToggleFurnishingListWindow(out string? error)
    {
        error = null;
        if (!_memory.IsHousingOpen())
        {
            _windows.FurnishingListOpen = false;
            error = "Cannot open furnishing list unless housing menu is open.";
            _actionError = error;
            return false;
        }

        if (_memory.IsOutdoors())
        {
            _windows.FurnishingListOpen = false;
            error = "Cannot open furnishing list outdoors currently.";
            _actionError = error;
            return false;
        }

        _windows.FurnishingListOpen = !_windows.FurnishingListOpen;
        if (_windows.FurnishingListOpen)
        {
            _lastActiveItem = null;
            _renderCount = 0;
        }

        _actionError = null;
        return true;
    }

    public void ResetPanelState()
    {
        _actionError = null;
        _renderCount = 0;
        _lastActiveItem = null;
    }

    public void OnConflictStarted()
    {
        _showFurnishingList = false;
        _windows.FurnishingListOpen = false;
    }

    private void DrawSettingsRows()
    {
        using (Widgets.BeginSettingsTable("##bdthSettingsRows", 160f))
        {
            var placeAnywhere = _settings.PlaceAnywhere;
            if (Widgets.ToggleRow(
                    "Place Anywhere",
                    "Allows the placement of objects without limitation from the game engine.",
                    ref placeAnywhere))
            {
                SetPlaceAnywhere(placeAnywhere);
            }

            var useGizmo = _settings.UseGizmo;
            if (Widgets.ToggleRow(
                    "Gizmo",
                    "Displays a movement gizmo on the selected item to allow in-game movement on all axes.",
                    ref useGizmo))
            {
                _settings.UseGizmo = useGizmo;
                PersistSettings();
            }

            var doSnap = _settings.DoSnap;
            if (Widgets.ToggleRow(
                    "Snap",
                    "Enables snapping of gizmo movement based on the drag value.",
                    ref doSnap))
            {
                _settings.DoSnap = doSnap;
                PersistSettings();
            }

            Widgets.Row(
                "Gizmo mode",
                "Changes the gizmo between local and world movement.",
                () =>
                {
                    var label = _gizmo.Mode == ImGuizmoMode.Local ? "Local" : "World";
                    if (ImGui.Button(label + "##bdthGizmoMode"))
                    {
                        _gizmo.Mode = _gizmo.Mode == ImGuizmoMode.Local
                            ? ImGuizmoMode.World
                            : ImGuizmoMode.Local;
                    }
                },
                120f);

            Widgets.Row(
                "Drag amount",
                "Sets how much an item moves while dragging. Also controls the gizmo snap step.",
                () =>
                {
                    var drag = _settings.Drag;
                    if (ImGui.InputFloat("##bdthDragAmount", ref drag, 0.05f, 0.5f, "%.3f", ImGuiInputTextFlags.None))
                    {
                        _settings.Drag = float.IsFinite(drag) ? drag : _settings.Drag;
                        _settings.Normalize();
                        PersistSettings();
                    }
                },
                140f);

            var dummyHousingGoods = _atk.HousingGoodsVisible;
            if (Widgets.ToggleRow(
                    "Display in-game list",
                    "Shows the game's own furnishing list while the housing menu is open.",
                    ref dummyHousingGoods))
            {
                _atk.ShowFurnishingList(dummyHousingGoods);
                _settings.DisplayFurnishingList = dummyHousingGoods;
                PersistSettings();
            }

            var dummyInventory = _atk.InventoryVisible;
            if (Widgets.ToggleRow(
                    "Display inventory",
                    "Shows the game's inventory while the housing menu is open.",
                    ref dummyInventory))
            {
                _atk.ShowInventory(dummyInventory);
                _settings.DisplayInventory = dummyInventory;
                PersistSettings();
            }

            var autoVisible = _settings.AutoVisible;
            if (Widgets.ToggleRow(
                    "Auto Open",
                    "Opens the vault's BDTH card automatically when the housing menu is entered.",
                    ref autoVisible))
            {
                _settings.AutoVisible = autoVisible;
                PersistSettings();
            }
        }

        if (!string.IsNullOrWhiteSpace(_saveError))
        {
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
                ImGui.TextWrapped($"BDTH settings: {_saveError}");
        }
    }

    private void DrawPlacementError()
    {
        if (string.IsNullOrWhiteSpace(PlaceAnywhereError))
            return;

        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
            ImGui.TextWrapped($"Place Anywhere: {PlaceAnywhereError}");
    }

    private void DrawItemControlsSection()
    {
        var structure = _memory.HousingStructure;
        if (structure == null || structure->Mode == BdthHousingLayoutMode.None)
        {
            DrawError("Enter housing mode to get started");
            return;
        }

        if (_memory.GamepadMode)
        {
            DrawError("Does not support Gamepad");
            return;
        }

        if (structure->ActiveItem == null || structure->Mode != BdthHousingLayoutMode.Rotate)
        {
            DrawError("Select a housing item in Rotate mode");
            ImGui.SameLine();
            ImGuiComponents.HelpMarker(
                "Are you doing everything right? Try using /azu bdth debug and report this issue!");
            return;
        }

        _itemControls.Draw();
    }

    private void DrawPanelButtons()
    {
        if (ImGui.Button("Open Furnishing List##bdthOpenFurnishingList"))
        {
            if (!TryToggleFurnishingList(out _))
                _context.ChatGui.PrintError($"[{Plugin.DisplayName}] {_actionError}");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            try
            {
                ImGui.TextUnformatted("Opens a furnishing list that you can use to sort by distance and click to select objects.");
                ImGui.TextUnformatted("NOTE: Does not currently work outdoors!");
            }
            finally
            {
                ImGui.EndTooltip();
            }
        }

        ImGui.SameLine();
        if (ImGui.Button(_showDebug ? "Hide Debug##bdthToggleDebug" : "Show Debug##bdthToggleDebug"))
            _showDebug = !_showDebug;

        ImGui.SameLine();
        if (ImGui.Button("Open Controls Window##bdthOpenControlsWindow"))
            ToggleMainWindow();

        if (!string.IsNullOrWhiteSpace(_actionError))
        {
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
                ImGui.TextWrapped(_actionError);
        }
    }

    /// <summary>Draws the small floating controls window, matching the original main window.</summary>
    public void DrawMainWindowContents()
    {
        _settings.Normalize();

        ImGui.BeginGroup();
        try
        {
            var placeAnywhere = _settings.PlaceAnywhere;
            if (ImGui.Checkbox("Place Anywhere##bdthWindow", ref placeAnywhere))
                SetPlaceAnywhere(placeAnywhere);
            DrawTooltip("Allows the placement of objects without limitation from the game engine.");

            ImGui.SameLine();
            var useGizmo = _settings.UseGizmo;
            if (ImGui.Checkbox("Gizmo##bdthWindow", ref useGizmo))
            {
                _settings.UseGizmo = useGizmo;
                PersistSettings();
            }

            DrawTooltip("Displays a movement gizmo on the selected item to allow in-game movement on all axes.");

            ImGui.SameLine();
            var doSnap = _settings.DoSnap;
            if (ImGui.Checkbox("Snap##bdthWindow", ref doSnap))
            {
                _settings.DoSnap = doSnap;
                PersistSettings();
            }

            DrawTooltip("Enables snapping of gizmo movement based on the drag value set below.");

            ImGui.SameLine();
            var gizmoModeIcon = _gizmo.Mode == ImGuizmoMode.Local
                ? FontAwesomeIcon.ArrowsAlt
                : FontAwesomeIcon.Globe;
            if (ImGuiComponents.IconButton((int)ImGui.GetID("##bdthWindowGizmoMode"), gizmoModeIcon))
            {
                _gizmo.Mode = _gizmo.Mode == ImGuizmoMode.Local
                    ? ImGuizmoMode.World
                    : ImGuizmoMode.Local;
            }

            DrawTooltip(
                $"Mode: {(_gizmo.Mode == ImGuizmoMode.Local ? "Local" : "World")}\n" +
                "Changes the gizmo mode between local and world movement.");

            if (!string.IsNullOrWhiteSpace(PlaceAnywhereError))
                DrawWrappedError($"Place Anywhere: {PlaceAnywhereError}");

            ImGui.Separator();
            DrawItemControlsSection();
            ImGui.Separator();

            var drag = _settings.Drag;
            if (ImGui.InputFloat("drag##bdthWindow", ref drag, 0.05f))
            {
                _settings.Drag = float.IsFinite(drag) ? drag : _settings.Drag;
                _settings.Normalize();
                PersistSettings();
            }

            DrawTooltip("Sets the amount to change when dragging the controls, also influences the gizmo snap feature.");

            var dummyHousingGoods = _atk.HousingGoodsVisible;
            if (ImGui.Checkbox("Display in-game list##bdthWindow", ref dummyHousingGoods))
            {
                _atk.ShowFurnishingList(dummyHousingGoods);
                _settings.DisplayFurnishingList = dummyHousingGoods;
                PersistSettings();
            }

            ImGui.SameLine();
            var dummyInventory = _atk.InventoryVisible;
            if (ImGui.Checkbox("Display inventory##bdthWindow", ref dummyInventory))
            {
                _atk.ShowInventory(dummyInventory);
                _settings.DisplayInventory = dummyInventory;
                PersistSettings();
            }

            if (ImGui.Button("Open Furnishing List##bdthWindow"))
            {
                if (!TryToggleFurnishingListWindow(out _) && !string.IsNullOrWhiteSpace(_actionError))
                    _context.ChatGui.PrintError($"[{Plugin.DisplayName}] {_actionError}");
            }

            DrawTooltip(
                "Opens a furnishing list that you can use to sort by distance and click to select objects.\n" +
                "NOTE: Does not currently work outdoors!");

            var autoVisible = _settings.AutoVisible;
            if (ImGui.Checkbox("Auto Open##bdthWindow", ref autoVisible))
            {
                _settings.AutoVisible = autoVisible;
                PersistSettings();
            }

            if (!string.IsNullOrWhiteSpace(_saveError))
                DrawWrappedError($"BDTH settings: {_saveError}");
        }
        finally
        {
            ImGui.EndGroup();
        }
    }

    /// <summary>Draws the body of the separate floating furnishing list window.</summary>
    public void DrawFurnishingListWindowContents()
    {
        var sortByDistance = _settings.SortByDistance;
        if (ImGui.Checkbox("Sort by distance##bdthWindowSort", ref sortByDistance))
        {
            _settings.SortByDistance = sortByDistance;
            PersistSettings();
        }

        ImGui.Separator();
        DrawFurnishingListContents();
    }

    private static void DrawTooltip(string text)
    {
        if (!ImGui.IsItemHovered())
            return;

        ImGui.BeginTooltip();
        try
        {
            ImGui.TextUnformatted(text);
        }
        finally
        {
            ImGui.EndTooltip();
        }
    }

    private static void DrawWrappedError(string text)
    {
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
            ImGui.TextWrapped(text);
    }

    private void SetPlaceAnywhere(bool enabled)
    {
        try
        {
            _patches.SetEnabled(enabled);
            _settings.PlaceAnywhere = enabled;
            PlaceAnywhereError = null;
            PersistSettings();
        }
#pragma warning disable CA1031 // A failed patch switch must revert cleanly and stay visible in the UI.
        catch (Exception ex)
        {
            PlaceAnywhereError = ex.Message;
            _context.PluginLog.Error(ex, "BDTH could not change the Place Anywhere state.");
        }
#pragma warning restore CA1031
    }

    private void PersistSettings()
    {
        _settings.SaveTo(_context.Settings);
        if (_context.SaveSettings())
        {
            _saveError = null;
            return;
        }

        _saveError = "The settings could not be saved. See the Dalamud log for details.";
    }

    private void DrawFurnishingListPanel()
    {
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Sm)));
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextUnformatted("Furnishing List");

        var sortByDistance = _settings.SortByDistance;
        if (ImGui.Checkbox("Sort by distance##bdthSortByDistance", ref sortByDistance))
        {
            _settings.SortByDistance = sortByDistance;
            PersistSettings();
        }

        ImGui.BeginChild("###bdthFurnishingListPanel", new Vector2(0, Theme.Px(300f)), true);
        try
        {
            DrawFurnishingListContents();
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    private void DrawFurnishingListContents()
    {
        var structure = _memory.HousingStructure;
        if (structure == null)
        {
            ImGui.TextDisabled("The housing structure is unavailable.");
            return;
        }

        var player = _context.ObjectTable.LocalPlayer;
        if (player == null)
        {
            ImGui.TextDisabled("The local player is unavailable.");
            return;
        }

        if (!_memory.GetFurnishings(out var items, player.Position, _settings.SortByDistance))
        {
            ImGui.TextDisabled("No furnishing data is available.");
            return;
        }

        var hasActiveItem = structure->ActiveItem != null;
        var fontScale = ImGui.GetIO().FontGlobalScale;

        if (!ImGui.BeginTable("###bdthFurnishingListItems", 3))
            return;

        try
        {
            ImGui.TableSetupColumn("Icon", ImGuiTableColumnFlags.WidthFixed, 0f);
            ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 0f);
            ImGui.TableSetupColumn("Distance", ImGuiTableColumnFlags.WidthFixed, 0f);
            ImGui.TableHeadersRow();

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var (name, icon) = GetHousingItem(item);
                if (string.IsNullOrEmpty(name) || icon == 0)
                    continue;

                ImGui.TableNextRow(ImGuiTableRowFlags.None, 28f * fontScale);
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();

                var thisActive = hasActiveItem
                    && item.SharedGroupLayoutInstance == structure->ActiveItem;

                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(2f, 4f));
                try
                {
                    if (ImGui.Selectable(
                            $"##bdthFurnishingItem{i}",
                            thisActive,
                            ImGuiSelectableFlags.SpanAllColumns,
                            new Vector2(0f, 20f * fontScale)))
                    {
                        _memory.SelectItem(structure, item.SharedGroupLayoutInstance);
                    }
                }
                finally
                {
                    ImGui.PopStyleVar();
                }

                if (thisActive)
                    ImGui.SetItemDefaultFocus();

                // Scroll if the active item has changed from last time.
                if (thisActive && _lastActiveItem != (ulong)(nint)structure->ActiveItem)
                    ImGui.SetScrollHereY();

                var distance = BdthUtil.DistanceFromPlayer(item, player.Position);

                ImGui.SameLine();
                DrawIcon(icon, new Vector2(24f * fontScale, 24f * fontScale));

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(name);

                ImGui.TableNextColumn();
                DrawDistance(distance);
            }

            if (_renderCount >= 10)
                _lastActiveItem = hasActiveItem ? (ulong)(nint)structure->ActiveItem : null;
            if (_renderCount != 10)
                _renderCount++;
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private (string Name, ushort Icon) GetHousingItem(GameObject gameObject)
    {
#pragma warning disable CA1031 // Unknown furniture ids are simply skipped in the list.
        try
        {
            if (_catalog.TryGetYardObject(gameObject.BaseId, out var yardObject))
            {
                var item = yardObject.Item.Value;
                return (item.Name.ToString(), item.Icon);
            }

            if (_catalog.TryGetFurnishing(gameObject.BaseId, out var furnitureObject))
            {
                var item = furnitureObject.Item.Value;
                return (item.Name.ToString(), item.Icon);
            }
        }
        catch (Exception)
        {
            // Fall through and return an empty entry so the row is skipped.
        }
#pragma warning restore CA1031

        return (string.Empty, 0);
    }

    private void DrawIcon(ushort icon, Vector2 size)
    {
        if (icon == 0 || icon >= 65000)
        {
            ImGui.Dummy(size);
            return;
        }

#pragma warning disable CA1031 // Missing or not-yet-loaded icons must not break the list.
#pragma warning disable CA2000 // GetFromGameIcon returns a shared texture wrapper that is not owned here.
        try
        {
            var iconTexture = _context.TextureProvider.GetFromGameIcon(new GameIconLookup(icon));
            if (iconTexture.TryGetWrap(out var wrap, out _))
            {
                ImGui.Image(wrap.Handle, size);
                return;
            }
        }
        catch (Exception)
        {
            // Draw a placeholder below.
        }
#pragma warning restore CA2000
#pragma warning restore CA1031

        ImGui.Dummy(size);
    }

    private static void DrawDistance(float distance)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(0.5f, 0.5f, 0.5f, 1f)))
        {
            var distanceString = distance.ToString("F2", CultureInfo.InvariantCulture);
            var textWidth = ImGui.CalcTextSize(distanceString).X;
            var containerWidth = ImGui.GetContentRegionAvail().X;
            var padding = ImGui.GetStyle().ItemSpacing.X;
            var x = ImGui.GetCursorPosX() + containerWidth - textWidth - padding;
            ImGui.SetCursorPosX(x);
            ImGui.TextUnformatted(distanceString);
        }
    }

    private void DrawDebugPanel()
    {
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Sm)));
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextUnformatted("BDTH Debug");
        DrawDebugContents();
    }

    public void DrawDebugWindowContents() => DrawDebugContents();

    private void DrawDebugContents()
    {
        ImGui.TextUnformatted("Gamepad Mode: " + (_memory.GamepadMode ? "True" : "False"));
        ImGui.TextUnformatted("CanEditItem: " + (_memory.CanEditItem() ? "True" : "False"));
        ImGui.TextUnformatted("IsHousingOpen: " + (_memory.IsHousingOpen() ? "True" : "False"));
        ImGui.Separator();

        var layoutWorld = _memory.LayoutWorldPointer;
        var structure = _memory.HousingStructure;
        ImGui.TextUnformatted($"LayoutWorld: 0x{layoutWorld:X}");
        ImGui.TextUnformatted($"Housing Structure: 0x{(structure == null ? 0 : (nint)structure):X}");

        if (structure != null)
        {
            ImGui.TextUnformatted($"Mode: {structure->Mode}");
            ImGui.TextUnformatted($"State: {structure->State}");
            ImGui.TextUnformatted($"State2: {structure->State2}");
            ImGui.TextUnformatted($"Active: 0x{(nint)structure->ActiveItem:X}");
            ImGui.TextUnformatted($"Hover: 0x{(nint)structure->HoverItem:X}");
            ImGui.TextUnformatted("Rotating: " + (structure->Rotating ? "True" : "False"));
        }
        else
        {
            ImGui.TextDisabled("Housing structure is unavailable.");
        }

        ImGui.Separator();
        var housingModule = _memory.HousingModule;
        ImGui.TextUnformatted($"Housing Module: 0x{(housingModule == null ? 0 : (nint)housingModule):X}");
        if (housingModule != null)
        {
            ImGui.TextUnformatted($"Current Territory: 0x{(nint)housingModule->CurrentTerritory:X}");
            ImGui.TextUnformatted($"Outdoor Territory: 0x{(nint)housingModule->OutdoorTerritory:X}");
            ImGui.TextUnformatted($"Indoor Territory: 0x{(nint)housingModule->IndoorTerritory:X}");
        }
        else
        {
            ImGui.TextDisabled("Housing module is unavailable.");
        }

        if (structure != null && structure->ActiveItem != null)
        {
            ImGui.Separator();
            var position = structure->ActiveItem->Transform.Translation;
            ImGui.TextUnformatted(
                $"Position: {position.X.ToString("F3", CultureInfo.InvariantCulture)}, " +
                $"{position.Y.ToString("F3", CultureInfo.InvariantCulture)}, " +
                $"{position.Z.ToString("F3", CultureInfo.InvariantCulture)}");
        }
    }

    private static void DrawError(string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0f, 0f, 1f)))
            ImGui.TextUnformatted(text);
    }
}
