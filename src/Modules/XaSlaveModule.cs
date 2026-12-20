// Source of this module:
// - Module id: xa-slave
// - Feature name: XA Slave
// - Plugin: XASlave
// - Original author: xaio
// - Repository: https://github.com/xa-io/XA-Slave
// - Reviewed version: 0.0.0.78
// - Reviewed commit: 91b537f75def5849e0d11b1bfc5b3ba3c7bdfc70
// - Upstream files: XASlave/Services/PopupCleanerService.cs, XASlave/Services/XAPeepService.cs, XASlave/Services/BetterCompanyChestService.cs, XASlave/Services/ArPostProcessService.cs, DozeAnywhere/Plugin.cs (SoyaX/DozeAnywhere), Skippy/Skips/SigHooks.cs, Skippy/Skips/Exemptions.cs, Skippy/Skips/Territory.cs (BoxuChan/Skippy)
// - Adaptation: Vault Tweaks module. Only the locally enabled XA Slave helper features are ported, each as an independent option with its own switch: popup cleaner, XA Peep (without the database history and targeter overlays), AutoRetainer ship bailout and startup recovery, skip cutscenes (hook set from Skippy, without its telemetry/tester/party matching) and Doze & Sit Anywhere (from DozeAnywhere). The FC chest quick move already exists in the Vault's Pandora's Box module; its XA extensions (default page, numeric auto-confirm, exchangeable value overlay) were added there instead of duplicating the feature. XA's hotkey manager, the expanded right-click search and the title-as-name feature are intentionally not ported. The standalone /xa command becomes /azu xa.

using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.XaSlave;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.Modules;

/// <summary>The locally enabled XA Slave helper features as independent Vault options.</summary>
internal sealed class XaSlaveModule : TweaksModuleBase
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu xa", "Open the XA Slave options in the vault."),
        new("/azu xa list", "List every option and its state."),
        new("/azu xa on <id>", "Enable one option."),
        new("/azu xa off <id>", "Disable one option."),
        new("/azu doze [nosnap]", "Doze anywhere; 'nosnap' keeps the current position."),
        new("/azu sit", "Sit anywhere and return to the original spot when standing up."),
        new("/azu xa help", "Show the XA Slave command help."),
    ];

    public XaSlaveModule(ModuleMetadata metadata)
        : base(metadata)
    {
    }

    protected override string OriginalPluginInternalName => "XASlave";

    protected override void LoadSettings(ModuleContext context) => XaSlaveSettingsImporter.ImportOnce(context);

    protected override IEnumerable<TweakDefinition> CreateTweaks(ModuleContext context, JObject settings)
        => XaSlaveCatalog.Create(context, settings);
}
