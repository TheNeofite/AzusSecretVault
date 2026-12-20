// Source of this module:
// - Module id: housing-alert
// - Feature name: Housing Alert
// - Plugin: Azu's Secret Vault
// - Original author: Neofite
// - Repository: this source tree; public repository URL will be added when published
// - Reviewed version: 1.0.0.0
// - Reviewed commit: first-party-2026-12-17
// - Upstream files: none - this module was written for Azu's Secret Vault
// - Adaptation: not applicable; first-party implementation using the public PaissaDB API.
//   The host-agnostic runtime lives in src/HousingAlert and is shared with the standalone
//   Housing Alert plugin.

using AzusSecretVault.Core;
using AzusSecretVault.HousingAlert;
using System;

namespace AzusSecretVault.Modules;

/// <summary>
/// Watches the public PaissaDB housing API (the data behind zhu.codes/paissa) for open plots
/// on a chosen world and notifies in game when a plot matches the server/district/size filter.
/// The runtime is shared with the standalone Housing Alert plugin; this module only wires it
/// into the Vault lifecycle.
/// </summary>
public sealed class HousingAlertModule : IVaultModule
{
    private HousingAlertController? _controller;

    public HousingAlertModule(ModuleMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Metadata = metadata;
    }

    public ModuleMetadata Metadata { get; }

    public void Initialize(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _controller = new HousingAlertController(new HousingAlertHost
        {
            DisplayName = Plugin.DisplayName,
            WindowId = "azuHousingFavorite",
            PluginInterface = context.PluginInterface,
            DataManager = context.DataManager,
            ChatGui = context.ChatGui,
            NotificationManager = context.NotificationManager,
            PluginLog = context.PluginLog,
            Framework = context.Framework,
            Settings = context.Settings,
            SaveSettings = context.SaveSettings,
        });

        context.SubscribeFrameworkUpdate(_controller.OnFrameworkUpdate);
        context.SubscribeLogin(_controller.OnLogin);
        context.SubscribeUiDraw(_controller.DrawFavoritePopup);
    }

    public void DrawSettings() => _controller?.DrawSettings();

    public void Dispose()
    {
        _controller?.Dispose();
        _controller = null;
    }
}
