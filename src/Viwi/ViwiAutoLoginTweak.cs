using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Memory;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.Viwi;

/// <summary>
/// Logs the configured character in from the title screen. Port of VIWI's AutoLogin, reduced
/// to the local login flow (no client restart, region recovery or quick-launch overlay).
/// </summary>
internal sealed unsafe class ViwiAutoLoginTweak : ViwiTweak
{
    public const string FeatureId = "AutoLogin";

    private const long ThrottleMilliseconds = 250;

    private long _lastTick;
    private bool _wasLoggedIn;
    private bool _pendingCommands;
    private bool _disconnected;
    private string _newCommand = string.Empty;

    public ViwiAutoLoginTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Auto Login";

    public override string Description =>
        "Logs the last used character in automatically when the title or character selection screen appears.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _disconnected = false;
        Track(Context.SubscribeLogout(OnLogout));
        OnFramework(Tick);
        if (Context.IsLoggedIn)
            CaptureSnapshot();
    }

    protected override void OnDisable()
    {
        _pendingCommands = false;
        _wasLoggedIn = false;
        _disconnected = false;
    }

    /// <summary>
    /// Marks a real disconnection. Like the original VIWI, only the network error codes
    /// start the automatic login; a normal logout or AutoRetainer's relog does not.
    /// </summary>
    private void OnLogout(int type, int code)
    {
        if (code is 90001 or 90002 or 90006 or 90007)
            _disconnected = true;
    }

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 260f))
        {
            var serviceAccount = GetInt("ServiceAccountIndex", 0);
            ImGui.SetNextItemWidth(120f);
            if (ImGui.InputInt("Service account index##autoLoginServiceAccount", ref serviceAccount))
            {
                SetValue("ServiceAccountIndex", Math.Max(0, serviceAccount));
                SaveConfig();
            }

            var runCommands = GetBool("RunLoginCommands", false);
            if (Widgets.ToggleRow("Run login commands after login", null, ref runCommands))
            {
                SetValue("RunLoginCommands", runCommands);
                SaveConfig();
            }
        }

        DrawCommandList();

        var character = GetString("CharacterName");
        var world = GetString("HomeWorldName");
        ImGui.TextDisabled(character.Length == 0
            ? "No character captured yet. Log in once with this option enabled."
            : $"Last character: {character}@{world}");

        if (ImGui.Button("Capture current character##autoLoginCapture") && Context.IsLoggedIn)
            CaptureSnapshot();
    }

    private void DrawCommandList()
    {
        var commands = GetStringList("LoginCommands");
        for (var i = 0; i < commands.Count; i++)
        {
            ImGui.PushID($"autoLoginCommand{i}");
            if (ImGui.SmallButton("Remove"))
            {
                commands.RemoveAt(i);
                SetStringList("LoginCommands", commands);
                SaveConfig();
                ImGui.PopID();
                break;
            }

            ImGui.SameLine();
            ImGui.TextUnformatted(commands[i]);
            ImGui.PopID();
        }

        ImGui.SetNextItemWidth(260f);
        ImGui.InputText("##autoLoginNewCommand", ref _newCommand, 500);
        ImGui.SameLine();
        if (ImGui.Button("Add command##autoLoginAddCommand") && _newCommand.Length > 0)
        {
            commands.Add(_newCommand);
            SetStringList("LoginCommands", commands);
            _newCommand = string.Empty;
            SaveConfig();
        }
    }

    private void SetStringList(string key, IEnumerable<string> values) => Config[key] = new JArray(values);

    private void Tick()
    {
        var now = Environment.TickCount64;
        if (now - _lastTick < ThrottleMilliseconds)
            return;
        _lastTick = now;

        if (Context.IsLoggedIn)
        {
            if (!_wasLoggedIn)
            {
                _wasLoggedIn = true;
                CaptureSnapshot();
                _pendingCommands = GetBool("RunLoginCommands", false) && _disconnected;
                _disconnected = false;
            }

            if (_pendingCommands)
                RunLoginCommands();
            return;
        }

        _wasLoggedIn = false;
        if (Context.ObjectTable.LocalPlayer is not null)
            return;

        // The original only drives the title screen after a real disconnection.
        if (!_disconnected)
            return;

        if (TryCloseLobbyError())
            return;

        if (TryGetAddon("TitleDCWorldMap", out var dcMap) && dcMap->IsVisible)
        {
            var dc = GetTargetDataCenter();
            if (dc != 0)
                FireCallback(dcMap, true, 17, dc);
            return;
        }

        if (TryGetAddon("SelectString", out var selectString) && selectString->IsVisible)
        {
            SelectServiceAccount((AddonSelectString*)selectString);
            return;
        }

        // After the data center the game shows the world list of that DC.
        if (TryGetAddon("_CharaSelectWorldServer", out var worldServer) && worldServer->IsVisible)
        {
            SelectWorld((AtkUnitBase*)worldServer);
            return;
        }

        if (TryGetAddon("_CharaSelectListMenu", out var charaMenu) && charaMenu->IsVisible)
        {
            SelectCharacter((AtkUnitBase*)charaMenu);
            return;
        }

        if (TryGetAddon("SelectYesno", out var yesno) && yesno->IsVisible)
        {
            ConfirmLogin((AddonSelectYesno*)yesno);
            return;
        }

        if (TryGetAddon("SelectOk", out var ok) && ok->IsVisible)
        {
            ClickButton(ok, ((AddonSelectOk*)ok)->OkButton);
            return;
        }

        // Last, because the title menu can stay visible behind the data center map.
        if (TryGetAddon("_TitleMenu", out var title) && title->IsVisible)
        {
            ClickButton(title, title->GetComponentButtonById(5)); // Data Center
        }
    }

    /// <summary>
    /// Picks the world to log in from the world list: the home world normally, the current
    /// world when the last session was on another data center (same rule as the original).
    /// </summary>
    private void SelectWorld(AtkUnitBase* addon)
    {
        var homeDc = GetInt("DataCenterId", 0);
        var currentDc = GetInt("VisitingDataCenterId", 0);
        var target = currentDc == homeDc
            ? GetString("HomeWorldName")
            : GetString("CurrentWorldName");
        if (target.Length == 0)
            return;

        var rapture = RaptureAtkModule.Instance();
        if (rapture is null)
            return;

        var stringArray = rapture->AtkArrayDataHolder.StringArrays[1];
        if (stringArray is null)
            return;

        for (var i = 0; i < 60; i++)
        {
            var pointer = stringArray->StringArray[i];
            if (pointer.Value is null)
                break;

            var worldName = MemoryHelper.ReadStringNullTerminated((nint)pointer.Value).Trim();
            if (worldName.Length == 0)
                break;
            if (!string.Equals(worldName, target, StringComparison.Ordinal))
                continue;

            FireCallback(addon, true, 25, 0, i);
            return;
        }
    }

    private int GetTargetDataCenter()
    {
        var visitingDc = GetInt("VisitingDataCenterId", 0);
        if (GetBool("VisitingWorld", false) && visitingDc != 0)
            return visitingDc;

        return GetInt("DataCenterId", 0);
    }

    private static bool TryGetAddon(string name, out AtkUnitBase* addon)
    {
        addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name, 1).Address;
        return addon is not null && addon->UldManager.LoadedState == AtkLoadState.Loaded;
    }

    private bool TryCloseLobbyError()
    {
        foreach (var name in new[] { "Dialogue", "_TitleError", "TitleError", "TitleServerError", "TitleNetworkError" })
        {
            if (!TryGetAddon(name, out var addon) || !addon->IsVisible)
                continue;

            if (name is "Dialogue")
            {
                ClickButton(addon, addon->GetComponentButtonById(4));
                return true;
            }

            addon->Close(true);
            return true;
        }

        return false;
    }

    private void SelectServiceAccount(AddonSelectString* addon)
    {
        var lobby = Plugin.DataManager.GetExcelSheet<Lobby>();
        if (lobby is null || !lobby.TryGetRow(11, out var row))
            return;

        var expected = row.Text.ExtractText();
        if (string.IsNullOrEmpty(expected))
            return;

        var textNode = addon->AtkUnitBase.GetTextNodeById(2);
        if (textNode is null)
            return;

        var text = textNode->NodeText.ExtractText();
        if (!string.Equals(text, expected, StringComparison.Ordinal))
            return;

        var index = Math.Clamp(GetInt("ServiceAccountIndex", 0), 0, Math.Max(0, addon->PopupMenu.PopupMenu.EntryCount - 1));
        FireCallback(&addon->AtkUnitBase, true, index);
    }

    private void SelectCharacter(AtkUnitBase* addon)
    {
        var lobby = AgentLobby.Instance();
        if (lobby is null)
            return;

        var name = GetString("CharacterName");
        if (name.Length == 0)
            return;

        // The content id disambiguates characters with the same name on different worlds.
        var savedContentIdText = GetString("CharacterContentId");
        ulong.TryParse(
            savedContentIdText,
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture,
            out var savedContentId);

        var entries = lobby->LobbyData.CharaSelectEntries;
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index].Value;
            if (entry is null || !string.Equals(entry->NameString, name, StringComparison.Ordinal))
                continue;
            if (savedContentId != 0 && entry->ContentId != savedContentId)
                continue;

            if (lobby->HoveredCharacterContentId != entry->ContentId)
            {
                FireCallback(addon, true, 21, index);
                return;
            }

            var eventIndex = (byte)(5 + index);
            var atkEvent = stackalloc AtkEvent[1];
            atkEvent[0] = CreateAtkEvent(eventIndex);
            var eventData = stackalloc AtkEventData[1];
            eventData[0] = CreateAtkEventData(0);
            addon->ReceiveEvent(AtkEventType.MouseClick, eventIndex, atkEvent, eventData);
            return;
        }
    }

    private static AtkEvent CreateAtkEvent(byte param)
    {
        var atkEvent = new AtkEvent
        {
            Param = param,
            State = new AtkEventState
            {
                EventType = AtkEventType.MouseClick,
            },
        };
        return atkEvent;
    }

    private static AtkEventData CreateAtkEventData(byte value)
    {
        var data = new AtkEventData();
        data.MouseData.ButtonId = value;
        return data;
    }

    private static void ConfirmLogin(AddonSelectYesno* addon)
    {
        var prompt = addon->PromptText is null ? string.Empty : addon->PromptText->NodeText.ToString();
        if (prompt.Length == 0)
            return;

        var isLoginPrompt = prompt.Contains("Log in", StringComparison.OrdinalIgnoreCase)
            || prompt.Contains("Logging in", StringComparison.OrdinalIgnoreCase)
            || prompt.Contains("last logged out", StringComparison.OrdinalIgnoreCase)
            || prompt.Contains("でログインします", StringComparison.OrdinalIgnoreCase)
            || prompt.Contains("環境で最後にログ", StringComparison.Ordinal)
            || prompt.Contains("einloggen?", StringComparison.OrdinalIgnoreCase)
            || prompt.Contains("eingeloggt", StringComparison.OrdinalIgnoreCase)
            || prompt.Contains("ausgeloggt hast", StringComparison.Ordinal)
            || prompt.Contains("Se connecter", StringComparison.OrdinalIgnoreCase)
            || prompt.Contains("connecter avec", StringComparison.OrdinalIgnoreCase)
            || prompt.Contains("dernière connexion n'a pas", StringComparison.Ordinal);

        if (!isLoginPrompt)
            return;

        if (addon->YesButton is not null && !addon->YesButton->IsEnabled)
        {
            var flags = (ushort*)&addon->YesButton->AtkComponentBase.OwnerNode->AtkResNode.NodeFlags;
            *flags ^= 1 << 5;
        }

        ClickButton(&addon->AtkUnitBase, addon->YesButton);
    }

    private static void ClickButton(AtkUnitBase* addon, AtkComponentButton* button)
    {
        if (addon is null || button is null || !button->IsEnabled)
            return;

        var owner = button->AtkComponentBase.OwnerNode;
        if (owner is null)
            return;

        var atkEvent = owner->AtkResNode.AtkEventManager.Event;
        if (atkEvent is null)
            return;

        addon->ReceiveEvent(atkEvent->State.EventType, (int)atkEvent->Param, atkEvent, null);
    }

    private static void FireCallback(AtkUnitBase* addon, bool close, params int[] values)
    {
        if (addon is null || values.Length == 0)
            return;

        var atkValues = stackalloc AtkValue[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            atkValues[i].Type = AtkValueType.Int;
            atkValues[i].Int = values[i];
        }

        addon->FireCallback((uint)values.Length, atkValues, close);
    }

    private void CaptureSnapshot()
    {
        var player = Context.ObjectTable.LocalPlayer;
        if (player is null)
            return;

        var worldSheet = Context.DataManager.GetExcelSheet<World>();
        var homeWorldId = player.HomeWorld.RowId;
        var currentWorldId = player.CurrentWorld.RowId;

        SetValue("CharacterName", player.Name.TextValue.ToString());
        var contentId = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance()->ContentId;
        SetValue("CharacterContentId", contentId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SetValue("HomeWorldName", player.HomeWorld.Value.Name.ToString());
        SetValue("CurrentWorldName", player.CurrentWorld.Value.Name.ToString());
        SetValue("VisitingWorld", homeWorldId != currentWorldId);

        if (worldSheet.TryGetRow(homeWorldId, out var homeWorld))
            SetValue("DataCenterId", (int)homeWorld.DataCenter.RowId);
        if (worldSheet.TryGetRow(currentWorldId, out var currentWorld))
            SetValue("VisitingDataCenterId", (int)currentWorld.DataCenter.RowId);

        SaveConfig();
    }

    private void RunLoginCommands()
    {
        var commands = GetStringList("LoginCommands");
        if (commands.Count == 0)
        {
            _pendingCommands = false;
            return;
        }

        foreach (var command in commands)
        {
            if (command.Length > 0)
                Context.CommandManager.ProcessCommand(command);
        }

        _pendingCommands = false;
    }
}
