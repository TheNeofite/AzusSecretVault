namespace AzusSecretVault.Core;

/// <summary>
/// Optional command support for a module hosted below the vault's <c>/azu</c> command.
/// </summary>
public interface IModuleCommandHandler
{
    /// <summary>Executes a module command with the arguments following its name.</summary>
    void ExecuteCommand(string arguments);
}
