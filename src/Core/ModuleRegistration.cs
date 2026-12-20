namespace AzusSecretVault.Core;

/// <summary>
/// Registration data for a module. The factory creates a fresh instance for every start so a
/// module is never initialized or disposed twice on the same object.
/// </summary>
public sealed record ModuleRegistration(
    ModuleMetadata Metadata,
    Func<IVaultModule> Factory);
