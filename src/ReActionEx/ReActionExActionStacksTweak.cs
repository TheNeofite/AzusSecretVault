// Source of this feature:
// - Feature id: ActionStacks
// - Plugin: ReActionEX
// - Original authors: UnknownX (ReAction), Taurenkey (ReActionEX)
// - Repository: https://github.com/Taurenkey/ReActionEX
// - Reviewed version: 1.0.1.2
// - Reviewed commit: 63582cf780112539e03a893e4477950137407b10
// - Upstream files: ReAction/ActionStackManager.cs, ReAction/Modules/ActionStacks.cs, ReAction/PluginUI.cs, ReAction/PronounManager.cs
// - Adaptation: Vault Tweaks option with a local stack editor. Targets use the slim local pronoun resolver.

using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AzusSecretVault.ReActionEx;

internal sealed class ReActionStackAction
{
    public uint ID { get; set; }
    public bool UseAdjustedID { get; set; }
}

internal sealed class ReActionStackItem
{
    public uint ID { get; set; }
    public uint TargetID { get; set; } = 10_000;
}

internal sealed class ReActionStack
{
    public string Name { get; set; } = string.Empty;
    public List<ReActionStackAction> Actions { get; set; } = [];
    public List<ReActionStackItem> Items { get; set; } = [];
    public uint ModifierKeys { get; set; }
    public bool BlockOriginal { get; set; }
    public bool CheckRange { get; set; }
    public bool CheckCooldown { get; set; }
}

/// <summary>Replaces an action and its target with another one from a user-defined stack.</summary>
internal sealed unsafe class ReActionExActionStacksTweak : ReActionExTweak
{
    public const string FeatureId = "ActionStacks";

    private static readonly (uint Value, string Name)[] ModifierOptions =
    [
        (0, "None"),
        (1, "Shift"),
        (2, "Ctrl"),
        (4, "Alt"),
        (3, "Shift+Ctrl"),
        (5, "Shift+Alt"),
        (6, "Ctrl+Alt"),
        (7, "Shift+Ctrl+Alt"),
        (9, "Exactly Shift"),
        (10, "Exactly Ctrl"),
        (12, "Exactly Alt"),
        (11, "Exactly Shift+Ctrl"),
        (13, "Exactly Shift+Alt"),
        (14, "Exactly Ctrl+Alt"),
        (15, "Exactly Shift+Ctrl+Alt"),
    ];

    private readonly List<ReActionStack> _stacks = [];

    public ReActionExActionStacksTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Action stacks";

    public override string Description =>
        "Replaces an action and target with another action or target when a stack matches.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        LoadStacks();
        Core.PreActionStack += OnPreActionStack;
    }

    protected override void OnDisable()
    {
        Core.PreActionStack -= OnPreActionStack;
    }

    private void LoadStacks()
    {
        _stacks.Clear();
        if (Config["Stacks"] is not JArray array)
            return;

        try
        {
            _stacks.AddRange(array.ToObject<List<ReActionStack>>() ?? []);
        }
        catch (JsonException ex)
        {
            Context.PluginLog.Warning(ex, "ReActionEX: the stored action stacks could not be read and were reset.");
        }
    }

    private void SaveStacks()
    {
        Config["Stacks"] = JToken.FromObject(_stacks);
        SaveConfig();
    }

    private void OnPreActionStack(ActionManager* actionManager, ref ActionType actionType, ref uint actionId,
        ref uint adjustedActionId, ref ulong targetId, uint param, uint useType, ref int pvp, ref bool? result)
    {
        if (useType != 0 || actionType != ActionType.Action || !Core.ActionSheet.TryGetValue(adjustedActionId, out var action))
            return;

        var currentActionId = adjustedActionId;
        var modifierKeys = GetModifierKeys();
        foreach (var stack in _stacks)
        {
            var exactMatch = (stack.ModifierKeys & 8) != 0;
            if (exactMatch
                    ? stack.ModifierKeys != modifierKeys
                    : (stack.ModifierKeys & modifierKeys) != stack.ModifierKeys)
                continue;

            if (!stack.Actions.Any(stackAction =>
                    stackAction.ID == 0
                    || (stackAction.ID == 1 && action.CanTargetHostile)
                    || (stackAction.ID == 2 && (action.CanTargetAlly || action.CanTargetParty))
                    || (stackAction.UseAdjustedID
                        ? ReActionExCore.Manager->GetAdjustedActionId(stackAction.ID)
                        : stackAction.ID) == currentActionId))
                continue;

            if (!CheckActionStack(adjustedActionId, stack, out var newAction, out var newTarget))
            {
                if (stack.BlockOriginal)
                    result = false;
                break;
            }

            actionId = newAction;
            adjustedActionId = newAction;
            targetId = newTarget;
            break;
        }
    }

    private bool CheckActionStack(uint id, ReActionStack stack, out uint action, out ulong target)
    {
        action = 0;
        target = ReActionExCore.InvalidObjectId;

        var actionManager = ReActionExCore.Manager;
        foreach (var item in stack.Items)
        {
            var newId = item.ID != 0 ? actionManager->GetAdjustedActionId(item.ID) : id;
            var newTarget = ReActionExPronouns.GetObjectById(Context, item.TargetID);
            if (newTarget == null)
                continue;

            if (!Core.CanUseActionOnGameObject(newId, newTarget))
                continue;

            if (stack.CheckRange && Core.IsActionOutOfRange(newId, newTarget))
                continue;

            if (stack.CheckCooldown
                && actionManager->GetActionStatus(ActionType.Action, newId, Core.GetObjectId(newTarget), true, true) != 0)
                continue;

            action = newId;
            target = Core.GetObjectId(newTarget);
            return true;
        }

        return false;
    }

    private static uint GetModifierKeys()
    {
        var keys = 8u;
        var input = UIInputData.Instance();
        if (input == null)
            return keys;

        if (input->IsKeyHeld(16))
            keys |= 1;
        if (input->IsKeyHeld(17))
            keys |= 2;
        if (input->IsKeyHeld(18))
            keys |= 4;
        return keys;
    }

    public override void DrawSettings()
    {
        if (ImGui.Button("Add stack"))
        {
            _stacks.Add(new ReActionStack { Name = "New stack" });
            SaveStacks();
        }

        ReActionStack? toRemove = null;
        for (var i = 0; i < _stacks.Count; i++)
        {
            var stack = _stacks[i];
            ImGui.PushID($"ReActionStack{i}");

            var name = stack.Name;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.InputText("Name", ref name, 64))
            {
                stack.Name = name;
                SaveStacks();
            }

            ImGui.SameLine();
            if (ImGui.Button("Remove stack"))
                toRemove = stack;

            var modifierIndex = Array.FindIndex(ModifierOptions, option => option.Value == stack.ModifierKeys);
            if (modifierIndex < 0)
                modifierIndex = 0;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.BeginCombo("Modifier keys", ModifierOptions[modifierIndex].Name))
            {
                foreach (var option in ModifierOptions)
                {
                    if (!ImGui.Selectable(option.Name, option.Value == stack.ModifierKeys))
                        continue;

                    stack.ModifierKeys = option.Value;
                    SaveStacks();
                }

                ImGui.EndCombo();
            }

            ImGui.SameLine();
            var blockOriginal = stack.BlockOriginal;
            if (ImGui.Checkbox("Block original", ref blockOriginal))
            {
                stack.BlockOriginal = blockOriginal;
                SaveStacks();
            }

            ImGui.SameLine();
            var checkRange = stack.CheckRange;
            if (ImGui.Checkbox("Check range", ref checkRange))
            {
                stack.CheckRange = checkRange;
                SaveStacks();
            }

            ImGui.SameLine();
            var checkCooldown = stack.CheckCooldown;
            if (ImGui.Checkbox("Check cooldown", ref checkCooldown))
            {
                stack.CheckCooldown = checkCooldown;
                SaveStacks();
            }

            ImGui.TextUnformatted("Trigger actions (0 = any, 1 = hostile, 2 = ally/party):");
            ReActionStackAction? actionToRemove = null;
            foreach (var stackAction in stack.Actions)
            {
                ImGui.PushID($"stackAction{stackAction.ID}");
                var id = (int)stackAction.ID;
                ImGui.SetNextItemWidth(90f);
                if (ImGui.InputInt("##actionId", ref id))
                {
                    stackAction.ID = (uint)Math.Max(0, id);
                    SaveStacks();
                }

                ImGui.SameLine();
                var useAdjustedId = stackAction.UseAdjustedID;
                if (ImGui.Checkbox("Adjusted id", ref useAdjustedId))
                {
                    stackAction.UseAdjustedID = useAdjustedId;
                    SaveStacks();
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"))
                    actionToRemove = stackAction;
                ImGui.PopID();
            }

            if (actionToRemove != null)
            {
                stack.Actions.Remove(actionToRemove);
                SaveStacks();
            }

            if (ImGui.SmallButton("Add trigger action"))
            {
                stack.Actions.Add(new ReActionStackAction());
                SaveStacks();
            }

            ImGui.TextUnformatted("Replace with:");
            ReActionStackItem? itemToRemove = null;
            foreach (var item in stack.Items)
            {
                ImGui.PushID($"stackItem{item.ID}_{item.TargetID}");
                var id = (int)item.ID;
                ImGui.SetNextItemWidth(90f);
                if (ImGui.InputInt("Action id (0 = keep)", ref id))
                {
                    item.ID = (uint)Math.Max(0, id);
                    SaveStacks();
                }

                ImGui.SameLine();
                var targetName = ReActionExPronouns.Entries.FirstOrDefault(entry => entry.Id == item.TargetID).Name
                    ?? item.TargetID.ToString(CultureInfo.InvariantCulture);
                ImGui.SetNextItemWidth(180f);
                if (ImGui.BeginCombo("Target", targetName))
                {
                    foreach (var entry in ReActionExPronouns.Entries)
                    {
                        if (!ImGui.Selectable(entry.Name, entry.Id == item.TargetID))
                            continue;

                        item.TargetID = entry.Id;
                        SaveStacks();
                    }

                    ImGui.EndCombo();
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"))
                    itemToRemove = item;
                ImGui.PopID();
            }

            if (itemToRemove != null)
            {
                stack.Items.Remove(itemToRemove);
                SaveStacks();
            }

            if (ImGui.SmallButton("Add replacement"))
            {
                stack.Items.Add(new ReActionStackItem());
                SaveStacks();
            }

            ImGui.Separator();
            ImGui.PopID();
        }

        if (toRemove != null)
        {
            _stacks.Remove(toRemove);
            SaveStacks();
        }
    }
}
