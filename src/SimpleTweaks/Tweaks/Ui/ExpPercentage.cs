using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.Text;
using Dalamud.Game.Text;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Calculates and shows the current experience percentage on the experience bar.</summary>
internal sealed unsafe class ExpPercentage : SimpleTweak
{
    public ExpPercentage(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@ExpPercentage";

    public override string Name => "Show Experience Percentage";

    public override string Description => "Calculate and display the current EXP percentage on the EXP bar.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        OnAddon(AddonEvent.PostRequestedUpdate, "_Exp", OnExpUpdate);
        RefreshExp();
    }

    protected override void OnDisable()
    {
        var addonExp = GetAddon("_Exp");
        if (addonExp is null)
            return;

        addonExp->OnRequestedUpdate(AtkStage.Instance()->GetNumberArrayData(), AtkStage.Instance()->GetStringArrayData());
        MoveText(addonExp, 4, above: false);
        MoveText(addonExp, 5, above: false);
    }

    public override void DrawSettings()
    {
        var decimals = GetInt("Decimals", 1);
        ImGui.SetNextItemWidth(140f);
        if (ImGui.SliderInt("Decimals##expDecimals", ref decimals, 0, 3))
        {
            SetValue("Decimals", decimals);
            SaveConfig();
            RefreshExp();
        }

        var percentageOnly = GetBool("PercentageOnly");
        if (ImGui.Checkbox("Only show percentage##expPercentageOnly", ref percentageOnly))
        {
            SetValue("PercentageOnly", percentageOnly);
            SaveConfig();
            RefreshExp();
        }

        var showRested = GetBool("ShowRestedExperience");
        if (ImGui.Checkbox("Show Rested Experience##expShowRested", ref showRested))
        {
            SetValue("ShowRestedExperience", showRested);
            SaveConfig();
            RefreshExp();
        }

        if (showRested && !percentageOnly)
        {
            var noExpPercentage = GetBool("NoExpPercentage");
            if (ImGui.Checkbox("Show only Rested Experience as percentage##expNoPercentage", ref noExpPercentage))
            {
                SetValue("NoExpPercentage", noExpPercentage);
                SaveConfig();
                RefreshExp();
            }
        }

        var moveExp = GetBool("MoveExp");
        if (ImGui.Checkbox("Move EXP text above bar##expMoveExp", ref moveExp))
        {
            SetValue("MoveExp", moveExp);
            SaveConfig();
            RefreshExp();
        }

        var moveChain = GetBool("MoveChainBonus");
        if (ImGui.Checkbox("Move chain bonus text above bar##expMoveChain", ref moveChain))
        {
            SetValue("MoveChainBonus", moveChain);
            SaveConfig();
            RefreshExp();
        }
    }

    private void RefreshExp()
    {
        var addonExp = GetAddon("_Exp");
        if (addonExp is not null)
            UpdateExpDisplay(addonExp);
    }

    private void OnExpUpdate(AddonEvent eventType, AddonArgs args)
        => UpdateExpDisplay((AtkUnitBase*)args.Addon.Address);

    private void UpdateExpDisplay(AtkUnitBase* addonExp)
    {
        if (addonExp is null)
            return;

        MoveText(addonExp, 4, GetBool("MoveExp"));
        MoveText(addonExp, 5, GetBool("MoveChainBonus"));

        var stage = AtkStage.Instance();
        if (stage is null)
            return;

        var stringArray = stage->GetStringArrayData()[2];
        if (stringArray is null)
            return;

        var strPtr = stringArray->StringArray[69];
        if (strPtr.Value is null)
            return;

        var numberArray = stage->GetNumberArrayData()[3];
        if (numberArray is null)
            return;

        var textNode = addonExp->GetTextNodeById(4);
        if (textNode is null)
            return;

        var str = MemoryHelper.ReadSeStringNullTerminated((nint)strPtr.Value);

        // Leave the max-level marker alone while the hide-experience-bar tweak is active;
        // rewriting it would make that tweak show the bar again.
        if (HideExperienceBar.IsActive && str.TextValue.Contains("-/-", StringComparison.Ordinal))
            return;

        var percent = 1f;
        if (!str.TextValue.Contains("-/-", StringComparison.Ordinal))
            percent = numberArray->IntArray[16] / (float)numberArray->IntArray[18];
        percent *= 100f;

        var culture = CultureInfo.CurrentCulture;
        var decimals = GetInt("Decimals", 1);
        var percentText = percent.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), culture);

        if (GetBool("PercentageOnly"))
        {
            var classJob = Context.DataManager.GetExcelSheet<ClassJob>()
                .GetRowOrDefault((uint)numberArray->IntArray[26]);
            if (classJob is not null)
            {
                str.Payloads.Clear();
                str.Append(classJob.Value.Abbreviation.ExtractText());

                var levelIcon = Plugin.ClientState.ClientLanguage switch
                {
                    ClientLanguage.French => SeIconChar.LevelFr,
                    ClientLanguage.German => SeIconChar.LevelDe,
                    _ => SeIconChar.LevelEn,
                };

                str.Append($"  {(char)levelIcon}{LevelTextConvert(numberArray->IntArray[24])}    ");

                if (percent < 100f)
                {
                    str.Append(Plugin.ClientState.ClientLanguage switch
                    {
                        ClientLanguage.French => "Exp: ",
                        ClientLanguage.German => string.Empty,
                        _ => "EXP ",
                    });
                    str.Append(percentText + "%");
                }
            }
        }
        else if (percent < 100 && !(GetBool("ShowRestedExperience") && GetBool("NoExpPercentage")))
        {
            str.Payloads.Add(new TextPayload($" ({percentText}%)"));
        }

        if (GetBool("ShowRestedExperience"))
        {
            var restedExperience = (numberArray->IntArray[19] / (float)numberArray->IntArray[18]) / 0.03f;
            str.Append($"  {(char)SeIconChar.ExperienceFilled} {restedExperience.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), culture)}%");
        }

        textNode->SetText(str.EncodeWithNullTerminator());
    }

    private static string LevelTextConvert(int level)
    {
        var builder = new StringBuilder();
        foreach (var chr in level.ToString(CultureInfo.InvariantCulture))
        {
            builder.Append(chr switch
            {
                '0' => (char)SeIconChar.Number0,
                '1' => (char)SeIconChar.Number1,
                '2' => (char)SeIconChar.Number2,
                '3' => (char)SeIconChar.Number3,
                '4' => (char)SeIconChar.Number4,
                '5' => (char)SeIconChar.Number5,
                '6' => (char)SeIconChar.Number6,
                '7' => (char)SeIconChar.Number7,
                '8' => (char)SeIconChar.Number8,
                '9' => (char)SeIconChar.Number9,
                _ => (char)SeIconChar.Circle,
            });
        }

        return builder.ToString();
    }

    private static void MoveText(AtkUnitBase* unitBase, uint nodeId, bool above)
    {
        if (unitBase is null)
            return;

        var node = unitBase->GetNodeById(nodeId);
        if (node is null)
            return;

        node->SetYFloat(above ? 0 : 20);
    }
}
