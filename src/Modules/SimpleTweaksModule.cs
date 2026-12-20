// Source of this module:
// - Module id: simple-tweaks
// - Feature name: Simple Tweaks
// - Plugin: SimpleTweaksPlugin
// - Original author: Caraxi
// - Repository: https://github.com/Caraxi/SimpleTweaksPlugin
// - Reviewed version: 1.15.0.9
// - Reviewed commit: d6a27f1acf7eb0da4a89459fe23960a9ded769fb
// - Upstream files: Tweaks/Chat/*, Tweaks/UiAdjustment/*, Tweaks/Tooltips/*, Tweaks/*.cs (37 ported options; every ported upstream file is named in its tweak class)
// - Adaptation: Vault Tweaks module. The enabled Simple Tweaks options became independent tweak options with their own switches and settings, the standalone configuration window is replaced by the Vault module card, and the original /st command is replaced by /azu simple. Original per-tweak configuration files are imported once. Options that have not been ported yet are not listed.
using AzusSecretVault.Core;
using AzusSecretVault.SimpleTweaks;
using AzusSecretVault.Tweaks;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.Modules;

/// <summary>The enabled Simple Tweaks options as independent Vault tweak options.</summary>
internal sealed class SimpleTweaksModule : TweaksModuleBase
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu simple", "Open the Simple Tweaks options in the vault."),
        new("/azu simple list", "List every option and its state."),
        new("/azu simple on <id>", "Enable one option."),
        new("/azu simple off <id>", "Disable one option."),
        new("/azu simple help", "Show the Simple Tweaks command help."),
    ];

    public SimpleTweaksModule(ModuleMetadata metadata)
        : base(metadata)
    {
    }

    protected override string OriginalPluginInternalName => "SimpleTweaksPlugin";

    protected override void LoadSettings(ModuleContext context) => SimpleTweaksSettingsImporter.ImportOnce(context);

    protected override IEnumerable<TweakDefinition> CreateTweaks(ModuleContext context, JObject settings)
        => SimpleTweaksCatalog.Create(context, settings);
}
