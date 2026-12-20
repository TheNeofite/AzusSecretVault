using System.Collections.ObjectModel;

namespace AzusSecretVault.Core;

/// <summary>Pure helpers for the user-defined display order of the modules.</summary>
public static class ModuleOrdering
{
    /// <summary>The fixed display order of the module categories. Unknown categories come last.</summary>
    public static readonly string[] CategoryOrder = ["Vault", "Tweaks"];

    /// <summary>The display rank of a category; lower ranks are shown first.</summary>
    public static int CategoryRank(string? category)
    {
        var index = Array.IndexOf(CategoryOrder, category?.Trim() ?? string.Empty);
        return index < 0 ? CategoryOrder.Length : index;
    }

    /// <summary>Removes empty entries and duplicates, keeping the first occurrence.</summary>
    public static Collection<string> Normalize(IEnumerable<string>? ids)
    {
        var result = new Collection<string>();
        if (ids is null)
            return result;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                continue;

            result.Add(id);
        }

        return result;
    }

    /// <summary>
    /// Returns <paramref name="ids"/> in stored order. Ids that are not in the stored order keep
    /// their original relative position at the end.
    /// </summary>
    public static Collection<string> Apply(IReadOnlyList<string>? storedOrder, IEnumerable<string> ids)
    {
        var all = ids.Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
        var order = Normalize(storedOrder);
        if (order.Count == 0)
            return new Collection<string>(all);

        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < order.Count; i++)
            ranks.TryAdd(order[i], i);

        return new Collection<string>(all
            .Select((id, index) => (
                id,
                index,
                rank: ranks.TryGetValue(id, out var rank) ? rank : int.MaxValue))
            .OrderBy(entry => entry.rank)
            .ThenBy(entry => entry.index)
            .Select(entry => entry.id)
            .ToList());
    }

    /// <summary>
    /// Moves <paramref name="movedId"/> in front of or behind <paramref name="targetId"/>.
    /// Unknown ids leave the order unchanged.
    /// </summary>
    public static Collection<string> Move(
        IReadOnlyList<string> order,
        string movedId,
        string targetId,
        bool insertAfter)
    {
        var result = order.ToList();
        if (string.Equals(movedId, targetId, StringComparison.Ordinal))
            return new Collection<string>(result);

        var from = result.IndexOf(movedId);
        if (from < 0)
            return new Collection<string>(result);

        result.RemoveAt(from);
        var target = result.IndexOf(targetId);
        if (target < 0)
        {
            result.Insert(from, movedId);
            return new Collection<string>(result);
        }

        result.Insert(insertAfter ? target + 1 : target, movedId);
        return new Collection<string>(result);
    }
}
