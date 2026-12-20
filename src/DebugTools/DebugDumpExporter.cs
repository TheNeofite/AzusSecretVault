// Adapted from DalamudDebugTools (Neofite), https://github.com/Neofite/DalamudDebugTools.
// Reviewed local source snapshot: 2026-12-17, assembly version 1.0.0.0.
// The export directory is supplied by the caller so dumps live in the vault's own
// configuration folder instead of another plugin's development folder.
using Dalamud.Plugin.Services;
using System;
using System.Globalization;
using System.IO;

namespace AzusSecretVault.DebugTools;

/// <summary>Writes debug dumps as timestamped JSON files.</summary>
public sealed class DebugDumpExporter
{
    private readonly IPluginLog _log;
    private readonly string _exportDir;

    public DebugDumpExporter(IPluginLog log, string exportDir)
    {
        _log = log;
        _exportDir = exportDir;
        Directory.CreateDirectory(_exportDir);
    }

    public string Save(string json, string prefix = "Dump")
    {
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        var filename = $"{prefix}_{timestamp}.json";
        var filepath = Path.Combine(_exportDir, filename);

        File.WriteAllText(filepath, json);
        _log.Information($"Saved debug dump to {filepath}");
        return filepath;
    }

    public string ExportDirectory => _exportDir;
}
