using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.FateToolkit;

/// <summary>The subset of the upstream grind modes the Vault hosts.</summary>
internal interface IFateGrindMode
{
    string DisplayName { get; }

    int UiPriority => 0;

    IReadOnlySet<uint>? GetAllowedZones();

    bool IsComplete(FateKitRunningState state);

    string? GetRemainingDisplay(FateKitRunningState state);

    IEnumerable<ZoneItemTarget>? GetZoneItemTargets(FateKitRunningState? state = null);
}

/// <summary>The state a grind mode may inspect.</summary>
internal interface FateKitRunningState
{
    int CompletedCount { get; }
    int? RunUntilCompleted { get; }
    int? RemainingUntilCompleted { get; }
    bool CanSpendGemstones { get; }
}

/// <summary>One zone/item goal: farm the item in the listed zones.</summary>
internal readonly record struct ItemZoneGoal(uint ItemId, IReadOnlyList<uint> Zones, int? FixedRequired = null);

/// <summary>A zone that still needs an item for the active grind mode.</summary>
internal record struct ZoneItemTarget(uint TerritoryId, uint ItemId, int RequiredCount)
{
    public bool IsComplete { get; set; }
}

internal enum ZoneItemGoalKind
{
    FixedPerItem,
    PerRelicRemaining,
}

internal static unsafe class FateGrindModes
{
    public const string NoneDisplayName = "None";
    public const string GemstonesDisplayName = "Gemstones";

    public static IReadOnlyList<IFateGrindMode> All { get; } = Build();

    public static IFateGrindMode GetByDisplayName(string? displayName)
        => All.FirstOrDefault(mode => string.Equals(mode.DisplayName, displayName, StringComparison.Ordinal)) ?? None;

    public static IFateGrindMode None => All[0];

    private static IReadOnlyList<IFateGrindMode> Build()
    {
        var zeniths = RelicItemsByStep(2);
        var animateds = RelicsByQuestRow(3);
        var augmented = RelicsByQuestRow(17);

        return
        [
            new NoneGrindMode(),
            new GemstoneGrindMode(),

            new ZoneItemGrindMode
            {
                DisplayName = "Atma (Zodiac)",
                Goals =
                [
                    new(7851, [148]), new(7852, [146]), new(7853, [139]), new(7854, [152]),
                    new(7855, [145]), new(7856, [134]), new(7857, [140]), new(7858, [180]),
                    new(7859, [135]), new(7860, [154]), new(7861, [141]), new(7862, [138]),
                ],
                Kind = ZoneItemGoalKind.PerRelicRemaining,
                PerRelic = (1, Math.Max(0, zeniths.Count - 1)), // subtract pld shield
                RelicItemIds = zeniths,
                IsAvailable = () => AnyEquipped(zeniths),
                UnavailableMessage = "Need relic equipped!",
            },
            new ZoneItemGrindMode
            {
                DisplayName = "Luminous Crystals (Anima)",
                Goals =
                [
                    new(13569, [397]), new(13570, [401]), new(13571, [402]),
                    new(13572, [398]), new(13573, [400]), new(13574, [399]),
                ],
                Kind = ZoneItemGoalKind.PerRelicRemaining,
                PerRelic = (1, Math.Max(0, animateds.Count - 1)), // subtract pld shield
                RelicItemIds = animateds,
            },
            new ZoneItemGrindMode
            {
                DisplayName = "Memories (Resistance)",
                Goals =
                [
                    new(31573, [397, 401]), // Coerthas Western Highlands, Sea of Clouds
                    new(31574, [398, 400]), // Dravanian Forelands, Churning Mists
                    new(31575, [399, 402]), // Dravanian Hinterlands, Azys Lla
                ],
                Kind = ZoneItemGoalKind.PerRelicRemaining,
                PerRelic = (20, Math.Max(0, augmented.Count - 1)), // subtract pld shield
                RelicItemIds = augmented,
            },
            new ZoneItemGrindMode
            {
                DisplayName = "Law's Order (Resistance)",
                Goals =
                [
                    new(32957, [612, 620, 621], 18), // Fringes, Peaks, Lochs
                    new(32958, [613, 614, 622], 18), // Ruby Sea, Yanxia, Azim Steppe
                ],
                IsAvailable = () => QuestAccepted(69575), // The Resistance Remembers
                IsFullyDone = () => QuestComplete(69575),
                UnavailableMessage = $"Need quest {QuestName(69575)}",
            },
            new ZoneItemGrindMode
            {
                DisplayName = "Demiatmas (Phantom)",
                Goals =
                [
                    new(47744, [1187], 3), // Urqopacha
                    new(47745, [1188], 3), // Kozama'uka
                    new(47746, [1189], 3), // Yak T'el
                    new(47747, [1190], 3), // Shaaloani
                    new(47748, [1191], 3), // Heritage Found
                    new(47749, [1192], 3), // Living Memory
                ],
                IsAvailable = () => QuestAccepted(70855), // Arcane Artistry
                IsFullyDone = () => QuestComplete(70855),
                UnavailableMessage = $"Need quest {QuestName(70855)}",
            },
            new ZoneItemGrindMode
            {
                DisplayName = "Paste (Phantom)",
                Goals =
                [
                    new(50059, [.. OverworldZonesOfExpansion(5)], 1200),
                ],
                IsAvailable = () => QuestAccepted(70991), // In Pursuit of Perfection
                IsFullyDone = () => QuestComplete(70991),
                UnavailableMessage = $"Need quest {QuestName(70991)}",
            },
        ];
    }

    private static bool QuestAccepted(uint questId)
    {
        var manager = QuestManager.Instance();
        return manager is not null && manager->IsQuestAccepted(questId);
    }

    private static bool QuestComplete(uint questId) => QuestManager.IsQuestComplete(questId);

    private static string QuestName(uint questId)
        => Plugin.DataManager.GetExcelSheet<Quest>().TryGetRow(questId, out var row)
            ? row.Name.ToString()
            : questId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static List<uint> OverworldZonesOfExpansion(uint expansion)
        => [.. Plugin.DataManager.GetExcelSheet<TerritoryType>()
            .Where(row => row.IsInUse
                && !row.IsPvpZone
                && row.TerritoryIntendedUse.RowId is 1
                && row.ExVersion.RowId == expansion)
            .Select(row => row.RowId)];

    private static List<uint> RelicItemsByStep(uint step)
    {
        var sheet = Plugin.DataManager.GetExcelSheet<RelicItem>();
        if (!sheet.TryGetRow(step - 1, out var row))
            return [];

        return
        [
            row.GladiatorItem.RowId,
            row.PugilistItem.RowId,
            row.MarauderItem.RowId,
            row.LancerItem.RowId,
            row.ArcherItem.RowId,
            row.ConjurerItem.RowId,
            row.ThaumaturgeItem.RowId,
            row.ArcanistSMNItem.RowId,
            row.ArcanistSCHItem.RowId,
            row.ShieldItem.RowId,
            row.RogueItem.RowId,
        ];
    }

    private static List<uint> RelicsByQuestRow(uint rowId)
    {
        var result = new List<uint>();
        var sheet = Plugin.DataManager.GetSubrowExcelSheet<QuestClassJobReward>();
        if (!sheet.TryGetRow(rowId, out var subrows))
            return result;

        foreach (var subrow in subrows)
        {
            foreach (var reward in subrow.RewardItem)
            {
                if (reward.RowId == 0)
                    break;
                result.Add(reward.RowId);
            }
        }

        return result;
    }

    private static bool AnyEquipped(List<uint> itemIds)
    {
        var manager = InventoryManager.Instance();
        if (manager is null || itemIds.Count == 0)
            return false;

        var container = manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (container is null)
            return false;

        for (var slot = 0; slot < container->Size; slot++)
        {
            var item = container->GetInventorySlot(slot);
            if (item is not null && itemIds.Contains(item->ItemId))
                return true;
        }

        return false;
    }
}

internal sealed class NoneGrindMode : IFateGrindMode
{
    public string DisplayName => FateGrindModes.NoneDisplayName;

    public int UiPriority => -1;

    public IReadOnlySet<uint>? GetAllowedZones() => null;

    public bool IsComplete(FateKitRunningState state) => false;

    public string? GetRemainingDisplay(FateKitRunningState state)
        => state.RemainingUntilCompleted is { } remaining && remaining > 0 ? $"{remaining} FATEs" : null;

    public IEnumerable<ZoneItemTarget>? GetZoneItemTargets(FateKitRunningState? state = null) => null;
}

internal sealed unsafe class GemstoneGrindMode : IFateGrindMode
{
    private const uint BicolorGemstone = 26807;
    private const uint SpendThreshold = 1400;

    /// <summary>The currency cap; the inventory stack size is much larger and not the limit.</summary>
    private const uint GemstoneCap = 1500;

    public string DisplayName => FateGrindModes.GemstonesDisplayName;

    public IReadOnlySet<uint>? GetAllowedZones() => null;

    public bool IsComplete(FateKitRunningState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return IsCapped && !state.CanSpendGemstones;
    }

    public string? GetRemainingDisplay(FateKitRunningState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var remaining = GetGemstoneRemaining();
        if (remaining > 0)
            return $"{remaining} left";

        return state.CanSpendGemstones ? "Capped (spending)" : "Capped";
    }

    public IEnumerable<ZoneItemTarget>? GetZoneItemTargets(FateKitRunningState? state = null) => null;

    internal static bool IsCapped => GetGemstoneCount() >= GemstoneCap;

    internal static bool ShouldSpend
    {
        get
        {
            var manager = CurrencyManager.Instance();
            return manager is not null && manager->GetItemCount(BicolorGemstone) >= SpendThreshold;
        }
    }

    private static uint GetGemstoneRemaining()
    {
        var count = GetGemstoneCount();
        return count >= GemstoneCap ? 0 : GemstoneCap - count;
    }

    private static uint GetGemstoneCount()
    {
        var manager = CurrencyManager.Instance();
        return manager is null ? 0 : (uint)Math.Max(0, manager->GetItemCount(BicolorGemstone));
    }
}

/// <summary>Farms a relic-stage item in the zones the upstream mode defines.</summary>
internal sealed unsafe class ZoneItemGrindMode : IFateGrindMode
{
    public required string DisplayName { get; init; }

    public int UiPriority { get; init; } = 100;

    public required IReadOnlyList<ItemZoneGoal> Goals { get; init; }

    public ZoneItemGoalKind Kind { get; init; } = ZoneItemGoalKind.FixedPerItem;

    public (int PerRelic, int TotalRelics)? PerRelic { get; init; }

    public IReadOnlyList<uint>? RelicItemIds { get; init; }

    public Func<bool>? IsAvailable { get; init; }

    public Func<bool>? IsFullyDone { get; init; }

    public string? UnavailableMessage { get; init; }

    public IReadOnlySet<uint>? GetAllowedZones()
        => Goals.SelectMany(goal => goal.Zones).Where(id => id != 0).ToHashSet();

    public bool IsComplete(FateKitRunningState state)
    {
        if (IsFullyDone?.Invoke() ?? false)
            return true;
        if (!(IsAvailable?.Invoke() ?? true))
            return false;

        foreach (var goal in Goals)
        {
            if (GetItemCount(goal.ItemId) < GetEffectiveRequired(goal))
                return false;
        }

        return true;
    }

    public string? GetRemainingDisplay(FateKitRunningState state)
    {
        if (IsComplete(state))
            return "Done";
        if (!(IsAvailable?.Invoke() ?? true))
            return UnavailableMessage ?? "Unavailable";

        var total = Goals.Sum(goal => Math.Max(0, GetEffectiveRequired(goal) - GetItemCount(goal.ItemId)));
        return total == 0 ? null : $"{total} left";
    }

    public IEnumerable<ZoneItemTarget>? GetZoneItemTargets(FateKitRunningState? state = null)
    {
        foreach (var goal in Goals)
        {
            var total = GetEffectiveRequired(goal);
            if (total <= 0)
                continue;

            var remaining = Math.Max(0, total - GetItemCount(goal.ItemId));
            if (remaining <= 0)
                continue;

            foreach (var territoryId in goal.Zones.Where(id => id != 0))
                yield return new ZoneItemTarget(territoryId, goal.ItemId, total);
        }
    }

    private int GetEffectiveRequired(ItemZoneGoal goal)
    {
        if (Kind == ZoneItemGoalKind.PerRelicRemaining && PerRelic is (var per, var totalRelics))
        {
            var done = GetRelicsCompletedForStep(RelicItemIds);
            return Math.Max(0, (totalRelics - done) * per);
        }

        return goal.FixedRequired ?? 0;
    }

    /// <summary>
    /// Returns how many relics of this step are already complete. The upstream implementation
    /// is a TODO that always returns false, so the same conservative value is used here.
    /// </summary>
    private static int GetRelicsCompletedForStep(IReadOnlyList<uint>? relicItemIds)
        => relicItemIds is { Count: > 0 } ? relicItemIds.Count(IsRelicStepComplete) : 0;

    private static bool IsRelicStepComplete(uint relicItemId) => false;

    private static int GetItemCount(uint itemId)
    {
        var manager = InventoryManager.Instance();
        return manager is null ? 0 : manager->GetInventoryItemCount(itemId);
    }
}
