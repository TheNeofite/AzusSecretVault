using AzusSecretVault.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Memory;
using Dalamud.Plugin.Ipc;
using Dalamud.Utility;
using Dalamud.Plugin.Ipc.Exceptions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace AzusSecretVault.Viwi.Workshoppa;

internal sealed unsafe partial class WorkshoppaCraftTweak
{
    private const string ExternalOwner = "Workshoppa";
    private const string PandoraAutoTurnIn = "Auto-select Turn-ins";

    private ICallGateSubscriber<string, bool?>? _pandoraGetEnabled;
    private ICallGateSubscriber<string, bool, object?>? _pandoraSetEnabled;

    private void OnFrameworkUpdate()
    {
        try
        {
            UpdateWorkshop();
        }
#pragma warning disable CA1031 // A faulty automation step must stop the stage, not the game's frame loop.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "Workshoppa: the crafting automation failed and was stopped.");
            RestoreExternalState();
            _stage = WorkshoppaStage.Stopped;
        }
#pragma warning restore CA1031
    }

    private void UpdateWorkshop()
    {
        IGameObject? station = null;
        var near = false;
        if (Context.IsLoggedIn
            && WorkshopTerritories.Contains(Context.TerritoryType)
            && !Context.Condition[ConditionFlag.BoundByDuty]
            && !Context.Condition[ConditionFlag.BetweenAreas]
            && !Context.Condition[ConditionFlag.BetweenAreas51])
        {
            var distance = GetDistanceToEventObject(FabricationStationIds, out station);
            near = distance < 3f;
        }

        _nearStation = near;
        if (!near)
        {
            if (_windowOpen && _openReason == OpenReason.NearFabricationStation && _current is null && _queue.Count == 0)
                _windowOpen = false;

            _autoOpenPaused = false;
            return;
        }

        if (GetBool("AutoOpen", true) && !_windowOpen && !_autoOpenPaused)
            OpenWindow(OpenReason.NearFabricationStation);

        if (DateTime.Now < _continueAt)
            return;

        if (_buttonState is ButtonState.Pause or ButtonState.Stop)
        {
            _buttonState = ButtonState.None;
            if (_stage != WorkshoppaStage.Stopped)
            {
                RestoreExternalState();
                _stage = WorkshoppaStage.Stopped;
            }

            return;
        }

        if (_buttonState is ButtonState.Start or ButtonState.Resume && _stage == WorkshoppaStage.Stopped)
        {
            _buttonState = ButtonState.None;
            _stage = WorkshoppaStage.TakeItemFromQueue;
        }

        if (_stage != WorkshoppaStage.Stopped && _stage != WorkshoppaStage.RequestStop && !_externalSaved)
            SaveExternalState();

        if (_stage != WorkshoppaStage.Stopped && _stage == _lastStage)
        {
            _stallTicks++;
            if (_stallTicks >= MaxStallTicks
                || (_lastProgressAt != DateTime.MinValue && DateTime.Now - _lastProgressAt > MaxNoProgress))
            {
                if (_stage == WorkshoppaStage.MergeStacks)
                {
                    _stage = WorkshoppaStage.TargetFabricationStation;
                    return;
                }

                Context.ChatGui.PrintError($"[{Plugin.DisplayName}] Workshop crafting stalled on {_stage}. Stopping.");
                _stage = WorkshoppaStage.RequestStop;
                return;
            }
        }
        else
        {
            _stallTicks = 0;
            _lastStage = _stage;
        }

        switch (_stage)
        {
            case WorkshoppaStage.TakeItemFromQueue:
                if (CheckContinueWithDelivery())
                    _stage = WorkshoppaStage.ContributeMaterials;
                else
                    TakeItemFromQueue();
                break;

            case WorkshoppaStage.TargetFabricationStation:
                if (_current is { StartedCrafting: true } || _mergeAttempts > 0)
                    _stage = WorkshoppaStage.SelectCraftBranch;
                else
                    _stage = WorkshoppaStage.OpenCraftingLog;

                MarkProgress();
                InteractWithFabricationStation(station!);
                break;

            case WorkshoppaStage.OpenCraftingLog:
                OpenCraftingLog();
                MarkProgress();
                InteractWithFabricationStation(station!); // Safety check.
                break;

            case WorkshoppaStage.SelectCraftCategory:
                SelectCraftCategory();
                break;

            case WorkshoppaStage.SelectCraft:
                SelectCraft();
                break;

            case WorkshoppaStage.ConfirmCraft:
                ConfirmCraft();
                break;

            case WorkshoppaStage.RequestStop:
                RestoreExternalState();
                _stage = WorkshoppaStage.Stopped;
                break;

            case WorkshoppaStage.SelectCraftBranch:
                SelectCraftBranch();
                break;

            case WorkshoppaStage.ContributeMaterials:
                ContributeMaterials();
                MarkProgress();
                break;

            case WorkshoppaStage.MergeStacks:
                UpdateMergeStacks();
                break;

            case WorkshoppaStage.OpenRequestItemWindow:
                // Handled by the Request add-on callbacks; fall back to delivering materials.
                if (DateTime.Now > _fallbackAt)
                    goto case WorkshoppaStage.ContributeMaterials;
                break;

            case WorkshoppaStage.OpenRequestItemSelect:
            case WorkshoppaStage.ConfirmRequestItemWindow:
            case WorkshoppaStage.ConfirmMaterialDelivery:
            case WorkshoppaStage.ConfirmCollectProduct:
            case WorkshoppaStage.DiscontinueProject:
                // Handled by the add-on callbacks.
                break;

            case WorkshoppaStage.CloseDeliveryMenu:
                CloseMaterialDelivery();
                break;

            case WorkshoppaStage.Stopped:
                break;

            default:
                Context.PluginLog.Warning($"Workshoppa: unknown stage {_stage}.");
                break;
        }
    }

    // ---------------------------------------------------------------------------------------
    // Queue and crafting log
    // ---------------------------------------------------------------------------------------

    private void TakeItemFromQueue()
    {
        if (_current is null)
        {
            while (_queue.Count > 0 && _current is null)
            {
                var first = _queue[0];
                if (first.Quantity > 0)
                {
                    _current = new CurrentItem { WorkshopItemId = first.WorkshopItemId };
                    if (first.Quantity > 1)
                        first.Quantity--;
                    else
                        _queue.Remove(first);
                }
                else
                {
                    _queue.Remove(first);
                }
            }

            PersistQueue();
            PersistCurrent();
        }

        _stage = _current is not null ? WorkshoppaStage.TargetFabricationStation : WorkshoppaStage.RequestStop;
    }

    private void OpenCraftingLog()
    {
        if (SelectSelectString("craftlog", 0, s => s == _strings!.ViewCraftingLog))
            _stage = WorkshoppaStage.SelectCraftCategory;
    }

    private void SelectCraftCategory()
    {
        var addon = GetCompanyCraftingLogAddon();
        if (addon == null)
            return;

        if (!TryGetCurrentCraft(out var craft) || craft is null)
        {
            Context.ChatGui.PrintError($"[{Plugin.DisplayName}] The current workshop project was not found in the catalogue. Stopping.");
            _stage = WorkshoppaStage.RequestStop;
            return;
        }

        var selectCategory = stackalloc AtkValue[8]
        {
            new() { Type = AtkValueType.Int, Int = 2 },
            new() { Type = AtkValueType.Undefined, Int = 0 },
            new() { Type = AtkValueType.UInt, UInt = (uint)craft.Category },
            new() { Type = AtkValueType.UInt, UInt = craft.Type },
            new() { Type = AtkValueType.UInt, UInt = 0 },
            new() { Type = AtkValueType.UInt, UInt = 0 },
            new() { Type = AtkValueType.UInt, UInt = 0 },
            new() { Type = AtkValueType.Undefined, Int = 0 },
        };

        addon->FireCallback(8, selectCategory);
        _stage = WorkshoppaStage.SelectCraft;
        _continueAt = DateTime.Now.AddSeconds(0.2);
    }

    private void SelectCraft()
    {
        var addon = GetCompanyCraftingLogAddon();
        if (addon == null)
            return;

        if (!TryGetCurrentCraft(out var craft) || craft is null)
        {
            Context.ChatGui.PrintError($"[{Plugin.DisplayName}] The current workshop project was not found in the catalogue. Stopping.");
            _stage = WorkshoppaStage.RequestStop;
            return;
        }

        var atkValues = addon->AtkValues;
        if (atkValues == null || addon->AtkValuesCount <= 13)
            return;

        var shownItemCount = atkValues[13].UInt;
        var known = false;
        for (var i = 0; i < shownItemCount; i++)
        {
            if (atkValues[14 + 4 * i].UInt == craft.WorkshopItemId)
            {
                known = true;
                break;
            }
        }

        if (!known)
        {
            Context.PluginLog.Error($"Workshoppa: {craft.Name} is not in the current crafting log list (is it unlocked?).");
            _stage = WorkshoppaStage.RequestStop;
            return;
        }

        var selectCraft = stackalloc AtkValue[8]
        {
            new() { Type = AtkValueType.Int, Int = 1 },
            new() { Type = AtkValueType.Undefined, Int = 0 },
            new() { Type = AtkValueType.Undefined, Int = 0 },
            new() { Type = AtkValueType.Undefined, Int = 0 },
            new() { Type = AtkValueType.UInt, UInt = craft.WorkshopItemId },
            new() { Type = AtkValueType.Undefined, Int = 0 },
            new() { Type = AtkValueType.Undefined, Int = 0 },
            new() { Type = AtkValueType.Undefined, Int = 0 },
        };

        addon->FireCallback(8, selectCraft);
        _stage = WorkshoppaStage.ConfirmCraft;
        _continueAt = DateTime.Now.AddSeconds(0.2);
    }

    private void ConfirmCraft()
    {
        var craftName = TryGetCurrentCraft(out var craft) ? craft?.Name : null;
        if (SelectSelectYesno(0, s => s.StartsWith("Craft ", StringComparison.Ordinal)
                || (craftName is not null && s.Contains(craftName, StringComparison.Ordinal))))
        {
            _current!.StartedCrafting = true;
            PersistCurrent();
            _stage = WorkshoppaStage.TargetFabricationStation;
        }
    }

    // ---------------------------------------------------------------------------------------
    // Workshop branch menu
    // ---------------------------------------------------------------------------------------

    private void SelectCraftBranch()
    {
        var deliveryMenu = GetAddonByName("SubmarinePartsMenu");
        if (deliveryMenu != null && WorkshoppaAddonState.IsAddonReady(deliveryMenu))
        {
            CloseMaterialDelivery();
            return;
        }

        var strings = _strings!;
        if (_mergePending && SelectSelectString("Nothing", 3, s => s == strings.WorkshopMenuExit))
        {
            _stage = WorkshoppaStage.MergeStacks;
            _continueAt = DateTime.Now.AddSeconds(0.25);
        }
        else if (SelectSelectString("contrib", 0, s => s.StartsWith(strings.ContributeMaterialsMenu, StringComparison.Ordinal)))
        {
            _stage = WorkshoppaStage.ContributeMaterials;
            _continueAt = DateTime.Now.AddSeconds(0.5);
        }
        else if (SelectSelectString("advance", 0, s => s.StartsWith(strings.AdvancePhaseMenu, StringComparison.Ordinal)))
        {
            _current!.PhasesComplete++;
            _current.ContributedItemsInCurrentPhase = [];
            PersistCurrent();
            _stage = WorkshoppaStage.TargetFabricationStation;
            _continueAt = DateTime.Now.AddSeconds(1.5);
        }
        else if (SelectSelectString("complete", 0, s => s.StartsWith(strings.CompleteConstructionMenu, StringComparison.Ordinal)))
        {
            _stage = WorkshoppaStage.TargetFabricationStation;
            _continueAt = DateTime.Now.AddSeconds(1.5);
        }
        else if (SelectSelectString("collect", 0, s => s.StartsWith(strings.CollectProductMenu, StringComparison.Ordinal)))
        {
            _stage = WorkshoppaStage.ConfirmCollectProduct;
            _continueAt = DateTime.Now.AddSeconds(0.25);
        }
    }

    // ---------------------------------------------------------------------------------------
    // Material contribution
    // ---------------------------------------------------------------------------------------

    private void ContributeMaterials()
    {
        var addonMaterialDelivery = GetMaterialDeliveryAddon();
        if (addonMaterialDelivery == null)
            return;

        var craftState = ReadCraftState(addonMaterialDelivery);
        if (craftState == null || craftState.ResultItem == 0)
        {
            Context.PluginLog.Warning("Workshoppa: could not parse the craft state.");
            _continueAt = DateTime.Now.AddSeconds(0.5);
            return;
        }

        if (_current!.UpdateFromCraftState(craftState))
            PersistCurrent();

        for (var i = 0; i < craftState.Items.Count; ++i)
        {
            var item = craftState.Items[i];
            if (item.Finished)
                continue;

            if (!HasItemInSingleSlot(item.ItemId, item.ItemCountPerStep))
            {
                Context.PluginLog.Error($"Workshoppa: could not find {item.ItemCountPerStep}x item {item.ItemId} in a single inventory slot.");

                var inventoryManager = InventoryManager.Instance();
                var itemCount = 0;
                if (inventoryManager != null)
                {
                    itemCount =
                        inventoryManager->GetInventoryItemCount(item.ItemId, true, false, false) +
                        inventoryManager->GetInventoryItemCount(item.ItemId, false, false, false);
                }

                if (itemCount < item.ItemCountPerStep)
                {
                    if (_reattempted)
                    {
                        Context.ChatGui.PrintError($"[{Plugin.DisplayName}] You do not have the needed {item.ItemCountPerStep}x {SafeItemName(item.ItemName)} to continue.");
                        _stage = WorkshoppaStage.RequestStop;
                        break;
                    }

                    _reattempted = true;
                    break;
                }

                if (_mergeItemId != item.ItemId)
                    _mergeAttempts = 0;

                if (!GetBool("AutoMerge", true))
                {
                    Context.ChatGui.PrintError($"[{Plugin.DisplayName}] {SafeItemName(item.ItemName)} is split across inventory slots and automatic stack merging is off.");
                    _stage = WorkshoppaStage.RequestStop;
                    break;
                }

                if (_mergeAttempts >= MaxMergeAttempts)
                {
                    Context.ChatGui.PrintError($"[{Plugin.DisplayName}] Could not auto-merge {SafeItemName(item.ItemName)} after {_mergeAttempts} attempts. Merge it manually to continue.");
                    _stage = WorkshoppaStage.RequestStop;
                    break;
                }

                _mergePending = true;
                _mergeItemId = item.ItemId;
                _mergeRequired = item.ItemCountPerStep;
                _mergeItemName = SafeItemName(item.ItemName);
                _stage = WorkshoppaStage.CloseDeliveryMenu;
                _mergeAttempts++;
                break;
            }

            _reattempted = false;
            SaveTextAdvanceState();

            _contributingItemId = item.ItemId;
            var contributeMaterial = stackalloc AtkValue[4]
            {
                new() { Type = AtkValueType.Int, Int = 0 },
                new() { Type = AtkValueType.UInt, Int = i },
                new() { Type = AtkValueType.UInt, UInt = item.ItemCountPerStep },
                new() { Type = AtkValueType.Undefined, Int = 0 },
            };

            addonMaterialDelivery->FireCallback(4, contributeMaterial);
            _fallbackAt = DateTime.Now.AddSeconds(0.2);
            _stage = WorkshoppaStage.OpenRequestItemWindow;
            break;
        }
    }

    private void UpdateMergeStacks()
    {
        if (_mergeRunner == null)
            return;

        if (_mergeRunner.IsRunning)
            return;

        if (HasItemInSingleSlot(_mergeItemId, _mergeRequired))
        {
            Context.PluginLog.Information($"Workshoppa: merge satisfied for {_mergeRequired}x {_mergeItemName}, resuming.");
            ClearMergeState();
            _stage = WorkshoppaStage.TargetFabricationStation;
            MarkProgress();
            return;
        }

        if (!_mergeRunner.TryStartMergeForItem(_mergeItemId))
        {
            Context.PluginLog.Warning($"Workshoppa: the merge pass could not start for {_mergeItemName}.");
            _mergeAttempts++;
            if (_mergeAttempts >= MaxMergeAttempts)
            {
                Context.ChatGui.PrintError($"[{Plugin.DisplayName}] Could not auto-merge {_mergeItemName} after {_mergeAttempts} attempts. Merge it manually to continue.");
                _stage = WorkshoppaStage.RequestStop;
                ClearMergeState();
                return;
            }

            return;
        }

        _stage = WorkshoppaStage.TargetFabricationStation;
        _continueAt = DateTime.Now.AddSeconds(5);
    }

    private void ConfirmMaterialDeliveryFollowUp()
    {
        var addonMaterialDelivery = GetMaterialDeliveryAddon();
        if (addonMaterialDelivery == null)
            return;

        var craftState = ReadCraftState(addonMaterialDelivery);
        if (craftState == null || craftState.ResultItem == 0)
        {
            Context.PluginLog.Warning("Workshoppa: could not parse the craft state.");
            _continueAt = DateTime.Now.AddSeconds(0.2);
            return;
        }

        var item = craftState.Items.FirstOrDefault(x => x.ItemId == _contributingItemId);
        if (item == null)
            return;

        item.StepsComplete++;

        if (craftState.IsPhaseComplete())
        {
            _stage = WorkshoppaStage.TargetFabricationStation;
            _continueAt = DateTime.Now.AddSeconds(0.5);
            return;
        }

        var contributed = _current?.ContributedItemsInCurrentPhase
            .FirstOrDefault(x => x.ItemId == item.ItemId);
        if (contributed != null)
            contributed.QuantityComplete = item.QuantityComplete;

        PersistCurrent();
        _stage = WorkshoppaStage.ContributeMaterials;
        _continueAt = DateTime.Now.AddSeconds(1);
    }

    private bool CheckContinueWithDelivery()
    {
        if (_current is null)
            return false;

        var addonMaterialDelivery = GetMaterialDeliveryAddon();
        if (addonMaterialDelivery == null)
            return false;

        var craftState = ReadCraftState(addonMaterialDelivery);
        if (craftState == null || craftState.ResultItem == 0)
        {
            Context.PluginLog.Error("Workshoppa: unable to read the craft state.");
            _continueAt = DateTime.Now.AddSeconds(0.2);
            return false;
        }

        var craft = _cache?.Crafts.FirstOrDefault(x => x.ResultItem == craftState.ResultItem);
        if (craft == null || craft.WorkshopItemId != _current.WorkshopItemId)
        {
            Context.PluginLog.Error("Workshoppa: unable to match the current project with the game state.");
            _continueAt = DateTime.Now.AddSeconds(0.2);
            return false;
        }

        return true;
    }

    private void CloseMaterialDelivery()
    {
        var addonMaterialDelivery = GetAddonByName("SubmarinePartsMenu");
        if (addonMaterialDelivery == null || !WorkshoppaAddonState.IsAddonReady(addonMaterialDelivery))
            return;

        var values = stackalloc AtkValue[1] { new() { Type = AtkValueType.Int, Int = -1 } };
        addonMaterialDelivery->FireCallback(1, values, true);
        _stage = WorkshoppaStage.TargetFabricationStation;
    }

    // ---------------------------------------------------------------------------------------
    // Add-on callbacks
    // ---------------------------------------------------------------------------------------

    private void OnSelectYesNo(AddonEvent type, AddonArgs args)
    {
        var addonSelectYesNo = (AddonSelectYesno*)args.Addon.Address;
        if (addonSelectYesNo == null || addonSelectYesNo->PromptText == null)
            return;

        var text = addonSelectYesNo->PromptText->NodeText.ExtractText()
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal);

        if (_stage == WorkshoppaStage.ConfirmMaterialDelivery && _strings!.TurnInHighQualityItem == text)
        {
            addonSelectYesNo->AtkUnitBase.FireCallbackInt(0);
        }
        else if (_stage == WorkshoppaStage.ConfirmMaterialDelivery && _strings!.ContributeItems.IsMatch(text))
        {
            addonSelectYesNo->AtkUnitBase.FireCallbackInt(0);
            ConfirmMaterialDeliveryFollowUp();
        }
        else if (_stage == WorkshoppaStage.ConfirmCollectProduct && _strings!.RetrieveFinishedItem.IsMatch(text))
        {
            addonSelectYesNo->AtkUnitBase.FireCallbackInt(0);
            ConfirmCollectProductFollowUp();
        }
        else if (_stage == WorkshoppaStage.MergeStacks && _strings!.WorkshopMenuExit == text)
        {
            addonSelectYesNo->AtkUnitBase.FireCallbackInt(0);
            _continueAt = DateTime.Now.AddSeconds(1.2);
        }
    }

    private void ConfirmCollectProductFollowUp()
    {
        _current = null;
        PersistCurrent();
        _stage = WorkshoppaStage.TakeItemFromQueue;
        _continueAt = DateTime.Now.AddSeconds(0.5);
    }

    private void OnRequestSetup(AddonEvent type, AddonArgs args)
    {
        if (_stage != WorkshoppaStage.OpenRequestItemWindow)
            return;

        var addonRequest = (AddonRequest*)args.Addon.Address;
        if (addonRequest->EntryCount != 1)
            return;

        _fallbackAt = DateTime.MaxValue;
        _stage = WorkshoppaStage.OpenRequestItemSelect;
        var values = stackalloc AtkValue[4]
        {
            new() { Type = AtkValueType.Int, Int = 2 },
            new() { Type = AtkValueType.UInt, UInt = 0 },
            new() { Type = AtkValueType.UInt, UInt = 44 },
            new() { Type = AtkValueType.UInt, UInt = 0 },
        };
        addonRequest->AtkUnitBase.FireCallback(4, values);
    }

    private void OnContextIconMenu(AddonEvent type, AddonArgs args)
    {
        if (_stage != WorkshoppaStage.OpenRequestItemSelect)
            return;

        _stage = WorkshoppaStage.ConfirmRequestItemWindow;
        var values = stackalloc AtkValue[5]
        {
            new() { Type = AtkValueType.Int, Int = 0 },
            new() { Type = AtkValueType.Int, Int = 0 },
            new() { Type = AtkValueType.UInt, UInt = 20802 },
            new() { Type = AtkValueType.UInt, UInt = 0 },
            new() { Type = AtkValueType.Undefined, Int = 0 },
        };
        ((AddonContextIconMenu*)args.Addon.Address)->AtkUnitBase.FireCallback(5, values);
    }

    private void OnRequestRefresh(AddonEvent type, AddonArgs args)
    {
        if (_stage != WorkshoppaStage.ConfirmRequestItemWindow)
            return;

        var addonRequest = (AddonRequest*)args.Addon.Address;
        if (addonRequest->EntryCount != 1)
            return;

        _stage = WorkshoppaStage.ConfirmMaterialDelivery;
        var values = stackalloc AtkValue[4]
        {
            new() { Type = AtkValueType.Int, Int = 0 },
            new() { Type = AtkValueType.UInt, UInt = 0 },
            new() { Type = AtkValueType.UInt, UInt = 0 },
            new() { Type = AtkValueType.UInt, UInt = 0 },
        };
        addonRequest->AtkUnitBase.FireCallback(4, values);
        addonRequest->AtkUnitBase.Close(false);
        RestoreTextAdvanceState();
    }

    // ---------------------------------------------------------------------------------------
    // Game state helpers
    // ---------------------------------------------------------------------------------------

    private void InteractWithFabricationStation(IGameObject station)
    {
        var targetSystem = TargetSystem.Instance();
        if (targetSystem != null)
            targetSystem->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)station.Address, false);

        _continueAt = DateTime.Now.AddSeconds(0.2);
    }

    private float GetDistanceToEventObject(IReadOnlyList<uint> npcIds, out IGameObject? target)
    {
        target = null;
        var localPlayer = Context.ObjectTable.LocalPlayer;
        if (localPlayer is null)
            return float.MaxValue;

        foreach (var obj in Context.ObjectTable)
        {
            if (obj.ObjectKind != ObjectKind.EventObj || !npcIds.Contains(obj.BaseId))
                continue;

            var distance = Vector3.Distance(localPlayer.Position, obj.Position + new Vector3(0, -2, 0));
            if (distance > 0.01f)
            {
                target = obj;
                return distance;
            }
        }

        return float.MaxValue;
    }

    private bool TryGetCurrentCraft(out WorkshopCraft? craft)
    {
        craft = null;
        if (_current is null)
            return false;

        craft = FindCraft(_current.WorkshopItemId);
        return craft is not null;
    }

    private AtkUnitBase* GetCompanyCraftingLogAddon()
    {
        var addon = GetAddonByName("CompanyCraftRecipeNoteBook");
        return addon != null && WorkshoppaAddonState.IsAddonReady(addon) ? addon : null;
    }

    private AtkUnitBase* GetMaterialDeliveryAddon()
    {
        var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.CompanyCraftMaterial);
        if (agent == null || !agent->IsAgentActive())
            return null;

        var addonId = agent->GetAddonId();
        if (addonId == 0)
            return null;

        var addon = WorkshoppaAddonState.GetAddonById((ushort)addonId);
        return WorkshoppaAddonState.IsAddonReady(addon) ? addon : null;
    }

    private AtkUnitBase* GetAddonByName(string name)
        => Context.GameGui.GetAddonByName<AtkUnitBase>(name, 1);

    private bool SelectSelectString(string marker, int choice, Predicate<string> predicate)
    {
        var addonSelectString = Context.GameGui.GetAddonByName<AddonSelectString>("SelectString", 1);
        if (addonSelectString == null || !WorkshoppaAddonState.IsAddonReady(&addonSelectString->AtkUnitBase))
            return false;

        var menu = addonSelectString->PopupMenu;
        var entries = menu.EntryCount;
        if (entries <= 0 || choice < 0 || choice >= entries)
            return false;

        var entryNames = menu.EntryNames;
        if (entryNames == null)
            return false;

        var textPointer = entryNames[choice];
        if (!textPointer.HasValue)
            return false;

        var text = MemoryHelper.ReadSeStringNullTerminated((nint)textPointer.Value).ToString();
        if (string.IsNullOrEmpty(text))
            return false;

        Context.PluginLog.Verbose($"Workshoppa({marker}): choice {choice}/{entries} '{text}'");
        if (!predicate(text))
            return false;

        addonSelectString->AtkUnitBase.FireCallbackInt(choice);
        return true;
    }

    private bool SelectSelectYesno(int choice, Predicate<string> predicate)
    {
        var addonSelectYesno = Context.GameGui.GetAddonByName<AddonSelectYesno>("SelectYesno", 1);
        if (addonSelectYesno == null || !WorkshoppaAddonState.IsAddonReady(&addonSelectYesno->AtkUnitBase) || addonSelectYesno->PromptText == null)
            return false;

        var text = addonSelectYesno->PromptText->NodeText.ExtractText()
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal);
        if (!predicate(text))
            return false;

        addonSelectYesno->AtkUnitBase.FireCallbackInt(choice);
        return true;
    }

    private CraftState? ReadCraftState(AtkUnitBase* addonMaterialDelivery)
    {
        try
        {
            var atkValues = addonMaterialDelivery->AtkValues;
            if (addonMaterialDelivery->AtkValuesCount != 157 || atkValues == null)
                return null;

            var listItemCount = atkValues[11].UInt;
            var items = Enumerable.Range(0, (int)listItemCount)
                .Select(i => new CraftItem
                {
                    ItemId = atkValues[12 + i].UInt,
                    IconId = atkValues[24 + i].UInt,
                    ItemName = atkValues[36 + i].ReadAtkString(),
                    CrafterIconId = atkValues[48 + i].Int,
                    ItemCountPerStep = atkValues[60 + i].UInt,
                    ItemCountNQ = atkValues[72 + i].UInt,
                    ItemCountHQ = ParseAtkItemCountHq(atkValues[84 + i]),
                    Experience = atkValues[96 + i].UInt,
                    StepsComplete = atkValues[108 + i].UInt,
                    StepsTotal = atkValues[120 + i].UInt,
                    Finished = atkValues[132 + i].UInt > 0,
                    CrafterMinimumLevel = atkValues[144 + i].UInt,
                })
                .ToList();

            return new CraftState
            {
                ResultItem = atkValues[0].UInt,
                StepsComplete = atkValues[6].UInt,
                StepsTotal = atkValues[7].UInt,
                Items = items,
            };
        }
#pragma warning disable CA1031 // A malformed add-on state must not break the automation.
        catch (Exception ex)
        {
            Context.PluginLog.Warning(ex, "Workshoppa: could not parse the company craft material add-on.");
            return null;
        }
#pragma warning restore CA1031
    }

    private static uint ParseAtkItemCountHq(AtkValue atkValue)
    {
        var text = atkValue.ReadAtkString();
        if (text == null)
            return 0;

        var parts = text.Replace("\ue03c", string.Empty, StringComparison.Ordinal).Split('/');
        if (parts.Length <= 1)
            return 0;

        return uint.TryParse(
            parts[1].Replace(",", string.Empty, StringComparison.Ordinal)
                .Replace(".", string.Empty, StringComparison.Ordinal)
                .Trim(),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var quantity)
            ? quantity
            : 0;
    }

    private static bool HasItemInSingleSlot(uint itemId, uint count)
    {
        var inventoryManager = InventoryManager.Instance();
        if (inventoryManager == null)
            return false;

        for (var type = InventoryType.Inventory1; type <= InventoryType.Inventory4; ++type)
        {
            var container = inventoryManager->GetInventoryContainer(type);
            if (container == null)
                continue;

            for (var i = 0; i < container->Size; ++i)
            {
                var item = container->GetInventorySlot(i);
                if (item != null && item->ItemId == itemId && item->Quantity >= count)
                    return true;
            }
        }

        return false;
    }

    private static string SafeItemName(string? itemName)
        => string.IsNullOrWhiteSpace(itemName) ? "item" : Regex.Replace(itemName, @"<[^>]+>", string.Empty);

    private void MarkProgress()
    {
        _stallTicks = 0;
        _lastProgressAt = DateTime.Now;
    }

    private void ClearMergeState()
    {
        _mergePending = false;
        _mergeAttempts = 0;
        _mergeItemId = 0;
        _mergeRequired = 0;
        _mergeItemName = string.Empty;
    }

    // ---------------------------------------------------------------------------------------
    // Interaction with other plugins (YesAlready, TextAdvance, Pandora's Box)
    // ---------------------------------------------------------------------------------------

    private void SaveExternalState()
    {
        if (_externalSaved)
            return;

        AddStopRequest("YesAlready.StopRequests");
        SavePandoraState();
        _externalSaved = true;
    }

    private void SaveTextAdvanceState() => AddStopRequest("TextAdvance.StopRequests");

    private void AddStopRequest(string key)
    {
        if (Context.PluginInterface.TryGetData<HashSet<string>>(key, out var data) && !data.Contains(ExternalOwner))
            data.Add(ExternalOwner);
    }

    private void RemoveStopRequest(string key)
    {
        if (Context.PluginInterface.TryGetData<HashSet<string>>(key, out var data) && data.Contains(ExternalOwner))
            data.Remove(ExternalOwner);
    }

    private void SavePandoraState()
    {
        try
        {
            _pandoraGetEnabled ??= Context.PluginInterface.GetIpcSubscriber<string, bool?>("PandorasBox.GetFeatureEnabled");
            _pandoraSetEnabled ??= Context.PluginInterface.GetIpcSubscriber<string, bool, object?>("PandorasBox.SetFeatureEnabled");
            _pandoraState = _pandoraGetEnabled.InvokeFunc(PandoraAutoTurnIn);
            if (_pandoraState == true)
                _pandoraSetEnabled.InvokeAction(PandoraAutoTurnIn, false);
        }
        catch (IpcNotReadyError ex)
        {
            Context.PluginLog.Debug(ex, "Workshoppa: Pandora's Box is not available.");
            _pandoraState = null;
        }
    }

    private void RestorePandoraState()
    {
        if (_pandoraState != true || _pandoraSetEnabled == null)
            return;

        try
        {
            _pandoraSetEnabled.InvokeAction(PandoraAutoTurnIn, true);
        }
        catch (IpcNotReadyError ex)
        {
            Context.PluginLog.Debug(ex, "Workshoppa: Pandora's Box is not available for restoring its state.");
        }
    }

    private void RestoreTextAdvanceState() => RemoveStopRequest("TextAdvance.StopRequests");

    private void RestoreExternalState()
    {
        if (_externalSaved)
        {
            RemoveStopRequest("YesAlready.StopRequests");
            RestorePandoraState();
        }

        RestoreTextAdvanceState();
        _externalSaved = false;
        _pandoraState = null;
    }
}

/// <summary>Add-on lookup helpers shared by the workshop automation.</summary>
internal static unsafe class WorkshoppaAddonState
{
    private const int UnitListCount = 18;

    public static AtkUnitBase* GetAddonById(uint id)
    {
        var unitManagers = &AtkStage.Instance()->RaptureAtkUnitManager->AtkUnitManager.DepthLayerOneList;
        for (var i = 0; i < UnitListCount; i++)
        {
            var unitManager = &unitManagers[i];
            foreach (var j in Enumerable.Range(0, Math.Min(unitManager->Count, unitManager->Entries.Length)))
            {
                var unitBase = unitManager->Entries[j].Value;
                if (unitBase != null && unitBase->Id == id)
                    return unitBase;
            }
        }

        return null;
    }

    public static bool IsAddonReady(AtkUnitBase* addon)
    {
        if (addon == null)
            return false;

        if (!addon->IsVisible)
            return false;

        if (addon->UldManager.LoadedState != AtkLoadState.Loaded)
            return false;

        return addon->UldManager.NodeList != null && addon->UldManager.NodeListCount != 0;
    }
}
