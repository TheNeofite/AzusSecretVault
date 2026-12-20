using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.UI;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Syncs the player's level to a FATE when they are overlevelled.</summary>
internal sealed unsafe class AutoSyncFateTweak : TweakDefinition
{
    public const string FeatureId = "AutoSyncFate";

    private ushort _lastFateId;
    private byte _fateMaxLevel;

    public AutoSyncFateTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Auto-Sync FATEs";

    public override string Description => "Syncs when entering a FATE if you're overlevelled.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
    }

    protected override void OnDisable()
    {
        _lastFateId = 0;
    }

    private void OnFrameworkUpdate()
    {
        var fate = FateManager.Instance()->CurrentFate;
        if (fate is null)
        {
            _lastFateId = 0;
            return;
        }

        _fateMaxLevel = fate->MaxLevel;
        if (fate->FateId == _lastFateId)
            return;

        _lastFateId = fate->FateId;
        SyncFate(_lastFateId);
    }

    private void SyncFate(ushort fateId)
    {
        if (fateId == 0)
            return;

        if (!Context.DataManager.GetExcelSheet<TerritoryType>().TryGetRow(Context.TerritoryType, out var zone))
            return;

        var expansion = zone.ExVersion.RowId;
        if (expansion == 0 && PandoraJson.Bool(Config, "ExcludeARR", false)) return;
        if (expansion == 1 && PandoraJson.Bool(Config, "ExcludeHW", false)) return;
        if (expansion == 2 && PandoraJson.Bool(Config, "ExcludeSB", false)) return;
        if (expansion == 3 && PandoraJson.Bool(Config, "ExcludeShB", false)) return;
        if (expansion == 4 && PandoraJson.Bool(Config, "ExcludeEW", false)) return;
        if (Context.Condition[ConditionFlag.InCombat] && PandoraJson.Bool(Config, "ExcludeCombat", false)) return;

        var player = Context.ObjectTable.LocalPlayer;
        if (player is null)
            return;

        // /lsync does not work for crafters or gatherers.
        if (player.ClassJob.Value.ClassJobCategory.RowId is 32 or 33)
            return;

        if (player.Level > _fateMaxLevel)
            PandoraNative.SendCommand("/lsync");
    }

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 220f))
        {
            DrawOption("Exclude \"A Realm Reborn\" zones", "ExcludeARR");
            DrawOption("Exclude \"Heavensward\" zones", "ExcludeHW");
            DrawOption("Exclude \"Stormblood\" zones", "ExcludeSB");
            DrawOption("Exclude \"Shadowbringers\" zones", "ExcludeShB");
            DrawOption("Exclude \"Endwalker\" zones", "ExcludeEW");
            DrawOption("Don't trigger when in combat", "ExcludeCombat");
        }
    }

    private void DrawOption(string label, string key)
    {
        var value = PandoraJson.Bool(Config, key, false);
        if (!Widgets.ToggleRow(label, null, ref value))
            return;

        Config[key] = value;
        SaveConfig();
    }
}
