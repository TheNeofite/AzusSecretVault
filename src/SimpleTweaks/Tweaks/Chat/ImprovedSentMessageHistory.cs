using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Runtime.CompilerServices;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Increases the chat history and keeps a written message when recalling older entries.</summary>
internal sealed unsafe class ImprovedSentMessageHistory : SimpleTweak
{
    private Hook<TrimHistoryDelegate>? _trimHistoryHook;
    private Hook<AddHistoryDelegate>? _addHistoryHook;
    private Hook<PreviousDelegate>? _previousHook;

    public ImprovedSentMessageHistory(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "ImprovedSentMessageHistory";

    public override string Name => "Improved Sent Message History";

    public override string Description =>
        "Recover messages after accidentally pressing up in the chat, and increase the amount of history retained.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _trimHistoryHook = AddHook<TrimHistoryDelegate>(
            "48 89 5C 24 ?? 57 48 83 EC 20 48 8B 51 18 48 8B F9",
            TrimHistoryDetour);

        _addHistoryHook = AddHook<AddHistoryDelegate>(
            "E8 ?? ?? ?? ?? 4C 8B C7 C6 87 ?? ?? ?? ?? ?? 48 8B D6",
            AddHistoryDetour);

        _previousHook = AddHook<PreviousDelegate>(
            "8B 41 28 8B 51 30 FF C8",
            PreviousDetour);
    }

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        var maxHistory = GetInt("MaxHistory", 10);
        ImGui.SetNextItemWidth(250f);
        if (ImGui.SliderInt("Max messages in history##historyMax", ref maxHistory, 0, 100))
        {
            SetValue("MaxHistory", Math.Max(0, maxHistory));
            SaveConfig();
        }

        var saveWritten = GetBool("SaveWrittenMessage", true);
        if (ImGui.Checkbox("Save written message##historySaveWritten", ref saveWritten))
        {
            SetValue("SaveWrittenMessage", saveWritten);
            SaveConfig();
        }

        ImGui.SameLine();
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(
                "Saves the current chat message to history when recalling history, preventing you from losing a message you wrote.");
        }
    }

    private static RaptureAtkHistory* ChatAtkHistory
    {
        get
        {
            var history = UIModule.Instance()->AtkHistory;
            return (RaptureAtkHistory*)Unsafe.AsPointer(ref history[0]);
        }
    }

    private void TrimHistoryDetour(void* a1)
    {
        if (a1 == (void*)((ulong)ChatAtkHistory + 8))
            return;

        _trimHistoryHook!.Original(a1);
    }

    private void AddHistoryDetour(RaptureAtkHistory* atkHistory, Utf8String* a2, Utf8String* a3)
    {
        _addHistoryHook!.Original(atkHistory, a2, a3);
        if (atkHistory != ChatAtkHistory)
            return;

        var maxHistory = GetInt("MaxHistory", 10);
        var trimCount = 0;
        while (atkHistory->Length > maxHistory && atkHistory->Length > 0 && trimCount++ < 10)
            _trimHistoryHook!.Original((void*)((ulong)atkHistory + 8));
    }

    private void HandleSaveWrittenMessage(RaptureAtkHistory* atkHistory)
    {
        if (atkHistory->Current != -1 || !GetBool("SaveWrittenMessage", true) || atkHistory != ChatAtkHistory)
            return;

        var chatLog = GetAddon("ChatLog");
        if (chatLog is null)
            return;

        var component = chatLog->GetComponentByNodeId(5);
        if (component is null)
            return;

        var componentInfo = (AtkUldComponentInfo*)component->UldManager.Objects;
        if (componentInfo is null || componentInfo->ComponentType != ComponentType.TextInput)
            return;

        var textInputComponent = (AtkComponentTextInput*)component;
        if (textInputComponent->AtkTextNode is null)
            return;

        var text = textInputComponent->AtkTextNode->GetText();
        if (text.Value is null)
            return;

        var str = SimpleTweaksUi.ReadString(text.Value, 500);
        if (string.IsNullOrWhiteSpace(str))
            return;

        var utf8String = Utf8String.FromString(str);
        UIModule.Instance()->AddAtkHistoryEntry(utf8String, 0);
        atkHistory->Current = 0;
        utf8String->Dtor(true);
    }

    private byte PreviousDetour(RaptureAtkHistory* atkHistory)
    {
        if (atkHistory == ChatAtkHistory)
            HandleSaveWrittenMessage(atkHistory);

        return _previousHook!.Original(atkHistory);
    }

    private delegate void TrimHistoryDelegate(void* a1);

    private delegate void AddHistoryDelegate(RaptureAtkHistory* atkHistory, Utf8String* a2, Utf8String* a3);

    private delegate byte PreviousDelegate(RaptureAtkHistory* atkHistory);
}
