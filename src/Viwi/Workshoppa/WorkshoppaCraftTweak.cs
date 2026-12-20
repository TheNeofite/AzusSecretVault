// Source of this feature:
// - Feature id: WorkshopCrafting
// - Plugin: VIWI (Workshoppa)
// - Original author: VeraNala
// - Repository: https://github.com/VeraNala/VIWI
// - Reviewed version: 0.0.0.62
// - Reviewed commit: b03d6255a560885d98ae03ae1652dbc3f8281f91
// - Upstream files: VIWI.Core/Modules/Workshoppa/WorkshoppaModule*.cs, WorkshoppaConfig.cs,
//   StackMergeRunner.cs, Stage.cs, GameData/*, Windows/WorkshoppaWindow.cs
// - Adaptation: Vault Tweaks option without the Grindstone shop, leveling mode and travel handoff.
//   The standalone /ws and /workshoppa commands become settings of the /azu viwi module.

using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;

namespace AzusSecretVault.Viwi.Workshoppa;

/// <summary>
/// Workshop crafting queue: builds a list of company workshop projects, walks the
/// fabrication station menus for them and turns in the required materials.
/// Port of VIWI's Workshoppa crafting queue (normal turn-in mode, no leveling mode).
/// </summary>
internal sealed unsafe partial class WorkshoppaCraftTweak : ViwiTweak
{
    public const string FeatureId = "WorkshopCrafting";

    private static readonly uint[] FabricationStationIds = [2005236, 2005238, 2005240, 2007821, 2011588];

    private static readonly ushort[] WorkshopTerritories = [423, 424, 425, 653, 984];

    private static readonly TimeSpan MaxNoProgress = TimeSpan.FromSeconds(15);
    private const int MaxMergeAttempts = 2;
    private const int MaxStallTicks = 2000;

    private WorkshoppaCache? _cache;
    private WorkshoppaGameStrings? _strings;
    private WorkshoppaIconCache? _icons;
    private WorkshoppaRecipeTree? _recipeTree;
    private WorkshoppaStackMergeRunner? _mergeRunner;

    private List<QueuedItem> _queue = [];
    private CurrentItem? _current;
    private List<Preset> _presets = [];

    private WorkshoppaStage _stage = WorkshoppaStage.Stopped;
    private DateTime _continueAt = DateTime.MinValue;
    private DateTime _fallbackAt = DateTime.MaxValue;
    private bool _nearStation;
    private bool _windowOpen;
    private bool _autoOpenPaused;
    private OpenReason _openReason;
    private ButtonState _buttonState;
    private string _searchString = string.Empty;
    private bool _checkInventory;
    private string _newPresetName = string.Empty;

    private bool _mergePending;
    private uint _mergeItemId;
    private uint _mergeRequired;
    private string _mergeItemName = string.Empty;
    private int _mergeAttempts;

    private int _stallTicks;
    private WorkshoppaStage _lastStage;
    private DateTime _lastProgressAt = DateTime.MinValue;

    private bool _externalSaved;
    private bool? _pandoraState;

    private uint? _contributingItemId;
    private bool _reattempted;

    public WorkshoppaCraftTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Workshop Crafting";

    public override string Description =>
        "Queues company workshop projects, crafts them at the fabrication station and turns in the materials.";

    public override bool HasSettings => true;

    private bool IsDiscipleOfHandOrLand =>
        Context.ObjectTable.LocalPlayer is { } player && player.ClassJob.RowId is >= 8 and <= 18;

    protected override void OnEnable()
    {
        _cache ??= new WorkshoppaCache(Context.DataManager, Context.PluginLog);
        _strings ??= new WorkshoppaGameStrings(Context.DataManager, Context.PluginLog);
        _recipeTree ??= new WorkshoppaRecipeTree(Context.DataManager, Context.PluginLog);
        _icons = new WorkshoppaIconCache(Context.TextureProvider);
        _mergeRunner = new WorkshoppaStackMergeRunner(Plugin.Framework, () => Context.IsLoggedIn);
        Track(_mergeRunner);

        LoadState();

        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
        Track(Context.SubscribeUiDraw(DrawWindow));
        Track(Context.SubscribeAddonEvent(Dalamud.Game.Addon.Lifecycle.AddonEvent.PostSetup, "SelectYesno", OnSelectYesNo));
        Track(Context.SubscribeAddonEvent(Dalamud.Game.Addon.Lifecycle.AddonEvent.PostSetup, "Request", OnRequestSetup));
        Track(Context.SubscribeAddonEvent(Dalamud.Game.Addon.Lifecycle.AddonEvent.PostRefresh, "Request", OnRequestRefresh));
        Track(Context.SubscribeAddonEvent(Dalamud.Game.Addon.Lifecycle.AddonEvent.PostUpdate, "ContextIconMenu", OnContextIconMenu));
    }

    protected override void OnDisable()
    {
        if (_stage != WorkshoppaStage.Stopped)
        {
            RestoreExternalState();
            _stage = WorkshoppaStage.Stopped;
        }

        PersistCurrent();
        _windowOpen = false;
        _nearStation = false;
        _autoOpenPaused = false;
        _openReason = OpenReason.None;
        _buttonState = ButtonState.None;
        _mergePending = false;
        _mergeAttempts = 0;
        _icons?.Dispose();
        _icons = null;
        _mergeRunner = null;
        _strings = null;
        _cache = null;
        _recipeTree = null;
    }

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 260f))
        {
            var autoOpen = GetBool("AutoOpen", true);
            if (Widgets.ToggleRow("Open near fabrication station", "Shows the crafting window automatically when you stand at a workshop fabrication station.", ref autoOpen))
            {
                SetValue("AutoOpen", autoOpen);
                SaveConfig();
            }

            var autoMerge = GetBool("AutoMerge", true);
            if (Widgets.ToggleRow("Merge split stacks", "Merges split material stacks in your inventory when a turn-in needs more items than one slot holds.", ref autoMerge))
            {
                SetValue("AutoMerge", autoMerge);
                SaveConfig();
            }
        }

        if (ImGui.Button("Open workshop crafting window"))
            OpenWindow(OpenReason.Command);

        ImGui.TextWrapped("Queue workshop projects, then start the automation near a fabrication station. "
            + "The window also lists the materials needed by everything in the queue.");
    }

    // ---------------------------------------------------------------------------------------
    // Persisted queue state
    // ---------------------------------------------------------------------------------------

    private void LoadState()
    {
        _queue = ReadList<QueuedItem>("ItemQueue");
        _presets = ReadList<Preset>("Presets");
        _current = Config["CurrentlyCraftedItem"] is JObject current
            ? ReadObject<CurrentItem>(current)
            : null;
    }

    private List<T> ReadList<T>(string key)
    {
        if (Config[key] is not JArray array)
            return [];

        try
        {
            return array.ToObject<List<T>>() ?? [];
        }
        catch (JsonException ex)
        {
            Context.PluginLog.Warning(ex, $"Workshoppa: the stored '{key}' setting could not be read and was reset.");
            return [];
        }
    }

    private T? ReadObject<T>(JObject source)
        where T : class
    {
        try
        {
            return source.ToObject<T>();
        }
        catch (JsonException ex)
        {
            Context.PluginLog.Warning(ex, $"Workshoppa: the stored '{typeof(T).Name}' setting could not be read and was reset.");
            return null;
        }
    }

    private void PersistQueue()
    {
        Config["ItemQueue"] = JToken.FromObject(_queue);
        SaveConfig();
    }

    private void PersistPresets()
    {
        Config["Presets"] = JToken.FromObject(_presets);
        SaveConfig();
    }

    private void PersistCurrent()
    {
        if (_current is null)
            Config.Remove("CurrentlyCraftedItem");
        else
            Config["CurrentlyCraftedItem"] = JToken.FromObject(_current);

        SaveConfig();
    }

    // ---------------------------------------------------------------------------------------
    // Window
    // ---------------------------------------------------------------------------------------

    private void OpenWindow(OpenReason reason)
    {
        _windowOpen = true;
        _openReason = reason;
        _autoOpenPaused = false;
    }

    private void DrawWindow()
    {
        if (!_windowOpen)
            return;

        var wasOpen = _windowOpen;
        ImGui.SetNextWindowSize(new Vector2(420, 320), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Workshop Crafting##azusVaultWorkshoppa", ref _windowOpen,
                ImGuiWindowFlags.MenuBar | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.End();
            return;
        }

        if (wasOpen && !_windowOpen)
            _autoOpenPaused = true;

        try
        {
            if (ImGui.BeginMenuBar())
            {
                ImGui.BeginDisabled(_stage != WorkshoppaStage.Stopped);
                DrawPresetsMenu();
                DrawClipboardMenu();
                ImGui.EndDisabled();
                ImGui.EndMenuBar();
            }

            DrawCurrentCraft();

            if (_checkInventory)
            {
                ImGui.Separator();
                DrawMaterialList();
            }

            ImGui.Separator();
            DrawQueue();
            ImGui.Separator();
            ImGui.TextUnformatted($"Stage: {_stage}");
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawCurrentCraft()
    {
        if (_current is not null)
        {
            var craft = FindCraft(_current.WorkshopItemId);
            if (craft is null)
            {
                ImGui.TextColored(ImGuiColors.DalamudRed, "The current project is no longer in the workshop catalogue.");
                if (ImGui.Button("Clear current project"))
                {
                    _current = null;
                    PersistCurrent();
                }

                return;
            }

            ImGui.Text("Currently crafting:");
            DrawIcon(craft.IconId, ImGui.GetFrameHeight());
            ImGui.TextUnformatted(craft.Name);
            ImGui.Spacing();

            if (_stage == WorkshoppaStage.Stopped)
            {
                if (ImGui.Button("Check inventory"))
                    _checkInventory = !_checkInventory;

                ImGui.SameLine();
                ImGui.BeginDisabled(!_nearStation || !IsDiscipleOfHandOrLand);
                var startLabel = _current.StartedCrafting ? "Resume" : "Start crafting";
                if (ImGui.Button(startLabel))
                {
                    _buttonState = _current.StartedCrafting ? ButtonState.Resume : ButtonState.Start;
                    _checkInventory = false;
                }

                ImGui.EndDisabled();
                ImGui.SameLine();

                var keysHeld = ImGui.GetIO().KeyCtrl && ImGui.GetIO().KeyShift;
                ImGui.BeginDisabled(!keysHeld);
                if (ImGui.Button("Cancel"))
                {
                    _buttonState = ButtonState.Pause;
                    _current = null;
                    PersistCurrent();
                }

                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !keysHeld)
                {
                    ImGui.SetTooltip("Hold CTRL+SHIFT to remove this project from the queue. "
                        + "Cancel or finish the workshop project by hand before you continue.");
                }

                ShowErrorConditions();
            }
            else
            {
                ImGui.BeginDisabled(_stage == WorkshoppaStage.RequestStop);
                if (ImGui.Button("Pause"))
                    _buttonState = ButtonState.Pause;
                ImGui.EndDisabled();
            }

            return;
        }

        ImGui.Text("Currently crafting: ---");
        if (ImGui.Button("Check inventory"))
            _checkInventory = !_checkInventory;

        ImGui.SameLine();
        var canStart = _nearStation
            && _queue.Sum(x => x.Quantity) > 0
            && _stage == WorkshoppaStage.Stopped
            && IsDiscipleOfHandOrLand;
        ImGui.BeginDisabled(!canStart);
        if (ImGui.Button("Start crafting"))
        {
            _buttonState = ButtonState.Start;
            _checkInventory = false;
        }

        ImGui.EndDisabled();
        ShowErrorConditions();
    }

    private void DrawQueue()
    {
        ImGui.Text("Queue:");
        ImGui.BeginDisabled(_stage != WorkshoppaStage.Stopped);

        QueuedItem? itemToRemove = null;
        for (var i = 0; i < _queue.Count; ++i)
        {
            ImGui.PushID($"ItemQueue{i}");
            var item = _queue[i];
            var craft = FindCraft(item.WorkshopItemId);
            if (craft is not null)
            {
                DrawIcon(craft.IconId, ImGui.GetFrameHeight());

                ImGui.SetNextItemWidth(Math.Max(100 * ImGui.GetIO().FontGlobalScale,
                    4 * (ImGui.GetFrameHeight() + ImGui.GetStyle().FramePadding.X)));
                var quantity = item.Quantity;
                if (ImGui.InputInt(craft.Name, ref quantity))
                {
                    item.Quantity = Math.Max(0, quantity);
                    PersistQueue();
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"))
                    itemToRemove = item;
            }
            else
            {
                ImGui.TextColored(ImGuiColors.DalamudRed, $"Unknown workshop item {item.WorkshopItemId}");
                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"))
                    itemToRemove = item;
            }

            ImGui.PopID();
        }

        if (itemToRemove is not null)
        {
            _queue.Remove(itemToRemove);
            PersistQueue();
        }

        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (ImGui.BeginCombo("##CraftSelection", "Add craft...", ImGuiComboFlags.HeightLarge))
        {
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            ImGui.InputTextWithHint("##CraftFilter", "Filter...", ref _searchString, 256);

            var crafts = _cache?.Crafts ?? [];
            foreach (var craft in crafts
                         .Where(x => x.Name.Contains(_searchString, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(x => x.WorkshopItemId))
            {
                if (ImGui.Selectable($"{craft.Name}##SelectCraft{craft.WorkshopItemId}", false, ImGuiSelectableFlags.SpanAllColumns))
                {
                    _queue.Add(new QueuedItem { WorkshopItemId = craft.WorkshopItemId, Quantity = 1 });
                    PersistQueue();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.EndDisabled();
    }

    private void DrawPresetsMenu()
    {
        if (!ImGui.BeginMenu("Presets"))
            return;

        if (_presets.Count == 0)
        {
            ImGui.BeginDisabled();
            ImGui.MenuItem("Import queue from preset");
            ImGui.EndDisabled();
        }
        else if (ImGui.BeginMenu("Import queue from preset"))
        {
            foreach (var preset in _presets)
            {
                ImGui.PushID($"Preset{preset.Id}");
                if (ImGui.MenuItem(preset.Name))
                {
                    foreach (var item in preset.ItemQueue)
                    {
                        var queued = _queue.FirstOrDefault(x => x.WorkshopItemId == item.WorkshopItemId);
                        if (queued is not null)
                            queued.Quantity += item.Quantity;
                        else
                            _queue.Add(new QueuedItem { WorkshopItemId = item.WorkshopItemId, Quantity = item.Quantity });
                    }

                    PersistQueue();
                    Notify($"Imported {preset.ItemQueue.Count} items from preset.");
                }

                ImGui.PopID();
            }

            ImGui.EndMenu();
        }

        if (_queue.Count == 0)
        {
            ImGui.BeginDisabled();
            ImGui.MenuItem("Export queue to preset");
            ImGui.EndDisabled();
        }
        else if (ImGui.BeginMenu("Export queue to preset"))
        {
            ImGui.InputTextWithHint("##NewPresetName", "Preset name...", ref _newPresetName, 64);

            ImGui.BeginDisabled(_presets.Any(x => x.Name.Equals(_newPresetName, StringComparison.OrdinalIgnoreCase)));
            if (ImGui.Button("Save preset"))
            {
                _presets.Add(new Preset
                {
                    Id = Guid.NewGuid(),
                    Name = _newPresetName,
                    ItemQueue = _queue.Select(x => new QueuedItem
                    {
                        WorkshopItemId = x.WorkshopItemId,
                        Quantity = x.Quantity,
                    }).ToList(),
                });

                PersistPresets();
                Notify($"Saved queue as preset '{_newPresetName}'.");
                _newPresetName = string.Empty;
            }

            ImGui.EndDisabled();
            ImGui.EndMenu();
        }

        if (_presets.Count == 0)
        {
            ImGui.BeginDisabled();
            ImGui.MenuItem("Delete preset");
            ImGui.EndDisabled();
        }
        else if (ImGui.BeginMenu("Delete preset"))
        {
            Guid? presetToRemove = null;
            foreach (var preset in _presets)
            {
                ImGui.PushID($"Preset{preset.Id}");
                if (ImGui.MenuItem(preset.Name))
                    presetToRemove = preset.Id;
                ImGui.PopID();
            }

            if (presetToRemove is not null)
            {
                var preset = _presets.First(x => x.Id == presetToRemove);
                _presets.Remove(preset);
                PersistPresets();
                Notify($"Deleted preset '{preset.Name}'.");
            }

            ImGui.EndMenu();
        }

        ImGui.EndMenu();
    }

    private void DrawClipboardMenu()
    {
        if (!ImGui.BeginMenu("Clipboard"))
            return;

        List<QueuedItem> fromClipboard = [];
        try
        {
            var clipboardText = ImGui.GetClipboardText();
            if (!string.IsNullOrWhiteSpace(clipboardText))
            {
                foreach (var line in clipboardText.ReplaceLineEndings().Split(Environment.NewLine))
                {
                    var match = CountAndName.Match(line);
                    if (!match.Success)
                        continue;

                    var craft = (_cache?.Crafts ?? []).FirstOrDefault(x =>
                        x.Name.Equals(match.Groups[2].Value, StringComparison.OrdinalIgnoreCase));
                    if (craft is not null && int.TryParse(match.Groups[1].Value, out var quantity))
                        fromClipboard.Add(new QueuedItem { WorkshopItemId = craft.WorkshopItemId, Quantity = quantity });
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Context.PluginLog.Debug(ex, "Workshoppa: the clipboard could not be read.");
        }

        ImGui.BeginDisabled(fromClipboard.Count == 0);
        if (ImGui.MenuItem("Import queue from clipboard"))
        {
            foreach (var item in fromClipboard)
            {
                var queued = _queue.FirstOrDefault(x => x.WorkshopItemId == item.WorkshopItemId);
                if (queued is not null)
                    queued.Quantity += item.Quantity;
                else
                    _queue.Add(new QueuedItem { WorkshopItemId = item.WorkshopItemId, Quantity = item.Quantity });
            }

            PersistQueue();
            Notify($"Imported {fromClipboard.Count} items from clipboard.");
        }

        ImGui.EndDisabled();

        ImGui.BeginDisabled(_queue.Count == 0);
        if (ImGui.MenuItem("Export queue to clipboard"))
        {
            var lines = _queue
                .Select(x => $"{x.Quantity.ToString(CultureInfo.InvariantCulture)}x {FindCraft(x.WorkshopItemId)?.Name ?? x.WorkshopItemId.ToString(CultureInfo.InvariantCulture)}");
            ImGui.SetClipboardText(string.Join(Environment.NewLine, lines));
            Notify("Copied the queue to the clipboard.");
        }

        if (ImGui.MenuItem("Export material list to clipboard"))
        {
            var mats = (_recipeTree?.ResolveRecipes(GetMaterialList()) ?? [])
                .Where(x => x.Type == Ingredient.EType.Craftable);
            ImGui.SetClipboardText(string.Join(Environment.NewLine, mats.Select(x => $"{x.TotalQuantity}x {x.Name}")));
            Notify("Copied the material list to the clipboard.");
        }

        if (ImGui.MenuItem("Export gathered/venture materials to clipboard"))
        {
            var mats = (_recipeTree?.ResolveRecipes(GetMaterialList()) ?? [])
                .Where(x => x.Type == Ingredient.EType.Gatherable);
            ImGui.SetClipboardText(string.Join(Environment.NewLine, mats.Select(x => $"{x.TotalQuantity}x {x.Name}")));
            Notify("Copied the gathered material list to the clipboard.");
        }

        ImGui.EndDisabled();
        ImGui.EndMenu();
    }

    private void DrawMaterialList()
    {
        ImGui.Text("Items needed for all crafts in queue:");
        var items = GetMaterialList();
        var inventoryManager = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance();

        ImGui.Indent(20);
        foreach (var item in items)
        {
            var inInventory = 0;
            if (inventoryManager != null)
            {
                inInventory =
                    inventoryManager->GetInventoryItemCount(item.ItemId, true, false, false) +
                    inventoryManager->GetInventoryItemCount(item.ItemId, false, false, false);
            }

            DrawIcon(item.IconId, ImGui.GetFrameHeight());
            ImGui.TextColored(inInventory >= item.TotalQuantity ? ImGuiColors.HealerGreen : ImGuiColors.DalamudRed,
                $"{item.Name} ({inInventory} / {item.TotalQuantity})");
        }

        ImGui.Unindent(20);
    }

    private List<Ingredient> GetMaterialList()
    {
        var workshopItemIds = _queue
            .SelectMany(x => Enumerable.Range(0, Math.Max(0, x.Quantity)).Select(_ => x.WorkshopItemId))
            .ToList();

        var completedForCurrentCraft = new Dictionary<uint, int>();
        if (_current is not null)
        {
            workshopItemIds.Add(_current.WorkshopItemId);

            var craft = FindCraft(_current.WorkshopItemId);
            if (craft is not null)
            {
                for (var i = 0; i < _current.PhasesComplete && i < craft.Phases.Count; ++i)
                {
                    foreach (var item in craft.Phases[(int)i].Items)
                        AddMaterial(completedForCurrentCraft, item.ItemId, item.TotalQuantity);
                }

                if (_current.PhasesComplete < craft.Phases.Count)
                {
                    foreach (var item in _current.ContributedItemsInCurrentPhase)
                        AddMaterial(completedForCurrentCraft, item.ItemId, (int)item.QuantityComplete);
                }
            }
        }

        return workshopItemIds
            .Select(FindCraft)
            .Where(x => x is not null)
            .SelectMany(x => x!.Phases)
            .SelectMany(x => x.Items)
            .GroupBy(x => new { x.Name, x.ItemId, x.IconId })
            .OrderBy(x => x.Key.Name)
            .Select(x => new Ingredient
            {
                ItemId = x.Key.ItemId,
                IconId = x.Key.IconId,
                Name = x.Key.Name,
                TotalQuantity = completedForCurrentCraft.TryGetValue(x.Key.ItemId, out var completed)
                    ? x.Sum(y => y.TotalQuantity) - completed
                    : x.Sum(y => y.TotalQuantity),
                Type = Ingredient.EType.Craftable,
            })
            .ToList();
    }

    private static void AddMaterial(Dictionary<uint, int> completedForCurrentCraft, uint itemId, int quantity)
    {
        completedForCurrentCraft[itemId] = completedForCurrentCraft.TryGetValue(itemId, out var existing)
            ? existing + quantity
            : quantity;
    }

    private void ShowErrorConditions()
    {
        if (!WorkshopTerritories.Contains(Context.TerritoryType))
            ImGui.TextColored(ImGuiColors.DalamudRed, "You are not in the Company Workshop.");
        else if (!_nearStation)
            ImGui.TextColored(ImGuiColors.DalamudRed, "You are not near a Fabrication Station.");

        if (!IsDiscipleOfHandOrLand)
            ImGui.TextColored(ImGuiColors.DalamudRed, "You need to be a Disciple of the Hand or Land to start crafting.");
    }

    private WorkshopCraft? FindCraft(uint workshopItemId)
        => _cache?.Crafts.FirstOrDefault(x => x.WorkshopItemId == workshopItemId);

    private void DrawIcon(uint iconId, float size)
    {
#pragma warning disable CA2000 // The texture wrap is owned and cached by the texture provider.
        var icon = _icons?.GetIcon(iconId);
#pragma warning restore CA2000
        if (icon is null)
            return;

        ImGui.Image(icon.Handle, new Vector2(size));
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight()) / 2);
    }

    private static readonly System.Text.RegularExpressions.Regex CountAndName = new(@"^(\d{1,5})x?\s+(.*)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private enum ButtonState
    {
        None,
        Start,
        Resume,
        Pause,
        Stop,
    }

    private enum OpenReason
    {
        None,
        Command,
        NearFabricationStation,
    }
}
