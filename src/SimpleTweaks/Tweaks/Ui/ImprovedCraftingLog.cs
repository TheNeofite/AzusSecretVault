using AzusSecretVault.Core;
using Dalamud.Game;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Command;
using Dalamud.Hooking;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>
/// Turns the Synthesize button of the crafting log into a job switch or a stop button so the
/// log no longer has to be closed while crafting. Port of the upstream ImprovedCraftingLog
/// tweak, which still uses its old StopCraftingButton key in imported configurations.
/// </summary>
internal sealed unsafe class ImprovedCraftingLog : SimpleTweak
{
    private readonly Stopwatch _removeFrameworkUpdateEventStopwatch = new();
    private bool _standingUp;
    private delegate*<RecipeNote*, void*> _passThroughFunction;
    private Hook<CancelCraftingDelegate>? _cancelCraftingHook;
    private Hook<AtkUnitBase.Delegates.ReceiveEvent>? _receiveEventHook;
    private IDisposable? _commandRegistration;

    public ImprovedCraftingLog(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => SimpleTweaksSettingsImporter.ImprovedCraftingLogKey;

    public override string Name => "Improved Crafting Log";

    public override string Description =>
        "Modifies the Synthesize button in the Crafting Log to switch job or stand up from the crafting position, allowing you to stop crafting without closing the crafting log.";

    protected override void OnEnable()
    {
        if (!Context.SigScanner.TryScanText("E8 ?? ?? ?? ?? 48 8D 8F ?? ?? ?? ?? E8 ?? ?? ?? ?? 33 F6 48 89 B7", out var passThroughAddress))
        {
            Context.PluginLog.Warning($"{Id}: the crafting passthrough function was not found in this game version.");
            return;
        }

        _passThroughFunction = (delegate*<RecipeNote*, void*>)passThroughAddress;

        _cancelCraftingHook = AddHook<CancelCraftingDelegate>(
            "E8 ?? ?? ?? ?? 48 8B 4B 10 33 FF C6 83",
            CancelCraftingDetour);

        _receiveEventHook = AddHook<AtkUnitBase.Delegates.ReceiveEvent>(
            "40 55 53 56 57 41 56 48 8D 6C 24 ?? 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45 0F 48 8B 75 7F 49 8B D9 0F B7 C2 41 8B F8",
            ReceiveEventDetour);

        _commandRegistration = Context.TryRegisterCommand(
            "/stopcrafting",
            new CommandInfo((_, _) => StopCrafting())
            {
                HelpMessage = "Stops crafting without closing the crafting log.",
                ShowInHelp = true,
            });

        OnFramework(OnFrameworkUpdate);

        // The original refreshes the button label on every requested update of the log, so the
        // text follows recipe/job changes instead of staying stale until a toggle.
        OnAddon(AddonEvent.PostRequestedUpdate, "RecipeNote", (_, args) =>
        {
            if (args.Addon.Address == nint.Zero)
                return;

            CraftingLogUpdated((AddonRecipeNote*)args.Addon.Address);
        });

        ForceUpdate();
    }

    protected override void OnDisable()
    {
        _commandRegistration?.Dispose();
        _commandRegistration = null;
        _standingUp = false;

        var addon = (AddonRecipeNote*)GetAddon("RecipeNote");
        if (addon is not null && addon->SynthesizeButton is not null && addon->SynthesizeButton->ButtonTextNode is not null)
        {
            var text = Context.DataManager.GetExcelSheet<Addon>().GetRow(1404).Text.ExtractText();
            addon->SynthesizeButton->ButtonTextNode->NodeText.SetString(text);
        }
    }

    private void StopCrafting()
    {
        var localPlayerObject = Context.ObjectTable.LocalPlayer;
        if (localPlayerObject is not null && !_standingUp)
        {
            var localPlayer = (Character*)localPlayerObject.Address;
            var addon = GetAddon("RecipeNote");
            if (addon is not null)
            {
                GetCraftReadyState(out var selectedRecipeId);
                if (selectedRecipeId > 0 && localPlayer->Mode == CharacterModes.Crafting)
                {
                    ReopenCraftingLog();
                    return;
                }
            }
        }

        NotifyError("You can't use that command right now.");
    }

    private void* CancelCraftingDetour(RecipeNote* recipeNote)
    {
        if (_standingUp)
            return _passThroughFunction(recipeNote);

        return _cancelCraftingHook!.Original(recipeNote);
    }

    private void OnFrameworkUpdate()
    {
        ForceUpdateFramework();
    }

    private void ForceUpdateFramework()
    {
        if (!_standingUp)
            return;

        if (_removeFrameworkUpdateEventStopwatch.ElapsedMilliseconds > 5000)
        {
            _removeFrameworkUpdateEventStopwatch.Stop();
            _standingUp = false;
            return;
        }

        var localPlayerObject = Context.ObjectTable.LocalPlayer;
        if (localPlayerObject is null)
            return;

        var localPlayer = (Character*)localPlayerObject.Address;
        if (localPlayer->Mode != CharacterModes.Crafting)
            _standingUp = false;

        ForceUpdate();
    }

    private void ForceUpdate()
    {
        var addon = (AddonRecipeNote*)GetAddon("RecipeNote");
        if (addon is not null)
            CraftingLogUpdated(addon);
    }

    private byte? GetGearsetForClassJob(uint classJobId)
    {
        var gearsetModule = RaptureGearsetModule.Instance();
        if (gearsetModule is null)
            return null;

        for (var i = 0; i < 100; i++)
        {
            var gearset = gearsetModule->GetGearset(i);
            if (gearset is null
                || !gearset->Flags.HasFlag(RaptureGearsetModule.GearsetFlag.Exists)
                || gearset->Id != i
                || gearset->ClassJob != classJobId)
                continue;

            return gearset->Id;
        }

        return null;
    }

    private void ReceiveEventDetour(
        AtkUnitBase* unitBase,
        AtkEventType eventType,
        int eventParam,
        AtkEvent* atkEvent,
        AtkEventData* atkEventData)
    {
        try
        {
            if (eventType == AtkEventType.ButtonClick && eventParam == 14 && ClickSynthesisButtonDetour())
                return;
        }
#pragma warning disable CA1031 // Button handling must never block the original UI event.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "Simple Tweaks: improved crafting log failed.");
        }
#pragma warning restore CA1031

        _receiveEventHook!.Original(unitBase, eventType, eventParam, atkEvent, atkEventData);
    }

    private bool ClickSynthesisButtonDetour()
    {
        try
        {
            uint requiredClass = 0;
            var readyState = GetCraftReadyState(ref requiredClass, out _);
            switch (readyState)
            {
                case CraftReadyState.AlreadyCrafting:
                    if (Context.ObjectTable.LocalPlayer is not null && !_standingUp)
                        ReopenCraftingLog();
                    else
                        return true;
                    break;

                case CraftReadyState.WrongClass:
                    var gearset = GetGearsetForClassJob(requiredClass);
                    if (gearset is not null)
                    {
                        RaptureGearsetModule.Instance()->EquipGearset(gearset.Value);
                        return true;
                    }

                    var jobName = Context.DataManager.GetExcelSheet<ClassJob>().GetRow(requiredClass).Name.ExtractText();
                    NotifyError($"You have no saved gearset for {jobName}.");
                    return true;
            }
        }
#pragma warning disable CA1031 // Button handling must never block the original UI event.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "Simple Tweaks: improved crafting log failed.");
        }
#pragma warning restore CA1031

        return false;
    }

    private CraftReadyState GetCraftReadyState(out ushort selectedRecipeId)
    {
        uint requiredClass = 0;
        return GetCraftReadyState(ref requiredClass, out selectedRecipeId);
    }

    private CraftReadyState GetCraftReadyState(ref uint requiredClass, out ushort selectedRecipeId)
    {
        selectedRecipeId = 0;
        var localPlayer = Context.ObjectTable.LocalPlayer;
        if (localPlayer is null)
            return CraftReadyState.NotReady;

        var recipeNote = RecipeNote.Instance();
        if (recipeNote is null || recipeNote->RecipeList is null)
            return CraftReadyState.NotReady;

        var selectedRecipe = recipeNote->RecipeList->SelectedRecipe;
        if (selectedRecipe is null)
            return CraftReadyState.NotReady;

        selectedRecipeId = selectedRecipe->RecipeId;
        if (selectedRecipe->CraftType >= 8)
            return CraftReadyState.NotReady;

        requiredClass = recipeNote->Jobs[selectedRecipe->CraftType];
        if (localPlayer.ClassJob.RowId == requiredClass)
            return CraftReadyState.Ready;

        var character = (Character*)localPlayer.Address;
        return character->Mode == CharacterModes.Crafting ? CraftReadyState.AlreadyCrafting : CraftReadyState.WrongClass;
    }

    private void CraftingLogUpdated(AddonRecipeNote* addon)
    {
        var ready = GetCraftReadyState(out _);
        if (ready == CraftReadyState.NotReady)
            return;

        var addonSheet = Context.DataManager.GetExcelSheet<Addon>();
        var buttonTextNode = addon->SynthesizeButton->ButtonTextNode;
        switch (ready)
        {
            case CraftReadyState.Ready:
                buttonTextNode->NodeText.SetString(addonSheet.GetRow(1404).Text.ExtractText());
                break;
            case CraftReadyState.AlreadyCrafting:
                buttonTextNode->NodeText.SetString(addonSheet.GetRow(643).Text.ExtractText());
                break;
            case CraftReadyState.WrongClass:
                buttonTextNode->NodeText.SetString(GetWrongClassButtonText());
                break;
        }
    }

    private void ReopenCraftingLog()
    {
        var addon = (AtkUnitBase*)GetAddon("RecipeNote");
        var localPlayerObject = Context.ObjectTable.LocalPlayer;
        if (addon is null || localPlayerObject is null)
            return;

        var localPlayer = (Character*)localPlayerObject.Address;
        GetCraftReadyState(out var selectedRecipeId);
        if (selectedRecipeId <= 0 || localPlayer->Mode != CharacterModes.Crafting)
            return;

        var agent = AgentRecipeNote.Instance();
        addon->Hide(true, true, 0);
        agent->OpenRecipeByRecipeId(selectedRecipeId);

        _standingUp = true;
        _removeFrameworkUpdateEventStopwatch.Restart();
    }

    private static string GetWrongClassButtonText()
        => Plugin.ClientState.ClientLanguage switch
        {
            ClientLanguage.Japanese => "スイッチ・ジョブ",
            ClientLanguage.German => "Job wechseln",
            ClientLanguage.French => "Changer de Job",
            _ => "Switch Job",
        };

    private enum CraftReadyState
    {
        NotReady,
        Ready,
        WrongClass,
        AlreadyCrafting,
    }

    private delegate void* CancelCraftingDelegate(RecipeNote* recipeNote);
}
