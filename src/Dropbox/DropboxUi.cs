using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Dropbox;

/// <summary>Draws the original Dropbox tabs directly inside the vault module card.</summary>
internal sealed class DropboxUi
{
    private static readonly Vector4 ErrorColor = new(1f, 0.35f, 0.35f, 1f);
    private static readonly Vector4 SuccessColor = new(0.4f, 0.85f, 0.4f, 1f);
    private static readonly NumberFormatInfo NumberFormat = new() { NumberGroupSeparator = "." };

    /// <summary>Fixed content height so switching tabs does not resize the card.</summary>
    private static float TabContentHeight => Theme.Px(260f);

    private readonly ModuleContext _context;
    private readonly DropboxSettings _settings;
    private readonly DropboxTradeController _controller;
    private readonly Dictionary<DropboxItemDescriptor, int> _quantities = [];
    private readonly DropboxTradeQueueEntry _newTrade = new();
    private string _filter = string.Empty;
    private bool _onlySelected;
    private string? _actionError;

    public DropboxUi(ModuleContext context, DropboxSettings settings, DropboxTradeController controller)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(controller);

        _context = context;
        _settings = settings;
        _controller = controller;
    }

    public void Draw()
    {
        DrawStatus();

        if (!ImGui.BeginTabBar("###dropboxTabs"))
            return;

        try
        {
            if (ImGui.BeginTabItem("Main"))
            {
                try
                {
                    DrawTabContent("###dropboxMainTab", DrawMainTab);
                }
                finally
                {
                    ImGui.EndTabItem();
                }
            }

            if (ImGui.BeginTabItem("Item Trade Queue"))
            {
                try
                {
                    DrawTabContent("###dropboxItemTab", DrawItemQueueTab);
                }
                finally
                {
                    ImGui.EndTabItem();
                }
            }

            if (ImGui.BeginTabItem("Trade Queue"))
            {
                try
                {
                    DrawTabContent("###dropboxTradeTab", DrawTradeQueueTab);
                }
                finally
                {
                    ImGui.EndTabItem();
                }
            }

            if (ImGui.BeginTabItem("Debug"))
            {
                try
                {
                    DrawTabContent("###dropboxDebugTab", DrawDebugTab);
                }
                finally
                {
                    ImGui.EndTabItem();
                }
            }
        }
        finally
        {
            ImGui.EndTabBar();
        }
    }

    private static void DrawTabContent(string id, Action draw)
    {
        var visible = ImGui.BeginChild(id, new Vector2(0, TabContentHeight), false);
        try
        {
            if (visible)
                draw();
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    private void DrawStatus()
    {
        if (_controller.IsSuspended)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
            {
                ImGui.TextWrapped(
                    "The original Dropbox plugin is active. The vault's Dropbox automation is paused " +
                    "until the original plugin is unloaded.");
            }

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        if (!string.IsNullOrWhiteSpace(_actionError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
                ImGui.TextWrapped(_actionError);
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }
    }

    private void DrawMainTab()
    {
        var changed = false;

        var active = _settings.Active;
        if (ImGui.Checkbox("Enable auto-accept trades", ref active))
        {
            _settings.Active = active;
            changed = true;
        }

        var permanent = _settings.PermanentActive;
        if (ImGui.Checkbox("Save enabled state through game restarts", ref permanent))
        {
            _settings.PermanentActive = permanent;
            changed = true;
        }

        ImGui.SetNextItemWidth(200f);
        var delay = _settings.Delay;
        if (ImGui.SliderInt("Delay before accepting (ms)", ref delay, 0, DropboxSettings.MaxDelay))
        {
            _settings.Delay = delay;
            changed = true;
        }

        var autoConfirm5 = _settings.AutoConfirm5;
        if (ImGui.Checkbox("Auto-confirm once 5 item slots are filled", ref autoConfirm5))
        {
            _settings.AutoConfirm5 = autoConfirm5;
            changed = true;
        }

        ImGui.SetNextItemWidth(200f);
        var autoConfirmGil = _settings.AutoConfirmGil;
        if (ImGui.SliderInt(
                "Auto-confirm on incoming gil offering, >=",
                ref autoConfirmGil,
                0,
                DropboxSettings.MaxGilPerTrade))
        {
            _settings.AutoConfirmGil = autoConfirmGil;
            changed = true;
        }

        var silent = _settings.Silent;
        if (ImGui.Checkbox("Silent operation", ref silent))
        {
            _settings.Silent = silent;
            changed = true;
        }

        ImGui.Separator();
        var noOp = _settings.NoOp;
        if (ImGui.Checkbox("Not operational", ref noOp))
        {
            _settings.NoOp = noOp;
            changed = true;
        }

        if (changed)
            SaveSettings();
    }

    private void DrawItemQueueTab()
    {
        if (_controller.Tasks.IsBusy)
        {
            if (ImGui.Button("Stop##dropboxStopItems"))
                _controller.StopTasks();

            ImGui.TextUnformatted($"Processing task:\n{_controller.Tasks.CurrentTaskName}");
            return;
        }

        if (!_controller.IsOfferAvailable)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
                ImGui.TextWrapped(_controller.OfferError ?? "Item trading is unavailable.");
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        ImGui.TextUnformatted("Select items to trade:");
        ImGui.SetNextItemWidth(200f);
        ImGui.InputTextWithHint("##dropboxFilter", "Search", ref _filter, 100);
        ImGui.SameLine();
        ImGui.Checkbox("Show only selected", ref _onlySelected);
        ImGui.SameLine();
        DrawFocusControls();
        if (_context.TargetManager.FocusTarget is IPlayerCharacter tradePartner)
        {
            ImGui.SameLine();
            DrawBeginTradingButton(tradePartner);
        }

        var records = _controller.GetTradeableItems();
        PurgeSelection(records);

        var listHeight = Math.Max(
            Theme.Px(120f),
            ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing());
        ImGui.BeginChild("###dropboxItemList", new Vector2(0, listHeight), true);
        try
        {
            DrawItemTable(records);
        }
        finally
        {
            ImGui.EndChild();
        }

        if (_context.TargetManager.FocusTarget is not IPlayerCharacter)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
                ImGui.TextUnformatted("Focus target your trade partner to begin trading.");
        }
    }

    private void DrawBeginTradingButton(IPlayerCharacter player)
    {
        var hasItems = _quantities.Any(entry => entry.Value > 0);
        ImGui.BeginDisabled(hasItems && !_controller.IsOfferAvailable);
        var beginClicked = false;
        try
        {
            beginClicked = ImGui.Button($"Begin trading with {player.Name}");
        }
        finally
        {
            ImGui.EndDisabled();
        }

        if (!beginClicked)
            return;

        try
        {
            if (_controller.BeginTradingWithFocusTarget(_quantities, out var error))
                _actionError = null;
            else
                _actionError = error;
        }
#pragma warning disable CA1031 // A failed selection must stay contained in the module card.
        catch (Exception ex)
        {
            _actionError = ex.Message;
        }
#pragma warning restore CA1031
    }

    private void DrawFocusControls()
    {
        if (_context.TargetManager.FocusTarget is IPlayerCharacter focusTarget)
        {
            if (ImGui.Button("Clear focus target"))
                _context.TargetManager.FocusTarget = null;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Focus target: {focusTarget.Name}");
        }
        else if (_context.TargetManager.Target is IPlayerCharacter)
        {
            if (ImGui.Button("Focus target"))
                _context.TargetManager.FocusTarget = _context.TargetManager.Target;
        }
        else
        {
            ImGui.BeginDisabled();
            try
            {
                ImGui.Button("Focus target");
            }
            finally
            {
                ImGui.EndDisabled();
            }
        }
    }

    private void DrawItemTable(List<DropboxItemRecord> records)
    {
        if (!ImGui.BeginTable(
                "###dropboxItemTable",
                3,
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
        {
            return;
        }

        try
        {
            ImGui.TableSetupColumn("Icon", ImGuiTableColumnFlags.WidthFixed, Theme.Px(32f));
            ImGui.TableSetupColumn("Quantity", ImGuiTableColumnFlags.WidthFixed, Theme.Px(280f));
            ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);

            foreach (var record in records)
            {
                var name = _controller.GetItemName(record.Descriptor.Id, record.Descriptor.Hq);
                if (_filter.Length > 0 && !name.Contains(_filter, StringComparison.OrdinalIgnoreCase))
                    continue;

                _quantities.TryGetValue(record.Descriptor, out var quantity);
                if (_onlySelected && quantity <= 0)
                    continue;

                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                DrawIcon(_controller.GetItemIcon(record.Descriptor.Id), new Vector2(24f));

                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(Theme.Px(170f));
                if (ImGui.DragInt($"##dropboxQuantity{record.Descriptor}", ref quantity, 1f, 0, (int)record.Count))
                    _quantities[record.Descriptor] = Math.Clamp(quantity, 0, (int)record.Count);
                ImGui.SameLine();
                ImGui.TextUnformatted($"/ {record.Count.ToString("N0", NumberFormat)}");

                ImGui.TableNextColumn();
                if (quantity > 0)
                    ImGui.TextColored(SuccessColor, name);
                else
                    ImGui.TextUnformatted(name);
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private void DrawTradeQueueTab()
    {
        if (_controller.Tasks.IsBusy)
        {
            ImGui.TextColored(
                SuccessColor,
                $"{_controller.Tasks.NumQueuedTasks.ToString(CultureInfo.InvariantCulture)} steps remaining");
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop##dropboxStopQueue"))
                _controller.StopTasks();
        }
        else
        {
            ImGui.TextUnformatted("No tasks are running");
            ImGui.SameLine();
            if (ImGui.SmallButton("Run all"))
                _controller.RunAllTradeQueue();
        }

        ImGui.SetNextItemWidth(200f);
        var hint = _context.TargetManager.Target is IPlayerCharacter target
            ? DropboxItemCatalog.GetSender(target)
            : "Player Name@World";
        var tradeName = _newTrade.Player;
        if (ImGui.InputTextWithHint("##dropboxTradeName", hint, ref tradeName, 100))
            _newTrade.Player = tradeName;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(180f);
        var gil = _newTrade.Gil;
        if (ImGui.InputInt("Gil", ref gil, 100000, 100000))
            _newTrade.Gil = Math.Max(0, gil);
        ImGui.SameLine();
        if (ImGui.Button("Add"))
        {
            var player = _newTrade.Player;
            if (player.Length == 0 && _context.TargetManager.Target is IPlayerCharacter targetPlayer)
                player = DropboxItemCatalog.GetSender(targetPlayer);

            _controller.AddTradeQueueEntry(player, _newTrade.Gil);
            _actionError = null;
        }

        var removeIndex = -1;
        for (var i = 0; i < _settings.TradeQueue.Count; i++)
        {
            var entry = _settings.TradeQueue[i];
            ImGui.PushID(i);
            try
            {
                if (ImGui.ArrowButton("##dropboxUp", ImGuiDir.Up) && i > 0)
                {
                    (_settings.TradeQueue[i], _settings.TradeQueue[i - 1]) =
                        (_settings.TradeQueue[i - 1], _settings.TradeQueue[i]);
                    SaveSettings();
                }

                ImGui.SameLine();
                if (ImGui.ArrowButton("##dropboxDown", ImGuiDir.Down)
                    && i < _settings.TradeQueue.Count - 1)
                {
                    (_settings.TradeQueue[i], _settings.TradeQueue[i + 1]) =
                        (_settings.TradeQueue[i + 1], _settings.TradeQueue[i]);
                    SaveSettings();
                }

                ImGui.SameLine();
                ImGui.TextUnformatted(
                    $"{entry.Player}: {entry.Gil.ToString("N0", NumberFormat)}");

                ImGui.SameLine();
                if (ImGuiComponents.IconButton(FontAwesomeIcon.Trash))
                    removeIndex = i;

                ImGui.SameLine();
                if (ImGuiComponents.IconButton(FontAwesomeIcon.StepForward))
                    _controller.EnqueueTradeQueueEntry(entry);
            }
            finally
            {
                ImGui.PopID();
            }
        }

        if (removeIndex >= 0)
        {
            _settings.TradeQueue.RemoveAt(removeIndex);
            SaveSettings();
        }
    }

    private void DrawDebugTab()
    {
        ImGui.TextUnformatted($"Trade partner: {_controller.TradePartnerName}");
        ImGui.TextUnformatted($"Current task: {_controller.Tasks.CurrentTaskName}");
        ImGui.TextUnformatted(
            $"Queued tasks: {_controller.Tasks.NumQueuedTasks.ToString(CultureInfo.InvariantCulture)}");

        if (ImGui.Button("Step on"))
            _controller.Tasks.SetStepMode(true);
        ImGui.SameLine();
        if (ImGui.Button("Step off"))
            _controller.Tasks.SetStepMode(false);
        ImGui.SameLine();
        if (ImGui.Button("Step"))
            _controller.Tasks.Step();

        var maxGil = _controller.MaxGil;
        if (ImGui.InputInt("Max gil per trade", ref maxGil))
            _controller.MaxGil = Math.Clamp(maxGil, 1, DropboxSettings.MaxGilPerTrade);

        if (ImGui.Button("Open gil input"))
            _controller.OpenGilInputNow();
        ImGui.SameLine();
        if (ImGui.Button("Set numeric input to 6"))
            _controller.SetNumericInputNow(6);

        if (!_controller.IsOfferAvailable)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
                ImGui.TextWrapped(_controller.OfferError ?? "Item trading is unavailable.");
        }
    }

    private void PurgeSelection(List<DropboxItemRecord> records)
    {
        var available = new Dictionary<DropboxItemDescriptor, uint>(records.Count);
        foreach (var record in records)
            available[record.Descriptor] = record.Count;

        List<DropboxItemDescriptor>? missing = null;
        foreach (var descriptor in _quantities.Keys.ToList())
        {
            if (available.TryGetValue(descriptor, out var count))
            {
                _quantities[descriptor] = Math.Min(_quantities[descriptor], (int)count);
            }
            else
            {
                (missing ??= []).Add(descriptor);
            }
        }

        if (missing is null)
            return;

        foreach (var descriptor in missing)
            _quantities.Remove(descriptor);
    }

    private void SaveSettings()
    {
        if (!_controller.SaveSettings())
            _actionError = "The Dropbox settings could not be saved. See the Dalamud log for details.";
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
}
