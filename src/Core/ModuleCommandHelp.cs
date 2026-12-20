namespace AzusSecretVault.Core;

/// <summary>One command line shown in the vault's collapsible command overview.</summary>
/// <param name="Command">The command syntax, including the leading slash.</param>
/// <param name="Description">A short explanation of what the command does.</param>
public sealed record ModuleCommandHelp(string Command, string Description);
