namespace AzusSecretVault.Core;

/// <summary>Host services used by the module manager.</summary>
public interface IModuleManagerHost
{
    void LogDebug(string message);
    void LogError(Exception exception, string message);
    void SaveConfiguration();
}
