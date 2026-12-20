// Source of these features:
// - Feature ids: TurboHotbars, PlayerNamesInCommands, MacroQueue
// - Plugin: ReActionEX
// - Original authors: UnknownX (ReAction), Taurenkey (ReActionEX)
// - Repository: https://github.com/Taurenkey/ReActionEX
// - Reviewed version: 1.0.1.2
// - Reviewed commit: 63582cf780112539e03a893e4477950137407b10
// - Upstream files: ReAction/Modules/TurboHotbars.cs, ReAction/Game.cs, ReAction/ReActionEx.cs
// - Adaptation: Vault Tweaks options. Turbo Hotbars uses the public InputData member functions
//   instead of the upstream raw function pointers; the macro queue keeps its patch enabled while
//   the option is on because the vault has no separate /macroqueue command.

using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace AzusSecretVault.ReActionEx;

/// <summary>Repeats held hotbar inputs (turbo mode).</summary>
internal sealed unsafe class ReActionExTurboHotbarsTweak : ReActionExTweak
{
    public const string FeatureId = "TurboHotbars";

    private const string CheckHotbarBindingsSignature = "89 54 24 10 53 41 55 41 57";

    private sealed class TurboInfo
    {
        public Stopwatch LastPress { get; } = new();
        public bool LastFrameHeld { get; set; }
        public int RepeatDelay { get; set; }
        public bool Toggled { get; set; }
        public bool CanToggle { get; set; }
        public Stopwatch TimeHeld { get; set; } = new();

        public bool IsReady => LastPress.IsRunning && LastPress.ElapsedMilliseconds >= RepeatDelay;
    }

    private readonly Dictionary<uint, TurboInfo> _infos = [];
    private Hook<IsInputIdPressedDelegate>? _pressedHook;
    private Hook<CheckHotbarBindingsDelegate>? _bindingsHook;
    private bool _anyTurboRunning;

    public ReActionExTurboHotbarsTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Turbo hotbars";

    public override string Description =>
        "Repeats a held hotbar button so actions fire as fast as possible.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _pressedHook = Context.GameInteropProvider.HookFromAddress<IsInputIdPressedDelegate>(
            (nint)InputData.MemberFunctionPointers.IsInputIdPressed,
            IsInputIdPressedDetour);
        Track(_pressedHook);

        if (!Context.SigScanner.TryScanText(CheckHotbarBindingsSignature, out var bindingsAddress) || bindingsAddress == nint.Zero)
            throw new InvalidOperationException("ReActionEX: the hotbar bindings signature was not found in this game version.");

        _bindingsHook = Context.GameInteropProvider.HookFromAddress<CheckHotbarBindingsDelegate>(bindingsAddress, CheckHotbarBindingsDetour);
        Track(_bindingsHook);
        _bindingsHook.Enable();
    }

    protected override void OnDisable()
    {
        _pressedHook?.Disable();
        _pressedHook = null;
        _bindingsHook?.Disable();
        _bindingsHook = null;
        _infos.Clear();
    }

    public override void DrawSettings()
    {
        var interval = GetInt("TurboHotbarInterval", 400);
        if (ImGui.InputInt("Repeat interval (ms)", ref interval))
        {
            SetValue("TurboHotbarInterval", Math.Max(1, interval));
            SaveConfig();
        }

        var initial = GetInt("InitialTurboHotbarInterval");
        if (ImGui.InputInt("First repeat delay (ms, 0 = off)", ref initial))
        {
            SetValue("InitialTurboHotbarInterval", Math.Max(0, initial));
            SaveConfig();
        }

        var outOfCombat = GetBool("EnableTurboHotbarsOutOfCombat");
        if (ImGui.Checkbox("Also out of combat", ref outOfCombat))
        {
            SetValue("EnableTurboHotbarsOutOfCombat", outOfCombat);
            SaveConfig();
        }

        var toggleMode = GetBool("ToggleTurboMode");
        if (ImGui.Checkbox("Toggle on long press instead of holding", ref toggleMode))
        {
            SetValue("ToggleTurboMode", toggleMode);
            SaveConfig();
        }
    }

    private bool IsInputIdPressedDetour(InputData* inputData, InputId inputId)
    {
        var id = (uint)inputId;
        if (!_infos.TryGetValue(id, out var info))
            _infos[id] = info = new TurboInfo();

        var isPressed = _pressedHook!.Original(inputData, inputId);
        var isHeld = inputData->IsInputIdHeld(inputId);
        if (GetBool("ToggleTurboMode"))
        {
            if (isHeld && !info.TimeHeld.IsRunning)
            {
                info.TimeHeld.Restart();
                info.CanToggle = true;
            }
            else if (!isHeld)
            {
                info.TimeHeld.Reset();
            }

            if (info.CanToggle && info.TimeHeld.Elapsed.TotalMilliseconds > 300)
            {
                info.CanToggle = false;
                info.Toggled = !info.Toggled;
                if (info.Toggled)
                {
                    foreach (var other in _infos.Where(x => x.Key != id).Select(x => x.Value))
                        other.Toggled = false;
                }

                Context.ChatGui.Print($"[{Plugin.DisplayName}] Turbo for input {id}: {(info.Toggled ? "on" : "off")}");
            }
        }

        var useHeld = info.IsReady && (GetBool("EnableTurboHotbarsOutOfCombat") || Context.Condition[ConditionFlag.InCombat]);
        var useToggle = info.Toggled && useHeld && GetBool("ToggleTurboMode");
        var result = useToggle || (useHeld ? isHeld : isPressed);

        if (result)
        {
            info.RepeatDelay = isPressed && GetInt("InitialTurboHotbarInterval") > 0
                ? GetInt("InitialTurboHotbarInterval")
                : GetInt("TurboHotbarInterval", 400);
            info.LastPress.Restart();
        }
        else if (isHeld != info.LastFrameHeld || useToggle)
        {
            if ((isHeld && _anyTurboRunning) || useToggle)
            {
                info.RepeatDelay = 200;
                info.LastPress.Restart();
            }
            else if (!info.Toggled)
            {
                info.LastPress.Reset();
            }
        }

        info.LastFrameHeld = isHeld;
        return result;
    }

    private void CheckHotbarBindingsDetour(nint a1, byte a2)
    {
        _anyTurboRunning = _infos.Any(t => t.Value.LastPress.IsRunning);
        _pressedHook?.Enable();
        _bindingsHook!.Original(a1, a2);
        _pressedHook?.Disable();
    }

    private delegate bool IsInputIdPressedDelegate(InputData* inputData, InputId inputId);

    private delegate void CheckHotbarBindingsDelegate(nint a1, byte a2);
}

/// <summary>Allows player names in text commands where the game normally only allows NPC names.</summary>
internal sealed unsafe class ReActionExPlayerNamesTweak : ReActionExTweak
{
    public const string FeatureId = "PlayerNamesInCommands";

    private const string ResolvePlaceholderSignature = "E8 ?? ?? ?? ?? 33 ED 4C 8B F8";

    private Hook<ResolvePlaceholderDelegate>? _hook;

    public ReActionExPlayerNamesTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Player names in commands";

    public override string Description =>
        "Lets placeholders like <t> resolve to player names in text commands.";

    protected override void OnEnable()
    {
        if (!Context.SigScanner.TryScanText(ResolvePlaceholderSignature, out var address) || address == nint.Zero)
            throw new InvalidOperationException("ReActionEX: the placeholder resolver signature was not found in this game version.");

        var function = address + 5 + *(int*)(address + 1);
        _hook = Context.GameInteropProvider.HookFromAddress<ResolvePlaceholderDelegate>(function, Detour);
        Track(_hook);
        _hook.Enable();
    }

    protected override void OnDisable()
    {
        _hook?.Disable();
        _hook = null;
    }

    private FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject* Detour(
        PronounModule* pronounModule,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string text,
        byte defaultToTarget,
        byte allowPlayerNames,
        byte a5)
        => _hook!.Original(pronounModule, text, defaultToTarget, 1, a5);

    private delegate FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject* ResolvePlaceholderDelegate(
        PronounModule* pronounModule,
        string text,
        byte defaultToTarget,
        byte allowPlayerNames,
        byte a5);
}

/// <summary>Queues /ac commands inside macros.</summary>
internal sealed unsafe class ReActionExMacroQueueTweak : ReActionExTweak
{
    public const string FeatureId = "MacroQueue";

    private const string PatchSignature = "02 00 00 00 41 8B D7 89";
    private static readonly byte[] PatchBytes = [0x64];

    private ReActionExAsmPatch? _patch;

    public ReActionExMacroQueueTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Macro action queue";

    public override string Description =>
        "Queues /ac actions inside macros instead of dropping them while the previous action runs.";

    protected override void OnEnable()
    {
        _patch = CreatePatch("macro queue", PatchSignature, PatchBytes);
        Track(_patch);
        _patch.Enable();
    }

    protected override void OnDisable()
    {
        _patch?.Disable();
        _patch = null;
    }
}
