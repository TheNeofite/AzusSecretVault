using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Switches the movement mode between Standard and Legacy based on combat or weapon state.</summary>
internal sealed unsafe class CombatMovementControl : SimpleTweak
{
    private bool? _previousUnsheathedState;

    public CombatMovementControl(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "CombatMovementControl";

    public override string Name => "Combat Movement Type Control";

    public override string Description =>
        "Set movement type between Standard and Legacy when in/out of combat or when the weapon is drawn/sheathed.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        OnCondition(OnConditionChange);
        OnFramework(OnFrameworkUpdate);
    }

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        ShowOption("Out of Combat", "OutOfCombat");
        ShowOption("In Combat", "InCombat");
        ShowOption("Weapon Drawn", "WeaponDrawn");
        ShowOption("Weapon Sheathed", "WeaponSheathed");
    }

    private void ShowOption(string label, string key)
    {
        var value = GetEnum(key, MoveModeType.Ignore);
        ImGui.SetNextItemWidth(160f);
        if (!ImGui.BeginCombo(label + "##combatMovement" + key, value.ToString()))
            return;

        foreach (var option in Enum.GetValues<MoveModeType>())
        {
            if (!ImGui.Selectable(option + "##" + key + option, option == value))
                continue;

            SetEnum(key, option);
            SaveConfig();
        }

        ImGui.EndCombo();
    }

    private void OnFrameworkUpdate()
    {
        var uiState = UIState.Instance();
        if (uiState is null)
            return;

        var unsheathedState = uiState->WeaponState.IsUnsheathed;
        if (_previousUnsheathedState is null)
        {
            _previousUnsheathedState = unsheathedState;
            return;
        }

        if (unsheathedState == _previousUnsheathedState)
            return;

        _previousUnsheathedState = unsheathedState;
        SetMoveMode(GetEnum(unsheathedState ? "WeaponDrawn" : "WeaponSheathed", MoveModeType.Ignore));
    }

    private void OnConditionChange(ConditionFlag flag, bool value)
    {
        if (flag != ConditionFlag.InCombat)
            return;

        SetMoveMode(GetEnum(value ? "InCombat" : "OutOfCombat", MoveModeType.Ignore));
    }

    private void SetMoveMode(MoveModeType mode)
    {
        if (mode == MoveModeType.Ignore)
            return;

        // The UiControl section resolves the entry by name and uses the keyboard or gamepad
        // table depending on the active PadMode, exactly like Simple Tweaks did.
        Context.GameConfig?.UiControl.Set("MoveMode", (uint)mode);
    }

    internal enum MoveModeType
    {
        Ignore = -1,
        Standard,
        Legacy,
    }
}
