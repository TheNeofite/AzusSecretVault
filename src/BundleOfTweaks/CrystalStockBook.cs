using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// The remembered crystal stock of one character, item by item (shards, crystals and clusters
/// of every element). The game only loads the inventory of the logged-in character, so every
/// character is recorded while it is logged in and the values are persisted for the overview.
/// </summary>
internal sealed record CrystalStock(
    ulong ContentId,
    string Name,
    string World,
    IReadOnlyDictionary<uint, long> Items,
    DateTimeOffset Updated)
{
    public long Total => Items.Values.Sum();

    /// <summary>The individual crystal types above the display threshold, lowest item id first.</summary>
    public IEnumerable<KeyValuePair<uint, long>> EntriesAboveThreshold()
        => Items
            .Where(pair => pair.Value > CrystalStockBook.DisplayThreshold)
            .OrderBy(pair => pair.Key);
}

/// <summary>
/// JSON backed store for the per-character crystal counts inside one tweak configuration.
/// Only characters above <see cref="DisplayThreshold"/> are listed in the overview.
/// </summary>
internal sealed class CrystalStockBook
{
    /// <summary>Only characters with more than this many of a single crystal type are shown.</summary>
    public const int DisplayThreshold = 9000;

    private const string EntriesKey = "Characters";
    private const string ItemsKey = "Items";

    private readonly JObject _config;

    public CrystalStockBook(JObject config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
    }

    /// <summary>
    /// Stores the current counts of one character. Returns true when the stored entry changed,
    /// so the caller only saves the configuration when there is something new.
    /// </summary>
    public bool Record(
        ulong contentId,
        string name,
        string world,
        IReadOnlyDictionary<uint, long> items,
        DateTimeOffset updated)
    {
        if (contentId == 0)
            return false;

        ArgumentNullException.ThrowIfNull(items);

        var entries = Entries;
        var key = contentId.ToString(CultureInfo.InvariantCulture);
        if (entries[key] is JObject existing
            && string.Equals(existing.Value<string>("Name"), name, StringComparison.Ordinal)
            && string.Equals(existing.Value<string>("World"), world, StringComparison.Ordinal)
            && SameItems(existing[ItemsKey] as JObject, items))
        {
            return false;
        }

        var storedItems = new JObject();
        foreach (var (itemId, count) in Normalize(items))
            storedItems[itemId.ToString(CultureInfo.InvariantCulture)] = count;

        entries[key] = new JObject
        {
            ["Name"] = name,
            ["World"] = world,
            [ItemsKey] = storedItems,
            ["Updated"] = updated.ToUnixTimeSeconds(),
        };
        return true;
    }

    /// <summary>Every recorded character, highest crystal count first.</summary>
    public IReadOnlyList<CrystalStock> All()
    {
        var result = new List<CrystalStock>();
        if (_config[EntriesKey] is not JObject entries)
            return result;

        foreach (var property in entries.Properties())
        {
            if (property.Value is not JObject entry)
                continue;

            if (!ulong.TryParse(property.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var contentId))
                continue;

            var items = new Dictionary<uint, long>();
            if (entry[ItemsKey] is JObject storedItems)
            {
                foreach (var item in storedItems.Properties())
                {
                    if (uint.TryParse(item.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var itemId)
                        && item.Value.Type == JTokenType.Integer
                        && item.Value.Value<long>() > 0)
                    {
                        items[itemId] = item.Value.Value<long>();
                    }
                }
            }

            result.Add(new CrystalStock(
                contentId,
                entry.Value<string>("Name") ?? string.Empty,
                entry.Value<string>("World") ?? string.Empty,
                items,
                DateTimeOffset.FromUnixTimeSeconds(entry.Value<long?>("Updated") ?? 0)));
        }

        return result.OrderByDescending(stock => stock.Total).ToList();
    }

    /// <summary>
    /// The characters with at least one crystal type above <see cref="DisplayThreshold"/>.
    /// </summary>
    public IReadOnlyList<CrystalStock> AboveThreshold()
        => All().Where(stock => stock.Items.Values.Any(count => count > DisplayThreshold)).ToList();

    public void Clear() => _config.Remove(EntriesKey);

    private JObject Entries
    {
        get
        {
            if (_config[EntriesKey] is JObject existing)
                return existing;

            var created = new JObject();
            _config[EntriesKey] = created;
            return created;
        }
    }

    private static IEnumerable<(uint ItemId, long Count)> Normalize(IReadOnlyDictionary<uint, long> items)
        => items.Where(pair => pair.Value > 0).OrderBy(pair => pair.Key).Select(pair => (pair.Key, pair.Value));

    private static bool SameItems(JObject? stored, IReadOnlyDictionary<uint, long> items)
    {
        if (stored is null)
            return false;

        var normalized = Normalize(items).ToList();
        if (stored.Count != normalized.Count)
            return false;

        foreach (var (itemId, count) in normalized)
        {
            var token = stored[itemId.ToString(CultureInfo.InvariantCulture)];
            if (token is null || token.Type != JTokenType.Integer || token.Value<long>() != count)
                return false;
        }

        return true;
    }
}
