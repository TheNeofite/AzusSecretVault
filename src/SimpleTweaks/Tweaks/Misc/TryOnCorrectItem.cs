using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Uses the original or the glamoured item when trying on a glamoured piece.</summary>
internal sealed unsafe class TryOnCorrectItem : SimpleTweak
{
    private static readonly string[] ChoiceNames = ["Original", "Glamoured"];

    private Hook<AgentTryon.Delegates.TryOn>? _hook;
    private readonly List<string> _newWindows = [];

    public TryOnCorrectItem(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "TryOnCorrectItem";

    public override string Name => "Try On Correct Item";

    public override string Description => "Show the correct item when trying on a glamoured item.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _hook = AddHook<AgentTryon.Delegates.TryOn>(AgentTryon.Addresses.TryOn.Value, TryOnDetour);
    }

    protected override void OnDisable()
    {
        _newWindows.Clear();
    }

    public override void DrawSettings()
    {
        DrawWindowSettings("Default", DefaultSettings());

        var windowSettings = WindowSettingsObject();
        string? remove = null;
        foreach (var property in windowSettings.Properties())
        {
            if (property.Value is not JObject settings)
                continue;

            DrawWindowSettings(property.Name, settings);
            ImGui.SameLine();
            if (ImGui.Button("Remove##tryOnRemove" + property.Name))
                remove = property.Name;
        }

        if (remove is not null)
        {
            windowSettings.Remove(remove);
            SaveConfig();
        }

        if (_newWindows.Count == 0)
            return;

        ImGui.SetNextItemWidth(220f);
        if (!ImGui.BeginCombo("##tryOnNewWindow", "Select Window to Add..."))
            return;

        foreach (var window in _newWindows)
        {
            if (!ImGui.Selectable(window))
                continue;

            windowSettings[window] = new JObject
            {
                ["NoModifier"] = (int)GetChoice(DefaultSettings(), "NoModifier", TryOnItem.Glamoured),
                ["HoldingShift"] = (int)GetChoice(DefaultSettings(), "HoldingShift", TryOnItem.Original),
            };
            _newWindows.Remove(window);
            SaveConfig();
            break;
        }

        ImGui.EndCombo();
    }

    private bool DrawWindowSettings(string name, JObject settings)
    {
        ImGui.PushID("tryOnWindow" + name);
        ImGui.TextUnformatted(name);
        ImGui.SameLine(180f);
        var changed = DrawChoice(settings, "NoModifier");
        ImGui.SameLine();
        changed |= DrawChoice(settings, "HoldingShift");
        ImGui.PopID();
        return changed;
    }

    private bool DrawChoice(JObject settings, string key)
    {
        var value = GetChoice(settings, key, TryOnItem.Original);
        ImGui.SetNextItemWidth(110f);
        if (!ImGui.BeginCombo("##" + key, ChoiceNames[(int)value]))
            return false;

        var changed = false;
        for (var i = 0; i < ChoiceNames.Length; i++)
        {
            if (!ImGui.Selectable(ChoiceNames[i] + "##" + key, i == (int)value))
                continue;

            settings[key] = i;
            changed = true;
        }

        ImGui.EndCombo();
        if (changed)
            SaveConfig();
        return changed;
    }

    private TryOnWindowSettings GetActiveWindowSettings()
    {
        var addonId = 0U;
        var agentContext = AgentContext.Instance();
        if (agentContext is not null && agentContext->AgentInterface.IsAgentActive())
        {
            addonId = agentContext->OwnerAddon;
        }
        else
        {
            var inventoryContext = AgentInventoryContext.Instance();
            if (inventoryContext is not null && inventoryContext->AgentInterface.IsAgentActive())
                addonId = inventoryContext->OwnerAddonId;
        }

        if (addonId is 0 or > ushort.MaxValue)
            return DefaultWindowSettings();

        var addon = AtkStage.Instance()->RaptureAtkUnitManager->GetAddonById((ushort)addonId);
        if (addon is null)
            return DefaultWindowSettings();

        var addonName = addon->NameString;
        if (string.IsNullOrEmpty(addonName))
            return DefaultWindowSettings();

        if (WindowSettingsObject()[addonName] is JObject settings)
            return new TryOnWindowSettings(GetChoice(settings, "NoModifier", TryOnItem.Glamoured), GetChoice(settings, "HoldingShift", TryOnItem.Original));

        if (!_newWindows.Contains(addonName))
            _newWindows.Add(addonName);

        return DefaultWindowSettings();
    }

    private TryOnWindowSettings DefaultWindowSettings()
    {
        var settings = DefaultSettings();
        return new TryOnWindowSettings(GetChoice(settings, "NoModifier", TryOnItem.Glamoured), GetChoice(settings, "HoldingShift", TryOnItem.Original));
    }

    private JObject DefaultSettings()
    {
        if (Config["Default"] is JObject settings)
            return settings;

        settings = new JObject { ["NoModifier"] = 1, ["HoldingShift"] = 0 };
        Config["Default"] = settings;
        return settings;
    }

    private JObject WindowSettingsObject()
    {
        if (Config["WindowSettings"] is JObject settings)
            return settings;

        settings = new JObject();
        Config["WindowSettings"] = settings;
        return settings;
    }

    private static TryOnItem GetChoice(JObject settings, string key, TryOnItem fallback)
    {
        if (settings[key]?.Type != JTokenType.Integer)
            return fallback;

        var value = settings.Value<int>(key);
        return value is 0 or 1 ? (TryOnItem)value : fallback;
    }

    private bool TryOnDetour(uint openerAddonId, uint itemId, byte stain0Id, byte stain1Id, uint glamourItemId, bool applyCompanyCrest)
    {
        var settings = GetActiveWindowSettings();
        var choice = settings.NoModifier;
        var input = UIInputData.Instance();
        if (input is not null && input->IsKeyDown(SeVirtualKey.SHIFT))
            choice = settings.HoldingShift;

        if (choice == TryOnItem.Original)
            return _hook!.Original(openerAddonId, itemId, stain0Id, stain1Id, 0, applyCompanyCrest);

        return _hook!.Original(openerAddonId, glamourItemId != 0 ? glamourItemId : itemId, stain0Id, stain1Id, 0, applyCompanyCrest);
    }

    private enum TryOnItem
    {
        Original,
        Glamoured,
    }

    private readonly record struct TryOnWindowSettings(TryOnItem NoModifier, TryOnItem HoldingShift);
}
