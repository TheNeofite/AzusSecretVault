using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.Viwi.Workshoppa;

/// <summary>Merges split inventory stacks of one item by moving slots in a paced queue.</summary>
internal sealed unsafe class WorkshoppaStackMergeRunner : IDisposable
{
    private readonly IFramework _framework;
    private readonly Func<bool> _canOperate;
    private readonly int _moveDelayMs;
    private readonly Queue<MoveOp> _queue = new();
    private DateTime _nextMoveAtUtc = DateTime.MinValue;

    public WorkshoppaStackMergeRunner(IFramework framework, Func<bool> canOperate, int moveDelayMs = 175)
    {
        _framework = framework;
        _canOperate = canOperate;
        _moveDelayMs = Math.Max(50, moveDelayMs);
        _framework.Update += OnFrameworkUpdate;
    }

    public bool IsRunning => _queue.Count > 0;

    public void Dispose()
    {
        _framework.Update -= OnFrameworkUpdate;
        _queue.Clear();
    }

    public bool TryStartMergeForItem(uint itemId)
    {
        if (IsRunning)
            return false;

        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return false;

        var plan = BuildPlanForItem(inventory, itemId);
        if (plan.Count == 0)
            return false;

        foreach (var op in plan)
            _queue.Enqueue(op);

        _nextMoveAtUtc = DateTime.UtcNow;
        return true;
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (_queue.Count == 0)
            return;

        var now = DateTime.UtcNow;
        if (now < _nextMoveAtUtc || !_canOperate())
            return;

        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return;

        var op = _queue.Dequeue();
        inventory->MoveItemSlot(op.SourceContainer, op.SourceSlot, op.TargetContainer, op.TargetSlot, true);
        _nextMoveAtUtc = now.AddMilliseconds(_moveDelayMs);
    }

    private static List<MoveOp> BuildPlanForItem(InventoryManager* inventory, uint itemId)
    {
        const uint maxStack = 999;

        var bagTypes = new[]
        {
            InventoryType.Inventory1,
            InventoryType.Inventory2,
            InventoryType.Inventory3,
            InventoryType.Inventory4,
        };

        var stacks = new List<ItemStackRef>();
        foreach (var type in bagTypes)
        {
            var container = inventory->GetInventoryContainer(type);
            if (container == null)
                continue;

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = container->GetInventorySlot(slot);
                if (item == null || item->ItemId == 0 || item->ItemId != itemId)
                    continue;

                if (item->Flags.HasFlag(InventoryItem.ItemFlags.Collectable))
                    continue;

                var quantity = (uint)item->Quantity;
                if (quantity == 0)
                    continue;

                stacks.Add(new ItemStackRef(type, (ushort)slot, quantity, item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality)));
            }
        }

        if (stacks.Count < 2)
            return [];

        var groups = stacks.GroupBy(s => s.IsHq)
            .Select(g => new
            {
                List = g.ToList(),
                PartialCount = g.Count(x => x.Quantity < maxStack),
                Total = g.Sum(x => (long)x.Quantity),
            })
            .Where(g => g.List.Count > 1)
            .OrderByDescending(g => g.PartialCount)
            .ThenByDescending(g => g.Total)
            .ToList();

        if (groups.Count == 0)
            return [];

        var plan = new List<MoveOp>();
        foreach (var group in groups)
            plan.AddRange(BuildPlanForList(group.List));

        return plan;
    }

    private static List<MoveOp> BuildPlanForList(List<ItemStackRef> list)
    {
        const uint maxStack = 999;

        var stacks = list
            .Where(s => s.Quantity > 0)
            .OrderBy(s => ContainerSortKey(s.Container))
            .ThenBy(s => s.Slot)
            .ToList();

        if (stacks.Count < 2)
            return [];

        var simulated = stacks.ToDictionary(s => (s.Container, s.Slot), s => s.Quantity);
        var plan = new List<MoveOp>();

        // Fill every stack in slot order: once a target is full, the next partial stack
        // becomes the target, so all split stacks are merged and not only the first one.
        for (var targetIndex = 0; targetIndex < stacks.Count; targetIndex++)
        {
            var target = stacks[targetIndex];
            var targetKey = (target.Container, target.Slot);

            for (var sourceIndex = targetIndex + 1; sourceIndex < stacks.Count; sourceIndex++)
            {
                var targetQuantity = simulated[targetKey];
                if (targetQuantity >= maxStack)
                    break;

                var source = stacks[sourceIndex];
                var sourceKey = (source.Container, source.Slot);
                var sourceQuantity = simulated[sourceKey];
                if (sourceQuantity == 0)
                    continue;

                var amountMoved = Math.Min(maxStack - targetQuantity, sourceQuantity);
                if (amountMoved == 0)
                    continue;

                plan.Add(new MoveOp(source.Container, source.Slot, target.Container, target.Slot));
                simulated[sourceKey] -= amountMoved;
                simulated[targetKey] += amountMoved;
            }
        }

        return plan;
    }

    private static int ContainerSortKey(InventoryType type) => type switch
    {
        InventoryType.Inventory1 => 0,
        InventoryType.Inventory2 => 1,
        InventoryType.Inventory3 => 2,
        InventoryType.Inventory4 => 3,
        _ => 99,
    };

    private readonly record struct MoveOp(InventoryType SourceContainer, ushort SourceSlot, InventoryType TargetContainer, ushort TargetSlot);

    private readonly record struct ItemStackRef(InventoryType Container, ushort Slot, uint Quantity, bool IsHq);
}
