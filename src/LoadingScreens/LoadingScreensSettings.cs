using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.LoadingScreens;

/// <summary>The Custom Loading Screens configuration stored in the module's isolated JObject.</summary>
internal sealed class LoadingScreensSettings
{
    public List<string> ImagePaths { get; set; } = [];

    public static LoadingScreensSettings Load(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var settings = new LoadingScreensSettings();
        if (source[nameof(ImagePaths)] is JArray paths)
        {
            foreach (var token in paths)
            {
                if (token.Type != JTokenType.String)
                    continue;

                var path = token.Value<string>();
                if (!string.IsNullOrWhiteSpace(path))
                    settings.ImagePaths.Add(path);
            }
        }

        settings.Normalize();
        return settings;
    }

    public void SaveTo(JObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        Normalize();
        target[nameof(ImagePaths)] = new JArray(ImagePaths);
    }

    /// <summary>
    /// Adds an image path at the top of the list, so the newest image is shown first.
    /// </summary>
    /// <returns>False when the path is empty or already configured.</returns>
    public bool AddImage(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        Normalize();
        if (ImagePaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            return false;

        ImagePaths.Insert(0, path);
        return true;
    }

    /// <summary>Removes empty and duplicate paths while preserving their configured order.</summary>
    public void Normalize()
    {
        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in ImagePaths ?? [])
        {
            if (string.IsNullOrWhiteSpace(path) || !seen.Add(path))
                continue;

            normalized.Add(path);
        }

        ImagePaths = normalized;
    }
}
