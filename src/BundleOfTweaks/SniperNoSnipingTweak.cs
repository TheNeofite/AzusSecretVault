using AzusSecretVault.Core;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Common.Lua;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Completes "snipe" quest objectives automatically by short-circuiting the event task that
/// normally waits for the player to find the target. Port of the upstream Sniper no sniping
/// tweak. The upstream plugin exposes no dedicated IPC; the module's IsTweakEnabled IPC
/// reports this tweak's state instead.
/// </summary>
internal sealed unsafe class SniperNoSnipingTweak : BundleTweak
{
    public const string FeatureId = "AutoSnipeQuests";

    // Upstream signature (from CBT), attributed there to xan.
    private const string EnqueueSnipeTaskSignature =
        "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 48 83 EC 50 48 8B F9 48 8D 4C 24 ??";

    private delegate ulong EnqueueSnipeTaskDelegate(EventSceneModuleImplBase* scene, lua_State* state);

    private Hook<EnqueueSnipeTaskDelegate>? _hook;
    private ExcelSheet<Snipe> _snipeSheet = null!;

    public SniperNoSnipingTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Sniper no Sniping";

    public override string Description => "Automatically completes snipe quests.";

    protected override void OnEnable()
    {
        _hook = AddHook<EnqueueSnipeTaskDelegate>(EnqueueSnipeTaskSignature, EnqueueSnipeTask);
        if (_hook is null)
            return;

        _snipeSheet = Context.DataManager.GetExcelSheet<Snipe>();
        Context.PluginLog.Information($"{Id}: the snipe task hook is enabled.");
    }

    protected override void OnDisable()
    {
        _hook = null;
    }

    private ulong EnqueueSnipeTask(EventSceneModuleImplBase* scene, lua_State* state)
    {
        try
        {
            var value = state->top;
            value->tt = 3;
            value->value.n = IsTimedObserve(state) ? 3 : 1;
            state->top += 1;
            return 1;
        }
#pragma warning disable CA1031 // The upstream tweak falls back to the original on any failure.
        catch
        {
            return _hook?.Original(scene, state) ?? 0;
        }
#pragma warning restore CA1031
    }

    private bool IsTimedObserve(lua_State* state)
    {
        if (state->lua_gettop() < 2)
            return false;

        var rowId = (uint)state->lua_tonumber(2);
        return _snipeSheet.TryGetRow(rowId, out var row) && row.Unknown21 > 0;
    }
}
