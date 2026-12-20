using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Memory;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Confirms the game's "lower the quality" prompt automatically.</summary>
internal sealed unsafe class QuickLowerQualityTweak : TweakDefinition
{
    public const string FeatureId = "QuickLowerQuality";

    public QuickLowerQualityTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Quick Lower Quality";

    public override string Description => "Automatically confirms the lower quality popup menu.";

    protected override void OnEnable()
    {
        Track(Context.SubscribeAddonEvent(AddonEvent.PostSetup, "SelectYesno", OnSelectYesnoSetup));
    }

    protected override void OnDisable()
    {
    }

    private void OnSelectYesnoSetup(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon is null || !addon->IsVisible || addon->AtkValuesCount == 0)
            return;

        var prompt = GetPromptText(addon);
        if (prompt is null)
            return;

        var sheetText = GetLowerQualityText();
        if (sheetText is null || !string.Equals(sheetText, prompt, StringComparison.Ordinal))
            return;

        var value = new AtkValue
        {
            Type = AtkValueType.Int,
            Int = 0,
        };
        addon->FireCallback(1, &value, true);
    }

    // The part of a Yes/No prompt's text that names what it is asking about, with the item name cut off.
    private static string? GetPromptText(AtkUnitBase* addon)
    {
        if (addon->AtkValuesCount == 0)
            return null;

        var pointer = new IntPtr(addon->AtkValues[0].String);
        if (pointer == IntPtr.Zero)
            return null;

        var seString = MemoryHelper.ReadSeStringNullTerminated(pointer);
        if (seString.Payloads.Count < 3 || seString.Payloads[2] is not TextPayload payload)
            return null;

        var rawText = payload.Text?.Trim();
        if (string.IsNullOrEmpty(rawText))
            return null;

        var lastSpace = rawText.LastIndexOf(' ');
        return lastSpace >= 0
            ? rawText.Remove(lastSpace).TrimEnd()
            : rawText.TrimEnd();
    }

    // The same part of the game's own "lower the quality" prompt (Addon row 155).
    private string? GetLowerQualityText()
    {
        if (!Context.DataManager.GetExcelSheet<Addon>().TryGetRow(155, out var addon))
            return null;

        var payloads = addon.Text.ToDalamudString().Payloads;
        if (payloads.Count < 3 || payloads[2] is not TextPayload payload || payload.Text is null)
            return null;

        return payload.Text.Trim();
    }
}
