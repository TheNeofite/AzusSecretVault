using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.Dropbox;

/// <summary>One player/gil entry of the original Dropbox trade queue.</summary>
internal sealed class DropboxTradeQueueEntry
{
    public string Player { get; set; } = string.Empty;
    public int Gil { get; set; }
}

/// <summary>The original Dropbox configuration stored in this module's isolated settings object.</summary>
internal sealed class DropboxSettings
{
    public const int DefaultDelay = 1000;
    public const int MaxDelay = 10_000;
    public const int MaxGilPerTrade = 1_000_000;

    public int Delay { get; set; } = DefaultDelay;
    public bool NoOp { get; set; }
    public bool AutoConfirm5 { get; set; }
    public int AutoConfirmGil { get; set; }
    public bool Silent { get; set; }
    public bool PermanentActive { get; set; }
    public bool Active { get; set; }
    public List<DropboxTradeQueueEntry> TradeQueue { get; set; } = [];

    /// <summary>
    /// Reads the fields understood by this module. Original metadata such as <c>$type</c> or
    /// <c>Version</c> and fields of newer Dropbox versions are deliberately ignored.
    /// </summary>
    public static DropboxSettings Load(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var settings = new DropboxSettings
        {
            Delay = ReadInt(source, nameof(Delay)) ?? DefaultDelay,
            NoOp = ReadBool(source, nameof(NoOp)),
            AutoConfirm5 = ReadBool(source, nameof(AutoConfirm5)),
            AutoConfirmGil = ReadInt(source, nameof(AutoConfirmGil)) ?? 0,
            Silent = ReadBool(source, nameof(Silent)),
            PermanentActive = ReadBool(source, nameof(PermanentActive)),
            Active = ReadBool(source, nameof(Active)),
        };

        if (source[nameof(TradeQueue)] is JArray queue)
        {
            foreach (var token in queue)
            {
                if (token is not JObject entry)
                    continue;

                settings.TradeQueue.Add(new DropboxTradeQueueEntry
                {
                    Player = entry[nameof(DropboxTradeQueueEntry.Player)]?.Type == JTokenType.String
                        ? entry.Value<string>(nameof(DropboxTradeQueueEntry.Player)) ?? string.Empty
                        : string.Empty,
                    Gil = entry[nameof(DropboxTradeQueueEntry.Gil)]?.Type == JTokenType.Integer
                        ? entry.Value<int>(nameof(DropboxTradeQueueEntry.Gil))
                        : 0,
                });
            }
        }

        settings.Normalize();
        return settings;
    }

    public void SaveTo(JObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        Normalize();
        target[nameof(Delay)] = Delay;
        target[nameof(NoOp)] = NoOp;
        target[nameof(AutoConfirm5)] = AutoConfirm5;
        target[nameof(AutoConfirmGil)] = AutoConfirmGil;
        target[nameof(Silent)] = Silent;
        target[nameof(PermanentActive)] = PermanentActive;
        target[nameof(Active)] = Active;

        var queue = new JArray();
        foreach (var entry in TradeQueue)
        {
            queue.Add(new JObject
            {
                [nameof(DropboxTradeQueueEntry.Player)] = entry.Player,
                [nameof(DropboxTradeQueueEntry.Gil)] = entry.Gil,
            });
        }

        target[nameof(TradeQueue)] = queue;
    }

    /// <summary>Clamps values to the ranges the original UI allows and drops unusable queue entries.</summary>
    public void Normalize()
    {
        Delay = Math.Clamp(Delay, 0, MaxDelay);
        AutoConfirmGil = Math.Clamp(AutoConfirmGil, 0, MaxGilPerTrade);

        var normalized = new List<DropboxTradeQueueEntry>(TradeQueue.Count);
        foreach (var entry in TradeQueue)
        {
            if (entry is null)
                continue;

            entry.Player = entry.Player.Trim();
            entry.Gil = Math.Clamp(entry.Gil, 0, MaxGilPerTrade);

            // An entry without a player can never be traded with and would block the queue.
            if (entry.Player.Length == 0)
                continue;

            normalized.Add(entry);
        }

        TradeQueue = normalized;
    }

    private static int? ReadInt(JObject source, string key)
    {
        var token = source[key];
        if (token is null || token.Type != JTokenType.Integer)
            return null;

        try
        {
            return token.Value<int>();
        }
#pragma warning disable CA1031 // A malformed original value falls back to the default.
        catch (Exception)
        {
            return null;
        }
#pragma warning restore CA1031
    }

    private static bool ReadBool(JObject source, string key)
    {
        var token = source[key];
        return token is not null && token.Type == JTokenType.Boolean && token.Value<bool>();
    }
}
