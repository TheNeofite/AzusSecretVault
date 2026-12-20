using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace AzusSecretVault.LoadingScreens;

/// <summary>Manages the custom loading screen image list directly inside the module card.</summary>
internal sealed class LoadingScreensUi
{
    private static readonly Vector4 ErrorColor = new(1f, 0.35f, 0.35f, 1f);

    private readonly ModuleContext _context;
    private readonly LoadingScreensSettings _settings;
    private readonly NativeImageFilePicker _filePicker;
    private readonly Dictionary<string, ISharedImmediateTexture> _sharedTextures =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _textureErrors =
        new(StringComparer.OrdinalIgnoreCase);
    private string _selectedImagePath = string.Empty;
    private string? _filePickerError;

    public LoadingScreensUi(ModuleContext context, LoadingScreensSettings settings)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);

        _context = context;
        _settings = settings;
        _filePicker = new NativeImageFilePicker(context);
    }

    public string? SaveError { get; private set; }

    public void Draw()
    {
        _settings.Normalize();
        DrainFilePickerResults();

        if (!string.IsNullOrWhiteSpace(SaveError))
        {
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
                ImGui.TextWrapped($"Custom Loading Screens settings: {SaveError}");
        }

        if (!string.IsNullOrWhiteSpace(_filePickerError))
        {
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            using (ImRaii.PushColor(ImGuiCol.Text, ErrorColor))
                ImGui.TextWrapped(_filePickerError);
        }

        ImGui.BeginDisabled(_filePicker.IsOpen);
        var addClicked = false;
        try
        {
            addClicked = ImGui.Button("Add Image##loadingScreensAdd");
        }
        finally
        {
            ImGui.EndDisabled();
        }

        if (addClicked)
            _filePicker.Open();

        DrawTooltip(
            "Opens the Windows file dialog. " +
            "Choose an image that replaces the game's loading screen artwork.");

        ImGui.SameLine();
        ImGui.BeginDisabled(_settings.ImagePaths.Count == 0);
        var clearClicked = false;
        try
        {
            clearClicked = ImGui.Button("Clear all##loadingScreensClear");
        }
        finally
        {
            ImGui.EndDisabled();
        }

        if (clearClicked)
        {
            _settings.ImagePaths.Clear();
            _selectedImagePath = string.Empty;
            _sharedTextures.Clear();
            _textureErrors.Clear();
            PersistSettings();
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        var countText = _settings.ImagePaths.Count == 1
            ? "1 image configured"
            : $"{_settings.ImagePaths.Count} images configured";
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
            ImGui.TextUnformatted(countText);

        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));

        if (_settings.ImagePaths.Count == 0)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
            {
                ImGui.TextWrapped(
                    "No custom images configured. The game's default loading screen remains visible. " +
                    "Add one or more images to replace it while teleporting or changing territories.");
            }

            return;
        }

        var openPreview = false;
        ImGui.BeginChild("###loadingScreensImageList", new Vector2(0, Theme.Px(300f)), true);
        try
        {
            openPreview = DrawImageList();
        }
        finally
        {
            ImGui.EndChild();
        }

        if (openPreview)
            ImGui.OpenPopup("LoadingScreensLargePreview");

        DrawLargePreview();
    }

    private bool DrawImageList()
    {
        var openPreview = false;
        if (!ImGui.BeginTable(
                "###loadingScreensImageTable",
                3,
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
        {
            return false;
        }

        try
        {
            ImGui.TableSetupColumn("Preview", ImGuiTableColumnFlags.WidthFixed, Theme.Px(176f));
            ImGui.TableSetupColumn("Image", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, Theme.Px(88f));

            var paths = new List<string>(_settings.ImagePaths);
            for (var i = 0; i < paths.Count; i++)
            {
                var path = paths[i];
                ImGui.TableNextRow();
                ImGui.TableNextColumn();

                using (ImRaii.PushId(i))
                {
                    var clicked = false;
#pragma warning disable CA2000 // The wrap is owned by the shared texture, not by this UI.
                    var thumbnail = TryGetTexture(path);
#pragma warning restore CA2000
                    if (thumbnail is not null && thumbnail.Width > 0 && thumbnail.Height > 0)
                    {
                        var width = Theme.Px(160f);
                        var height = Math.Clamp(width * thumbnail.Height / thumbnail.Width, Theme.Px(52f), Theme.Px(160f));
                        clicked = ImGui.ImageButton(thumbnail.Handle, new Vector2(width, height));
                    }
                    else
                    {
                        ImGui.Dummy(new Vector2(Theme.Px(160f), Theme.Px(24f)));
                        var status = GetTextureStatus(path);
                        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                            ImGui.TextWrapped(status);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip(status);
                    }

                    if (clicked)
                    {
                        _selectedImagePath = path;
                        openPreview = true;
                    }

                    if (thumbnail is not null && ImGui.IsItemHovered())
                        ImGui.SetTooltip("Click to preview this image.");
                }

                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextWrapped(Path.GetFileName(path));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(path);

                ImGui.TableNextColumn();
                if (ImGui.Button($"Preview##loadingScreensPreview{i}"))
                {
                    _selectedImagePath = path;
                    openPreview = true;
                }

                if (ImGui.Button($"Delete##loadingScreensDelete{i}"))
                {
                    _settings.ImagePaths.Remove(path);
                    if (string.Equals(_selectedImagePath, path, StringComparison.OrdinalIgnoreCase))
                        _selectedImagePath = string.Empty;
                    _sharedTextures.Remove(path);
                    _textureErrors.Remove(path);
                    PersistSettings();
                }
            }
        }
        finally
        {
            ImGui.EndTable();
        }

        return openPreview;
    }

    private void DrawLargePreview()
    {
        if (string.IsNullOrWhiteSpace(_selectedImagePath))
            return;

        // Only set the next-window data when the popup actually begins this frame; otherwise it
        // would be applied to the next unrelated window.
        if (ImGui.IsPopupOpen("LoadingScreensLargePreview"))
            ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));

        using var popup = ImRaii.Popup("LoadingScreensLargePreview", ImGuiWindowFlags.AlwaysAutoResize);
        if (!popup.Success)
            return;

#pragma warning disable CA2000 // The wrap is owned by the shared texture, not by this UI.
        var preview = TryGetTexture(_selectedImagePath);
#pragma warning restore CA2000

        var width = 0f;
        var height = 0f;
        if (preview is not null && preview.Width > 0 && preview.Height > 0)
        {
            var displaySize = ImGui.GetIO().DisplaySize;
            width = MathF.Min(1024f, displaySize.X * 0.8f);
            height = width * preview.Height / preview.Width;
            var maxHeight = displaySize.Y * 0.8f;
            if (height > maxHeight)
            {
                height = maxHeight;
                width = height * preview.Width / preview.Height;
            }
        }

        // The header table uses an explicit width, so the right-aligned close button can never
        // feed back into the auto-resizing window and stretch it.
        if (DrawPreviewHeader(width))
            return;

        if (preview is null || width <= 0f || height <= 0f)
        {
            ImGui.TextWrapped(GetTextureStatus(_selectedImagePath));
            return;
        }

        ImGui.Image(preview.Handle, new Vector2(width, height));
    }

    /// <summary>Draws the file name and the top-right close button. Returns true when closed.</summary>
    private bool DrawPreviewHeader(float imageWidth)
    {
        var closeButtonSize = ImGui.GetFrameHeight();
        var tableWidth = imageWidth > 0f ? imageWidth : ImGui.GetFontSize() * 30f;
        var closed = false;

        if (!ImGui.BeginTable(
                "##loadingScreensPreviewHeader",
                2,
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings,
                new Vector2(tableWidth, 0f)))
        {
            return false;
        }

        try
        {
            ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Close", ImGuiTableColumnFlags.WidthFixed, closeButtonSize);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                ImGui.TextUnformatted(Path.GetFileName(_selectedImagePath));

            ImGui.TableNextColumn();
            if (ImGuiComponents.IconButton(
                    (int)ImGui.GetID("##loadingScreensPreviewClose"),
                    FontAwesomeIcon.Times))
            {
                ImGui.CloseCurrentPopup();
                closed = true;
            }
        }
        finally
        {
            ImGui.EndTable();
        }

        return closed;
    }

    private string GetTextureStatus(string path)
    {
        if (_textureErrors.TryGetValue(path, out var error))
            return error;

        return File.Exists(path)
            ? "Loading the image…"
            : "File not found. The image may have been moved or deleted.";
    }

#pragma warning disable CA2000 // The wrap is owned by the shared texture, not by this UI.
    private IDalamudTextureWrap? TryGetTexture(string path)
    {
        if (_sharedTextures.TryGetValue(path, out var sharedTexture))
            return TryGetWrap(path, sharedTexture);

        if (!File.Exists(path))
        {
            _textureErrors[path] = "File not found. The image may have been moved or deleted.";
            return null;
        }

        try
        {
            sharedTexture = _context.TextureProvider.GetFromFile(path);
            _sharedTextures[path] = sharedTexture;
            return TryGetWrap(path, sharedTexture);
        }
#pragma warning disable CA1031 // Invalid or missing image paths are reported inline instead of breaking the list.
        catch (Exception ex)
        {
            _textureErrors[path] = ex.Message;
            return null;
        }
#pragma warning restore CA1031
    }

    private IDalamudTextureWrap? TryGetWrap(string path, ISharedImmediateTexture sharedTexture)
    {
        try
        {
            if (sharedTexture.TryGetWrap(out var wrap, out var error))
            {
                _textureErrors.Remove(path);
                return wrap;
            }

            if (error is not null)
                _textureErrors[path] = error.Message;
            return null;
        }
#pragma warning disable CA1031 // A failed texture load is reported inline instead of breaking the list.
        catch (Exception ex)
        {
            _textureErrors[path] = ex.Message;
            return null;
        }
#pragma warning restore CA1031
    }
#pragma warning restore CA2000

    private void DrainFilePickerResults()
    {
        while (_filePicker.TryDequeueResult(out var path, out var error))
        {
            if (!string.IsNullOrWhiteSpace(error))
            {
                _filePickerError = error;
                continue;
            }

            if (string.IsNullOrWhiteSpace(path))
                continue;

            if (!IsSupportedImage(path))
            {
                _filePickerError =
                    $"'{Path.GetFileName(path)}' is not a supported image file. Use PNG, JPG, JPEG or BMP.";
                continue;
            }

            _filePickerError = null;
            if (_settings.AddImage(path))
                PersistSettings();
        }
    }

    private static bool IsSupportedImage(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase);
    }

    private void PersistSettings()
    {
        _settings.SaveTo(_context.Settings);
        if (_context.SaveSettings())
        {
            SaveError = null;
            return;
        }

        SaveError = "The settings could not be saved. See the Dalamud log for details.";
    }

    private static void DrawTooltip(string text)
    {
        if (!ImGui.IsItemHovered())
            return;

        ImGui.BeginTooltip();
        try
        {
            ImGui.TextUnformatted(text);
        }
        finally
        {
            ImGui.EndTooltip();
        }
    }
}
