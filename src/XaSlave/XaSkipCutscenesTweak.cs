using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.XaSlave;

/// <summary>
/// Skips cutscenes and dialogue cut-in scenes. Port of BoxuChan/Skippy's hook set, reduced to
/// the local skipping behaviour without its telemetry, tester gating or party matching.
/// </summary>
internal sealed unsafe class XaSkipCutscenesTweak : XaTweak
{
    public const string FeatureId = "AutoSkipCutscenes";

    private const string MsqSignature =
        "48 89 5C 24 ?? 57 48 83 EC 50 48 8B D1 48 8D 4C 24 ?? E8 ?? ?? ?? ?? 48 8B 4C 24 ?? BA ?? ?? ?? ?? B3 01 E8 ?? ?? ?? ?? BA ?? ?? ?? ?? 48 8D 4C 24 ?? 48 8B F8 E8 ?? ?? ?? ?? 48 8B 4C 24 ?? 4C 8B C0 BA ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 08 84 99 ?? ?? ?? ??";
    private const string MassivePcSignature =
        "48 89 5C 24 ?? 57 48 83 EC 50 48 8B D1 48 8D 4C 24 ?? E8 ?? ?? ?? ?? 48 8B 4C 24 ?? BA ?? ?? ?? ?? B3 01 E8 ?? ?? ?? ?? BA ?? ?? ?? ?? 48 8D 4C 24 ?? 48 8B F8 E8 ?? ?? ?? ?? 48 8B 4C 24 ?? 4C 8B C0 BA ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 08 48 8B 11";
    private const string CustomTalkSignature =
        "48 83 EC 58 48 8B D1 48 8D 4C 24 ?? E8 ?? ?? ?? ?? BA ?? ?? ?? ?? 48 8D 4C 24 ?? E8 ?? ?? ?? ?? 48 8B 4C 24 ?? 4C 8B C0 BA ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 08 48 85 C9 74 06";
    private const string NormalCutscenesSignature =
        "40 53 55 57 41 56 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 48 8B 59 08";
    private const string InnSignature =
        "48 83 EC 58 48 8B D1 48 8D 4C 24 ?? E8 ?? ?? ?? ?? BA ?? ?? ?? ?? 48 8D 4C 24 ?? E8 ?? ?? ?? ?? 48 8B 4C 24 ?? 4C 8B C0 BA ?? ?? ?? ?? E8 ?? ?? ?? ?? BA ?? ?? ?? ?? 48 8D 4C 24 ?? E8 ?? ?? ?? ?? 48 8B 4C 24 ??";
    private const string FeedBuddySignature =
        "48 8B 49 08 48 85 C9 74 0C 48 81 C1 ?? ?? ?? ?? E9 ?? ?? ?? ?? C3 CC CC CC CC CC CC CC CC CC CC 48 8B 41 08";
    private const string CutsceneSeenSignature = "E8 ?? ?? ?? ?? 33 D2 0F B6 CB 3A C3";
    private const string PatchOffset1Signature =
        "75 ?? 48 8b 0d ?? ?? ?? ?? ba ?? 00 00 00 48 83 c1 10 e8 ?? ?? ?? ?? 83 78 ?? ?? 74";
    private const string PatchOffset2Signature = "74 18 8B D7 48 8D 0D";

    private static readonly ushort[] TerritoryPrae = [1044];
    private static readonly ushort[] TerritoryCastrum = [1043];
    private static readonly ushort[] TerritoryPorta = [1048];
    private static readonly ushort[] TerritoryMahjong = [831];
    private static readonly TerritoryIntendedUse[] GoldSaucerIntendedUses =
    [
        TerritoryIntendedUse.ChocoboSquareOld,
        TerritoryIntendedUse.ChocoboRacing,
        TerritoryIntendedUse.GoldSaucer,
        TerritoryIntendedUse.OriginalStepsOfFaith,
        TerritoryIntendedUse.LordOfVerminion,
        TerritoryIntendedUse.TripleTriadBattlehall,
        TerritoryIntendedUse.LeapOfFaith,
        TerritoryIntendedUse.TripleTriadOpenTournament,
        TerritoryIntendedUse.TripleTriadInvitationalParlor,
        TerritoryIntendedUse.Blunderville,
        TerritoryIntendedUse.AirForceOne,
        TerritoryIntendedUse.KeyboundBrawler,
    ];

    private enum HookKind
    {
        MSQ,
        GoldSaucer,
        MassivePC,
        CustomTalk,
        NormalCutscenes,
        Inn,
        FeedBuddy,
    }

    private delegate long ContentDirectorDelegate(nint luaState);
    private delegate long NormalCutscenesDelegate(nint luaState1, nint luaState2);
    private delegate long SinglePtrDelegate(nint luaState);
    private delegate byte IsCutsceneSeenDelegate(UIState* state, uint cutsceneId);

    private Hook<ContentDirectorDelegate>? _msqHook;
    private Hook<ContentDirectorDelegate>? _massivePcHook;
    private Hook<ContentDirectorDelegate>? _customTalkHook;
    private Hook<NormalCutscenesDelegate>? _normalCutscenesHook;
    private Hook<SinglePtrDelegate>? _innHook;
    private Hook<SinglePtrDelegate>? _feedBuddyHook;
    private Hook<IsCutsceneSeenDelegate>? _cutsceneSeenHook;

    // Replaces the conditional jumps at both locations with NOP NOP.
    private static readonly byte[] PatchBytes = [0x90, 0x90];

    private nint _patch1;
    private nint _patch2;
    private byte[]? _original1;
    private byte[]? _original2;
    private bool _patched;
    private bool _patchAddressWarningLogged;
    private long _nextPatchCheck;

    public XaSkipCutscenesTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Skip Cutscenes";

    public override string Description =>
        "Skips normal cutscenes, MSQ roulette, Gold Saucer, inn and other cut-in scenes where configured.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _msqHook = AddHook<ContentDirectorDelegate>(MsqSignature, MsqDetour);
        _massivePcHook = AddHook<ContentDirectorDelegate>(MassivePcSignature, MassivePcDetour);
        _customTalkHook = AddHook<ContentDirectorDelegate>(CustomTalkSignature, CustomTalkDetour);
        _normalCutscenesHook = AddHook<NormalCutscenesDelegate>(NormalCutscenesSignature, NormalCutscenesDetour);
        _innHook = AddHook<SinglePtrDelegate>(InnSignature, InnDetour);
        _feedBuddyHook = AddHook<SinglePtrDelegate>(FeedBuddySignature, FeedBuddyDetour);

        if (ResolveFunction(CutsceneSeenSignature) is { } cutsceneSeenAddress)
            _cutsceneSeenHook = AddHook<IsCutsceneSeenDelegate>(cutsceneSeenAddress, CutsceneSeenDetour);

        if (Context.SigScanner.TryScanText(PatchOffset1Signature, out _patch1) is false)
            _patch1 = nint.Zero;
        if (Context.SigScanner.TryScanText(PatchOffset2Signature, out _patch2) is false)
            _patch2 = nint.Zero;
        _patchAddressWarningLogged = false;

        OnTerritory(_ => RefreshPatch(force: true));
        OnFramework(() => RefreshPatch(force: false));
        RefreshPatch(force: true);
    }

    protected override void OnDisable()
    {
        RestorePatch();
        _msqHook = null;
        _massivePcHook = null;
        _customTalkHook = null;
        _normalCutscenesHook = null;
        _innHook = null;
        _feedBuddyHook = null;
        _cutsceneSeenHook = null;
    }

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 260f))
        {
            DrawToggle("Skip normal cutscenes", "SkipNormalCutscenes", true);
            DrawToggle("Skip MSQ roulette", "SkipMSQRoulette", true);
            DrawToggle("Skip Gold Saucer", "SkipGoldSaucer", true);
            DrawToggle("Skip inn scenes", "SkipInn", true);
            DrawToggle("Skip feed-buddy animation", "SkipFeedBuddy", true);
            DrawToggle("Skip large multiplayer scenes", "SkipMassivePC", true);
            DrawToggle("Skip custom talk scenes", "SkipCustomTalk", true);
            DrawToggle("Skip ocean fishing", "SkipOceanFishing", true);
            DrawToggle("Skip Crystalline Conflict", "SkipCrystallineConflict", true);
            DrawToggle("Skip Frontline / Rival Wings", "SkipFrontlineRivalWings", false);
            DrawToggle("Skip Cosmic Exploration", "SkipCosmicExploration", false);
        }

        if (ImGui.CollapsingHeader("MSQ and Gold Saucer exemptions##cutsceneExemptions"))
        {
            using (Widgets.BeginSettingsTable($"##{FeatureId}Exemptions", 260f))
            {
                DrawToggle("Exempt Praetorium", "ExemptPrae", false);
                DrawToggle("Exempt Castrum", "ExemptCastrum", false);
                DrawToggle("Exempt Porta Decumana", "ExemptPorta", false);
                DrawToggle("Exempt Chocobo Racing", "ExemptChocoboRace", false);
                DrawToggle("Exempt Lord of Verminion", "ExemptVerminion", false);
                DrawToggle("Exempt Triple Triad", "ExemptTripleTriad", false);
                DrawToggle("Exempt Blunderville", "ExemptFallGuys", false);
                DrawToggle("Exempt Air Force One", "ExemptAirForceOne", false);
                DrawToggle("Exempt Keybound Brawler", "ExemptKeyboundBrawler", false);
                DrawToggle("Exempt Mahjong", "ExemptMahjong", false);
                DrawToggle("Exempt Fashion Report", "ExemptFashionReport", false);
            }
        }

        if (ImGui.CollapsingHeader("Zone filter##cutsceneZones"))
        {
            using (Widgets.BeginSettingsTable($"##{FeatureId}Zones", 260f))
            {
                var useWhitelist = GetBool("UseZoneWhitelist", false);
                if (Widgets.ToggleRow("Only skip in the whitelist zones", null, ref useWhitelist))
                {
                    SetValue("UseZoneWhitelist", useWhitelist);
                    SaveConfig();
                }
            }

            DrawTerritoryList("Whitelist (territory ids)", "WhitelistTerritories");
            DrawTerritoryList("Blacklist (territory ids)", "BlacklistTerritories");
            ImGui.TextDisabled("Comma separated, for example: 132, 1044, 1048");
        }
    }

    private void DrawTerritoryList(string label, string key)
    {
        var text = GetString(key);
        ImGui.SetNextItemWidth(320f);
        if (ImGui.InputText(label, ref text, 512))
        {
            SetValue(key, text);
            SaveConfig();
        }
    }

    private void DrawToggle(string label, string key, bool fallback)
    {
        var value = GetBool(key, fallback);
        if (!Widgets.ToggleRow(label, null, ref value))
            return;

        SetValue(key, value);
        SaveConfig();
        RefreshPatch(force: true);
    }

    private long MsqDetour(nint luaState)
        => ShouldSkip(HookKind.MSQ) || ShouldSkip(HookKind.GoldSaucer)
            ? 1L
            : _msqHook?.Original(luaState) ?? 0L;

    private long MassivePcDetour(nint luaState)
        => ShouldSkip(HookKind.MassivePC) ? 1L : _massivePcHook?.Original(luaState) ?? 0L;

    private long CustomTalkDetour(nint luaState)
        => ShouldSkip(HookKind.CustomTalk) ? 1L : _customTalkHook?.Original(luaState) ?? 0L;

    private long NormalCutscenesDetour(nint luaState1, nint luaState2)
        => ShouldSkip(HookKind.NormalCutscenes)
            ? 1L
            : _normalCutscenesHook?.Original(luaState1, luaState2) ?? 0L;

    private long InnDetour(nint luaState)
        => ShouldSkip(HookKind.Inn) ? 1L : _innHook?.Original(luaState) ?? 0L;

    private long FeedBuddyDetour(nint luaState)
        => ShouldSkip(HookKind.FeedBuddy) ? 1L : _feedBuddyHook?.Original(luaState) ?? 0L;

    private byte CutsceneSeenDetour(UIState* state, uint cutsceneId)
    {
        if (ShouldCutsceneBeTreatedAsSeen((ushort)Context.TerritoryType))
            return 1;

        return _cutsceneSeenHook?.Original(state, cutsceneId) ?? 0;
    }

    private bool ShouldCutsceneBeTreatedAsSeen(ushort territory)
    {
        if (!IsZoneAllowed(territory))
            return false;

        var use = GetIntendedUse(territory);
        if (IsRiskyTerritory(use, out var risky))
            return risky;
        if (IsPvPBlocked(use))
            return false;
        if (IsMSQTerritory(territory))
            return MSQSkipsIn(territory);
        if (use == TerritoryIntendedUse.CosmicExploration)
            return GetBool("SkipCosmicExploration", false);
        if (IsGoldSaucerTerritory(territory, use))
            return GoldSaucerSkipsIn(territory, use);
        if (IsWorkshopTerritory())
            return SubmarinesSkip;
        return false;
    }

    private bool ShouldSkip(HookKind hook)
    {
        var territory = Context.TerritoryType;
        if (!IsZoneAllowed(territory))
            return false;

        var use = GetIntendedUse(territory);
        if (IsRiskyTerritory(use, out var risky))
            return risky;
        if (IsPvPBlocked(use))
            return false;
        if (IsMSQTerritory(territory))
            return hook == HookKind.MSQ && MSQSkipsIn(territory);
        if (use == TerritoryIntendedUse.CosmicExploration)
            return hook is HookKind.MassivePC or HookKind.NormalCutscenes && GetBool("SkipCosmicExploration", false);
        if (IsGoldSaucerTerritory(territory, use))
        {
            return (hook == HookKind.GoldSaucer
                    || (use == TerritoryIntendedUse.ChocoboRacing
                        && hook is HookKind.MassivePC or HookKind.CustomTalk or HookKind.NormalCutscenes))
                && GoldSaucerSkipsIn(territory, use);
        }

        if (IsWorkshopTerritory())
            return hook is HookKind.CustomTalk or HookKind.NormalCutscenes && SubmarinesSkip;

        return hook switch
        {
            HookKind.MassivePC => GetBool("SkipMassivePC", true),
            HookKind.CustomTalk => GetBool("SkipCustomTalk", true),
            HookKind.NormalCutscenes => GetBool("SkipNormalCutscenes", true),
            HookKind.FeedBuddy => GetBool("SkipFeedBuddy", true),
            _ => false,
        };
    }

    private bool TerritoryActive(ushort territory)
    {
        if (!IsZoneAllowed(territory))
            return false;

        var use = GetIntendedUse(territory);
        if (IsRiskyTerritory(use, out var risky))
            return risky;
        if (IsPvPBlocked(use))
            return false;
        if (IsMSQTerritory(territory))
            return MSQSkipsIn(territory);
        if (use == TerritoryIntendedUse.CosmicExploration)
            return GetBool("SkipCosmicExploration", false);
        if (IsGoldSaucerTerritory(territory, use))
            return GoldSaucerSkipsIn(territory, use);
        if (IsWorkshopTerritory())
            return SubmarinesSkip;

        return GetBool("SkipMassivePC", true)
            || GetBool("SkipCustomTalk", true)
            || GetBool("SkipNormalCutscenes", true)
            || GetBool("SkipFeedBuddy", true);
    }

    private TerritoryIntendedUse GetIntendedUse(ushort territoryId)
    {
        var sheet = Context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>();
        return sheet.TryGetRow(territoryId, out var row) ? (TerritoryIntendedUse)row.TerritoryIntendedUse.RowId : 0;
    }

    private static bool IsMSQTerritory(ushort territory)
        => TerritoryPrae.Contains(territory) || TerritoryCastrum.Contains(territory) || TerritoryPorta.Contains(territory);

    private bool IsPvPBlocked(TerritoryIntendedUse use)
        => (use is TerritoryIntendedUse.Frontline or TerritoryIntendedUse.RivalWings)
            && !GetBool("SkipFrontlineRivalWings", false);

    private bool IsZoneAllowed(ushort territory)
    {
        if (!GetBool("UseZoneWhitelist", false))
            return !ParseTerritories(GetString("BlacklistTerritories")).Contains(territory);

        return ParseTerritories(GetString("WhitelistTerritories")).Contains(territory);
    }

    private static HashSet<ushort> ParseTerritories(string text)
    {
        var result = new HashSet<ushort>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (ushort.TryParse(part, System.Globalization.CultureInfo.InvariantCulture, out var id) && id != 0)
                result.Add(id);
        }

        return result;
    }

    private static bool IsGoldSaucerTerritory(ushort territory, TerritoryIntendedUse use)
        => GoldSaucerIntendedUses.Contains(use) || TerritoryMahjong.Contains(territory);

    private bool IsRiskyTerritory(TerritoryIntendedUse use, out bool skip)
    {
        switch (use)
        {
            case TerritoryIntendedUse.OceanFishing:
                skip = GetBool("SkipOceanFishing", true);
                return true;
            case TerritoryIntendedUse.CrystallineConflict:
            case TerritoryIntendedUse.CrystallineConflictCustomMatch:
                skip = GetBool("SkipCrystallineConflict", true);
                return true;
            case TerritoryIntendedUse.Inn:
                skip = GetBool("SkipInn", true);
                return true;
            default:
                skip = false;
                return false;
        }
    }

    private bool MSQSkipsIn(ushort territory)
    {
        var tick = TerritoryPrae.Contains(territory) ? GetBool("ExemptPrae", false)
            : TerritoryCastrum.Contains(territory) ? GetBool("ExemptCastrum", false)
            : TerritoryPorta.Contains(territory) && GetBool("ExemptPorta", false);
        return GetBool("SkipMSQRoulette", true) ? !tick : tick;
    }

    private bool GoldSaucerSkipsIn(ushort territory, TerritoryIntendedUse use)
    {
        var tick = use switch
        {
            TerritoryIntendedUse.ChocoboRacing => GetBool("ExemptChocoboRace", false),
            TerritoryIntendedUse.LordOfVerminion => GetBool("ExemptVerminion", false),
            TerritoryIntendedUse.TripleTriadBattlehall or TerritoryIntendedUse.TripleTriadOpenTournament
                or TerritoryIntendedUse.TripleTriadInvitationalParlor => GetBool("ExemptTripleTriad", false),
            TerritoryIntendedUse.Blunderville => GetBool("ExemptFallGuys", false),
            TerritoryIntendedUse.AirForceOne => GetBool("ExemptAirForceOne", false),
            TerritoryIntendedUse.KeyboundBrawler => GetBool("ExemptKeyboundBrawler", false),
            _ => TerritoryMahjong.Contains(territory)
                ? GetBool("ExemptMahjong", false)
                : GetBool("ExemptFashionReport", false),
        };
        return GetBool("SkipGoldSaucer", true) ? !tick : tick;
    }

    private bool SubmarinesSkip
        => GetBool("SkipCustomTalk", true) ? !GetBool("ExemptSubmarines", false) : GetBool("ExemptSubmarines", false);

    private static bool IsWorkshopTerritory()
    {
        var manager = FFXIVClientStructs.FFXIV.Client.Game.HousingManager.Instance();
        return manager != null && manager->IsInWorkshop();
    }

    private void RefreshPatch(bool force)
    {
        var now = Environment.TickCount64;
        if (!force && now < _nextPatchCheck)
            return;
        _nextPatchCheck = now + 1000;

        var active = Context.IsLoggedIn && TerritoryActive(Context.TerritoryType);
        if (active == _patched)
            return;

        if (active)
            ApplyPatch();
        else
            RestorePatch();
    }

    private void ApplyPatch()
    {
        if (_patched || _patch1 == nint.Zero || _patch2 == nint.Zero)
            return;

        if (!IsInGameModule(_patch1) || !IsInGameModule(_patch2))
        {
            if (!_patchAddressWarningLogged)
            {
                _patchAddressWarningLogged = true;
                Context.PluginLog.Warning(
                    $"{Id}: the unskippable cutscene patch addresses are outside the game module " +
                    $"(0x{_patch1:X}, 0x{_patch2:X}).");
            }
            return;
        }

        if (!SafeMemory.ReadBytes(_patch1, PatchBytes.Length, out var first)
            || !SafeMemory.ReadBytes(_patch2, PatchBytes.Length, out var second))
        {
            Context.PluginLog.Warning($"{Id}: the unskippable cutscene patch could not be read.");
            return;
        }

        // Never take ownership of a location another component already patched.
        if (first.AsSpan().SequenceEqual(PatchBytes) || second.AsSpan().SequenceEqual(PatchBytes))
            return;

        _original1 ??= first;
        _original2 ??= second;

        if (!first.AsSpan().SequenceEqual(_original1) || !second.AsSpan().SequenceEqual(_original2))
        {
            Context.PluginLog.Warning(
                $"{Id}: the unskippable cutscene patch location was changed by another component; it was not overwritten.");
            return;
        }

        // The game's code pages are read-only. SafeMemory applies the required page
        // protection for the write and restores it afterwards.
        if (!SafeMemory.WriteBytes(_patch1, PatchBytes))
        {
            Context.PluginLog.Warning($"{Id}: the unskippable cutscene patch could not be applied.");
            return;
        }

        if (!SafeMemory.WriteBytes(_patch2, PatchBytes))
        {
            SafeMemory.WriteBytes(_patch1, _original1);
            Context.PluginLog.Warning($"{Id}: the unskippable cutscene patch could not be applied.");
            return;
        }

        _patched = true;
    }

    private void RestorePatch()
    {
        if (!_patched)
            return;

        try
        {
            RestoreLocation(_patch1, _original1);
            RestoreLocation(_patch2, _original2);
        }
        finally
        {
            _patched = false;
            _original1 = null;
            _original2 = null;
        }
    }

    private static void RestoreLocation(nint address, byte[]? original)
    {
        if (address == nint.Zero || original is null)
            return;

        if (!SafeMemory.ReadBytes(address, PatchBytes.Length, out var current))
            return;

        // Only restore bytes this tweak still owns.
        if (!current.AsSpan().SequenceEqual(PatchBytes))
            return;

        SafeMemory.WriteBytes(address, original);
    }

    private bool IsInGameModule(nint address)
    {
        var module = Context.SigScanner.Module;
        if (module is null)
            return true; // SafeMemory still protects the write when the range is unknown.

        var start = (nint)module.BaseAddress;
        var end = start + module.ModuleMemorySize;
        return address >= start && address < end;
    }
}
