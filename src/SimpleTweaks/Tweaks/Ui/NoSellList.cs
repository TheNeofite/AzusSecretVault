using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Hooking;
using Dalamud.Interface.ImGuiNotification;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Locks a user-defined list of items so they cannot be sold to a vendor.</summary>
internal sealed unsafe class NoSellList : SimpleTweak
{
    private static readonly Regex TeamcraftRegex =
        new(@"^(\d+)x (.*)$", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private Hook<SellItemFromVirtual>? _sellItemFromRetainerHook;
    private Hook<SellItemFromVirtual>? _sellItemFromInventoryVFuncHook;
    private Hook<SellItemFromInventory>? _sellItemFromInventoryHook;

    private string _inputNewItemName = string.Empty;
    private string _addItemError = string.Empty;
    private List<Item> _matchedItems = [];

    public NoSellList(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "NoSellList";

    public override string Name => "No Sell List";

    public override string Description =>
        "Allows you to define a list of items that cannot be sold to a vendor.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _sellItemFromRetainerHook = AddHook<SellItemFromVirtual>(
            "48 89 6C 24 ?? 48 89 74 24 ?? 57 48 83 EC ?? 80 B9 ?? ?? ?? ?? ?? 41 8B F0",
            SellItemFromRetainerDetour);

        _sellItemFromInventoryVFuncHook = AddHook<SellItemFromVirtual>(
            "48 89 6C 24 ?? 48 89 74 24 ?? 57 48 83 EC 20 41 8B F0 8B EA E8",
            SellItemFromInventoryVFuncDetour);

        _sellItemFromInventoryHook = AddHook<SellItemFromInventory>(
            "E8 ?? ?? ?? ?? 48 8B 5C 24 ?? 33 C0 89 06",
            SellItemFromInventoryDetour);
    }

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        ImGui.TextUnformatted("Locked Items:");
        var tabBarOpen = ImGui.BeginTabBar("##noSellListTabs");
        if (tabBarOpen)
        {
            if (ImGui.BeginTabItem("Default List"))
        {
            if (DrawList(NoSellListIds()))
                SaveConfig();
            ImGui.EndTabItem();
        }

        var customLists = CustomLists();
        var removeIndex = -1;
        for (var i = 0; i < customLists.Count; i++)
        {
            if (customLists[i] is not JObject list)
                continue;

            ImGui.PushID("customList_" + i.ToString(CultureInfo.InvariantCulture));
            var enabled = ReadBool(list, "Enabled", true);
            var name = ReadString(list, "Name", "New List");
            var open = ImGui.BeginTabItem(name + "###customListTab");
            if (open)
            {
                if (ImGui.Checkbox("###customListEnabled", ref enabled))
                {
                    list["Enabled"] = enabled;
                    SaveConfig();
                }

                ImGui.SameLine();
                if (ImGui.InputText("###customListName", ref name, 32))
                {
                    list[nameof(Name)] = name;
                    SaveConfig();
                }

                ImGui.SameLine();
                if (ImGui.Button("Delete List") && ImGui.GetIO().KeyShift)
                    removeIndex = i;

                if (ImGui.IsItemHovered() && !ImGui.GetIO().KeyShift)
                    ImGui.SetTooltip("Hold SHIFT to confirm delete.");

                if (DrawList(GetListIds(list)))
                    SaveConfig();
                ImGui.EndTabItem();
            }

            ImGui.PopID();
        }

        if (removeIndex >= 0)
        {
            customLists.RemoveAt(removeIndex);
            SaveConfig();
        }

            if (ImGui.TabItemButton("+##addNoSellList"))
            {
                customLists.Add(new JObject
                {
                    ["Enabled"] = true,
                    [nameof(Name)] = "New List",
                    [nameof(Id)] = Guid.NewGuid().ToString(),
                    ["NoSellList"] = new JArray(),
                });
                SaveConfig();
            }
        }

        ImGui.EndTabBar();
    }

    private bool DrawList(JArray itemList)
    {
        var changed = false;
        if (!ImGui.BeginChild("##noSellItemListView", new Vector2(-1, 200)))
        {
            ImGui.EndChild();
            return false;
        }

        if (ImGui.BeginTable("##lockedItemsTable", 2))
        {
            ImGui.TableSetupColumn("Item Name", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("###deleteItem", ImGuiTableColumnFlags.WidthFixed, 100);
            ImGui.TableHeadersRow();
            ImGui.TableNextColumn();

            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##newItemName", ref _inputNewItemName, 150);
            ImGui.TextUnformatted(_addItemError);
            ImGui.TableNextColumn();

            changed |= DrawAddControls(itemList);

            var clickedMatch = false;
            foreach (var item in _matchedItems)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"[{item.RowId}] {item.Name.ExtractText()}");
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                if (!ImGui.Button("Add##addMatched" + item.RowId.ToString(CultureInfo.InvariantCulture)))
                    continue;

                clickedMatch = true;
                AddId(itemList, item.RowId);
                changed = true;
                _inputNewItemName = string.Empty;
                _addItemError = string.Empty;
            }

            if (clickedMatch)
                _matchedItems = [];

            var removeId = 0U;
            foreach (var id in ReadIds(itemList))
            {
                var itemInfo = Context.DataManager.GetExcelSheet<Item>().GetRowOrDefault(id);
                var name = itemInfo?.Name.ExtractText() ?? string.Empty;
                if (string.IsNullOrEmpty(name))
                    continue;

                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"[{id}] {name}");
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Button("Remove##removeItem" + id.ToString(CultureInfo.InvariantCulture)))
                    removeId = id;
            }

            if (removeId != 0 && RemoveId(itemList, removeId))
                changed = true;

            ImGui.EndTable();
        }

        ImGui.EndChild();
        return changed;
    }

    private bool DrawAddControls(JArray itemList)
    {
        if (!ImGui.GetIO().KeyShift)
        {
            if (!ImGui.Button("Add Item") || string.IsNullOrWhiteSpace(_inputNewItemName))
                return false;

            _addItemError = string.Empty;
            var idValid = uint.TryParse(_inputNewItemName, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id);
            var items = Context.DataManager.GetExcelSheet<Item>()
                .Where(item => (idValid && item.RowId == id)
                               || string.Equals(item.Name.ExtractText(), _inputNewItemName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            switch (items.Count)
            {
                case 0:
                    _addItemError = "No item found";
                    break;
                case > 1:
                    _addItemError = "Multiple matches found. Please select one.";
                    _matchedItems = items;
                    break;
                default:
                    if (!AddId(itemList, items[0].RowId))
                        _addItemError = "Item already in list";
                    else
                        _inputNewItemName = string.Empty;
                    break;
            }

            return true;
        }

        if (!ImGui.Button("Import Clipboard"))
            return false;

        var sheet = Context.DataManager.GetExcelSheet<Item>();
        foreach (var line in ImGui.GetClipboardText().Split('\n').Select(line => line.Trim()))
        {
            var match = TeamcraftRegex.Match(line);
            var name = match.Success ? match.Groups[2].Value : line;
            var found = sheet.FirstOrDefault(item => string.Equals(
                item.Name.ExtractText(),
                name,
                StringComparison.OrdinalIgnoreCase));
            if (found.RowId != 0)
                AddId(itemList, found.RowId);
        }

        return true;
    }

    private bool CanSell(int slotIndex, InventoryType inventory)
    {
        try
        {
            var container = InventoryManager.Instance()->GetInventoryContainer(inventory);
            if (container is null)
                return true;

            var slot = container->GetInventorySlot(slotIndex);
            if (slot is null)
                return true;

            var itemId = slot->ItemId;
            if (ReadIds(NoSellListIds()).Contains(itemId))
            {
                var item = Context.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId);
                if (item is null)
                    return false;

                var name = item.Value.Name.ExtractText();
                if (!string.IsNullOrEmpty(name))
                {
                    ShowLocked(name, Name);
                    return false;
                }
            }

            foreach (var list in CustomLists())
            {
                if (list is not JObject entry || !ReadBool(entry, "Enabled", true))
                    continue;

                if (!ReadIds(GetListIds(entry)).Contains(itemId))
                    continue;

                var item = Context.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId);
                if (item is null)
                    return false;

                var name = item.Value.Name.ExtractText();
                if (!string.IsNullOrEmpty(name))
                {
                    ShowLocked(name, ReadString(entry, "Name", "Custom List"));
                    return false;
                }
            }
        }
#pragma warning disable CA1031 // Selling must stay possible if the check fails.
        catch
        {
            // ignored, same as upstream
        }
#pragma warning restore CA1031

        return true;
    }

    private void ShowLocked(string itemName, string listName)
    {
        var message = new SeString(
            new TextPayload(itemName),
            new TextPayload(" is locked by "),
            new TextPayload(listName),
            new NewLinePayload(),
            new TextPayload(Name),
            new TextPayload(" in "),
            new TextPayload(Plugin.DisplayName),
            new TextPayload("."));

        Context.NotificationManager.AddNotification(new Notification
        {
            Type = NotificationType.Error,
            Title = Plugin.DisplayName,
            Content = message.TextValue,
            InitialDuration = TimeSpan.FromSeconds(4),
        });
    }

    private void SellItemFromInventoryDetour(int slotIndex, InventoryType inventory)
    {
        if (CanSell(slotIndex, inventory))
            _sellItemFromInventoryHook!.Original(slotIndex, inventory);
    }

    private void SellItemFromRetainerDetour(void* a1, int slotIndex, InventoryType inventory)
    {
        if (CanSell(slotIndex, inventory))
            _sellItemFromRetainerHook!.Original(a1, slotIndex, inventory);
    }

    private void SellItemFromInventoryVFuncDetour(void* a1, int slotIndex, InventoryType inventory)
    {
        if (CanSell(slotIndex, inventory))
            _sellItemFromInventoryVFuncHook!.Original(a1, slotIndex, inventory);
    }

    private JArray NoSellListIds()
    {
        if (Config["NoSellList"] is JArray list)
            return list;

        list = new JArray();
        Config["NoSellList"] = list;
        return list;
    }

    private JArray CustomLists()
    {
        if (Config["CustomLists"] is JArray lists)
            return lists;

        lists = new JArray();
        Config["CustomLists"] = lists;
        return lists;
    }

    private static JArray GetListIds(JObject entry)
    {
        if (entry["NoSellList"] is JArray list)
            return list;

        list = new JArray();
        entry["NoSellList"] = list;
        return list;
    }

    private static IEnumerable<uint> ReadIds(JArray array)
    {
        foreach (var token in array)
        {
            if (token.Type == JTokenType.Integer)
                yield return token.Value<uint>();
        }
    }

    private static bool AddId(JArray array, uint id)
    {
        if (ReadIds(array).Contains(id))
            return false;

        array.Add(id);
        return true;
    }

    private static bool RemoveId(JArray array, uint id)
    {
        foreach (var token in array)
        {
            if (token.Type != JTokenType.Integer || token.Value<uint>() != id)
                continue;

            token.Remove();
            return true;
        }

        return false;
    }

    private static bool ReadBool(JObject entry, string key, bool fallback)
        => entry[key]?.Type == JTokenType.Boolean ? entry.Value<bool>(key) : fallback;

    private static string ReadString(JObject entry, string key, string fallback)
        => entry[key]?.Type == JTokenType.String ? entry.Value<string>(key) ?? fallback : fallback;

    private delegate void SellItemFromVirtual(void* a1, int slotIndex, InventoryType inventory);

    private delegate void SellItemFromInventory(int slotIndex, InventoryType inventory);
}
