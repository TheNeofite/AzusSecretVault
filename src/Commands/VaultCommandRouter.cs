using AzusSecretVault.Core;
using System;
using System.Linq;

namespace AzusSecretVault.Commands;

/// <summary>Routes the vault's <c>/azu</c> command to host and module operations.</summary>
internal sealed class VaultCommandRouter
{
    private readonly ModuleManager _moduleManager;
    private readonly Action _openSettings;
    private readonly Action _showModules;
    private readonly Action<string> _showModule;
    private readonly Action<string> _print;
    private readonly Action<string> _printError;

    public VaultCommandRouter(
        ModuleManager moduleManager,
        Action openSettings,
        Action showModules,
        Action<string> showModule,
        Action<string> print,
        Action<string> printError)
    {
        ArgumentNullException.ThrowIfNull(moduleManager);
        ArgumentNullException.ThrowIfNull(openSettings);
        ArgumentNullException.ThrowIfNull(showModules);
        ArgumentNullException.ThrowIfNull(showModule);
        ArgumentNullException.ThrowIfNull(print);
        ArgumentNullException.ThrowIfNull(printError);

        _moduleManager = moduleManager;
        _openSettings = openSettings;
        _showModules = showModules;
        _showModule = showModule;
        _print = print;
        _printError = printError;
    }

    public void Execute(string arguments)
    {
        var input = arguments?.Trim() ?? string.Empty;
        if (input.Length == 0)
        {
            _openSettings();
            return;
        }

        var separator = input.IndexOf(' ', StringComparison.Ordinal);
        var command = separator < 0 ? input : input[..separator];
        var remainder = separator < 0 ? string.Empty : input[(separator + 1)..].Trim();

        switch (command.ToUpperInvariant())
        {
            case "CONFIG":
            case "SETTINGS":
                _openSettings();
                return;
            case "MODULES":
                _showModules();
                return;
            case "ENABLE":
                SetModuleEnabled(remainder, true);
                return;
            case "DISABLE":
                SetModuleEnabled(remainder, false);
                return;
            case "RESTART":
                RestartModule(remainder);
                return;
            case "HELP":
            case "?":
                PrintHelp();
                return;
            case "SIT":
            case "DOZE":
                // These are direct aliases for the XA Slave options; /sit itself stays untouched.
                ExecuteModuleCommand("xa", $"{command} {remainder}".Trim());
                return;
        }

        ExecuteModuleCommand(command, remainder);
    }

    private void SetModuleEnabled(string moduleId, bool enabled)
    {
        if (!TryGetRuntime(moduleId, out var runtime))
            return;

        _moduleManager.SetModuleEnabled(runtime.Metadata.Id, enabled);
        if (runtime.State == ModuleRunState.Error)
        {
            _printError(
                $"Module '{runtime.Metadata.DisplayName}' could not be {(enabled ? "enabled" : "disabled")}. " +
                (runtime.LastError ?? "See the Dalamud log for details."));
            return;
        }

        _print(enabled
            ? $"Module '{runtime.Metadata.DisplayName}' enabled and started."
            : $"Module '{runtime.Metadata.DisplayName}' disabled and stopped.");
    }

    private void RestartModule(string moduleId)
    {
        if (!TryGetRuntime(moduleId, out var runtime))
            return;

        _moduleManager.RestartModule(runtime.Metadata.Id);
        if (runtime.State == ModuleRunState.Error)
        {
            _printError(
                $"Module '{runtime.Metadata.DisplayName}' could not be restarted. " +
                (runtime.LastError ?? "See the Dalamud log for details."));
            return;
        }

        if (runtime.IsActive)
        {
            _print($"Module '{runtime.Metadata.DisplayName}' restarted.");
            return;
        }

        _print(
            $"Module '{runtime.Metadata.DisplayName}' was not restarted because it is not enabled.");
    }

    private void ExecuteModuleCommand(string commandName, string arguments)
    {
        var runtime = _moduleManager.Modules.FirstOrDefault(candidate =>
            string.Equals(candidate.Metadata.CommandName, commandName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidate.Metadata.Id, commandName, StringComparison.OrdinalIgnoreCase));

        if (runtime is null)
        {
            _printError($"Unknown command '{commandName}'. Use /azu help for the available commands.");
            return;
        }

        if (arguments.Length == 0)
        {
            if (runtime.IsActive && runtime.Module is IModuleOpenHandler)
            {
                if (!_moduleManager.ExecuteModuleOpen(runtime))
                {
                    _printError(
                        $"Module '{runtime.Metadata.DisplayName}' could not be opened. " +
                        (runtime.LastError ?? "See the Dalamud log for details."));
                }

                return;
            }

            _showModule(runtime.Metadata.Id);
            if (!runtime.IsActive)
                _printError($"Module '{runtime.Metadata.DisplayName}' is not active. Enable it in the vault first.");
            return;
        }

        if (!runtime.IsActive || runtime.Module is not IModuleCommandHandler)
        {
            _printError($"Module '{runtime.Metadata.DisplayName}' is not active. Enable it in the vault first.");
            return;
        }

        if (!_moduleManager.ExecuteModuleCommand(runtime, arguments))
        {
            _printError(
                $"Module '{runtime.Metadata.DisplayName}' command failed. " +
                (runtime.LastError ?? "See the Dalamud log for details."));
        }
    }

    private bool TryGetRuntime(string moduleId, out ModuleRuntime runtime)
    {
        runtime = null!;
        if (string.IsNullOrWhiteSpace(moduleId))
        {
            _printError("A module id is required.");
            return false;
        }

        var match = _moduleManager.Modules.FirstOrDefault(candidate =>
            string.Equals(candidate.Metadata.Id, moduleId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidate.Metadata.CommandName, moduleId, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            _printError($"Unknown module '{moduleId}'.");
            return false;
        }

        runtime = match;
        return true;
    }

    private void PrintHelp()
    {
        _print("Azu's Secret Vault commands:");
        _print("/azu - Open the vault settings");
        _print("/azu modules - Open the module page");
        _print("/azu enable <module> - Enable a module");
        _print("/azu disable <module> - Disable a module");
        _print("/azu restart <module> - Restart a module");

        foreach (var runtime in _moduleManager.Modules)
        {
            if (string.IsNullOrWhiteSpace(runtime.Metadata.CommandName))
                continue;

            _print($"/azu {runtime.Metadata.CommandName} - {runtime.Metadata.DisplayName} commands");
        }
    }
}
