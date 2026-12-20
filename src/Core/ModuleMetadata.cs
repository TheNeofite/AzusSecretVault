using System.Collections.Generic;

namespace AzusSecretVault.Core;

/// <summary>Stable, user-facing information about a module.</summary>
/// <param name="Id">A stable kebab-case id. It is the configuration key and must not change.</param>
/// <param name="DisplayName">The name shown in the interface.</param>
/// <param name="Description">A short explanation of what the module does.</param>
/// <param name="Source">The upstream source from which the feature was adapted.</param>
/// <param name="DefaultEnabled">Whether the module is enabled for a fresh configuration.</param>
/// <param name="CommandName">The optional command name used below <c>/azu</c>.</param>
/// <param name="Category">The user-facing category this module is grouped under in the interface.</param>
/// <param name="CommandHelp">Optional detailed command lines shown in the command overview.</param>
public sealed record ModuleMetadata(
    string Id,
    string DisplayName,
    string Description,
    ModuleSource Source,
    bool DefaultEnabled = false,
    string? CommandName = null,
    string Category = "Vault",
    IReadOnlyList<ModuleCommandHelp>? CommandHelp = null);

/// <summary>
/// The provenance of a module. These values are shown in the interface and are mandatory for
/// imported features, so an upstream update can be reviewed and attributed correctly.
/// </summary>
public sealed record ModuleSource(
    string PluginName,
    string OriginalAuthor,
    Uri? RepositoryUrl,
    string ReviewedVersion,
    string? ReviewedCommit = null,
    string? Notes = null,
    bool IsFirstParty = false)
{
    public string DisplayPlugin => $"{PluginName} ({OriginalAuthor})";
}
