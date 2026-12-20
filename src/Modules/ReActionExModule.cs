// Source of this module:
// - Module id: reaction-ex
// - Feature name: ReActionEX
// - Plugin: ReActionEx
// - Original author: Taurenkey
// - Repository: https://github.com/Taurenkey/ReActionEX
// - Reviewed version: 1.0.1.2
// - Reviewed commit: 63582cf780112539e03a893e4477950137407b10
// - Upstream files: ReAction/Modules/EnhancedAutoFaceTarget.cs, ReAction/Game.cs, ReAction/Hypostasis/Game/AsmPatch.cs
// - Adaptation: Vault Tweaks module for the locally enabled Enhanced Auto Face Target option. The standalone /reaction command becomes /azu reaction.

using AzusSecretVault.Core;
using AzusSecretVault.ReActionEx;
using AzusSecretVault.Tweaks;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.Modules;

/// <summary>ReActionEX battle helpers as independent Vault options.</summary>
internal sealed class ReActionExModule : TweaksModuleBase
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu reaction", "Open the ReActionEX options in the vault."),
        new("/azu reaction list", "List every option and its state."),
        new("/azu reaction on <id>", "Enable one option."),
        new("/azu reaction off <id>", "Disable one option."),
        new("/azu reaction help", "Show the ReActionEX command help."),
    ];

    public ReActionExModule(ModuleMetadata metadata)
        : base(metadata)
    {
    }

    private ReActionExCore? _core;

    protected override string OriginalPluginInternalName => "ReActionEx";

    protected override void LoadSettings(ModuleContext context) => ReActionExSettingsImporter.ImportOnce(context);

    protected override IEnumerable<TweakDefinition> CreateTweaks(ModuleContext context, JObject settings)
    {
        _core = new ReActionExCore(context);
        context.Track(_core);
        return ReActionExCatalog.Create(context, _core, settings);
    }

    protected override void OnSuspensionChanged(bool suspended)
    {
        if (suspended)
            _core?.DisableHook();
        else
            _core?.EnableHook();
    }
}
