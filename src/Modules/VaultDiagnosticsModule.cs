using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;

namespace AzusSecretVault.Modules;

/// <summary>
/// A small first-party module that verifies the module lifecycle and demonstrates isolated
/// module settings. It is not an imported third-party feature.
/// </summary>
// Source of this module:
// - Module id: vault-diagnostics
// - Feature name: Vault Diagnostics
// - Plugin: Azu's Secret Vault
// - Original author: Neofite
// - Repository: this source tree; public repository URL will be added when published
// - Reviewed version: 1.0.0.0
// - Reviewed commit: initial-workspace-snapshot-2026-12-16
// - Upstream files: none - this module was written for Azu's Secret Vault
// - Adaptation: not applicable; first-party implementation
public sealed class VaultDiagnosticsModule : IVaultModule
{
    private const string VerboseLifecycleKey = "VerboseLifecycle";
    private ModuleContext? _context;
    private bool _verboseLifecycle;

    public VaultDiagnosticsModule(ModuleMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Metadata = metadata;
    }

    public ModuleMetadata Metadata { get; }

    public void Initialize(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _verboseLifecycle = context.Settings.Value<bool?>(VerboseLifecycleKey) ?? false;

        if (_verboseLifecycle)
            context.PluginLog.Debug("[Azu's Secret Vault] Vault diagnostics module initialized.");
    }

    public void DrawSettings()
    {
        ImGui.TextWrapped(
            "This module is active. Its switch and settings are independent from every other module.");
        ImGui.Spacing();

        var verbose = _context?.Settings.Value<bool?>(VerboseLifecycleKey) ?? false;
        if (ImGui.Checkbox("Verbose lifecycle logging", ref verbose))
        {
            if (_context is not null)
                _context.Settings[VerboseLifecycleKey] = verbose;
        }

        ImGui.TextDisabled("The setting above is stored only for this module.");
        ImGui.Spacing();

        if (ImGui.Button("Simulate settings error##vaultDiagnosticsError"))
        {
            throw new InvalidOperationException(
                "Intentional Vault Diagnostics failure requested from the settings UI.");
        }
    }

    public void Dispose()
    {
        if (_verboseLifecycle)
            _context?.PluginLog.Debug("[Azu's Secret Vault] Vault diagnostics module stopped.");

        _context = null;
        _verboseLifecycle = false;
    }
}
