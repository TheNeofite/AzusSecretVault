using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System.Runtime.InteropServices;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Prevents the chat log from scrolling to the bottom while the user reads older messages.</summary>
internal sealed unsafe class DisableChatAutoscroll : SimpleTweak
{
    private static readonly string[] PanelKeys = ["Panel0", "Panel1", "Panel2", "Panel3"];
    private static readonly string[] PanelLabels = ["Tab 1", "Tab 2", "Tab 3", "Tab 4"];

    private Hook<ScrollToBottomDelegate>? _scrollToBottomHook;

    public DisableChatAutoscroll(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "ChatTweaks@DisableChatAutoscroll";

    public override string Name => "Smart AutoScroll";

    public override string Description =>
        "Attempts to prevent autoscrolling when receiving new chat messages while scrolled up.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _scrollToBottomHook = AddHook<ScrollToBottomDelegate>(
            "E8 ?? ?? ?? ?? 48 8B 43 10 33 D2",
            ScrollToBottomDetour);
    }

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        for (var i = 0; i < PanelKeys.Length; i++)
        {
            var key = PanelKeys[i];
            ImGui.PushID(key + "Config");

            var enabled = GetPanelBool(key, "Enabled", true);
            if (ImGui.Checkbox("Disable Autoscroll in " + PanelLabels[i], ref enabled))
            {
                SetPanelValue(key, "Enabled", enabled);
                SaveConfig();
            }

            if (enabled)
            {
                ImGui.Indent();
                ImGui.SetNextItemWidth(90f);
                var tolerance = GetPanelInt(key, "Tolerance");
                if (ImGui.InputInt("Minimum messages below scroll", ref tolerance))
                {
                    SetPanelValue(key, "Tolerance", tolerance);
                    SaveConfig();
                }

                ImGui.Unindent();
            }

            ImGui.Spacing();
            ImGui.PopID();
        }
    }

    private bool GetPanelBool(string panel, string name, bool fallback)
        => Config[panel] is JObject value && value[name]?.Type == JTokenType.Boolean
            ? value.Value<bool>(name)
            : fallback;

    private int GetPanelInt(string panel, string name)
        => Config[panel] is JObject value && value[name]?.Type == JTokenType.Integer
            ? value.Value<int>(name)
            : 0;

    private void SetPanelValue(string panel, string name, JToken value)
    {
        if (Config[panel] is not JObject obj)
        {
            obj = new JObject();
            Config[panel] = obj;
        }

        obj[name] = value;
    }

    private bool PreventScroll(LogViewer* logViewer)
    {
        if (logViewer is null || logViewer->ChatLogPanel is null)
            return false;

        var panelName = logViewer->ChatLogPanel->NameString;
        var panelKey = panelName switch
        {
            "ChatLogPanel_0" => "Panel0",
            "ChatLogPanel_1" => "Panel1",
            "ChatLogPanel_2" => "Panel2",
            "ChatLogPanel_3" => "Panel3",
            _ => null,
        };

        if (panelKey is null || !GetPanelBool(panelKey, "Enabled", true))
            return false;

        if (logViewer->TotalLineCount <= logViewer->LastLineVisible || logViewer->TotalLineCount == uint.MaxValue)
            return false;

        var tolerance = GetPanelInt(panelKey, "Tolerance");
        if (tolerance <= 0)
            return true;

        var messagesBelow = logViewer->TotalLineCount - logViewer->LastLineVisible;
        return messagesBelow >= tolerance;
    }

    private void* ScrollToBottomDetour(LogViewer* logViewer)
    {
        try
        {
            if (PreventScroll(logViewer))
                return null;
            return _scrollToBottomHook!.Original(logViewer);
        }
#pragma warning disable CA1031 // The chat view must keep scrolling if the check fails.
        catch
        {
            return _scrollToBottomHook!.Original(logViewer);
        }
#pragma warning restore CA1031
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x128)]
    private struct LogViewer
    {
        [FieldOffset(0x10)] public AddonChatLogPanel* ChatLogPanel;
        [FieldOffset(0x18)] public AtkTextNode* ChatText;
        [FieldOffset(0x48)] public byte FontSize;
        [FieldOffset(0x4C)] public uint FirstLineVisible;
        [FieldOffset(0x50)] public uint LastLineVisible;
        [FieldOffset(0x58)] public uint Unknown2C0;
        [FieldOffset(0x5C)] public uint TotalLineCount;
        [FieldOffset(0x90)] public uint MessagesAboveCurrent;
        [FieldOffset(0xD9)] public byte IsScrolledBottom;
    }

    private delegate void* ScrollToBottomDelegate(LogViewer* logViewer);
}
