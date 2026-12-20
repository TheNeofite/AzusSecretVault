using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Hides the job gauge while not in combat or in a duty.</summary>
internal sealed unsafe class HideJobGauge : SimpleTweak
{
    private static readonly uint[] NonCombatTerritory = [1055];
    private readonly Stopwatch _outOfCombatTimer = new();

    public HideJobGauge(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@HideJobGauge";

    public override string Name => "Hide Job Gauge";

    public override string Description => "Allows hiding the job gauge while not in combat or dungeons.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _outOfCombatTimer.Restart();
        OnFramework(OnFrameworkUpdate);
    }

    protected override void OnDisable() => Update(reset: true);

    public override void DrawSettings()
    {
        DrawBool("ShowInDuty", "Show In Duty", true);
        DrawBool("ShowInCombat", "Show In Combat", true);
        DrawBool("ShowWhileWeaponDrawn", "Show While Weapon Is Drawn", true);

        var buffer = GetInt("CombatBuffer");
        ImGui.SetNextItemWidth(100f);
        if (ImGui.SliderInt("Out of Combat Time (Seconds)##hideJobGaugeBuffer", ref buffer, 0, 300))
        {
            SetValue("CombatBuffer", buffer);
            SaveConfig();
        }
    }

    private void DrawBool(string key, string label, bool fallback)
    {
        var value = GetBool(key, fallback);
        if (!ImGui.Checkbox(label + "##hideJobGauge" + key, ref value))
            return;

        SetValue(key, value);
        SaveConfig();
    }

    private void OnFrameworkUpdate() => Update();

    private bool InCombatDuty()
        => (Context.Condition[ConditionFlag.BoundByDuty]
                || Context.Condition[ConditionFlag.BoundByDuty56])
            && !NonCombatTerritory.Contains(Context.TerritoryType);

    private void Update(bool reset = false)
    {
        if (GetAddon("JobHudNotice") is not null)
            reset = true;

        var stage = AtkStage.Instance();
        if (stage is null)
            return;

        var loadedUnitsList = &stage->RaptureAtkUnitManager->AtkUnitManager.AllLoadedUnitsList;
        var character = (Character*)(Context.ObjectTable.LocalPlayer?.Address ?? nint.Zero);

        var count = Math.Min(loadedUnitsList->Count, loadedUnitsList->Entries.Length);
        for (var i = 0; i < count; i++)
        {
            var addon = loadedUnitsList->Entries[i].Value;
            if (addon is null)
                continue;

            var name = addon->NameString;
            if (name is null || !name.StartsWith("JobHud", StringComparison.Ordinal))
                continue;

            if (reset || (GetBool("ShowInDuty", true) && InCombatDuty()))
            {
                EnsureDrawList(addon);
            }
            else if (GetBool("ShowInCombat", true) && Context.Condition[ConditionFlag.InCombat])
            {
                _outOfCombatTimer.Restart();
                EnsureDrawList(addon);
            }
            else if (GetBool("ShowInCombat", true)
                     && _outOfCombatTimer.ElapsedMilliseconds < GetInt("CombatBuffer") * 1000L)
            {
                EnsureDrawList(addon);
            }
            else if (GetBool("ShowWhileWeaponDrawn", true) && character is not null && character->IsWeaponDrawn)
            {
                EnsureDrawList(addon);
            }
            else
            {
                addon->UldManager.NodeListCount = 0;
            }
        }
    }

    private static void EnsureDrawList(AtkUnitBase* addon)
    {
        if (addon->UldManager.NodeListCount == 0)
            addon->UldManager.UpdateDrawNodeList();
    }
}
