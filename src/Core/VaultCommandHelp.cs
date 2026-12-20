using System;
using System.Collections.Generic;

namespace AzusSecretVault.Core;

/// <summary>A titled group of commands, for example the host commands or one module's commands.</summary>
public sealed record CommandHelpGroup(string Title, IReadOnlyList<ModuleCommandHelp> Entries);

/// <summary>Collects the host commands and every registered module's command help.</summary>
public static class VaultCommandHelp
{
    public static IReadOnlyList<CommandHelpGroup> Collect(ModuleManager moduleManager)
    {
        ArgumentNullException.ThrowIfNull(moduleManager);

        var groups = new List<CommandHelpGroup>
        {
            new("Vault", HostCommands),
        };

        foreach (var runtime in moduleManager.Modules)
        {
            var entries = GetModuleCommands(runtime.Metadata);
            if (entries.Count > 0)
                groups.Add(new CommandHelpGroup(runtime.Metadata.DisplayName, entries));
        }

        return groups;
    }

    public static IReadOnlyList<ModuleCommandHelp> GetModuleCommands(ModuleMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        if (metadata.CommandHelp is { Count: > 0 } configured)
            return configured;

        if (string.IsNullOrWhiteSpace(metadata.CommandName))
            return [];

        return
        [
            new ModuleCommandHelp(
                $"/azu {metadata.CommandName}",
                $"Open the {metadata.DisplayName} module."),
        ];
    }

    private static readonly ModuleCommandHelp[] HostCommands =
    [
        new("/azu", "Open the vault settings."),
        new("/azu config", "Open the vault settings."),
        new("/azu settings", "Open the vault settings."),
        new("/azu modules", "Open the module page."),
        new("/azu enable <module>", "Enable a module by module id or command name."),
        new("/azu disable <module>", "Disable a module by module id or command name."),
        new("/azu restart <module>", "Restart a module with a fresh instance."),
        new("/azu help", "List the available commands."),
        new("/azusvault, /azv, /vault", "Toggle the vault settings window."),
    ];
}
