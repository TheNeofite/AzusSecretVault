// Source of this module:
// - Module id: bundle-of-tweaks
// - Feature name: Bundle of Tweaks
// - Plugin: Automaton
// - Original author: Jaksuhn
// - Repository: https://github.com/Jaksuhn/ffxiv-bundleoftweaks
// - Reviewed version: 0.0
// - Reviewed commit: 2ab8e3d630acbef87fa91baeb7140c5f32176d09
// - Upstream files: Tweaks/AntiAFK.cs, Tweaks/AutoMerge.cs, Tweaks/FasterRepairAll.cs, Tweaks/RetrieveMateria.cs, Tweaks/AutoSnipeQuests.cs, Tweaks/TimezoneTranslator/TimezoneTranslator.cs, Tweaks/TimezoneTranslator/ServerTimestampTranslator.cs, Tweaks/WondrousTailsClickToOpen.cs
// - Adaptation: Vault Tweaks module. The seven selected tweaks became independent options with their own switches, the standalone configuration window is replaced by the Vault module card, and the original /automaton command is replaced by /azu bundle. The original tweak config (ezAutomaton.yaml) is imported once on a best-effort basis. The clib helper library and the upstream task framework are replaced by Vault services and small instance-owned frame loops. The TimeZoneNames package is replaced by an offset-based local time zone label.

using AzusSecretVault.BundleOfTweaks;
using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Plugin.Ipc;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.Modules;

/// <summary>The selected Bundle of Tweaks options as independent Vault tweak options.</summary>
internal sealed class BundleOfTweaksModule : TweaksModuleBase
{
    private const string VaultIpcName = "AzuSecretVault.IsTweakEnabled";
    private const string AutomatonIpcName = "Automaton.IsTweakEnabled";

    private ModuleContext? _ipcContext;
    private ICallGateProvider<string, bool>? _vaultProvider;
    private ICallGateProvider<string, bool>? _automatonProvider;

    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu bundle", "Open the Bundle of Tweaks options in the vault."),
        new("/azu bundle list", "List every option and its state."),
        new("/azu bundle on <id>", "Enable one option."),
        new("/azu bundle off <id>", "Disable one option."),
        new("/azu bundle help", "Show the Bundle of Tweaks command help."),
    ];

    public BundleOfTweaksModule(ModuleMetadata metadata)
        : base(metadata)
    {
    }

    protected override string OriginalPluginInternalName => "Automaton";

    protected override void LoadSettings(ModuleContext context)
    {
        BundleOfTweaksSettingsImporter.ImportOnce(context);

        _ipcContext = context;
        _vaultProvider = context.PluginInterface.GetIpcProvider<string, bool>(VaultIpcName);
        _vaultProvider.RegisterFunc(IsTweakEnabled);
        context.OnDispose(() =>
        {
            _vaultProvider?.UnregisterFunc();
            _vaultProvider = null;
            _automatonProvider?.UnregisterFunc();
            _automatonProvider = null;
            _ipcContext = null;
        });
    }

    protected override void OnSuspensionChanged(bool suspended)
    {
        // While the original Automaton plugin is loaded it owns its IPC name. The
        // compatibility provider is only registered when the original is not running.
        if (suspended || _ipcContext is null)
        {
            _automatonProvider?.UnregisterFunc();
            _automatonProvider = null;
            return;
        }

        if (_automatonProvider is not null)
            return;

        _automatonProvider = _ipcContext.PluginInterface.GetIpcProvider<string, bool>(AutomatonIpcName);
        _automatonProvider.RegisterFunc(IsTweakEnabled);
    }

    private bool IsTweakEnabled(string tweakId)
    {
        if (_ipcContext?.Settings["Features"] is not JObject features)
            return false;

        return features[tweakId]?["Enabled"]?.Type == JTokenType.Boolean
            && features[tweakId]!.Value<bool>("Enabled");
    }

    protected override IEnumerable<TweakDefinition> CreateTweaks(ModuleContext context, JObject settings)
        => BundleOfTweaksCatalog.Create(context, settings);
}
