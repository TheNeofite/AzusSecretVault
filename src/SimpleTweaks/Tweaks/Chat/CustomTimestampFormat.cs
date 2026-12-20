using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.Numerics;
using SeStringBuilder = Lumina.Text.SeStringBuilder;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Replaces the chat timestamp text with a user-defined format.</summary>
internal sealed unsafe class CustomTimestampFormat : SimpleTweak
{
    private Hook<ApplyTextFormatDelegate>? _hook;
    private Utf8String* _string;

    public CustomTimestampFormat(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "ChatTweaks@CustomTimestampFormat";

    public override string Name => "Custom Timestamp Format";

    public override string Description => "Customize the timestamps displayed on chat messages.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _string = Utf8String.FromString(string.Empty);
        _hook = AddHook<ApplyTextFormatDelegate>("E9 ?? ?? ?? ?? 7D 20", FormatTextDetour);
    }

    protected override void OnDisable()
    {
        if (_string is null)
            return;

        _string->Dtor(true);
        _string = null;
    }

    public override void DrawSettings()
    {
        var useServerTime = GetBool("UseServerTime");
        if (ImGui.Checkbox("Use Server Time##timestampServerTime", ref useServerTime))
        {
            SetValue("UseServerTime", useServerTime);
            SaveConfig();
        }

        var doColor = GetBool("DoColor");
        if (ImGui.Checkbox("Apply Color##timestampColor", ref doColor))
        {
            SetValue("DoColor", doColor);
            SaveConfig();
        }

        if (doColor)
        {
            ImGui.SameLine();
            var color = GetVector3("Color", Vector3.One);
            if (ImGui.ColorEdit3("##timestampColorEdit", ref color, ImGuiColorEditFlags.NoInputs))
            {
                SetValue("Color", color);
                SaveConfig();
            }
        }

        ImGui.SetNextItemWidth(200f);
        var format = GetString("Format", "[HH:mm:ss]");
        if (ImGui.InputText("Format##timestampFormatEditInput", ref format, 80))
        {
            SetValue("Format", format);
            SaveConfig();
        }

        ImGui.SameLine();
        try
        {
            ImGui.TextDisabled("   " + (useServerTime ? DateTime.UtcNow : DateTime.Now).ToString(format, CultureInfo.CurrentCulture));
        }
        catch (FormatException ex)
        {
            ImGui.TextColored(new Vector4(1f, 0.35f, 0.35f, 1f), ex.Message);
        }

        ImGui.TextUnformatted("Presets:");
        if (!ImGui.BeginTable("##timestampPresets", 2))
            return;

        foreach (var preset in new[] { "[HH:mm]", "[HH:mm:ss]", "[hh:mm tt]", "[hh:mm:ss tt]" })
        {
            ImGui.TableNextColumn();
            if (!ImGui.Button((useServerTime ? DateTime.UtcNow : DateTime.Now).ToString(preset, CultureInfo.CurrentCulture) + "##preset" + preset, new Vector2(ImGui.GetContentRegionAvail().X, 25f)))
                continue;

            SetValue("Format", preset);
            SaveConfig();
        }

        ImGui.EndTable();
    }

    private byte* FormatTextDetour(RaptureTextModule* raptureTextModule, uint addonTextId, int value)
    {
        if (addonTextId is not (7840 or 7841) || _string is null)
            return _hook!.Original(raptureTextModule, addonTextId, value);

        var time = DateTimeOffset.FromUnixTimeSeconds(value);
        var builder = new SeStringBuilder();
        var doColor = GetBool("DoColor");
        if (doColor)
            builder.PushColorRgba(new Vector4(GetVector3("Color", Vector3.One), 1f));

        try
        {
            builder.Append((GetBool("UseServerTime") ? time.DateTime : time.LocalDateTime).ToString(GetString("Format", "[HH:mm:ss]"), CultureInfo.CurrentCulture));
        }
        catch (FormatException)
        {
            builder.Append((GetBool("UseServerTime") ? time.DateTime : time.LocalDateTime).ToString("[HH:mm:ss]", CultureInfo.CurrentCulture));
        }

        if (doColor)
            builder.PopColor();

        _string->SetString(builder.GetViewAsSpan());
        return _string->StringPtr;
    }

    private delegate byte* ApplyTextFormatDelegate(RaptureTextModule* raptureTextModule, uint addonTextId, int value);
}
