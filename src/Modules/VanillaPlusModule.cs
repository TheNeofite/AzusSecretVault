// Source of this module:
// - Module id: vanilla-plus
// - Feature name: VanillaPlus
// - Plugin: VanillaPlus
// - Original author: MidoriKami
// - Repository: https://github.com/MidoriKami/VanillaPlus
// - Reviewed version: 1.4.6.16
// - Reviewed commit: 165c5830cf6b7105919a1ec0fb796583a59a3b42
// - Upstream files: Features/ShowAetherytesOnTop/ShowAetherytesOnTop.cs, Features/ShowPlayers/ShowPlayers.cs, Features/ShowPlayers/PlayerMapMarker.cs, Features/HideUnwantedBanners/HideUnwantedBanners.cs, Features/HideUnwantedBanners/HideUnwantedBannersConfig.cs, Features/ConfigSearchBar/SystemConfigSearchBar.cs, Features/ConfigSearchBar/TabEntry.cs, Features/ConfigSearchBar/TextEntry.cs, Features/ConfigSearchBar/ConfigSearchBarConfig.cs, Features/LockChatButton/LockChatButton.cs, Features/LockChatButton/ChatPanelController.cs, Features/LockChatButton/LockChatButtonData.cs, Features/LockChatButton/PadlockButtonNode.cs
// - Adaptation: Vault Tweaks module. The original modifications became independent tweak options with their own switches and settings, the standalone configuration window is replaced by the Vault module card, and the original /vanilla command is replaced by /azu vanilla. The stale DutyLootPreview entry of the installed version has no implementation upstream anymore and is not ported.
using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.VanillaPlus;
using AzusSecretVault.VanillaPlus.Features;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.Modules;

/// <summary>The enabled VanillaPlus modifications as independent Vault tweak options.</summary>
internal sealed class VanillaPlusModule : TweaksModuleBase
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu vanilla", "Open the VanillaPlus options in the vault."),
        new("/azu vanilla list", "List every option and its state."),
        new("/azu vanilla on <id>", "Enable one option."),
        new("/azu vanilla off <id>", "Disable one option."),
        new("/azu vanilla help", "Show the VanillaPlus command help."),
    ];

    public VanillaPlusModule(ModuleMetadata metadata)
        : base(metadata)
    {
    }

    protected override string OriginalPluginInternalName => "VanillaPlus";

    protected override void LoadSettings(ModuleContext context) => VanillaPlusSettingsImporter.ImportOnce(context);

    protected override IEnumerable<TweakDefinition> CreateTweaks(ModuleContext context, JObject settings)
    {
        yield return new HideUnwantedBannersTweak(context, FeatureConfig(settings, "HideUnwantedBanners"));
        yield return new ShowAetherytesOnTopTweak(context, FeatureConfig(settings, "ShowAetherytesOnTop"));
        yield return new SystemConfigSearchBarTweak(context, FeatureConfig(settings, "SystemConfigSearchBar"));
        yield return new ShowPlayersOnMapTweak(context, FeatureConfig(settings, "ShowPlayersOnMap"));
        yield return new LockChatButtonTweak(context, FeatureConfig(settings, "LockChatButton"));
    }
}
