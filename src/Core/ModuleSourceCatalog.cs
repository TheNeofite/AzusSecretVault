using Newtonsoft.Json;
using System.Reflection;
using System.Text.RegularExpressions;

namespace AzusSecretVault.Core;

/// <summary>Loads the structured provenance record used by both the plugin and the build tools.</summary>
internal static class ModuleSourceCatalog
{
    private const string ResourceName = "AzusSecretVault.module-sources.json";
    private static readonly Regex ModuleIdPattern = new(
        "^[a-z0-9]+(?:-[a-z0-9]+)*$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    public static IReadOnlyList<ModuleSourceEntry> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded source catalog '{ResourceName}' was not found.");
        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();

        var entries = JsonConvert.DeserializeObject<List<ModuleSourceEntry>>(json)
            ?? throw new InvalidOperationException("The embedded source catalog is invalid.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!ids.Add(entry.Id))
                throw new InvalidOperationException($"Duplicate module source id '{entry.Id}'.");
            if (string.IsNullOrWhiteSpace(entry.Id) || !ModuleIdPattern.IsMatch(entry.Id))
                throw new InvalidOperationException($"Module source id '{entry.Id}' is invalid.");
            if (string.IsNullOrWhiteSpace(entry.FeatureName)
                || string.IsNullOrWhiteSpace(entry.PluginName)
                || string.IsNullOrWhiteSpace(entry.OriginalAuthor)
                || string.IsNullOrWhiteSpace(entry.ReviewedVersion)
                || string.IsNullOrWhiteSpace(entry.ReviewedCommit))
            {
                throw new InvalidOperationException($"Module source entry '{entry.Id}' is incomplete.");
            }

            if (!entry.IsFirstParty)
            {
                if (string.IsNullOrWhiteSpace(entry.RepositoryUrl)
                    || !Uri.TryCreate(entry.RepositoryUrl, UriKind.Absolute, out var repository)
                    || !string.Equals(repository.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Imported module source '{entry.Id}' must provide an absolute HTTPS repository URL.");
                }
            }
        }

        return entries;
    }

    public static ModuleSourceEntry GetRequired(IReadOnlyList<ModuleSourceEntry> entries, string id)
        => entries.FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"No source metadata exists for module '{id}'.");
}

/// <summary>The serializable source record from module-sources.json.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Performance",
    "CA1812",
    Justification = "The type is instantiated by Json.NET through reflection.")]
internal sealed class ModuleSourceEntry
{
    public string Id { get; set; } = string.Empty;
    public string FeatureName { get; set; } = string.Empty;
    public string PluginName { get; set; } = string.Empty;
    public string OriginalAuthor { get; set; } = string.Empty;
    public string? RepositoryUrl { get; set; }
    public string ReviewedVersion { get; set; } = string.Empty;
    public string? ReviewedCommit { get; set; }
    public string? Notes { get; set; }
    public bool IsFirstParty { get; set; }

    public ModuleSource ToModuleSource()
        => new(
            PluginName,
            OriginalAuthor,
            string.IsNullOrWhiteSpace(RepositoryUrl) ? null : new Uri(RepositoryUrl),
            ReviewedVersion,
            ReviewedCommit,
            Notes,
            IsFirstParty);
}
