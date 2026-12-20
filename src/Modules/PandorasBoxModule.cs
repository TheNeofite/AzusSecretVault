// Source of this module:
// - Module id: pandoras-box
// - Feature name: Pandora's Box
// - Plugin: PandorasBox
// - Original author: Taurenkey, croizat, NightmareXIV
// - Repository: https://github.com/PunishXIV/PandorasBox
// - Reviewed version: 1.7.0.8
// - Reviewed commit: a4d5970f145df49d5a0599e09ac28a0ef2137c56
// - Upstream files: PandorasBox.cs, Configuration.cs, FeaturesSetup/BaseFeature.cs, FeaturesSetup/Feature.cs, FeaturesSetup/FeatureConfig.cs, FeaturesSetup/Events.cs, Helpers/AtkResNodeHelper.cs, UI/AddonButton.cs, Features/UI/OpenAllCoffers.cs, Features/UI/AutoSelectTurnin.cs, Features/UI/ExtractAll.cs, Features/UI/TradeAllCollectibles.cs, Features/UI/RepairAll.cs, Features/UI/EnableYesButtons.cs, Features/UI/DisableKnownGlam.cs, Features/UI/QuickLowerQuality.cs, Features/UI/FCChestQuickDeposit.cs, Features/UI/AutoVoteMvp.cs, Features/Actions/AutoTankStance.cs, Features/Actions/AutoFairy.cs, Features/Other/ATMSolver.cs, Features/Other/AutoSyncFate.cs, Features/Targets/AutoOpenChests.cs, Features/Targets/FATETargeting.cs
// - Adaptation: Vault module with one TweakDefinition per original feature. Upstream ECommons and Dalamud services are replaced by the ModuleContext services, instance-owned task queues, throttlers and native helpers. Add-on buttons are drawn as ImGui overlays on the native windows instead of native KamiToolKit nodes. RepairAll has no active upstream implementation (the upstream file is commented out), so the port reimplements the commented-out logic. The standalone /pandora command becomes /azu pandora.

using AzusSecretVault.Core;
using AzusSecretVault.PandorasBox;
using AzusSecretVault.PandorasBox.Features;
using AzusSecretVault.Tweaks;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Numerics;

namespace AzusSecretVault.Modules;

/// <summary>Pandora's Box quality-of-life and automation features as one vault module.</summary>
internal sealed class PandorasBoxModule : TweaksModuleBase
{
    private string? _settingsImportError;

    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu pandora", "Open the Pandora's Box settings in the vault."),
        new("/azu pandora list", "List every option and its state."),
        new("/azu pandora on <id>", "Enable one option."),
        new("/azu pandora off <id>", "Disable one option."),
        new("/azu pandora help", "Show the Pandora's Box command help."),
    ];

    public PandorasBoxModule(ModuleMetadata metadata)
        : base(metadata)
    {
    }

    protected override string OriginalPluginInternalName => "PandorasBox";

    protected override void LoadSettings(ModuleContext context)
        => _settingsImportError = PandoraSettingsImporter.ImportOnce(context);

    protected override void DrawModuleStatus()
    {
        if (string.IsNullOrWhiteSpace(_settingsImportError))
            return;

        ImGui.TextColored(
            new Vector4(1f, 0.35f, 0.35f, 1f),
            $"Original Pandora's Box settings import: {_settingsImportError}");
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
    }

    protected override IEnumerable<TweakDefinition> CreateTweaks(ModuleContext context, JObject settings)
    {
        yield return new OpenAllCoffersTweak(context, FeatureConfig(settings, OpenAllCoffersTweak.FeatureId));
        yield return new AutoSelectTurninTweak(context, FeatureConfig(settings, AutoSelectTurninTweak.FeatureId));
        yield return new ExtractAllTweak(context, FeatureConfig(settings, ExtractAllTweak.FeatureId));
        yield return new AtmSolverTweak(context, FeatureConfig(settings, AtmSolverTweak.FeatureId));
        yield return new TradeAllCollectiblesTweak(context, FeatureConfig(settings, TradeAllCollectiblesTweak.FeatureId));
        yield return new RepairAllTweak(context, FeatureConfig(settings, RepairAllTweak.FeatureId));
        yield return new EnableYesButtonsTweak(context, FeatureConfig(settings, EnableYesButtonsTweak.FeatureId));
        yield return new AutoTankStanceTweak(context, FeatureConfig(settings, AutoTankStanceTweak.FeatureId));
        yield return new AutoFairyTweak(context, FeatureConfig(settings, AutoFairyTweak.FeatureId));
        yield return new AutoOpenChestsTweak(context, FeatureConfig(settings, AutoOpenChestsTweak.FeatureId));
        yield return new FcChestQuickDepositTweak(context, FeatureConfig(settings, FcChestQuickDepositTweak.FeatureId));
        yield return new AutoSyncFateTweak(context, FeatureConfig(settings, AutoSyncFateTweak.FeatureId));
        yield return new FateTargetingTweak(context, FeatureConfig(settings, FateTargetingTweak.FeatureId));
        yield return new AutoVoteMvpTweak(context, FeatureConfig(settings, AutoVoteMvpTweak.FeatureId));
        yield return new DisableKnownGlamTweak(context, FeatureConfig(settings, DisableKnownGlamTweak.FeatureId));
        yield return new QuickLowerQualityTweak(context, FeatureConfig(settings, QuickLowerQualityTweak.FeatureId));
    }
}
