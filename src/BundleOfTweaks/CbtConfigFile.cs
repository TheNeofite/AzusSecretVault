using AzusSecretVault.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Reads the parts of the original Bundle of Tweaks configuration (<c>ezAutomaton.yaml</c>)
/// that the Vault imports. The upstream file is YAML with anchors; only the enabled tweak list
/// and the flat scalar/list values of individual tweak sections are read, which is all the
/// ported options use. Unknown or nested structures are ignored.
/// </summary>
internal sealed class CbtConfigFile
{
    private readonly Dictionary<string, List<string>> _sections = new(StringComparer.Ordinal);

    private CbtConfigFile(IReadOnlyCollection<string> enabledTweaks)
    {
        EnabledTweaks = new HashSet<string>(enabledTweaks, StringComparer.Ordinal);
    }

    public IReadOnlySet<string> EnabledTweaks { get; }

    /// <summary>All raw lines of one top-level tweak section, without the section header.</summary>
    public IReadOnlyList<string> GetSection(string tweakName)
        => _sections.TryGetValue(tweakName, out var lines) ? lines : [];

    /// <summary>Loads the original configuration next to the vault's own configuration directory.</summary>
    public static CbtConfigFile? TryLoad(ModuleContext context, out string path)
    {
        ArgumentNullException.ThrowIfNull(context);

        path = string.Empty;
        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
            return null;

        path = Path.Combine(configDirectory, "Automaton", "ezAutomaton.yaml");
        return File.Exists(path) ? Parse(File.ReadAllLines(path)) : null;
    }

    internal static CbtConfigFile Parse(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var enabled = new List<string>();
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string>? currentSection = null;
        var inEnabled = false;
        var inTweaks = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Length == 0)
                continue;

            if (line.StartsWith("EnabledTweaks:", StringComparison.Ordinal))
            {
                inEnabled = true;
                continue;
            }

            if (inEnabled)
            {
                if (line.StartsWith("- ", StringComparison.Ordinal))
                {
                    var value = line[2..].Trim();
                    if (value.Length > 0 && !value.StartsWith('&') && !value.StartsWith('*'))
                        enabled.Add(value);
                    continue;
                }

                inEnabled = false;
            }

            if (!line.StartsWith(' '))
            {
                var colon = line.IndexOf(':', StringComparison.Ordinal);
                if (colon <= 0)
                {
                    currentSection = null;
                    continue;
                }

                var name = line[..colon];
                inTweaks = name == "Tweaks";
                currentSection = null;
                continue;
            }

            if (!inTweaks)
                continue;

            // "  FateToolKit:" starts one tweak section; everything deeper belongs to it.
            if (line.Length > 2 && line[0] == ' ' && line[1] == ' ' && line[2] != ' ' && line.TrimEnd().EndsWith(':'))
            {
                var name = line.Trim();
                currentSection = [];
                sections[name[..^1]] = currentSection;
                continue;
            }

            currentSection?.Add(line);
        }

        var result = new CbtConfigFile(enabled);
        foreach (var (name, sectionLines) in sections)
            result._sections[name] = sectionLines;
        return result;
    }

    /// <summary>
    /// Reads the flat <c>key: value</c> entries of a section. The upstream serializer writes
    /// every entry twice; the first occurrence wins.
    /// </summary>
    public IReadOnlyDictionary<string, string> GetScalars(string tweakName)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in GetSection(tweakName))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("- ", StringComparison.Ordinal))
                continue;

            var separator = trimmed.IndexOf(": ", StringComparison.Ordinal);
            if (separator <= 0)
                continue;

            var key = trimmed[..separator].Trim();
            var value = trimmed[(separator + 2)..].Trim();
            if (key.Length == 0 || value.Length == 0 || value.StartsWith('&') || value.StartsWith('*'))
                continue;

            result.TryAdd(key, value);
        }

        return result;
    }

    /// <summary>Reads a simple block list (<c>Key:</c> followed by indented <c>- value</c> lines).</summary>
    public IReadOnlyList<string> GetList(string tweakName, string key)
    {
        var values = new List<string>();
        var inList = false;
        foreach (var line in GetSection(tweakName))
        {
            var trimmed = line.Trim();
            if (!inList)
            {
                if (string.Equals(trimmed, key + ":", StringComparison.Ordinal))
                    inList = true;
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                var value = trimmed[2..].Trim();
                if (value.Length > 0)
                    values.Add(value);
                continue;
            }

            if (trimmed.Length == 0)
                continue;

            break;
        }

        return values;
    }

    public static bool ParseBool(string value, bool fallback)
        => bool.TryParse(value, out var parsed) ? parsed : fallback;

    public static int ParseInt(string value, int fallback)
        => int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;
}
