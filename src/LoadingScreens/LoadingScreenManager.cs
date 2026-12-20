using AzusSecretVault.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Controllers;
using KamiToolKit.Enums;
using KamiToolKit.Nodes;
using KamiToolKit.Timelines;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace AzusSecretVault.LoadingScreens;

/// <summary>
/// Replaces the artwork of the native <c>_LocationTitle</c> loading screen add-on with random
/// images from the configured list.
/// </summary>
/// <remarks>
/// The flow follows VanillaPlus' FancyLoadingScreens handling: the image is chosen and the
/// presentation is started at the teleport or territory-change trigger, and the add-on setup
/// only attaches the node. In contrast to the original Custom Loading Screens plugin, the
/// texture load is generation-checked and the animation starts once the texture is ready, so
/// slow or overlapping image loads cannot show a stale image or leave the screen without one.
/// </remarks>
internal sealed class LoadingScreenManager : IDisposable
{
    private readonly ModuleContext _context;
    private readonly LoadingScreensSettings _settings;
    private readonly ConcurrentQueue<TextureLoadResult> _completedLoads = new();
    private Hook<Telepo.Delegates.Teleport>? _teleportHook;
    private AddonController? _locationTitleController;
    private IDisposable? _postHideSubscription;
    private IDisposable? _territorySubscription;
    private TimelineNode<ImGuiImageNode>? _artworkImageNode;
    private CancellationTokenSource? _loadCancellation;
    private IDalamudTextureWrap? _readyTexture;
    private long _loadGeneration;
    private string? _nextImagePath;
    private string? _currentImagePath;
    private bool _presentationActive;
    private bool _isTeleporting;
    private bool _started;
    private bool _disposed;
    private bool _loadErrorLogged;
    private bool _missingImagesLogged;

    public LoadingScreenManager(ModuleContext context, LoadingScreensSettings settings)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);

        _context = context;
        _settings = settings;
    }

    public bool IsStarted => _started;

    /// <summary>Starts the native hook and the <c>_LocationTitle</c> add-on controller.</summary>
    public unsafe void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
            return;

        try
        {
            _teleportHook = _context.GameInteropProvider.HookFromAddress<Telepo.Delegates.Teleport>(
                Telepo.MemberFunctionPointers.Teleport,
                OnTeleport);
            _teleportHook.Enable();

            _locationTitleController = new AddonController
            {
                AddonName = "_LocationTitle",
                OnSetup = OnLocationTitleSetup,
                OnDraw = OnLocationTitleDraw,
                OnFinalize = OnLocationTitleFinalize,
            };
            _locationTitleController.Enable();

            _postHideSubscription = _context.SubscribeAddonEvent(
                AddonEvent.PostHide,
                "_LocationTitle",
                OnLoadingScreenHide);
            _territorySubscription = _context.SubscribeTerritoryChanged(OnTerritoryChanged);
            _started = true;
            _loadErrorLogged = false;
        }
        catch (Exception)
        {
            StopCore();
            throw;
        }
    }

    /// <summary>Stops the native hook and removes the attached node.</summary>
    public void Stop()
    {
        if (!_started && _teleportHook is null && _locationTitleController is null)
            return;

        StopCore();
    }

    /// <summary>Processes completed texture loads on the framework thread.</summary>
    public void Update()
    {
        if (_disposed)
            return;

        while (_completedLoads.TryDequeue(out var result))
        {
            if (result.Generation != _loadGeneration || !_presentationActive || !_started)
            {
                DisposeTexture(result.Texture);
                continue;
            }

            if (result.Error is not null)
            {
                LogLoadError(result.Path, result.Error);
                continue;
            }

            if (result.Texture is null)
                continue;

            DisposeReadyTexture();
            _readyTexture = result.Texture;
            _loadErrorLogged = false;
            TryApplyReadyTexture();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopCore();

        while (_completedLoads.TryDequeue(out var result))
            DisposeTexture(result.Texture);
    }

    private void StopCore()
    {
        _started = false;
        _presentationActive = false;
        _isTeleporting = false;
        _nextImagePath = null;

        DisposeSubscription(ref _postHideSubscription);
        DisposeSubscription(ref _territorySubscription);
        CancelPendingLoad();

        try
        {
            _locationTitleController?.Dispose();
        }
#pragma warning disable CA1031 // A failed controller shutdown must not skip the rest of the cleanup.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "Custom Loading Screens could not dispose its add-on controller.");
        }
#pragma warning restore CA1031
        finally
        {
            _locationTitleController = null;
        }

        DisposeArtworkNode();

        var hook = _teleportHook;
        _teleportHook = null;
        if (hook is not null)
        {
            try
            {
                hook.Dispose();
            }
#pragma warning disable CA1031 // A failed hook cleanup must not skip the rest of the cleanup.
            catch (Exception ex)
            {
                _context.PluginLog.Error(ex, "Custom Loading Screens could not dispose its teleport hook.");
            }
#pragma warning restore CA1031
        }

        while (_completedLoads.TryDequeue(out var result))
            DisposeTexture(result.Texture);
    }

    private void DisposeSubscription(ref IDisposable? subscription)
    {
        var current = subscription;
        subscription = null;
        if (current is null)
            return;

        try
        {
            current.Dispose();
        }
#pragma warning disable CA1031 // Event cleanup failures are logged and must not block the rest of Stop.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "Custom Loading Screens could not unregister an event subscription.");
        }
#pragma warning restore CA1031
    }

    private unsafe void OnLocationTitleSetup(AtkUnitBase* addon)
    {
        if (_disposed || addon is null)
            return;

        DisposeArtworkNode();

        _artworkImageNode = new TimelineNode<ImGuiImageNode>
        {
            ContentNode =
            {
                FitTexture = true,
            },
            IsVisible = false,

            LabelsetTimeline = new TimelineBuilder()
                .BeginFrameSet(1, 480)
                .AddLabel(1, 1, AtkTimelineJumpBehavior.Start, 0)
                .AddLabel(480, 0, AtkTimelineJumpBehavior.PlayOnce, 0)
                .EndFrameSet()
                .Build(),

            ContentTimeline = new TimelineBuilder()
                .BeginFrameSet(1, 480)
                .AddFrame(1, scale: new Vector2(1f, 1f), alpha: 0)
                .AddFrame(60, scale: new Vector2(1.1f, 1.1f), alpha: 255)
                .AddFrame(480, scale: new Vector2(1.4f, 1.4f), alpha: 255)
                .EndFrameSet()
                .Build(),
        };

        _artworkImageNode.AttachNode(addon, NodePosition.AsFirstChild);
        TryApplyReadyTexture();
    }

    private unsafe void OnLocationTitleDraw(AtkUnitBase* addon)
    {
        if (_artworkImageNode is null || addon is null || addon->RootNode is null)
            return;

        var screenSize = (Vector2)AtkStage.Instance()->ScreenSize;
        var rootScale = new Vector2(addon->RootNode->GetScaleX(), addon->RootNode->GetScaleY());
        if (!float.IsFinite(rootScale.X) || !float.IsFinite(rootScale.Y)
            || rootScale.X == 0f || rootScale.Y == 0f)
        {
            return;
        }

        var position = new Vector2(addon->RootNode->X, addon->RootNode->Y);
        _artworkImageNode.Position = -position / rootScale;
        _artworkImageNode.Size = screenSize / rootScale;
        _artworkImageNode.ContentNode.Origin = screenSize / rootScale / 2f;
    }

    private unsafe void OnLocationTitleFinalize(AtkUnitBase* addon)
    {
        DisposeArtworkNode();
        _presentationActive = false;
        _isTeleporting = false;
        CancelPendingLoad();
    }

    private void OnLoadingScreenHide(AddonEvent type, AddonArgs args)
    {
        if (_disposed)
            return;

        HideArtworkNode();
        _presentationActive = false;
        _isTeleporting = false;
        CancelPendingLoad();
        PrepareNextImage();
    }

    private void OnTerritoryChanged(uint territoryId)
    {
        if (_disposed || !_started)
            return;

        if (_isTeleporting)
        {
            _isTeleporting = false;
            return;
        }

        BeginPresentation();
    }

    private unsafe bool OnTeleport(Telepo* thisPtr, uint aetheryteId, byte subIndex)
    {
        if (_teleportHook is null)
            return false;

        var accepted = _teleportHook.Original(thisPtr, aetheryteId, subIndex);
        try
        {
            if (accepted && _started && !_disposed)
            {
                _isTeleporting = true;
                BeginPresentation();
            }
        }
#pragma warning disable CA1031 // A failing custom image must never break the teleport call.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "Custom Loading Screens failed while handling a teleport.");
        }
#pragma warning restore CA1031

        return accepted;
    }

    private void BeginPresentation()
    {
        if (_disposed || !_started)
            return;

        if (_settings.ImagePaths.Count == 0)
        {
            _presentationActive = false;
            HideArtworkNode();
            CancelPendingLoad();
            return;
        }

        _presentationActive = true;
        HideArtworkNode();

        var path = TakeNextImagePath();
        if (string.IsNullOrWhiteSpace(path))
        {
            _presentationActive = false;
            return;
        }

        _currentImagePath = path;
        StartTextureLoad(path);
    }

    private string? TakeNextImagePath()
    {
        var paths = GetExistingImagePaths();
        if (paths.Count == 0)
            return null;

        string? candidate = null;
        if (!string.IsNullOrWhiteSpace(_nextImagePath)
            && paths.Contains(_nextImagePath, StringComparer.OrdinalIgnoreCase))
        {
            candidate = _nextImagePath;
        }

        _nextImagePath = null;
        return candidate ?? PickRandomPath(paths, _currentImagePath);
    }

    /// <summary>
    /// Returns only the configured images that still exist on disk. A path that was moved or
    /// deleted must not produce a failing native texture load on every loading screen.
    /// </summary>
    private List<string> GetExistingImagePaths()
    {
        var existing = new List<string>(_settings.ImagePaths.Count);
        foreach (var path in _settings.ImagePaths)
        {
            if (File.Exists(path))
                existing.Add(path);
        }

        if (existing.Count == 0 && _settings.ImagePaths.Count > 0 && !_missingImagesLogged)
        {
            _missingImagesLogged = true;
            _context.PluginLog.Warning(
                "None of the configured loading screen images exist on disk; the game's loading screen remains visible.");
        }
        else if (existing.Count > 0)
        {
            _missingImagesLogged = false;
        }

        return existing;
    }

    private static string PickRandomPath(System.Collections.Generic.List<string> paths, string? exclude)
    {
        if (paths.Count == 1)
            return paths[0];

        for (var attempt = 0; attempt < 8; attempt++)
        {
            var candidate = paths[RandomNumberGenerator.GetInt32(paths.Count)];
            if (!string.Equals(candidate, exclude, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return paths[RandomNumberGenerator.GetInt32(paths.Count)];
    }

    private void PrepareNextImage()
    {
        _nextImagePath = null;
        var paths = GetExistingImagePaths();
        if (paths.Count == 0)
            return;

        _nextImagePath = PickRandomPath(paths, _currentImagePath);

        // Ask the shared texture provider to begin loading the next file while the loading
        // screen is hidden, so the next presentation usually receives it quickly.
        try
        {
            _ = _context.TextureProvider.GetFromFile(_nextImagePath).GetWrapOrDefault();
        }
#pragma warning disable CA1031 // Preloading is only an optimization; the next presentation loads again if needed.
        catch (Exception)
        {
            // Ignore preload failures; the real load reports the error.
        }
#pragma warning restore CA1031
    }

    private void StartTextureLoad(string path)
    {
        CancelPendingLoad();

        var generation = _loadGeneration;
        var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        var token = cancellation.Token;

        ISharedImmediateTexture sharedTexture;
        try
        {
            sharedTexture = _context.TextureProvider.GetFromFile(path);
        }
#pragma warning disable CA1031 // An invalid path is reported in the UI log instead of breaking the loading screen.
        catch (Exception ex)
        {
            LogLoadError(path, ex);
            return;
        }
#pragma warning restore CA1031

        _ = LoadTextureAsync(sharedTexture, generation, path, token);
    }

    private async Task LoadTextureAsync(
        ISharedImmediateTexture sharedTexture,
        long generation,
        string path,
        CancellationToken token)
    {
        try
        {
            var texture = await sharedTexture.RentAsync(token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                texture.Dispose();
                return;
            }

            _completedLoads.Enqueue(new TextureLoadResult(generation, path, texture, null));
        }
        catch (OperationCanceledException)
        {
            // A newer loading screen or module stop superseded this request.
        }
#pragma warning disable CA1031 // Background texture loading must report failures through the main-thread queue.
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                _completedLoads.Enqueue(new TextureLoadResult(generation, path, null, ex));
        }
#pragma warning restore CA1031
    }

    private void CancelPendingLoad()
    {
        _loadGeneration = Interlocked.Increment(ref _loadGeneration);

        var cancellation = _loadCancellation;
        _loadCancellation = null;
        if (cancellation is not null)
        {
            try
            {
                cancellation.Cancel();
            }
#pragma warning disable CA1031 // Cancellation callbacks must not interrupt the loading-screen cleanup.
            catch (Exception)
            {
                // Ignore cancellation callback failures.
            }
#pragma warning restore CA1031

            cancellation.Dispose();
        }

        DisposeReadyTexture();
    }

    private void TryApplyReadyTexture()
    {
        if (_readyTexture is null
            || !_presentationActive
            || !_started
            || _disposed
            || _artworkImageNode is null)
        {
            return;
        }

        var texture = _readyTexture;
        _readyTexture = null;
        try
        {
            _artworkImageNode.ContentNode.LoadTexture(texture);
            _artworkImageNode.ContentNode.TextureSize = texture.Size;
            _artworkImageNode.ContentNode.MarkDirty();
            _artworkImageNode.Timeline?.PlayAnimation(1, true);
            _artworkImageNode.IsVisible = true;
        }
#pragma warning disable CA1031 // A failed texture swap must fall back to the game's loading screen.
        catch (Exception ex)
        {
            DisposeTexture(texture);
            HideArtworkNode();
            LogLoadError(_currentImagePath ?? string.Empty, ex);
        }
#pragma warning restore CA1031
    }

    private void HideArtworkNode()
    {
        if (_artworkImageNode is not null)
            _artworkImageNode.IsVisible = false;
    }

    private void DisposeArtworkNode()
    {
        var node = _artworkImageNode;
        _artworkImageNode = null;
        if (node is null)
            return;

        try
        {
            node.Dispose();
        }
#pragma warning disable CA1031 // A failed node disposal is logged and must not keep the module from stopping.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "Custom Loading Screens could not dispose its artwork node.");
        }
#pragma warning restore CA1031
    }

    private void DisposeReadyTexture()
    {
        var texture = _readyTexture;
        _readyTexture = null;
        DisposeTexture(texture);
    }

    private void DisposeTexture(IDalamudTextureWrap? texture)
    {
        if (texture is null)
            return;

        try
        {
            texture.Dispose();
        }
#pragma warning disable CA1031 // Texture cleanup failures are logged and ignored.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "Custom Loading Screens could not dispose a texture.");
        }
#pragma warning restore CA1031
    }

    private void LogLoadError(string path, Exception error)
    {
        if (_loadErrorLogged)
            return;

        _loadErrorLogged = true;
        _context.PluginLog.Error(
            error,
            $"Custom Loading Screens could not load image '{path}'. The game's loading screen remains visible.");
    }

    private readonly record struct TextureLoadResult(
        long Generation,
        string Path,
        IDalamudTextureWrap? Texture,
        Exception? Error);
}
