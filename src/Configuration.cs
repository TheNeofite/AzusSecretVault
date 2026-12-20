using Dalamud.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.ObjectModel;
using System.Numerics;
using System.Runtime.Serialization;
using AzusSecretVault.Core;

namespace AzusSecretVault;

/// <summary>Persistent settings for the vault and all of its modules.</summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public bool LightMode { get; set; }

    public Vector4 AccentColor { get; set; } = new(76f / 255f, 154f / 255f, 1f, 1f);

    public bool LogDebug { get; set; }

    /// <summary>
    /// Per-module state. The settings object is intentionally untyped so a new module can be
    /// added without changing the central configuration schema.
    /// </summary>
    [JsonProperty]
    public Dictionary<string, ModuleConfiguration> Modules { get; private set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The user-defined module display order. Missing ids fall back to the registration order,
    /// so a removed or newly added module never disappears from the list.
    /// </summary>
    [JsonProperty]
    public Collection<string> ModuleOrder { get; private set; } = [];

    [OnDeserialized]
    private void OnDeserialized(StreamingContext _)
    {
        Normalize();
    }

    /// <summary>Returns the state of a module, creating its default entry when necessary.</summary>
    public ModuleConfiguration GetOrCreateModule(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        if (Modules is null)
            Modules = new Dictionary<string, ModuleConfiguration>(StringComparer.Ordinal);

        if (!Modules.TryGetValue(moduleId, out var module) || module is null)
        {
            module = new ModuleConfiguration();
            Modules[moduleId] = module;
        }

        module.EnsureSettings();
        return module;
    }

    /// <summary>Repairs values that can become invalid through hand-edited or old JSON.</summary>
    public void Normalize()
    {
        Modules ??= new Dictionary<string, ModuleConfiguration>(StringComparer.Ordinal);
        ModuleOrder = ModuleOrdering.Normalize(ModuleOrder);

        var normalized = new Dictionary<string, ModuleConfiguration>(StringComparer.Ordinal);
        foreach (var (id, module) in Modules)
        {
            if (string.IsNullOrWhiteSpace(id) || module is null)
                continue;

            module.EnsureSettings();
            normalized[id] = module;
        }

        Modules = normalized;
    }

    /// <summary>Applies defaults after loading an older configuration.</summary>
    public void Migrate()
    {
        // The first public format already contains all current defaults. Existing values are
        // deliberately not reset: a disabled vault or an enabled debug log must stay unchanged
        // after a reload.
        Normalize();
        Version = CurrentVersion;
    }

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}

/// <summary>The persisted state of one module.</summary>
[Serializable]
public sealed class ModuleConfiguration
{
    /// <summary>Whether the user wants this module enabled.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Whether a previous cleanup failed. This is separate from <see cref="Enabled"/> so the
    /// user's preference is retained while an unsafe automatic restart is prevented.
    /// </summary>
    public bool CleanupBlocked { get; set; }

    /// <summary>
    /// The highest one-time settings migration completed for this module. The version is kept
    /// outside <see cref="Settings"/> so imported, upstream-compatible module data stays clean.
    /// </summary>
    public int SettingsMigrationVersion { get; set; }

    /// <summary>Module-specific settings. Each module owns the keys inside this object.</summary>
    [JsonProperty]
    public JObject Settings { get; private set; } = new();

    /// <summary>
    /// Optional lifecycle recovery data that must survive a plugin reload without becoming part
    /// of the module's user-facing settings object.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public JObject? RecoveryState { get; private set; }

    /// <summary>Repairs a missing settings object from hand-edited or old JSON.</summary>
    public void EnsureSettings() => Settings ??= new JObject();

    /// <summary>Returns this module's recovery state, creating it when necessary.</summary>
    public JObject EnsureRecoveryState()
    {
        RecoveryState ??= new JObject();
        return RecoveryState;
    }

    /// <summary>Clears this module's recovery state after the recovery completed successfully.</summary>
    public void ClearRecoveryState() => RecoveryState = null;
}
