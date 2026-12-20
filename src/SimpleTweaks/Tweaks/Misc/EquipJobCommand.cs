using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Adds <c>/equipjob</c> to switch to the best gearset of a class or job.</summary>
internal sealed unsafe class EquipJobCommand : SimpleTweak
{
    private const string CommandName = "/equipjob";
    private IDisposable? _commandRegistration;

    public EquipJobCommand(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "EquipJobCommand";

    public override string Name => "Equip Job Command";

    public override string Description => "Adds a command to switch to a class or job's gearset.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _commandRegistration = Context.TryRegisterCommand(
            CommandName,
            new CommandInfo((_, arguments) => OnCommand(arguments))
            {
                HelpMessage = "Switches to the highest item-level gearset for a job.",
                ShowInHelp = true,
            });
    }

    protected override void OnDisable()
    {
        _commandRegistration?.Dispose();
        _commandRegistration = null;
    }

    public override void DrawSettings()
    {
        var allowPriority = GetBool("AllowPriority");
        if (!ImGui.Checkbox("Allow priority list of jobs (abbreviations only)##equipJobPriority", ref allowPriority))
            return;

        SetValue("AllowPriority", allowPriority);
        SaveConfig();
    }

    private void OnCommand(string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            NotifyError(GetBool("AllowPriority")
                ? $"{CommandName} (priority list of job abbreviations...)"
                : $"{CommandName} (job abbreviation / name)");
            return;
        }

        if (GetBool("AllowPriority"))
        {
            foreach (var option in arguments.Split(' '))
            {
                switch (TrySwitchClassJob(option, abbreviationsOnly: true))
                {
                    case SwitchClassJobResult.Success:
                        return;
                    case SwitchClassJobResult.FailedToFindGearset:
                        continue;
                    case SwitchClassJobResult.FailedToFindClassJob:
                        NotifyError($"Bad job/class abbreviation: \"{option}\"");
                        continue;
                    case SwitchClassJobResult.InternalError:
                        NotifyError("An error occurred.");
                        return;
                }
            }

            return;
        }

        switch (TrySwitchClassJob(arguments, abbreviationsOnly: false))
        {
            case SwitchClassJobResult.Success:
                break;
            case SwitchClassJobResult.FailedToFindGearset:
                NotifyError("No suitable gearset found");
                break;
            case SwitchClassJobResult.FailedToFindClassJob:
                NotifyError($"Unable to find job {arguments}");
                break;
            case SwitchClassJobResult.InternalError:
                NotifyError("An error occurred.");
                break;
        }
    }

    private SwitchClassJobResult TrySwitchClassJob(string argument, bool abbreviationsOnly)
    {
        var sheet = Context.DataManager.GetExcelSheet<ClassJob>();
        var id = (uint)0;
        foreach (var row in sheet)
        {
            var abbreviation = row.Abbreviation.ExtractText();
            var matches = abbreviation.Equals(argument, StringComparison.OrdinalIgnoreCase);
            if (!matches && !abbreviationsOnly)
                matches = row.Name.ExtractText().Equals(argument, StringComparison.OrdinalIgnoreCase);

            if (!matches)
                continue;

            id = row.RowId;
            break;
        }

        return id == 0 ? SwitchClassJobResult.FailedToFindClassJob : SwitchClassJobId(id);
    }

    private static SwitchClassJobResult SwitchClassJobId(uint classJobId)
    {
        var gearsetModule = RaptureGearsetModule.Instance();
        if (gearsetModule is null)
            return SwitchClassJobResult.InternalError;

        var bestGearset = Enumerable.Range(0, 100)
            .Where(index => gearsetModule->IsValidGearset(index))
            .Select(index =>
            {
                var gearset = gearsetModule->GetGearset(index);
                return (Id: gearset->Id, ClassJob: gearset->ClassJob, ItemLevel: gearset->ItemLevel);
            })
            .Where(entry => entry.ClassJob == classJobId)
            .OrderByDescending(entry => entry.ItemLevel)
            .FirstOrDefault();

        if (bestGearset.ClassJob == 0)
            return SwitchClassJobResult.FailedToFindGearset;

        gearsetModule->EquipGearset(bestGearset.Id);
        Plugin.ChatGui.Print($"[{Plugin.DisplayName}] Equipping gearset #{bestGearset.Id + 1}");
        return SwitchClassJobResult.Success;
    }

    private enum SwitchClassJobResult
    {
        Success,
        FailedToFindGearset,
        FailedToFindClassJob,
        InternalError,
    }
}
