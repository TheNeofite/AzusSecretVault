// The window/sidebar layout intentionally derives from the author's own first-party project
// ActionEffectRangeReborn (Neofite).
using AzusSecretVault.Core;
using AzusSecretVault.DebugTools;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace AzusSecretVault.UI;

/// <summary>The vault's Artisan-style settings window.</summary>
public static class VaultUi
{
    private enum VaultPage
    {
        Overview,
        Modules,
        Sources,
        Diagnostics,
    }

    private static string? _lastConfigSnapshot;
    private static long _nextSnapshotCheck;
    private static VaultPage _page = VaultPage.Overview;
    private static string? _focusedModuleId;
    private static float _lastContentScroll;
    private static float? _restoreContentScroll;
    private static readonly Dictionary<string, bool> _expandedModules = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, bool> _expandedCategories = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, bool> _expandedCards = new(StringComparer.Ordinal);

    public static void Open()
    {
        Plugin.InConfig = true;
    }

    public static void ShowModules()
    {
        _page = VaultPage.Modules;
        _restoreContentScroll = null;
        Plugin.InConfig = true;
    }

    public static void ShowModule(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        _page = VaultPage.Modules;
        _focusedModuleId = moduleId;
        _expandedModules[moduleId] = true;
        _restoreContentScroll = null;

        // Opening a module from a command or link must reveal the category that contains it.
        var runtime = Plugin.ModuleManager.Modules.FirstOrDefault(candidate =>
            string.Equals(candidate.Metadata.Id, moduleId, StringComparison.Ordinal));
        if (runtime is not null)
            _expandedCategories[CategoryKey("modules", NormalizeCategory(runtime.Metadata.Category))] = true;

        Plugin.InConfig = true;
    }

    public static void Toggle()
    {
        if (Plugin.InConfig)
            Close();
        else
            Plugin.InConfig = true;
    }

    private static void Close()
    {
        // Remember where the user was, so reopening the window returns to the same spot.
        _restoreContentScroll = _lastContentScroll;
        Plugin.InConfig = false;
        SaveIfChanged(force: true);
    }

    public static void Draw()
    {
        if (!Plugin.InConfig)
            return;

        using var theme = Theme.Apply();
        ImGui.SetNextWindowSize(Theme.Px(900, 640), ImGuiCond.FirstUseEver);

        var open = Plugin.InConfig;
        var begun = false;

        try
        {
            var visible = ImGui.Begin(Plugin.DisplayName, ref open);
            begun = true;

            if (visible)
            {
                Theme.TitleBarAccent();
                DrawLayout();
                SaveIfChanged();
            }
        }
        finally
        {
            // Begin may return false while still owning a window-stack entry.
            if (begun)
                ImGui.End();
        }

        if (!open)
            Close();
    }

    private static void DrawLayout()
    {
        var sidebarWidth = Theme.Px(200f);
        var region = ImGui.GetContentRegionAvail();

        var panelMin = ImGui.GetCursorScreenPos();
        var panelMax = panelMin + new Vector2(sidebarWidth, region.Y);
        var rounding = Theme.Px(Theme.Radius.Md);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(panelMin, panelMax, Theme.U32(Theme.Sidebar), rounding);
        draw.AddRect(panelMin, panelMax, Theme.U32(Theme.Border), rounding, ImDrawFlags.None, Theme.Px(1f));

        using (Theme.PushPadding(Theme.Space.Sm))
        {
            ImGui.BeginChild("###vaultSidebar", new Vector2(sidebarWidth, region.Y), false,
                ImGuiWindowFlags.AlwaysUseWindowPadding);
            try
            {
                DrawSidebar();
            }
            finally
            {
                ImGui.EndChild();
            }
        }

        ImGui.SameLine(0, Theme.Px(Theme.Space.Md));

        using (Theme.PushPadding(Theme.Space.Lg))
        {
            ImGui.BeginChild("###vaultContent", new Vector2(0, region.Y), false,
                ImGuiWindowFlags.AlwaysUseWindowPadding);
            try
            {
                if (_restoreContentScroll is { } scroll)
                {
                    ImGui.SetScrollY(scroll);
                    _restoreContentScroll = null;
                }

                DrawPage();
                _lastContentScroll = ImGui.GetScrollY();
            }
            finally
            {
                ImGui.EndChild();
            }
        }
    }

    private static void DrawSidebar()
    {
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Sm)));
        DrawSidebarIcon();
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Sm)));
        Theme.GradientDivider();

        var navWidth = ImGui.GetContentRegionAvail().X;
        foreach (var (page, icon, label) in NavEntries())
        {
            if (Widgets.NavItem($"###nav{page}", icon, label, _page == page, navWidth))
            {
                _page = page;
                _restoreContentScroll = null;
            }
        }

        var bottomMargin = Theme.Px(Theme.Space.Lg);
        var footerHeight = Theme.Px(14f) + Theme.NavRowHeight
            + Theme.Px(Theme.Space.Md + Theme.Space.Sm) + bottomMargin;
        var footerSpace = ImGui.GetContentRegionAvail().Y - footerHeight;
        ImGui.Dummy(new Vector2(0, MathF.Max(Theme.Px(Theme.Space.Md), footerSpace)));

        DrawAccentSwatches();
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Sm)));

        var lightMode = Plugin.Config.LightMode;
        if (Widgets.NavItem("###lightTheme", lightMode ? FontAwesomeIcon.Moon : FontAwesomeIcon.Sun,
                lightMode ? "Dark Theme" : "Light Theme", lightMode, navWidth))
        {
            Plugin.Config.LightMode = !lightMode;
            Plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Switch between the dark and light interface.");
    }

    private static void DrawSidebarIcon()
    {
        var availableWidth = ImGui.GetContentRegionAvail().X;
        var size = MathF.Min(Theme.Px(96f), availableWidth);
        var iconPath = Path.Combine(
            Plugin.PluginInterface.AssemblyLocation.DirectoryName!, "images", "icon.png");

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (availableWidth - size) / 2f));

        // The texture provider owns the shared wrapper; it must not be disposed by this view.
#pragma warning disable CA2000
        if (File.Exists(iconPath) && Plugin.TextureProvider.GetFromFileAbsolute(iconPath)
                .TryGetWrap(out var texture, out _))
#pragma warning restore CA2000
        {
            ImGui.Image(texture.Handle, new Vector2(size));
        }
        else
        {
            ImGui.Dummy(new Vector2(size));
        }
    }

    private static IEnumerable<(VaultPage, FontAwesomeIcon, string)> NavEntries()
    {
        yield return (VaultPage.Overview, FontAwesomeIcon.Cog, "Overview");
        yield return (VaultPage.Modules, FontAwesomeIcon.Cubes, "Modules");
        yield return (VaultPage.Sources, FontAwesomeIcon.ListUl, "Sources");
        yield return (VaultPage.Diagnostics, FontAwesomeIcon.Bug, "Diagnostics");
    }

    private static void DrawAccentSwatches()
    {
        var size = Theme.Px(14f);
        var gap = Theme.Px(Theme.Space.Xs);
        var total = Theme.AccentPresets.Length * size + (Theme.AccentPresets.Length - 1) * gap;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetContentRegionAvail().X - total) / 2f));

        var draw = ImGui.GetWindowDrawList();
        for (var i = 0; i < Theme.AccentPresets.Length; i++)
        {
            var colour = Theme.AccentPresets[i];
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"###vaultAccent{i}", new Vector2(size, size)))
            {
                Plugin.Config.AccentColor = colour;
                Plugin.SaveConfiguration();
            }

            var selected = Theme.SameColour(Plugin.Config.AccentColor, colour);
            var displayed = ImGui.IsItemHovered() ? Vector4.Lerp(colour, Vector4.One, 0.17f) : colour;
            draw.AddCircleFilled(pos + new Vector2(size / 2f), size / 2f, Theme.U32(displayed));
            if (selected)
            {
                draw.AddCircle(pos + new Vector2(size / 2f), size / 2f + Theme.Px(2f),
                    Theme.U32(Theme.Text), 0, Theme.Px(1.5f));
            }

            if (i < Theme.AccentPresets.Length - 1)
                ImGui.SameLine(0, gap);
        }
    }

    private static void DrawPage()
    {
        switch (_page)
        {
            case VaultPage.Overview:
                DrawOverviewPage();
                break;
            case VaultPage.Modules:
                DrawModulesPage();
                break;
            case VaultPage.Sources:
                DrawSourcesPage();
                break;
            case VaultPage.Diagnostics:
                DrawDiagnosticsPage();
                break;
        }
    }

    private static void DrawOverviewPage()
    {
        Widgets.PageHeader(FontAwesomeIcon.Cog, "Overview",
            "A modular home for optional Dalamud features. Every module has its own switch, settings and source record.");

        using (Widgets.Card("vaultOverview"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.PowerOff, "Vault");

            using (Widgets.BeginSettingsTable("##vaultOverviewTable"))
            {
                Widgets.ValueRow("Registered modules",
                    Plugin.ModuleManager.Modules.Count.ToString(CultureInfo.InvariantCulture));
                Widgets.ValueRow("Active modules",
                    CountActiveModules().ToString(CultureInfo.InvariantCulture));
                Widgets.ValueRow("Dalamud API", "15");
                Widgets.ValueRow("Plugin version",
                    Plugin.PluginInterface.Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
            }
        }

        using (Widgets.Card("vaultWorkflow"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.ListUl, "How the vault works");

            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
            {
                ImGui.TextWrapped(
                    "Modules are isolated from one another. Disabling a module stops its callbacks and disposes " +
                    "its resources, while its settings remain available for the next time it is enabled.");
                ImGui.TextWrapped(
                    "Imported features record the original plugin, repository and reviewed version or commit. " +
                    "Those details are shown on the Sources page and are also stored in each module's source header.");
            }

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Sm)));
            if (ImGui.Button("Manage modules"))
                _page = VaultPage.Modules;
            ImGui.SameLine();
            if (ImGui.Button("View sources"))
                _page = VaultPage.Sources;
        }

        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Md)));
        DrawCommandsCard();
    }

    private static void DrawCommandsCard()
    {
        var groups = VaultCommandHelp.Collect(Plugin.ModuleManager);
        var commandCount = 0;
        foreach (var group in groups)
            commandCount += group.Entries.Count;

        var status = commandCount == 1 ? "1 command" : $"{commandCount} commands";
        DrawCollapsibleCard("vaultCommands", FontAwesomeIcon.ListUl, "Commands", status, false, () =>
        {
            for (var i = 0; i < groups.Count; i++)
            {
                if (i > 0)
                {
                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Sm)));
                    ImGui.Separator();
                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                }

                DrawCommandGroup(groups[i], i);
            }
        });
    }

    private static void DrawCommandGroup(CommandHelpGroup group, int groupIndex)
    {
        ImGui.TextUnformatted(group.Title);
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        DrawCommandTable($"##vaultCommandGroup{groupIndex}", group.Entries);
    }

    private static void DrawCommandTable(string id, IReadOnlyList<ModuleCommandHelp> entries)
    {
        if (!ImGui.BeginTable(
                id,
                2,
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
        {
            return;
        }

        try
        {
            ImGui.TableSetupColumn("Command", ImGuiTableColumnFlags.WidthFixed, Theme.Px(260f));
            ImGui.TableSetupColumn("Description", ImGuiTableColumnFlags.WidthStretch);

            foreach (var entry in entries)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
                    ImGui.TextUnformatted(entry.Command);
                ImGui.TableNextColumn();
                ImGui.TextWrapped(entry.Description);
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private static void DrawModuleCommands(ModuleRuntime runtime)
    {
        var entries = VaultCommandHelp.GetModuleCommands(runtime.Metadata);
        var status = entries.Count switch
        {
            0 => "No commands",
            1 => "1 command",
            _ => $"{entries.Count} commands",
        };

        DrawCollapsibleCard(
            $"moduleCommands_{runtime.Metadata.Id}",
            FontAwesomeIcon.ListUl,
            "Commands",
            status,
            false,
            () =>
            {
                if (entries.Count == 0)
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                        ImGui.TextWrapped("This module has no chat commands.");
                    return;
                }

                DrawCommandTable($"##moduleCommandsTable_{runtime.Metadata.Id}", entries);
            });
    }

    private static void DrawModulesPage()
    {
        Widgets.PageHeader(FontAwesomeIcon.Cubes, "Modules",
            "Enable or disable each feature independently. Module-specific options appear only while the module is active.");

        using (Widgets.Card("moduleControls"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.PowerOff, "Module controls");

            using (Widgets.BeginSettingsTable("##moduleControlsTable"))
            {
                Widgets.Row("Enable all modules", "Enable every module preference; active modules start with the vault.",
                    () =>
                    {
                        if (ImGui.Button("Enable all##modules"))
                            Plugin.ModuleManager.SetAllModulesEnabled(true);
                    }, 120);
                Widgets.Row("Disable all modules", "Stop every registered module without clearing its settings.",
                    () =>
                    {
                        if (ImGui.Button("Disable all##modules"))
                            Plugin.ModuleManager.SetAllModulesEnabled(false);
                    }, 120);
                Widgets.Row("Collapse all modules", "Collapse every module card to keep the page compact.",
                    () =>
                    {
                        if (ImGui.Button("Collapse all##modules"))
                        {
                            foreach (var runtime in Plugin.ModuleManager.Modules)
                                _expandedModules[runtime.Metadata.Id] = false;
                        }
                    }, 120);
                Widgets.Row("Module order", "Drag a module header to reorder the list. Newly added modules start at the top.",
                    () =>
                    {
                        if (ImGui.Button("Reset order##modules"))
                        {
                            Plugin.Config.ModuleOrder.Clear();
                            Plugin.SaveConfiguration();
                        }
                    }, 120);
            }
        }

        foreach (var group in ModulesByCategory())
        {
            var modules = group.ToList();
            var activeCount = modules.Count(module => module.IsActive);
            var status = modules.Count == 1
                ? $"1 module · {activeCount} active"
                : $"{modules.Count} modules · {activeCount} active";
            var hasError = modules.Any(module => module.State == ModuleRunState.Error);

            DrawCategoryCard("modules", group.Key, status, hasError, () =>
            {
                for (var i = 0; i < modules.Count; i++)
                {
                    if (i > 0)
                        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));

                    DrawModuleCard(modules[i]);
                }
            });
        }
    }

    private static IEnumerable<IGrouping<string, ModuleRuntime>> ModulesByCategory()
        => OrderedModules()
            .GroupBy(module => NormalizeCategory(module.Metadata.Category))
            // Categories keep their fixed order; dragging only reorders modules inside one.
            .OrderBy(group => ModuleOrdering.CategoryRank(group.Key));

    private static IEnumerable<ModuleRuntime> OrderedModules()
    {
        var modules = Plugin.ModuleManager.Modules;
        var byId = modules.ToDictionary(module => module.Metadata.Id, StringComparer.Ordinal);
        foreach (var id in ModuleOrdering.Apply(
                     Plugin.Config.ModuleOrder,
                     modules.Select(module => module.Metadata.Id)))
        {
            if (byId.TryGetValue(id, out var module))
                yield return module;
        }
    }

    private static string NormalizeCategory(string? category)
        => string.IsNullOrWhiteSpace(category) ? "Vault" : category.Trim();

    private static string CategoryKey(string page, string category)
        => $"{page}:{category}";

    private static void DrawCategoryCard(
        string page,
        string category,
        string status,
        bool isError,
        Action content,
        bool defaultExpanded = true)
    {
        var key = CategoryKey(page, category);
        var isExpanded = !_expandedCategories.TryGetValue(key, out var stored)
            ? defaultExpanded
            : stored;

        using (Widgets.Card($"category_{key}", Theme.Space.Sm))
        {
            if (Widgets.CollapsibleHeader(
                    $"category_{key}",
                    isExpanded ? FontAwesomeIcon.FolderOpen : FontAwesomeIcon.Folder,
                    category,
                    isExpanded,
                    status,
                    isError))
            {
                isExpanded = !isExpanded;
                _expandedCategories[key] = isExpanded;
            }

            if (!isExpanded)
                return;

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            content();
        }
    }

    private static void DrawCollapsibleCard(
        string id,
        FontAwesomeIcon icon,
        string title,
        string status,
        bool defaultExpanded,
        Action content,
        bool isError = false)
    {
        var isExpanded = !_expandedCards.TryGetValue(id, out var stored) ? defaultExpanded : stored;

        using (Widgets.Card($"card_{id}"))
        {
            if (Widgets.CollapsibleHeader(id, icon, title, isExpanded, status, isError))
            {
                isExpanded = !isExpanded;
                _expandedCards[id] = isExpanded;
            }

            if (!isExpanded)
                return;

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            content();
        }
    }

    private static void DrawModuleCard(ModuleRuntime runtime)
    {
        var moduleId = runtime.Metadata.Id;
        var isFocused = string.Equals(_focusedModuleId, moduleId, StringComparison.Ordinal);
        var hasExplicitExpansion = _expandedModules.ContainsKey(moduleId);
        var isExpanded = hasExplicitExpansion
            ? _expandedModules[moduleId]
            : runtime.State == ModuleRunState.Error;

        using (Widgets.Card($"module_{moduleId}"))
        {
            var enabled = Plugin.ModuleManager.IsModuleEnabled(moduleId);
            var status = $"{DescribeState(runtime)} · {(enabled ? "Enabled" : "Disabled")}";
            var headerClicked = Widgets.CollapsibleHeader(
                $"module_{moduleId}",
                FontAwesomeIcon.Cubes,
                runtime.Metadata.DisplayName,
                isExpanded,
                status,
                runtime.State == ModuleRunState.Error);
            var reordered = HandleModuleReorder(runtime);
            if (headerClicked && !reordered)
            {
                isExpanded = !isExpanded;
                _expandedModules[moduleId] = isExpanded;
            }

            if (!isExpanded)
            {
                // A collapsed card stays short, but a module error and its explicit recovery
                // action remain visible instead of being hidden behind the fold.
                if (!string.IsNullOrWhiteSpace(runtime.LastError))
                {
                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                    using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                        ImGui.TextWrapped($"Module error: {runtime.LastError}");
                }

                if (runtime.CanRetryAfterReload)
                {
                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                    if (ImGui.Button($"Retry after reload##retry_{moduleId}"))
                        Plugin.ModuleManager.SetModuleEnabled(moduleId, true);
                }

                return;
            }

            if (isFocused)
            {
                _focusedModuleId = null;
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
                    ImGui.TextUnformatted("Selected module");
                ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            }

            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                ImGui.TextWrapped(runtime.Metadata.Description);

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));

            using (Widgets.BeginSettingsTable($"##moduleTable_{moduleId}"))
            {
                if (Widgets.ToggleRow("Enabled", "Run this module when the vault is enabled.",
                        ref enabled))
                {
                    Plugin.ModuleManager.SetModuleEnabled(moduleId, enabled);
                }

                Widgets.ValueRow("State", DescribeState(runtime));
                Widgets.ValueRow("Upstream plugin", runtime.Metadata.Source.DisplayPlugin);
                Widgets.ValueRow("Reviewed version", DescribeVersion(runtime.Metadata.Source));
            }

            if (!string.IsNullOrWhiteSpace(runtime.LastError))
            {
                ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                    ImGui.TextWrapped($"Module error: {runtime.LastError}");
            }

            if (runtime.CanRetryAfterReload)
            {
                ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                if (ImGui.Button($"Retry after reload##retry_{moduleId}"))
                    Plugin.ModuleManager.SetModuleEnabled(moduleId, true);
            }

            if (runtime.IsActive)
            {
                ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                Theme.GradientDivider();
                ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                Plugin.ModuleManager.DrawModuleSettings(runtime);
            }

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            DrawModuleCommands(runtime);

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            if (ImGui.Button($"Restart module##restart_{moduleId}"))
                Plugin.ModuleManager.RestartModule(moduleId);
            ImGui.SameLine();
            if (ImGui.Button($"Open source##source_{moduleId}"))
                _page = VaultPage.Sources;
        }
    }

    private const string ModuleDragPayloadType = "AZU_MODULE";

    private static unsafe bool HandleModuleReorder(ModuleRuntime runtime)
    {
        var moduleId = runtime.Metadata.Id;

        if (ImGui.BeginDragDropSource())
        {
            try
            {
                ImGui.SetDragDropPayload(ModuleDragPayloadType, Encoding.UTF8.GetBytes(moduleId));
                ImGui.TextUnformatted(runtime.Metadata.DisplayName);
            }
            finally
            {
                ImGui.EndDragDropSource();
            }
        }

        if (!ImGui.BeginDragDropTarget())
            return false;

        try
        {
            var payload = ImGui.AcceptDragDropPayload(ModuleDragPayloadType);
            if (payload.IsNull)
                return false;

            var movedId = Marshal.PtrToStringUTF8((nint)payload.Data, payload.DataSize);
            if (string.IsNullOrEmpty(movedId))
                return false;

            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var insertAfter = ImGui.GetIO().MousePos.Y > min.Y + ((max.Y - min.Y) / 2f);

            // Modules can only be reordered inside their own category; the category order is fixed.
            var canMove = !string.Equals(movedId, moduleId, StringComparison.Ordinal)
                && IsSameCategory(movedId, moduleId);

            if (canMove)
            {
                var lineY = insertAfter ? max.Y : min.Y;
                ImGui.GetWindowDrawList().AddLine(
                    new Vector2(min.X, lineY),
                    new Vector2(max.X, lineY),
                    Theme.U32(Theme.Accent),
                    Theme.Px(2f));
            }

            if (!payload.IsDelivery())
                return false;

            if (canMove)
                MoveModule(movedId, moduleId, insertAfter);

            return true;
        }
        finally
        {
            ImGui.EndDragDropTarget();
        }
    }

    private static bool IsSameCategory(string movedId, string targetId)
    {
        var modules = Plugin.ModuleManager.Modules;
        var moved = modules.FirstOrDefault(module => module.Metadata.Id == movedId);
        var target = modules.FirstOrDefault(module => module.Metadata.Id == targetId);
        return moved is not null
            && target is not null
            && string.Equals(
                NormalizeCategory(moved.Metadata.Category),
                NormalizeCategory(target.Metadata.Category),
                StringComparison.Ordinal);
    }

    private static void MoveModule(string movedId, string targetId, bool insertAfter)
    {
        var current = ModuleOrdering.Apply(
            Plugin.Config.ModuleOrder,
            Plugin.ModuleManager.Modules.Select(module => module.Metadata.Id));
        var moved = ModuleOrdering.Move(current, movedId, targetId, insertAfter);
        if (moved.SequenceEqual(current, StringComparer.Ordinal))
            return;

        Plugin.Config.ModuleOrder.Clear();
        foreach (var id in moved)
            Plugin.Config.ModuleOrder.Add(id);
        Plugin.SaveConfiguration();
    }

    private static void DrawSourcesPage()
    {
        Widgets.PageHeader(FontAwesomeIcon.ListUl, "Sources",
            "The provenance of every hosted feature, so upstream changes can be reviewed and attributed correctly.");

        using (Widgets.Card("source_policy", Theme.Space.Sm))
        {
            Widgets.SectionHeader(FontAwesomeIcon.InfoCircle, "Source policy");
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
            {
                ImGui.TextWrapped(
                    "Every imported module must state where it came from in its source header. The metadata below " +
                    "is also visible in the interface, and third-party source notices are kept in " +
                    "THIRD_PARTY_NOTICES.md in the plugin repository.");
            }
        }

        foreach (var group in ModulesByCategory())
        {
            var modules = group.ToList();
            var status = modules.Count == 1 ? "1 source" : $"{modules.Count} sources";

            DrawCategoryCard("sources", group.Key, status, false, () =>
            {
                for (var i = 0; i < modules.Count; i++)
                {
                    if (i > 0)
                        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));

                    DrawSourceCard(modules[i]);
                }
            });
        }
    }

    private static void DrawSourceCard(ModuleRuntime runtime)
    {
        var source = runtime.Metadata.Source;
        var status = source.IsFirstParty ? "First-party" : "Imported";
        DrawCollapsibleCard(
            $"source_{runtime.Metadata.Id}",
            FontAwesomeIcon.ListUl,
            runtime.Metadata.DisplayName,
            status,
            defaultExpanded: false,
            () =>
            {
                using (Widgets.BeginSettingsTable($"##sourceTable_{runtime.Metadata.Id}"))
                {
                    Widgets.ValueRow("Original plugin", source.PluginName);
                    Widgets.ValueRow("Original author", source.OriginalAuthor);
                    Widgets.ValueRow("Repository",
                        source.RepositoryUrl?.AbsoluteUri ?? "Not published yet");
                    Widgets.ValueRow("Reviewed version", DescribeVersion(source));
                }

                if (!string.IsNullOrWhiteSpace(source.Notes))
                {
                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                    using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                        ImGui.TextWrapped(source.Notes);
                }

                ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                if (source.RepositoryUrl is not null)
                {
                    if (ImGui.Button($"Copy repository URL##copy_{runtime.Metadata.Id}"))
                        ImGui.SetClipboardText(source.RepositoryUrl.AbsoluteUri);
                }
                else
                {
                    ImGui.TextDisabled("The public repository URL will be added when this module is published.");
                }
            });
    }

    private static void DrawDiagnosticsPage()
    {
        Widgets.PageHeader(FontAwesomeIcon.Bug, "Diagnostics",
            "Runtime status and troubleshooting information for the vault and its modules.");

        DrawCategoryCard("diagnostics", "Vault", "Status, actions and log", false, () =>
        {
            DrawCollapsibleCard(
                "diag_status",
                FontAwesomeIcon.Terminal,
                "Status",
                string.Empty,
                defaultExpanded: true,
                () =>
                {
                    using (Widgets.BeginSettingsTable("##vaultDiagnosticsTable"))
                    {
                        Widgets.ValueRow("Modules registered",
                            Plugin.ModuleManager.Modules.Count.ToString(CultureInfo.InvariantCulture));
                        Widgets.ValueRow("Modules active",
                            CountActiveModules().ToString(CultureInfo.InvariantCulture));
                        Widgets.ValueRow("Modules in error",
                            CountErrorModules().ToString(CultureInfo.InvariantCulture));
                        Widgets.ValueRow("Dalamud API", "15");
                        Widgets.ValueRow("Author", "Neofite");
                    }
                });

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            DrawCollapsibleCard(
                "diag_actions",
                FontAwesomeIcon.Wrench,
                "Actions",
                string.Empty,
                defaultExpanded: true,
                () =>
                {
                    using (Widgets.BeginSettingsTable("##vaultDiagnosticsActionsTable"))
                    {
                        var logDebug = Plugin.Config.LogDebug;
                        if (Widgets.ToggleRow("Log debug info",
                                "Write module lifecycle information to the Dalamud log.", ref logDebug))
                        {
                            Plugin.Config.LogDebug = logDebug;
                            Plugin.SaveConfiguration();
                        }

                        Widgets.Row("Restart all modules", "Stop and start every enabled module.",
                            () =>
                            {
                                if (ImGui.Button("Restart all##diagnostics"))
                                    Plugin.ModuleManager.RestartAll();
                            }, 130);
                    }
                });

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            DrawCollapsibleCard(
                "diag_log",
                FontAwesomeIcon.InfoCircle,
                "Log location",
                string.Empty,
                defaultExpanded: true,
                () =>
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                    {
                        ImGui.TextWrapped(
                            "The Dalamud log is in the XIVLauncher folder of your Dalamud configuration. Entries from " +
                            $"this plugin are marked with \"[{Plugin.DisplayName}]\".");
                    }
                });
        }, defaultExpanded: false);

        var diagnosticsModules = Plugin.ModuleManager.Modules.ToList();
        var errorCount = diagnosticsModules.Count(module => module.State == ModuleRunState.Error);
        var modulesStatus = diagnosticsModules.Count == 1
            ? $"1 module · {errorCount} in error"
            : $"{diagnosticsModules.Count} modules · {errorCount} in error";

        DrawCategoryCard("diagnostics", "Modules", modulesStatus, errorCount > 0, () =>
        {
            for (var i = 0; i < diagnosticsModules.Count; i++)
            {
                if (i > 0)
                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));

                DrawModuleDiagnosticsCard(diagnosticsModules[i]);
            }
        }, defaultExpanded: false);

        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Sm)));
        DrawCategoryCard(
            "diagnostics",
            "Debug Tools",
            "Add-on dumps, UI event trace and automation recorder",
            false,
            DebugToolsCard.Draw,
            defaultExpanded: false);
    }

    private static void DrawModuleDiagnosticsCard(ModuleRuntime runtime)
    {
        var moduleId = runtime.Metadata.Id;
        var isError = runtime.State == ModuleRunState.Error;

        DrawCollapsibleCard(
            $"diag_module_{moduleId}",
            FontAwesomeIcon.Cubes,
            runtime.Metadata.DisplayName,
            DescribeState(runtime),
            defaultExpanded: isError,
            () =>
            {
                using (Widgets.BeginSettingsTable($"##diagTable_{moduleId}"))
                {
                    Widgets.ValueRow("State", DescribeState(runtime));
                    Widgets.ValueRow("Enabled preference",
                        Plugin.ModuleManager.IsModuleEnabled(moduleId) ? "Enabled" : "Disabled");
                    Widgets.ValueRow("Cleanup blocked",
                        Plugin.Config.GetOrCreateModule(moduleId).CleanupBlocked ? "Yes" : "No");
                    Widgets.ValueRow("Activated at",
                        runtime.ActivatedAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "-");
                }

                if (!string.IsNullOrWhiteSpace(runtime.LastError))
                {
                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                    using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                        ImGui.TextWrapped($"Module error: {runtime.LastError}");
                }

                if (runtime.CanRetryAfterReload)
                {
                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                    if (ImGui.Button($"Retry after reload##diagRetry_{moduleId}"))
                        Plugin.ModuleManager.SetModuleEnabled(moduleId, true);
                }

                ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
                if (ImGui.Button($"Restart module##diagRestart_{moduleId}"))
                    Plugin.ModuleManager.RestartModule(moduleId);
                ImGui.SameLine();
                if (ImGui.Button($"Open module##diagOpen_{moduleId}"))
                    ShowModule(moduleId);
            },
            isError);
    }

    private static int CountActiveModules()
        => Plugin.ModuleManager.Modules.Count(module => module.IsActive);

    private static int CountErrorModules()
        => Plugin.ModuleManager.Modules.Count(module => module.State == ModuleRunState.Error);

    private static string DescribeState(ModuleRuntime runtime)
        => runtime.State switch
        {
            ModuleRunState.Active => "Active",
            ModuleRunState.Error => "Error",
            _ => "Stopped",
        };

    private static string DescribeVersion(ModuleSource source)
    {
        if (string.IsNullOrWhiteSpace(source.ReviewedCommit))
            return source.ReviewedVersion;

        return $"{source.ReviewedVersion} ({source.ReviewedCommit})";
    }

    private static void SaveIfChanged(bool force = false)
    {
        if (!force)
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (now < _nextSnapshotCheck)
                return;
            _nextSnapshotCheck = now + System.Diagnostics.Stopwatch.Frequency / 4;
        }

        // Serialization and persistence are UI boundaries: a malformed module setting must
        // never corrupt the ImGui frame or crash the game.
#pragma warning disable CA1031
        string snapshot;
        try
        {
            snapshot = JsonConvert.SerializeObject(Plugin.Config);
        }
        catch (Exception)
        {
            return;
        }

        if (!force && string.Equals(_lastConfigSnapshot, snapshot, StringComparison.Ordinal))
            return;

        try
        {
            Plugin.Config.Save();
            _lastConfigSnapshot = snapshot;
        }
        catch (Exception ex)
        {
            Plugin.PluginLog.Error(ex, "Failed to save the vault configuration");
        }
#pragma warning restore CA1031
    }
}
