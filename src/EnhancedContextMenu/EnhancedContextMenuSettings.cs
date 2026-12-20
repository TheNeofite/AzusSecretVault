using Dalamud.Game.Gui.ContextMenu;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.EnhancedContextMenu;

/// <summary>Which side of the native menu the overlay opens toward.</summary>
internal enum ContextMenuPanelDirection
{
    Right,
    Left,
    Up,
    Down,
}

/// <summary>One discovered context menu entry. Callbacks are not stored.</summary>
internal sealed class ContextMenuEntryRecord
{
    public int MenuType { get; set; }
    public string Callback { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public bool Hidden { get; set; }
}

/// <summary>Persisted overlay appearance, entry visibility and capture state.</summary>
internal sealed class EnhancedContextMenuSettings
{
    public static readonly Vector4 DefaultBackground = new(87f / 255f, 85f / 255f, 87f / 255f, 230f / 255f);

    public static readonly Vector4 DefaultBackgroundActive = new(
        (255f * 0.22f + 87f * 0.78f) / 255f,
        (255f * 0.22f + 85f * 0.78f) / 255f,
        (255f * 0.22f + 87f * 0.78f) / 255f,
        1f);

    public static readonly Vector4 DefaultHeaderText = new(0.72f, 0.72f, 0.72f, 1f);
    public static readonly Vector4 DefaultBorder = new(120f / 255f, 120f / 255f, 120f / 255f, 0.8f);
    public static readonly Vector4 DefaultText = Vector4.One;
    public static readonly Vector4 DefaultTextActive = Vector4.One;

    public bool Active { get; set; } = true;
    public bool ShowHeader { get; set; } = true;
    public int FontSizePx { get; set; } = 16;
    public int FontScalePercent { get; set; } = 100;
    public int OffsetX { get; set; }
    public int OffsetY { get; set; }
    public ContextMenuPanelDirection Direction { get; set; } = ContextMenuPanelDirection.Right;
    public Vector4 Background { get; set; } = DefaultBackground;
    public Vector4 BackgroundActive { get; set; } = DefaultBackgroundActive;
    public Vector4 HeaderText { get; set; } = DefaultHeaderText;
    public Vector4 Border { get; set; } = DefaultBorder;
    public Vector4 Text { get; set; } = DefaultText;
    public Vector4 TextActive { get; set; } = DefaultTextActive;
    public bool OverridePluginTextColor { get; set; }
    public List<ContextMenuEntryRecord> Entries { get; set; } = [];

    /// <summary>Set when a remembered entry changed and the module should persist the settings.</summary>
    public bool Dirty { get; private set; }

    // The entry list is touched from the context-menu hook and from the settings UI; the
    // original guarded the same list with a lock.
    private readonly object _entriesGate = new();

    public static EnhancedContextMenuSettings Load(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var settings = new EnhancedContextMenuSettings
        {
            Active = ReadBool(source, nameof(Active), true),
            ShowHeader = ReadBool(source, nameof(ShowHeader), true),
            FontSizePx = ReadInt(source, nameof(FontSizePx)) ?? 16,
            FontScalePercent = ReadInt(source, nameof(FontScalePercent)) ?? 100,
            OffsetX = ReadInt(source, nameof(OffsetX)) ?? 0,
            OffsetY = ReadInt(source, nameof(OffsetY)) ?? 0,
            Direction = ReadEnum(source, nameof(Direction), ContextMenuPanelDirection.Right),
            Background = ReadColor(source, nameof(Background), DefaultBackground),
            BackgroundActive = ReadColor(source, nameof(BackgroundActive), DefaultBackgroundActive),
            HeaderText = ReadColor(source, nameof(HeaderText), DefaultHeaderText),
            Border = ReadColor(source, nameof(Border), DefaultBorder),
            Text = ReadColor(source, nameof(Text), DefaultText),
            TextActive = ReadColor(source, nameof(TextActive), DefaultTextActive),
            OverridePluginTextColor = ReadBool(source, nameof(OverridePluginTextColor), false),
        };

        if (source[nameof(Entries)] is JArray entries)
        {
            foreach (var token in entries)
            {
                if (token is not JObject entry)
                    continue;

                settings.Entries.Add(new ContextMenuEntryRecord
                {
                    MenuType = ReadInt(entry, nameof(ContextMenuEntryRecord.MenuType)) ?? 0,
                    Callback = ReadString(entry, nameof(ContextMenuEntryRecord.Callback)),
                    Name = ReadString(entry, nameof(ContextMenuEntryRecord.Name)),
                    Source = ReadString(entry, nameof(ContextMenuEntryRecord.Source)),
                    Hidden = ReadBool(entry, nameof(ContextMenuEntryRecord.Hidden), false),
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
        target[nameof(Active)] = Active;
        target[nameof(ShowHeader)] = ShowHeader;
        target[nameof(FontSizePx)] = FontSizePx;
        target[nameof(FontScalePercent)] = FontScalePercent;
        target[nameof(OffsetX)] = OffsetX;
        target[nameof(OffsetY)] = OffsetY;
        target[nameof(Direction)] = Direction.ToString();
        target[nameof(Background)] = WriteColor(Background);
        target[nameof(BackgroundActive)] = WriteColor(BackgroundActive);
        target[nameof(HeaderText)] = WriteColor(HeaderText);
        target[nameof(Border)] = WriteColor(Border);
        target[nameof(Text)] = WriteColor(Text);
        target[nameof(TextActive)] = WriteColor(TextActive);
        target[nameof(OverridePluginTextColor)] = OverridePluginTextColor;

        var entries = new JArray();
        foreach (var entry in Entries)
        {
            entries.Add(new JObject
            {
                [nameof(ContextMenuEntryRecord.MenuType)] = entry.MenuType,
                [nameof(ContextMenuEntryRecord.Callback)] = entry.Callback,
                [nameof(ContextMenuEntryRecord.Name)] = entry.Name,
                [nameof(ContextMenuEntryRecord.Source)] = entry.Source,
                [nameof(ContextMenuEntryRecord.Hidden)] = entry.Hidden,
            });
        }

        target[nameof(Entries)] = entries;
    }

    /// <summary>Clears the pending-save marker after the settings were persisted successfully.</summary>
    public void MarkSaved() => Dirty = false;

    public void Normalize()
    {
        FontSizePx = Math.Clamp(FontSizePx, 12, 32);
        FontScalePercent = Math.Clamp(FontScalePercent, 100, 300);
        OffsetX = Math.Clamp(OffsetX, -400, 400);
        OffsetY = Math.Clamp(OffsetY, -400, 400);
        if (!Enum.IsDefined(Direction))
            Direction = ContextMenuPanelDirection.Right;

        Background = ClampColor(Background);
        BackgroundActive = ClampColor(BackgroundActive);
        HeaderText = ClampColor(HeaderText);
        Border = ClampColor(Border);
        Text = ClampColor(Text);
        TextActive = ClampColor(TextActive);
        Entries ??= [];
        // The original drops entries without a callback at initialize: they can never run.
        Entries.RemoveAll(entry => string.IsNullOrWhiteSpace(entry.Callback));
    }

    /// <summary>Remembers entries of the opened menu and returns the ones that stay in the overlay.</summary>
    public IMenuItem[] SelectVisible(ContextMenuType type, IReadOnlyList<IMenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        lock (_entriesGate)
        {
            Remember(type, items);
            return items
                .Where(item => !IsHidden(type, item))
                .OrderBy(item => item.Priority)
                .ToArray();
        }
    }

    public ContextMenuEntryRecord[] Snapshot()
    {
        lock (_entriesGate)
            return Entries.ToArray();
    }

    public void SetShown(ContextMenuEntryRecord sample, bool shown)
    {
        ArgumentNullException.ThrowIfNull(sample);

        lock (_entriesGate)
        {
            var entry = Find(sample.MenuType, sample.Callback, sample.Name);
            if (entry == null || entry.Hidden == !shown)
                return;

            entry.Hidden = !shown;
            Dirty = true;
        }
    }

    private void Remember(ContextMenuType type, IReadOnlyList<IMenuItem> items)
    {
        var changed = false;
        foreach (var item in items)
        {
            var menuType = (int)type;
            var callback = MenuEntryKey.Callback(item);
            var name = MenuEntryKey.Name(item);
            var source = MenuEntryKey.Source(item);
            var existing = Find(menuType, callback, name);
            if (existing == null)
            {
                if (Entries.Count >= MenuEntryKey.MaxEntries)
                    continue;

                Entries.Add(new ContextMenuEntryRecord
                {
                    MenuType = menuType,
                    Callback = callback,
                    Name = name,
                    Source = source,
                });
                changed = true;
                continue;
            }

            if (existing.Source == source)
                continue;

            existing.Source = source;
            changed = true;
        }

        if (changed)
            Dirty = true;
    }

    private bool IsHidden(ContextMenuType type, IMenuItem item) =>
        Find((int)type, MenuEntryKey.Callback(item), MenuEntryKey.Name(item)) is { Hidden: true };

    private ContextMenuEntryRecord? Find(int menuType, string callback, string name) =>
        Entries.FirstOrDefault(entry =>
            entry.MenuType == menuType && entry.Callback == callback && entry.Name == name);

    private static Vector4 ClampColor(Vector4 color) => new(
        Math.Clamp(color.X, 0f, 1f),
        Math.Clamp(color.Y, 0f, 1f),
        Math.Clamp(color.Z, 0f, 1f),
        Math.Clamp(color.W, 0f, 1f));

    private static JArray WriteColor(Vector4 color) => new(color.X, color.Y, color.Z, color.W);

    private static Vector4 ReadColor(JObject source, string key, Vector4 fallback)
    {
        if (source[key] is not JArray { Count: 4 } array)
            return fallback;

        try
        {
            return new Vector4(
                array[0].Value<float>(),
                array[1].Value<float>(),
                array[2].Value<float>(),
                array[3].Value<float>());
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return fallback;
        }
    }

    private static string ReadString(JObject source, string key)
        => source[key]?.Type == JTokenType.String ? source.Value<string>(key) ?? string.Empty : string.Empty;

    private static bool ReadBool(JObject source, string key, bool fallback)
        => source[key]?.Type == JTokenType.Boolean ? source.Value<bool>(key) : fallback;

    private static int? ReadInt(JObject source, string key)
    {
        if (source[key]?.Type != JTokenType.Integer)
            return null;

        try
        {
            return source.Value<int>(key);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    private static ContextMenuPanelDirection ReadEnum(
        JObject source,
        string key,
        ContextMenuPanelDirection fallback)
    {
        var text = ReadString(source, key);
        return Enum.TryParse<ContextMenuPanelDirection>(text, ignoreCase: true, out var value)
            && Enum.IsDefined(value)
                ? value
                : fallback;
    }
}
