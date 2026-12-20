using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.Interop;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.FateToolkit;

/// <summary>The FATE rule of a public event, mirroring the upstream helper enum.</summary>
internal enum FateRule : byte
{
    None = 0,
    Normal = 1,
    Collect = 2,
    Escort = 3,
    Defend = 4,
    EventFate = 5,
    Chase = 6,
    ConcertedWorks = 7,
    Fete = 8,
}

/// <summary>The FATE state, mirroring the values of the client's FateState enum.</summary>
internal enum FatePhase : byte
{
    Unknown = 0,
    Preparing = 3,
    Running = 4,
    Ending = 5,
    Ended = 7,
    Failed = 8,
}

/// <summary>A read-only snapshot of one overworld FATE.</summary>
internal readonly record struct FateSnapshot(
    uint Id,
    string Name,
    Vector3 Position,
    float Radius,
    int Progress,
    int Duration,
    float TimeRemaining,
    byte Level,
    bool HasBonus,
    FatePhase State,
    FateRule Rule)
{
    public bool IsPending => State == FatePhase.Running && TimeRemaining <= 0;
}

/// <summary>
/// Reads the FATEs of the current zone and applies the upstream filters and sort order.
/// The logic is kept free of UI and automation so it can be tested.
/// </summary>
internal static unsafe class FateTracker
{
    public const int MinTimeToPrioritise = 240;
    public const string OverworldTypeKey = "Normal";

    private static readonly uint[] TwistOfFateStatusIds = [1288, 1289];

    /// <summary>All overworld FATEs that have a loaded map position.</summary>
    public static List<FateSnapshot> Enumerate(FateManager* manager, Func<uint, string> nameLookup)
    {
        ArgumentNullException.ThrowIfNull(nameLookup);

        var result = new List<FateSnapshot>();
        if (manager is null)
            return result;

        ReadOnlySpan<Pointer<FateContext>> fates = manager->Fates;
        foreach (var pointer in fates)
        {
            var fate = pointer.Value;
            if (fate is null || fate->Location == Vector3.Zero)
                continue;

            result.Add(Create(fate, nameLookup));
        }

        return result;
    }

    public static FateSnapshot Create(FateContext* fate, Func<uint, string> nameLookup)
    {
        ArgumentNullException.ThrowIfNull(fate);
        ArgumentNullException.ThrowIfNull(nameLookup);

        return new FateSnapshot(
            fate->FateId,
            nameLookup(fate->FateId),
            fate->Location,
            fate->Radius,
            fate->Progress,
            fate->Duration,
            fate->StartTimeEpoch + fate->Duration - DateTimeOffset.Now.ToUnixTimeSeconds(),
            fate->Level,
            fate->IsBonus,
            (FatePhase)fate->State,
            (FateRule)fate->Rule);
    }

    public static FateSnapshot? Current(FateManager* manager, Func<uint, string> nameLookup)
    {
        if (manager is null || manager->CurrentFate is null)
            return null;

        return Create(manager->CurrentFate, nameLookup);
    }

    public static bool HasTwistOfFate(Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter? player)
        => player is not null && player.StatusList.Any(status => TwistOfFateStatusIds.Contains(status.StatusId));

    public static bool IsEligible(in FateSnapshot fate, FateToolkitSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (fate.Duration > settings.MaxDuration)
            return false;
        if (fate.Progress > settings.MaxProgress)
            return false;
        if (fate.TimeRemaining >= 0 && fate.TimeRemaining <= settings.MinTimeRemaining)
            return false;
        if (settings.Blacklist.TryGetValue(OverworldTypeKey, out var ids) && ids.Contains(fate.Id))
            return false;
        if (settings.BlacklistedRules.Contains(fate.Rule.ToString()))
            return false;
        if (fate.Level < settings.MinLevel || fate.Level > settings.MaxLevel)
            return false;
        if (fate.IsPending)
            return false;

        return true;
    }

    public static IOrderedEnumerable<FateSnapshot> ApplySortOrder(
        IEnumerable<FateSnapshot> source,
        IReadOnlyList<FateSortOrder> sortOrder,
        Vector3 playerPosition,
        bool hasTwistOfFate)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sortOrder);

        if (sortOrder.Count == 0)
            return source.OrderBy(_ => 0);

        IOrderedEnumerable<FateSnapshot>? ordered = null;
        foreach (var sort in sortOrder)
        {
            var key = KeySelector(sort.Criteria, playerPosition, hasTwistOfFate);
            ordered = ordered is null
                ? sort.Descending ? source.OrderByDescending(key) : source.OrderBy(key)
                : sort.Descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key);
        }

        return ordered ?? source.OrderBy(_ => 0);
    }

    private static Func<FateSnapshot, IComparable> KeySelector(
        FateSortCriteria criteria,
        Vector3 playerPosition,
        bool hasTwistOfFate)
    {
        return criteria switch
        {
            FateSortCriteria.HasBonusWithTwist => fate => fate.HasBonus && hasTwistOfFate,
            FateSortCriteria.Progress => fate => fate.Progress,
            FateSortCriteria.HasBonus => fate => fate.HasBonus,
            // Unactivated FATEs report a negative time; treat them as non-urgent.
            FateSortCriteria.TimeRemainingUrgent => fate => fate.TimeRemaining is >= 0 and < MinTimeToPrioritise,
            FateSortCriteria.Distance => fate => Vector3.Distance(playerPosition, fate.Position),
            // Only rank by remaining time for active + urgent FATEs. Non-urgent and
            // unactivated FATEs tie here so later criteria (for example distance) can decide.
            FateSortCriteria.TimeRemaining => fate =>
                fate.TimeRemaining is >= 0 and < MinTimeToPrioritise ? fate.TimeRemaining : MinTimeToPrioritise,
            FateSortCriteria.Level => fate => fate.Level,
            FateSortCriteria.Name => fate => fate.Name,
            _ => _ => 0,
        };
    }

    public static string FormatDisplayName(FateSnapshot fate, string format)
    {
        var value = string.IsNullOrWhiteSpace(format) ? FateToolkitSettings.DefaultDisplayNameFormat : format;
        var time = fate.TimeRemaining >= 0
            ? TimeSpan.FromSeconds(fate.TimeRemaining).ToString(@"mm\:ss", CultureInfo.InvariantCulture)
            : "∞";

        return value
            .Replace("{Level}", fate.Level.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{Name}", fate.Name, StringComparison.Ordinal)
            .Replace("{Id}", fate.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{Progress}", fate.Progress.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{TimeRemaining}", time, StringComparison.Ordinal)
            .Replace("{State}", fate.State.ToString(), StringComparison.Ordinal);
    }
}
