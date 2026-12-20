namespace AzusSecretVault.Core;

/// <summary>
/// Optional behavior for a module whose command without arguments toggles its own controls
/// window instead of opening the module card in the vault.
/// </summary>
public interface IModuleOpenHandler
{
    /// <summary>Shows or hides the module's own controls.</summary>
    void Open();
}
