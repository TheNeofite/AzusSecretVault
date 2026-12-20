// Source of this module:
// - Module id: viwi
// - Feature name: VIWI
// - Plugin: VIWI
// - Original author: VeraNala
// - Repository: https://github.com/VeraNala/VIWI
// - Reviewed version: 0.0.0.62
// - Reviewed commit: b03d6255a560885d98ae03ae1652dbc3f8281f91
// - Upstream files: VIWI.Core/Modules/AutoLogin/AutoLoginModule.cs, VIWI.Core/Modules/AutoLogin/AutoLoginConfig.cs, VIWI.Core/Modules/Workshoppa/*
// - Adaptation: Vault Tweaks module. The local AutoLogin flow is ported without the client restart, region recovery and quick-launch overlay. Workshoppa is ported without the Grindstone shop. The standalone /viwi command becomes /azu viwi.

using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.Viwi;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.Modules;

/// <summary>Selected VIWI helpers as independent Vault options.</summary>
internal sealed class ViwiModule : TweaksModuleBase
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu viwi", "Open the VIWI options in the vault."),
        new("/azu viwi list", "List every option and its state."),
        new("/azu viwi on <id>", "Enable one option."),
        new("/azu viwi off <id>", "Disable one option."),
        new("/azu viwi help", "Show the VIWI command help."),
    ];

    public ViwiModule(ModuleMetadata metadata)
        : base(metadata)
    {
    }

    protected override string OriginalPluginInternalName => "VIWI";

    protected override void LoadSettings(ModuleContext context) => ViwiSettingsImporter.ImportOnce(context);

    protected override IEnumerable<TweakDefinition> CreateTweaks(ModuleContext context, JObject settings)
        => ViwiCatalog.Create(context, settings);
}
