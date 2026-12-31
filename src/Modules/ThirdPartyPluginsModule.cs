using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Utility;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using System.Threading.Tasks;

namespace AzusSecretVault.Modules;

/// <summary>
/// First-party module that lists all plugins from the third-party repositories
/// configured in Dalamud, with icons and screenshots like the installer.
/// </summary>
// Source of this module:
// - Module id: third-party-plugins
// - Feature name: Third-Party Plugins
// - Plugin: Azu's Secret Vault
// - Original author: Neofite
// - Repository: this source tree; public repository URL will be added when published
// - Reviewed version: 1.0.0.0
// - Reviewed commit: first-party-2026-12-31
// - Upstream files: none - inspired by the Dalamud plugin installer UI
// - Adaptation: first-party implementation; read-only list of plugins from enabled third-party repositories
public sealed class ThirdPartyPluginsModule : IVaultModule
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private readonly object _sync = new();
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private ModuleContext? _context;
    private IDalamudTextureWrap? _placeholder;
    private List<ManifestEntry> _entries = [];
    private string _search = string.Empty;
    private string _selectedCategory = "All";
    private SortMode _sortMode = SortMode.Name;
    private string _status = "Not loaded.";
    private bool _loading;
    private bool _windowOpen;

    public ThirdPartyPluginsModule(ModuleMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Metadata = metadata;
    }

    public ModuleMetadata Metadata { get; }

    public void Initialize(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        context.SubscribeUiDraw(DrawWindow);
        StartLoad();
    }

    public void DrawSettings()
    {
        if (ImGui.Button("Open in separate window##thirdPartyWindow"))
        {
            _windowOpen = true;
        }

        ImGui.Spacing();
        DrawContent();
    }

    private void DrawWindow()
    {
        if (!_windowOpen || _context is null)
        {
            return;
        }

        if (ImGui.Begin("Third-Party Plugins###thirdPartyPluginsWindow", ref _windowOpen, ImGuiWindowFlags.None))
        {
            try
            {
                DrawContent();
            }
            finally
            {
                ImGui.End();
            }
        }
        else
        {
            ImGui.End();
        }
    }

    private void DrawContent()
    {
        ImGui.TextWrapped("All plugins from enabled third-party repositories configured in Dalamud.");
        ImGui.Spacing();

        if (_context is null)
        {
            ImGui.TextDisabled("Module is not initialized.");
            return;
        }

        if (ImGui.Button("Refresh##thirdPartyRefresh") && !_loading)
        {
            StartLoad();
        }

        ImGui.SameLine();
        ImGui.TextDisabled(_status);
        ImGui.Spacing();

        List<ManifestEntry> entries;
        lock (_sync)
        {
            entries = _entries.ToList();
        }

        if (entries.Count == 0)
        {
            ImGui.TextDisabled("No third-party plugins found.");
            return;
        }

        var categories = entries
            .SelectMany(e => e.CategoryTags)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var categoryLabels = categories.ToDictionary(
            c => c,
            c => c.Length == 0 ? c : char.ToUpperInvariant(c[0]) + c[1..],
            StringComparer.OrdinalIgnoreCase);

        var sidebarWidth = ImGui.CalcTextSize("All").X;
        foreach (var label in categoryLabels.Values)
        {
            sidebarWidth = MathF.Max(sidebarWidth, ImGui.CalcTextSize(label).X);
        }

        sidebarWidth += ImGui.GetStyle().WindowPadding.X * 2 + ImGui.GetStyle().ScrollbarSize + 12f;
        sidebarWidth = MathF.Max(sidebarWidth, 80f);

        ImGui.BeginChild("ThirdPartyCategories", new Vector2(sidebarWidth, 420), true);
        try
        {
            if (ImGui.Selectable("All", _selectedCategory == "All"))
            {
                _selectedCategory = "All";
            }

            foreach (var category in categories)
            {
                if (ImGui.Selectable(categoryLabels[category], string.Equals(_selectedCategory, category, StringComparison.OrdinalIgnoreCase)))
                {
                    _selectedCategory = category;
                }
            }
        }
        finally
        {
            ImGui.EndChild();
        }

        ImGui.SameLine();
        ImGui.BeginChild("ThirdPartyRightPane", new Vector2(0, 420), false);
        try
        {
            ImGui.InputText("Search##thirdPartySearch", ref _search, 256);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(180);
            if (ImGui.BeginCombo("Sort by##thirdPartySort", _sortMode.ToString()))
            {
                foreach (var mode in Enum.GetValues<SortMode>())
                {
                    if (ImGui.Selectable(mode.ToString(), mode == _sortMode))
                    {
                        _sortMode = mode;
                    }
                }

                ImGui.EndCombo();
            }

            var query = _search.Trim();
            IEnumerable<ManifestEntry> filtered = entries;
            if (_selectedCategory != "All")
            {
                filtered = filtered.Where(e => e.CategoryTags.Contains(_selectedCategory, StringComparer.OrdinalIgnoreCase));
            }

            if (query.Length > 0)
            {
                filtered = filtered.Where(e =>
                    e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    e.Author.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    e.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    e.InternalName.Contains(query, StringComparison.OrdinalIgnoreCase));
            }

            entries = _sortMode switch
            {
                SortMode.Name => filtered.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                SortMode.Author => filtered.OrderBy(e => e.Author, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                SortMode.LastUpdate => filtered.OrderByDescending(e => e.LastUpdate).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                SortMode.DownloadCount => filtered.OrderByDescending(e => e.DownloadCount).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                _ => filtered.ToList(),
            };

            if (entries.Count == 0)
            {
                ImGui.TextDisabled("No plugins match the filter.");
                return;
            }

            var installedNames = _context.PluginInterface.InstalledPlugins
                .Select(p => p.InternalName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var placeholder = _placeholder;

            ImGui.BeginChild("ThirdPartyPluginsList", new Vector2(0, 0), true);
        try
        {
            foreach (var entry in entries)
            {
                ImGui.Separator();
                ImGui.Spacing();

                var icon = entry.Icon ?? placeholder;
                if (icon is not null)
                {
                    ImGui.Image(icon.Handle, new Vector2(30, 30));
                    ImGui.SameLine();
                }

                var isInstalled = installedNames.Contains(entry.InternalName);
                var nameWidth = ImGui.CalcTextSize(entry.Name).X + 8f;
                if (ImGui.Selectable($"{entry.Name}##{entry.InternalName}", false, ImGuiSelectableFlags.None, new Vector2(nameWidth, 30)))
                {
                    if (!_collapsed.Remove(entry.InternalName))
                    {
                        _collapsed.Add(entry.InternalName);
                    }
                }

                ImGui.SameLine();
                if (isInstalled)
                {
                    ImGui.TextColored(new Vector4(0.35f, 0.9f, 0.35f, 1f), "✓");
                }
                else
                {
                    ImGui.TextColored(new Vector4(0.95f, 0.35f, 0.35f, 1f), "X");
                }

                ImGui.Indent();
                try
                {
                    ImGui.TextDisabled($"by {entry.Author}  |  v{entry.Version}  |  {(installedNames.Contains(entry.InternalName) ? "Installed" : "Available")}");

                    if (!_collapsed.Contains(entry.InternalName))
                    {
                        ImGui.Spacing();
                        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.85f, 0.85f, 0.85f, 1f));
                        try
                        {
                            ImGui.TextWrapped(string.IsNullOrWhiteSpace(entry.Description) ? "No description provided." : entry.Description);
                        }
                        finally
                        {
                            ImGui.PopStyleColor();
                        }

                        ImGui.Spacing();
                        if (ImGui.Button($"Open in Installer##install_{entry.InternalName}"))
                        {
                            _context.PluginInterface.OpenPluginInstallerTo(PluginInstallerOpenKind.AllPlugins, entry.Name);
                        }

                        var installed = _context.PluginInterface.InstalledPlugins.FirstOrDefault(p => p.InternalName.Equals(entry.InternalName, StringComparison.OrdinalIgnoreCase));
                        if (installed is not null && installed.HasConfigUi)
                        {
                            ImGui.SameLine();
                            if (ImGui.Button($"Open Settings##settings_{entry.InternalName}"))
                            {
                                installed.OpenConfigUi();
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(entry.RepoUrl))
                        {
                            ImGui.SameLine();
                            if (ImGui.Button($"Website##website_{entry.InternalName}"))
                            {
                                Util.OpenLink(entry.RepoUrl);
                            }
                        }

                        foreach (var image in entry.Images)
                        {
                            ImGui.Spacing();
                            ImGui.Image(image.Handle, new Vector2(300, 169));
                        }
                    }
                }
                finally
                {
                    ImGui.Unindent();
                }

                ImGui.Spacing();
            }
        }
        finally
        {
            ImGui.EndChild();
        }
        }
        finally
        {
            ImGui.EndChild();
        }

        ImGui.Spacing();
        ImGui.TextDisabled("Read-only view. Installation remains in the official Dalamud installer.");
    }

    public void Dispose()
    {
        lock (_sync)
        {
            foreach (var entry in _entries)
            {
                entry.Dispose();
            }

            _entries = [];
            _placeholder?.Dispose();
            _placeholder = null;
        }

        _context = null;
    }

    private void StartLoad()
    {
        lock (_sync)
        {
            _loading = true;
            _status = "Loading...";
        }

        _ = Task.Run(LoadAsync);
    }

    private async Task LoadAsync()
    {
        var entries = new List<ManifestEntry>();
        var errors = 0;

        var cachePath = _context is null
            ? null
            : Path.Combine(_context.PluginInterface.GetPluginConfigDirectory(), "third-party-repos-cache.json");
        var cache = LoadCache(cachePath);
        var cacheChanged = false;

        try
        {
            var repos = ReadThirdPartyRepos();
            foreach (var repo in repos)
            {
                try
                {
                    cache.TryGetValue(repo, out var cachedRepo);
                    using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(repo));
                    if (!string.IsNullOrWhiteSpace(cachedRepo?.ETag))
                    {
                        request.Headers.TryAddWithoutValidation("If-None-Match", cachedRepo.ETag);
                    }

                    if (cachedRepo is not null && DateTimeOffset.TryParse(cachedRepo.LastModified, out var lastModified))
                    {
                        request.Headers.IfModifiedSince = lastModified;
                    }

                    using var response = await Http.SendAsync(request).ConfigureAwait(false);
                    List<CachedManifest> manifests;
                    if (response.StatusCode == System.Net.HttpStatusCode.NotModified && cachedRepo is not null)
                    {
                        manifests = cachedRepo.Manifests;
                    }
                    else if (response.IsSuccessStatusCode)
                    {
                        var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var array = JArray.Parse(json);
                        manifests = ParseManifests(array);
                        cachedRepo = new CachedRepo
                        {
                            ETag = response.Headers.ETag?.Tag,
                            LastModified = response.Content.Headers.LastModified?.ToString("O"),
                            Manifests = manifests,
                        };
                        cache[repo] = cachedRepo;
                        cacheChanged = true;
                    }
                    else if (cachedRepo is not null)
                    {
                        manifests = cachedRepo.Manifests;
                    }
                    else
                    {
                        errors++;
                        continue;
                    }

                    foreach (var manifest in manifests)
                    {
#pragma warning disable CA2000
                        var entry = ToEntry(manifest, repo);
#pragma warning restore CA2000
                        await LoadImagesAsync(entry).ConfigureAwait(false);
                        entries.Add(entry);
                    }
                }
                catch (HttpRequestException)
                {
                    if (cache.TryGetValue(repo, out var fallback))
                    {
                        foreach (var manifest in fallback.Manifests)
                        {
#pragma warning disable CA2000
                            var entry = ToEntry(manifest, repo);
#pragma warning restore CA2000
                            await LoadImagesAsync(entry).ConfigureAwait(false);
                            entries.Add(entry);
                        }
                    }
                    else
                    {
                        errors++;
                    }
                }
                catch (TaskCanceledException)
                {
                    if (cache.TryGetValue(repo, out var fallback))
                    {
                        foreach (var manifest in fallback.Manifests)
                        {
#pragma warning disable CA2000
                            var entry = ToEntry(manifest, repo);
#pragma warning restore CA2000
                            await LoadImagesAsync(entry).ConfigureAwait(false);
                            entries.Add(entry);
                        }
                    }
                    else
                    {
                        errors++;
                    }
                }
                catch (JsonException)
                {
                    errors++;
                }
                catch (UriFormatException)
                {
                    errors++;
                }
            }
        }
        catch (IOException)
        {
            errors++;
        }
        catch (UnauthorizedAccessException)
        {
            errors++;
        }
        catch (JsonException)
        {
            errors++;
        }

        if (cacheChanged)
        {
            SaveCache(cachePath, cache);
        }

        var uniqueEntries = entries
            .GroupBy(e => e.InternalName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (_placeholder is null && _context is not null)
        {
            try
            {
                var placeholderPath = Path.Combine(
                    Path.GetDirectoryName(_context.AssemblyLocation) ?? string.Empty,
                    "images",
                    "defaultPluginIcon.png");
                if (File.Exists(placeholderPath))
                {
                    var bytes = await File.ReadAllBytesAsync(placeholderPath).ConfigureAwait(false);
                    _placeholder = await _context.TextureProvider.CreateFromImageAsync(bytes, "thirdparty-placeholder").ConfigureAwait(false);
                }
            }
            catch (IOException)
            {
            }
        }

        lock (_sync)
        {
            var old = _entries;
            _entries = uniqueEntries;
            foreach (var entry in old)
            {
                entry.Dispose();
            }

            _loading = false;
            _status = errors == 0
                ? $"{uniqueEntries.Count} plugin(s) from third-party repositories"
                : $"{uniqueEntries.Count} plugin(s), {errors} repo(s) failed to load";
        }
    }

    private async Task LoadImagesAsync(ManifestEntry entry)
    {
        var context = _context;
        if (context is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(entry.IconUrl))
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(new Uri(entry.IconUrl)).ConfigureAwait(false);
                entry.Icon = await context.TextureProvider.CreateFromImageAsync(bytes, $"thirdparty-icon-{entry.InternalName}").ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException)
            {
            }
            catch (UriFormatException)
            {
            }
        }

        foreach (var url in entry.ImageUrlList.Take(3))
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(new Uri(url)).ConfigureAwait(false);
                var texture = await context.TextureProvider.CreateFromImageAsync(bytes, $"thirdparty-image-{entry.InternalName}").ConfigureAwait(false);
                entry.Images.Add(texture);
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException)
            {
            }
            catch (UriFormatException)
            {
            }
        }
    }

    private static Dictionary<string, CachedRepo> LoadCache(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new Dictionary<string, CachedRepo>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonConvert.DeserializeObject<Dictionary<string, CachedRepo>>(json)
                ?? new Dictionary<string, CachedRepo>(StringComparer.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return new Dictionary<string, CachedRepo>(StringComparer.OrdinalIgnoreCase);
        }
        catch (UnauthorizedAccessException)
        {
            return new Dictionary<string, CachedRepo>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, CachedRepo>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveCache(string? path, Dictionary<string, CachedRepo> cache)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, JsonConvert.SerializeObject(cache, Formatting.Indented));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static List<CachedManifest> ParseManifests(JArray array)
    {
        var manifests = new List<CachedManifest>();
        foreach (var item in array.OfType<JObject>())
        {
            var name = item["Name"]?.Value<string>();
            var internalName = item["InternalName"]?.Value<string>();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(internalName))
            {
                continue;
            }

            manifests.Add(new CachedManifest
            {
                Name = name,
                InternalName = internalName,
                Author = item["Author"]?.Value<string>() ?? string.Empty,
                Version = item["AssemblyVersion"]?.Value<string>() ?? string.Empty,
                Description = item["Description"]?.Value<string>() ?? string.Empty,
                RepoUrl = item["RepoUrl"]?.Value<string>(),
                IconUrl = item["IconUrl"]?.Value<string>(),
                ImageUrls = (item["ImageUrls"] as JArray)?.Values<string>().Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u!).ToList() ?? [],
                LastUpdate = item["LastUpdate"]?.Value<long>() ?? 0,
                DownloadCount = item["DownloadCount"]?.Value<long>() ?? 0,
                CategoryTags = (item["CategoryTags"] as JArray)?.Values<string>().Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u!).ToList() ?? [],
            });
        }

        return manifests;
    }

    private static ManifestEntry ToEntry(CachedManifest manifest, string repo) => new(
        manifest.Name,
        manifest.InternalName,
        manifest.Author,
        manifest.Version,
        manifest.Description,
        repo,
        manifest.RepoUrl,
        manifest.IconUrl,
        manifest.ImageUrls,
        manifest.LastUpdate,
        manifest.DownloadCount,
        manifest.CategoryTags);

    private static List<string> ReadThirdPartyRepos()
    {
        var repos = new List<string>();
        var configPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "XIVLauncher",
            "dalamudConfig.json");

        if (!File.Exists(configPath))
        {
            return repos;
        }

        var config = JObject.Parse(File.ReadAllText(configPath));
        var repoNode = config["ThirdRepoList"];
        var list = repoNode as JArray ?? repoNode?["$values"] as JArray;
        if (list is null)
        {
            return repos;
        }

        foreach (var repo in list.OfType<JObject>())
        {
            var url = repo["Url"]?.Value<string>();
            var enabled = repo["IsEnabled"]?.Value<bool>() ?? true;
            if (enabled && !string.IsNullOrWhiteSpace(url) && !repos.Contains(url, StringComparer.OrdinalIgnoreCase))
            {
                repos.Add(url);
            }
        }

        return repos;
    }

    private enum SortMode
    {
        Name,
        LastUpdate,
        DownloadCount,
        Author,
    }

    private sealed class CachedRepo
    {
        public string? ETag { get; set; }
        public string? LastModified { get; set; }
        public List<CachedManifest> Manifests { get; set; } = [];
    }

    private sealed class CachedManifest
    {
        public string Name { get; set; } = string.Empty;
        public string InternalName { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? RepoUrl { get; set; }
        public string? IconUrl { get; set; }
        public List<string> ImageUrls { get; set; } = [];
        public long LastUpdate { get; set; }
        public long DownloadCount { get; set; }
        public List<string> CategoryTags { get; set; } = [];
    }

    private sealed class ManifestEntry : IDisposable
    {
        public ManifestEntry(string name, string internalName, string author, string version, string description, string repo, string? repoUrl, string? iconUrl, List<string> imageUrls, long lastUpdate, long downloadCount, List<string> categoryTags)
        {
            CategoryTags = categoryTags;
            Name = name;
            InternalName = internalName;
            Author = author;
            Version = version;
            Description = description;
            Repo = repo;
            RepoUrl = repoUrl;
            IconUrl = iconUrl;
            ImageUrlList = imageUrls;
            LastUpdate = lastUpdate;
            DownloadCount = downloadCount;
        }

        public string Name { get; }
        public string InternalName { get; }
        public string Author { get; }
        public string Version { get; }
        public string Description { get; }
        public string Repo { get; }
        public string? RepoUrl { get; }
        public string? IconUrl { get; }
        public List<string> ImageUrlList { get; }
        public long LastUpdate { get; }
        public long DownloadCount { get; }
        public List<string> CategoryTags { get; }
        public IDalamudTextureWrap? Icon { get; set; }
        public List<IDalamudTextureWrap> Images { get; } = [];

        public void Dispose()
        {
            Icon?.Dispose();
            Icon = null;
            foreach (var image in Images)
            {
                image.Dispose();
            }

            Images.Clear();
        }
    }
}
