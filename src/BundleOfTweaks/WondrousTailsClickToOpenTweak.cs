using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Events;
using Dalamud.Game.Addon.Events.EventDataTypes;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Lets the Wondrous Tails duty tiles open the duty finder entry (Ctrl+click queues).
/// Port of the upstream Wondrous Tails Click To Open tweak.
/// </summary>
internal sealed unsafe class WondrousTailsClickToOpenTweak : BundleTweak
{
    public const string FeatureId = "WondrousTailsClickToOpen";

    private readonly IAddonEventHandle?[] _eventHandles = new IAddonEventHandle?[16];
    private ExcelSheet<ContentFinderCondition> _contentFinder = null!;
    private ExcelSheet<WeeklyBingoOrderData> _bingoOrderData = null!;
    private ExcelSheet<WeeklyBingoMultipleOrder> _bingoMultipleOrder = null!;
    private List<ContentFinderCondition> _sheet = null!;

    public WondrousTailsClickToOpenTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Wondrous Tails Click To Open";

    public override string Description =>
        "Click on a WT duty to open the duty finder to it. Ctrl+click to queue into the duty semi-smartly.";

    private static unsafe ContentsFinderQueueInfo* QueueInfo
    {
        get
        {
            var contentsFinder = ContentsFinder.Instance();
            return contentsFinder is null ? null : contentsFinder->GetQueueInfo();
        }
    }

    protected override void OnEnable()
    {
        OnAddon(AddonEvent.PostSetup, "WeeklyBingo", OnAddonSetup);
        OnAddon(AddonEvent.PreFinalize, "WeeklyBingo", OnAddonFinalize);
        _contentFinder = Context.DataManager.GetExcelSheet<ContentFinderCondition>();
        _bingoOrderData = Context.DataManager.GetExcelSheet<WeeklyBingoOrderData>();
        _bingoMultipleOrder = Context.DataManager.GetExcelSheet<WeeklyBingoMultipleOrder>();
        _sheet = [.. _contentFinder.Where(row => !row.MSQRoulette)];
    }

    protected override void OnDisable() => ResetEventHandles();

    private void OnAddonSetup(AddonEvent type, AddonArgs args)
    {
        var eventManager = Context.AddonEventManager;
        if (eventManager is null)
            return;

        var addon = (AddonWeeklyBingo*)args.Addon.Address;
        if (addon is null)
            return;

        ResetEventHandles();
        for (var index = 0; index < 16; index++)
        {
            var dutySlot = addon->DutySlotList[index];
            if (dutySlot.DutyButton is null)
                continue;

            _eventHandles[index] = eventManager.AddEvent(
                (nint)addon,
                (nint)dutySlot.DutyButton->OwnerNode,
                AddonEventType.ButtonClick,
                OnDutySlotClick);
        }
    }

    private void OnAddonFinalize(AddonEvent type, AddonArgs args) => ResetEventHandles();

    private void ResetEventHandles()
    {
        var eventManager = Context.AddonEventManager;
        for (var index = 0; index < _eventHandles.Length; index++)
        {
            if (_eventHandles[index] is not { } handle)
                continue;

            eventManager?.RemoveEvent(handle);
            _eventHandles[index] = null;
        }
    }

    private void OnDutySlotClick(AddonEventType atkEventType, AddonEventData data)
    {
        var dutyButtonNode = (AtkResNode*)data.NodeTargetPointer;
        if (dutyButtonNode is null)
            return;

        var tileIndex = (int)dutyButtonNode->NodeId - 12;
        if (tileIndex is < 0 or >= 16)
            return;

        var playerState = PlayerState.Instance();
        if (playerState is null)
            return;

        var selectedTask = playerState->GetWeeklyBingoTaskStatus(tileIndex);
        if (selectedTask is not PlayerState.WeeklyBingoTaskStatus.Open)
            return;

        var bingoData = playerState->WeeklyBingoOrderData[tileIndex];
        var dutiesForTask = GetInstanceListFromId(bingoData);
        var duties = _contentFinder
            .Where(row => dutiesForTask.Contains(row.TerritoryType.RowId))
            .Select(row => row.RowId)
            .ToList();
        if (duties.Count == 0)
            return;

        if (ImGui.GetIO().KeyCtrl)
        {
            if (_contentFinder.TryGetRow(duties[0], out var first)
                && first.ClassJobLevelRequired < playerState->MaxLevel - 20)
            {
                QueueDuty([duties[0]], false);
            }
            else
            {
                QueueDuty(duties, false);
            }
        }
        else
        {
            OpenDuty(duties, false);
        }
    }

    private void QueueDuty(List<uint> duties, bool roulette)
    {
        if (duties.Count == 0)
            return;

        var queueInfo = QueueInfo;
        if (queueInfo is null)
            return;

        if (queueInfo->QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued)
            queueInfo->CancelQueue();

        var contentsFinder = ContentsFinder.Instance();
        if (contentsFinder is null)
            return;

        if (roulette)
        {
            ResetFlags(contentsFinder);
            queueInfo->QueueRoulette((byte)duties[0]);
            return;
        }

        if (_contentFinder.TryGetRow(duties[0], out var firstRow)
            && firstRow.ClassJobLevelRequired < PlayerState.Instance()->MaxLevel - 20)
        {
            contentsFinder->IsUnrestrictedParty = true;
            var duty = duties[0];
            queueInfo->QueueDuties(&duty, 1);
            return;
        }

        ResetFlags(contentsFinder);
        var array = stackalloc uint[duties.Count];
        for (var i = 0; i < duties.Count; i++)
            array[i] = duties[i];
        queueInfo->QueueDuties(array, duties.Count);
    }

    private static void OpenDuty(List<uint> duties, bool roulette)
    {
        if (duties.Count == 0)
            return;

        var agent = AgentContentsFinder.Instance();
        if (agent is null)
            return;

        if (roulette)
            agent->OpenRouletteDuty((byte)duties[0]);
        else
            agent->OpenRegularDuty(duties[0]);
    }

    private static void ResetFlags(ContentsFinder* contentsFinder)
    {
        contentsFinder->IsExplorerMode = false;
        contentsFinder->IsLevelSync = false;
        contentsFinder->IsLimitedLevelingRoulette = false;
        contentsFinder->IsMinimalIL = false;
        contentsFinder->IsSilenceEcho = false;
        contentsFinder->IsUnrestrictedParty = false;
        contentsFinder->LootRules = ContentsFinder.LootRule.Normal;
    }

    private List<uint> GetInstanceListFromId(uint orderDataId)
    {
        if (!_bingoOrderData.TryGetRow(orderDataId, out var bingoOrderData))
            return [];

        switch (bingoOrderData.Type)
        {
            // Specific Duty
            case 0:
                return [.. _sheet
                    .Where(row => row.Content.RowId == bingoOrderData.Data.RowId)
                    .OrderBy(row => row.SortKey)
                    .Select(row => row.TerritoryType.RowId)];

            // Specific Level Dungeon
            case 1:
                return [.. _sheet
                    .Where(row => row.ContentType.RowId is 2)
                    .Where(row => row.ClassJobLevelRequired == bingoOrderData.Data.RowId)
                    .OrderBy(row => row.SortKey)
                    .Select(row => row.TerritoryType.RowId)];

            // Level Range Dungeon
            case 2:
                return [.. _sheet
                    .Where(row => row.ContentType.RowId is 2)
                    .Where(row => row.ClassJobLevelRequired >= bingoOrderData.Data.RowId - (bingoOrderData.Data.RowId > 50 ? 9 : 49)
                        && row.ClassJobLevelRequired <= bingoOrderData.Data.RowId)
                    .OrderBy(row => row.SortKey)
                    .Select(row => row.TerritoryType.RowId)];

            // Special categories
            case 3:
                switch (bingoOrderData.ContentCategory)
                {
                    // Treasure Maps, nothing to do
                    case 1:
                        return [];

                    // PvP
                    case 2:
                        switch (bingoOrderData.RowId)
                        {
                            // Crystalline Conflict
                            case 52:
                                if (ImGui.GetIO().KeyCtrl)
                                    QueueDuty([40], true); // Casual Match
                                else
                                    OpenDuty([40], true);
                                break;
                            // Frontlines
                            case 54:
                                if (ImGui.GetIO().KeyCtrl)
                                    QueueDuty([7], true);
                                else
                                    OpenDuty([7], true);
                                break;
                            // Rival Wings
                            case 67:
                                if (ImGui.GetIO().KeyCtrl)
                                    QueueDuty([599], false); // Hidden Gorge
                                else
                                    OpenDuty([599], false);
                                break;
                        }

                        return [];

                    // Deep Dungeons
                    case 3:
                        return [.. _sheet
                            .Where(row => row.ContentType.RowId is 21)
                            .OrderBy(row => row.SortKey)
                            .Select(row => row.TerritoryType.RowId)];
                }

                return [];

            // Multi-instance raids
            case 4:
                if (_bingoMultipleOrder.TryGetRow(bingoOrderData.Data.RowId, out var multiple))
                {
                    return [.. multiple.Content
                        .Where(content => content.IsValid && content.RowId != 0)
                        .Select(content => content.Value.ContentFinderCondition.Value.TerritoryType.RowId)];
                }

                return [];

            // Levelling Dungeons Range
            case 5:
                return [.. _sheet
                    .Where(row => row.ContentType.RowId is 2)
                    .Where(row => row.ClassJobLevelRequired >= GetFirstNumber(bingoOrderData.Text.Value.Description.ExtractText())
                        && row.ClassJobLevelRequired <= bingoOrderData.Data.RowId)
                    .OrderBy(row => row.SortKey)
                    .Select(row => row.TerritoryType.RowId)];

            // High-Level Dungeons (Capstone) Range
            case 6:
                return [.. _sheet
                    .Where(row => row.ContentType.RowId is 2)
                    .Where(row => row.ClassJobLevelRequired >= GetFirstNumber(bingoOrderData.Text.Value.Description.ExtractText())
                        && row.ClassJobLevelRequired <= bingoOrderData.Data.RowId)
                    .OrderBy(row => row.SortKey)
                    .Select(row => row.TerritoryType.RowId)];

            // Trials Range
            case 7:
                return [.. _sheet
                    .Where(row => row.ContentType.RowId is 4)
                    .Where(row => row.ClassJobLevelRequired >= GetFirstNumber(bingoOrderData.Text.Value.Description.ExtractText())
                        && row.ClassJobLevelRequired <= bingoOrderData.Data.RowId)
                    .OrderBy(row => row.SortKey)
                    .Select(row => row.TerritoryType.RowId)];

            // Alliance Raid Range
            case 8:
                return [.. _sheet
                    .Where(row => row.ContentType.RowId is 5 && row.ContentMemberType.RowId is 4)
                    .Where(row => row.ClassJobLevelRequired >= GetFirstNumber(bingoOrderData.Text.Value.Description.ExtractText())
                        && row.ClassJobLevelRequired <= bingoOrderData.Data.RowId)
                    .OrderBy(row => row.SortKey)
                    .Select(row => row.TerritoryType.RowId)];

            // Normal Raid Range
            case 9:
                return [.. _sheet
                    .Where(row => row.ContentType.RowId is 5 && row.ContentMemberType.RowId is 3)
                    .Where(row => row.ClassJobLevelRequired >= GetFirstNumber(bingoOrderData.Text.Value.Description.ExtractText())
                        && row.ClassJobLevelRequired <= bingoOrderData.Data.RowId)
                    .OrderBy(row => row.SortKey)
                    .Select(row => row.TerritoryType.RowId)];
        }

        Context.PluginLog.Warning($"{Id}: unrecognized Wondrous Tails order id {orderDataId}");
        return [];
    }

    // The bingoOrderData.Data.RowId is always the upper limit of the level range. There is no
    // known way of getting the lower bound, so the first number is extracted from the text.
    private static int GetFirstNumber(string text)
        => int.TryParse(Regex.Match(text, @"\d+").Value, out var number) ? number : 0;
}
