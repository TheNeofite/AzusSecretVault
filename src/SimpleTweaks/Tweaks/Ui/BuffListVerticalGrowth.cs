using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Lets the four status lists grow from bottom to top instead of top to bottom.</summary>
internal sealed unsafe class BuffListVerticalGrowth : SimpleTweak
{
    private static readonly (string Addon, string ConfigKey, int NodesBeforeList, int MaxEntries)[] Lists =
    [
        ("_StatusCustom0", "BuffListBool", 5, 20),
        ("_StatusCustom1", "DebuffListBool", 5, 20),
        ("_StatusCustom2", "AurasListBool", 5, 20),
        ("_StatusCustom3", "ConditionalBuffListBool", 4, 8),
    ];

    public BuffListVerticalGrowth(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@BuffListVerticalGrowth";

    public override string Name => "Grow Buff List Vertically";

    public override string Description =>
        "Changes the buff/debuff vertical justification so the list grows from bottom to top.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        for (var i = 0; i < Lists.Length; i++)
            Update(i);

        foreach (var (addon, _, _, _) in Lists)
            OnAddon(AddonEvent.PostRequestedUpdate, addon, OnAddonUpdate);
    }

    protected override void OnDisable()
    {
        for (var i = 0; i < Lists.Length; i++)
            Update(i, useConfig: false);
    }

    public override void DrawSettings()
    {
        var changed = false;
        foreach (var (_, configKey, _, _) in Lists)
        {
            var value = GetBool(configKey);
            if (ImGui.Checkbox(LabelFor(configKey) + "##" + configKey, ref value))
            {
                SetValue(configKey, value);
                changed = true;
            }
        }

        if (!changed)
            return;

        for (var i = 0; i < Lists.Length; i++)
            Update(i);
        SaveConfig();
    }

    private void OnAddonUpdate(AddonEvent eventType, AddonArgs args)
    {
        var addonName = args.AddonName;
        for (var i = 0; i < Lists.Length; i++)
        {
            if (Lists[i].Addon != addonName)
                continue;

            Update(i);
            return;
        }
    }

    private void Update(int index, bool useConfig = true)
    {
        var (addonName, configKey, nodesBeforeList, maxEntries) = Lists[index];
        var addon = GetAddon(addonName);
        if (addon is null || addon->UldManager.NodeList is null || addon->UldManager.NodeListCount < maxEntries + nodesBeforeList)
            return;

        var configBool = useConfig && GetBool(configKey);
        var yValues = new List<float>();
        for (var i = 0; i < maxEntries; i++)
            yValues.Add(addon->UldManager.NodeList[maxEntries + nodesBeforeList - 1 - i]->Y);

        if (index == 3)
        {
            var unique = yValues.Distinct().ToList();
            if (unique.Count == 3)
            {
                yValues[2] = yValues[0];
                yValues[5] = yValues[3];
            }
        }

        var sorted = yValues[0] < yValues[maxEntries - 1];
        for (var i = 0; i < maxEntries; i++)
        {
            var y = sorted ? yValues[i] : yValues[maxEntries - 1 - i];
            var node = configBool
                ? addon->UldManager.NodeList[nodesBeforeList + i]
                : addon->UldManager.NodeList[maxEntries + nodesBeforeList - 1 - i];
            node->Y = y;
            node->DrawFlags |= 0x1;
        }
    }

    private static string LabelFor(string configKey) => configKey switch
    {
        "BuffListBool" => "Buff List",
        "DebuffListBool" => "Debuff List",
        "AurasListBool" => "Food/FC Buffs List",
        "ConditionalBuffListBool" => "Conditional Buff List",
        _ => configKey,
    };
}
