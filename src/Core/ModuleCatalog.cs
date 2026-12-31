using AzusSecretVault.Modules;

namespace AzusSecretVault.Core;

/// <summary>Central list of all modules shipped with the vault.</summary>
public static class ModuleCatalog
{
    public static IEnumerable<ModuleRegistration> CreateRegistrations()
    {
        var sources = ModuleSourceCatalog.Load();

        // Imported modules are registered here. Each registration owns its configuration,
        // lifecycle and source metadata. A fresh instance is created for every start.
        // Newest modules come first, so the list runs in reverse creation order.
        var housingSource = ModuleSourceCatalog.GetRequired(sources, "housing-alert");
        var housingMetadata = new ModuleMetadata(
            Id: "housing-alert",
            DisplayName: housingSource.FeatureName,
            Description: "Watches PaissaDB for open housing plots matching your server, district and size filter and notifies you in game.",
            Source: housingSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "housing",
            Category: "Vault");

        yield return new ModuleRegistration(
            housingMetadata,
            () => new HousingAlertModule(housingMetadata));

        var reactionSource = ModuleSourceCatalog.GetRequired(sources, "reaction-ex");
        var reactionMetadata = new ModuleMetadata(
            Id: "reaction-ex",
            DisplayName: reactionSource.FeatureName,
            Description: "ReActionEX combat helpers (action stacks, queue, targeting and hotbar adjustments) as independent options.",
            Source: reactionSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "reaction",
            Category: "Vault",
            CommandHelp: ReActionExModule.CommandHelp);

        yield return new ModuleRegistration(
            reactionMetadata,
            () => new ReActionExModule(reactionMetadata));

        var bundleSource = ModuleSourceCatalog.GetRequired(sources, "bundle-of-tweaks");
        var bundleMetadata = new ModuleMetadata(
            Id: "bundle-of-tweaks",
            DisplayName: bundleSource.FeatureName,
            Description: "Selected Bundle of Tweaks quality-of-life options as independent tweak options.",
            Source: bundleSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "bundle",
            Category: "Tweaks",
            CommandHelp: BundleOfTweaksModule.CommandHelp);

        yield return new ModuleRegistration(
            bundleMetadata,
            () => new BundleOfTweaksModule(bundleMetadata));

        var fateSource = ModuleSourceCatalog.GetRequired(sources, "fate-toolkit");
        var fateMetadata = new ModuleMetadata(
            Id: "fate-toolkit",
            DisplayName: fateSource.FeatureName,
            Description: "A FATE tracker with filters, sort order, blacklist and optional FATE automation.",
            Source: fateSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "fate",
            Category: "Vault",
            CommandHelp: FateToolkitModule.CommandHelp);

        yield return new ModuleRegistration(
            fateMetadata,
            () => new FateToolkitModule(fateMetadata));

        var xaSource = ModuleSourceCatalog.GetRequired(sources, "xa-slave");
        var xaMetadata = new ModuleMetadata(
            Id: "xa-slave",
            DisplayName: xaSource.FeatureName,
            Description: "Selected XA Slave helper features as independent tweak options.",
            Source: xaSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "xa",
            Category: "Tweaks",
            CommandHelp: XaSlaveModule.CommandHelp);

        yield return new ModuleRegistration(
            xaMetadata,
            () => new XaSlaveModule(xaMetadata));

        var viwiSource = ModuleSourceCatalog.GetRequired(sources, "viwi");
        var viwiMetadata = new ModuleMetadata(
            Id: "viwi",
            DisplayName: viwiSource.FeatureName,
            Description: "Selected VIWI helpers (auto login and workshop tools) as independent options.",
            Source: viwiSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "viwi",
            Category: "Tweaks",
            CommandHelp: ViwiModule.CommandHelp);

        yield return new ModuleRegistration(
            viwiMetadata,
            () => new ViwiModule(viwiMetadata));

        var pandoraSource = ModuleSourceCatalog.GetRequired(sources, "pandoras-box");
        var pandoraMetadata = new ModuleMetadata(
            Id: "pandoras-box",
            DisplayName: pandoraSource.FeatureName,
            Description: "Pandora's Box quality-of-life and automation helpers as independent tweak options.",
            Source: pandoraSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "pandora",
            Category: "Tweaks",
            CommandHelp: PandorasBoxModule.CommandHelp);

        yield return new ModuleRegistration(
            pandoraMetadata,
            () => new PandorasBoxModule(pandoraMetadata));

        var simpleSource = ModuleSourceCatalog.GetRequired(sources, "simple-tweaks");
        var simpleMetadata = new ModuleMetadata(
            Id: "simple-tweaks",
            DisplayName: simpleSource.FeatureName,
            Description: "Simple Tweaks interface and quality-of-life adjustments as independent tweak options.",
            Source: simpleSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "simple",
            Category: "Tweaks",
            CommandHelp: SimpleTweaksModule.CommandHelp);

        yield return new ModuleRegistration(
            simpleMetadata,
            () => new SimpleTweaksModule(simpleMetadata));

        var vanillaPlusSource = ModuleSourceCatalog.GetRequired(sources, "vanilla-plus");
        var vanillaPlusMetadata = new ModuleMetadata(
            Id: "vanilla-plus",
            DisplayName: vanillaPlusSource.FeatureName,
            Description: "The enabled VanillaPlus interface tweaks as independent options: banner suppression, aetherytes on top and a search bar in the system configuration.",
            Source: vanillaPlusSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "vanilla",
            Category: "Tweaks",
            CommandHelp: VanillaPlusModule.CommandHelp);

        yield return new ModuleRegistration(
            vanillaPlusMetadata,
            () => new VanillaPlusModule(vanillaPlusMetadata));

        var flashSource = ModuleSourceCatalog.GetRequired(sources, "flash");
        var flashMetadata = new ModuleMetadata(
            Id: "flash",
            DisplayName: flashSource.FeatureName,
            Description: "Changes a character's gear through Glamourer when a mapped emote or action is used, then restores the captured appearance.",
            Source: flashSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "flash",
            Category: "Vault",
            CommandHelp: FlashModule.CommandHelp);

        yield return new ModuleRegistration(
            flashMetadata,
            () => new FlashModule(flashMetadata));

        var noClippySource = ModuleSourceCatalog.GetRequired(sources, "no-clippy");
        var noClippyMetadata = new ModuleMetadata(
            Id: "no-clippy",
            DisplayName: noClippySource.FeatureName,
            Description: "Reduces the effects of lag on animation locks and tracks clipping and wasted GCD time.",
            Source: noClippySource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "noclippy",
            Category: "Vault",
            CommandHelp: NoClippyModule.CommandHelp);

        yield return new ModuleRegistration(
            noClippyMetadata,
            () => new NoClippyModule(noClippyMetadata));

        var pingSource = ModuleSourceCatalog.GetRequired(sources, "ping-display");
        var pingMetadata = new ModuleMetadata(
            Id: "ping-display",
            DisplayName: pingSource.FeatureName,
            Description: "Measures the current server ping and shows it in a floating monitor and graph.",
            Source: pingSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "ping",
            Category: "Vault",
            CommandHelp: PingModule.CommandHelp);

        yield return new ModuleRegistration(
            pingMetadata,
            () => new PingModule(pingMetadata));

        var physicsSource = ModuleSourceCatalog.GetRequired(sources, "high-fps-physics");
        var physicsMetadata = new ModuleMetadata(
            Id: "high-fps-physics",
            DisplayName: physicsSource.FeatureName,
            Description: "Runs the game's movement physics at a configurable refresh rate so it behaves correctly at high frame rates.",
            Source: physicsSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "physics",
            Category: "Vault",
            CommandHelp: PhysicsModule.CommandHelp);

        yield return new ModuleRegistration(
            physicsMetadata,
            () => new PhysicsModule(physicsMetadata));

        var contextMenuSource = ModuleSourceCatalog.GetRequired(sources, "enhanced-context-menu");
        var contextMenuMetadata = new ModuleMetadata(
            Id: "enhanced-context-menu",
            DisplayName: contextMenuSource.FeatureName,
            Description: "Moves plugin context menu entries into a side panel beside the game menu, with per-entry visibility and appearance settings.",
            Source: contextMenuSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "contextmenu",
            Category: "Vault",
            CommandHelp: EnhancedContextMenuModule.CommandHelp);

        yield return new ModuleRegistration(
            contextMenuMetadata,
            () => new EnhancedContextMenuModule(contextMenuMetadata));

        var dropboxSource = ModuleSourceCatalog.GetRequired(sources, "dropbox-trade");
        var dropboxMetadata = new ModuleMetadata(
            Id: "dropbox-trade",
            DisplayName: dropboxSource.FeatureName,
            Description: "Dropbox's trade helpers: automatic trade accept, an item trade queue with gil support and a reusable player trade queue.",
            Source: dropboxSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "dropbox",
            Category: "Vault",
            CommandHelp: DropboxModule.CommandHelp);

        yield return new ModuleRegistration(
            dropboxMetadata,
            () => new DropboxModule(dropboxMetadata));

        var loadingScreensSource = ModuleSourceCatalog.GetRequired(sources, "custom-loading-screens");
        var loadingScreensMetadata = new ModuleMetadata(
            Id: "custom-loading-screens",
            DisplayName: loadingScreensSource.FeatureName,
            Description: "Replaces the game's loading screen artwork with random images from your own image list.",
            Source: loadingScreensSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "loadingscreens",
            Category: "Vault",
            CommandHelp: CustomLoadingScreensModule.CommandHelp);

        yield return new ModuleRegistration(
            loadingScreensMetadata,
            () => new CustomLoadingScreensModule(loadingScreensMetadata));

        var bdthSource = ModuleSourceCatalog.GetRequired(sources, "bdth-housing");
        var bdthMetadata = new ModuleMetadata(
            Id: "bdth-housing",
            DisplayName: bdthSource.FeatureName,
            Description: "Burning Down the House housing tools with precise position and rotation controls, a movement gizmo, a furnishing list and Place Anywhere.",
            Source: bdthSource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "bdth",
            Category: "Vault",
            CommandHelp: BdthModule.CommandHelp);

        yield return new ModuleRegistration(
            bdthMetadata,
            () => new BdthModule(bdthMetadata));

        var cammySource = ModuleSourceCatalog.GetRequired(sources, "cammy-camera");
        var cammyMetadata = new ModuleMetadata(
            Id: "cammy-camera",
            DisplayName: cammySource.FeatureName,
            Description: "Cammy's complete camera toolkit, including presets, spectating, camera collision control and the full Free Cam mode.",
            Source: cammySource.ToModuleSource(),
            DefaultEnabled: false,
            CommandName: "cammy",
            Category: "Vault",
            CommandHelp: CammyModule.CommandHelp);

        yield return new ModuleRegistration(
            cammyMetadata,
            () => new CammyModule(cammyMetadata));

        var diagnosticsSource = ModuleSourceCatalog.GetRequired(sources, "vault-diagnostics");
        var diagnosticsMetadata = new ModuleMetadata(
            Id: "vault-diagnostics",
            DisplayName: diagnosticsSource.FeatureName,
            Description: "A first-party diagnostic module that verifies independent module settings, restarts and error isolation.",
            Source: diagnosticsSource.ToModuleSource(),
            DefaultEnabled: false,
            Category: "Vault");

        yield return new ModuleRegistration(
            diagnosticsMetadata,
            () => new VaultDiagnosticsModule(diagnosticsMetadata));

        var thirdPartyPluginsSource = ModuleSourceCatalog.GetRequired(sources, "third-party-plugins");
        var thirdPartyPluginsMetadata = new ModuleMetadata(
            Id: "third-party-plugins",
            DisplayName: thirdPartyPluginsSource.FeatureName,
            Description: "A first-party read-only module that lists installed third-party plugins in an installer-like table.",
            Source: thirdPartyPluginsSource.ToModuleSource(),
            DefaultEnabled: false,
            Category: "Vault");

        yield return new ModuleRegistration(
            thirdPartyPluginsMetadata,
            () => new ThirdPartyPluginsModule(thirdPartyPluginsMetadata));
    }
}
