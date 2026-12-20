namespace AzusSecretVault.Core;

/// <summary>
/// A single independently switchable feature hosted by the vault.
/// </summary>
public interface IVaultModule : IDisposable
{
    /// <summary>Stable identity and provenance of this module.</summary>
    ModuleMetadata Metadata { get; }

    /// <summary>
    /// Starts the module. The manager calls this when the module is enabled.
    /// </summary>
    /// <remarks>
    /// Implementations must tolerate a partially completed initialization: the manager may call
    /// <see cref="Dispose"/> after an exception in this method.
    /// </remarks>
    void Initialize(ModuleContext context);

    /// <summary>
    /// Draws module-specific settings inside the module card. The manager only calls this
    /// while the module is active.
    /// </summary>
    /// <remarks>
    /// Every ImGui scope must be balanced in a finally block. The manager contains ordinary
    /// exceptions, but it cannot repair an ImGui stack that a module left unbalanced.
    /// </remarks>
    void DrawSettings();
}
