using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace AzusSecretVault.Cammy;

/// <summary>Finite slider values and bounds that are safe to pass to ImGui.</summary>
internal readonly record struct CammySliderRange(float Value, float Minimum, float Maximum);

/// <summary>Renders all Cammy controls directly inside the vault module card.</summary>
internal sealed unsafe class CammySettingsUi
{
    private readonly ModuleContext _context;
    private readonly CammySettings _settings;
    private readonly CammyGame _game;
    private readonly CammyPresetManager _presetManager;
    private readonly CammyFreeCam _freeCam;
    private int _selectedPreset = -1;
    private float _presetTabHeight;
    private string _lastSettingsSnapshot;
    private long _nextSaveAt;

    public CammySettingsUi(
        ModuleContext context,
        CammySettings settings,
        CammyGame game,
        CammyPresetManager presetManager,
        CammyFreeCam freeCam)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(presetManager);
        ArgumentNullException.ThrowIfNull(freeCam);

        _context = context;
        _settings = settings;
        _game = game;
        _presetManager = presetManager;
        _freeCam = freeCam;
        _lastSettingsSnapshot = context.Settings.ToString(Newtonsoft.Json.Formatting.None);
    }

    public void Draw()
    {
        // Match upstream Cammy's ImGui contract: only a successful Begin call owns the
        // corresponding End call. This is especially important for unselected tabs.
        if (ImGui.BeginTabBar("###cammyTabs"))
        {
            try
            {
                if (ImGui.BeginTabItem("Presets"))
                {
                    try
                    {
                        DrawFixedHeightTab(DrawPresets, isReferenceTab: true);
                    }
                    finally
                    {
                        ImGui.EndTabItem();
                    }
                }

                if (ImGui.BeginTabItem("Camera"))
                {
                    try
                    {
                        DrawFixedHeightTab(DrawCameraSettings);
                    }
                    finally
                    {
                        ImGui.EndTabItem();
                    }
                }

                if (ImGui.BeginTabItem("Free Cam"))
                {
                    try
                    {
                        DrawFixedHeightTab(DrawFreeCamSettings);
                    }
                    finally
                    {
                        ImGui.EndTabItem();
                    }
                }
            }
            finally
            {
                ImGui.EndTabBar();
            }
        }

        _settings.SaveTo(_context.Settings);

        // The UI edits the in-memory settings every frame. Persist real changes at a throttled
        // rate so a crash cannot lose preset or camera edits, like upstream Cammy saves on change.
        var snapshot = _context.Settings.ToString(Newtonsoft.Json.Formatting.None);
        if (string.Equals(snapshot, _lastSettingsSnapshot, StringComparison.Ordinal))
            return;

        var now = Environment.TickCount64;
        if (now < _nextSaveAt)
            return;

        if (_context.SaveSettings())
        {
            _lastSettingsSnapshot = snapshot;
            _nextSaveAt = now + 500;
        }
    }

    /// <summary>
    /// Keeps every tab at the height of the Presets tab so switching tabs does not resize the
    /// vault card. The reference height is measured from the first tab itself.
    /// </summary>
    private void DrawFixedHeightTab(Action draw, bool isReferenceTab = false)
    {
        ArgumentNullException.ThrowIfNull(draw);

        var start = ImGui.GetCursorPosY();
        draw();
        var used = ImGui.GetCursorPosY() - start;
        if (isReferenceTab)
        {
            _presetTabHeight = used;
            return;
        }

        if (_presetTabHeight > used)
            ImGui.Dummy(new Vector2(0f, _presetTabHeight - used));
    }

    private void DrawPresets()
    {
        if (_settings.Presets.Count == 0)
            _selectedPreset = -1;
        else if (_selectedPreset < 0 || _selectedPreset >= _settings.Presets.Count)
            _selectedPreset = 0;

        var currentPreset = SelectedPreset;

        if (ImGui.Button("Add preset"))
        {
            _settings.Presets.Add(new CammyPresetSettings
            {
                Name = $"New Preset {_settings.Presets.Count + 1}",
                LookAtHeightOffset = _game.GetDefaultLookAtHeightOffset() ?? 0f,
            });
            _selectedPreset = _settings.Presets.Count - 1;
            currentPreset = SelectedPreset;
        }

        ImGui.SameLine();
        if (ImGui.Button("Clone preset") && currentPreset is not null)
        {
            _settings.Presets.Add(currentPreset.Clone());
            _selectedPreset = _settings.Presets.Count - 1;
            currentPreset = SelectedPreset;
        }

        ImGui.SameLine();
        if (ImGui.Button("Move up") && currentPreset is not null && _selectedPreset > 0)
        {
            _settings.Presets.RemoveAt(_selectedPreset);
            _selectedPreset--;
            _settings.Presets.Insert(_selectedPreset, currentPreset);
            SyncPresetOverrideIdentity();
        }

        ImGui.SameLine();
        if (ImGui.Button("Move down")
            && currentPreset is not null
            && _selectedPreset < _settings.Presets.Count - 1)
        {
            _settings.Presets.RemoveAt(_selectedPreset);
            _selectedPreset++;
            _settings.Presets.Insert(_selectedPreset, currentPreset);
            SyncPresetOverrideIdentity();
        }

        ImGui.SameLine();
        if (ImGui.Button("Delete preset") && currentPreset is not null)
        {
            if (currentPreset == _presetManager.PresetOverride)
                SetPresetOverride(null);

            _settings.Presets.RemoveAt(_selectedPreset);
            _selectedPreset = Math.Min(_selectedPreset, _settings.Presets.Count - 1);
            currentPreset = null;
            SyncPresetOverrideIdentity();
        }

        ImGui.Separator();

        if (ImGui.Button("Apply preset") && currentPreset is not null)
            SetPresetOverride(currentPreset);

        ImGui.SameLine();
        if (ImGui.Button("Clear override"))
            SetPresetOverride(null);

        ImGui.SameLine();
        ImGui.TextDisabled("Double-click also applies a preset.");

        // A preset only forces zoom/FoV when the matching start option is enabled; otherwise it
        // merely limits the camera. Without this hint an applied preset can appear to do nothing.
        ImGui.TextDisabled(
            "Zoom and FoV are only forced when \"Use starting zoom/FoV\" is enabled; otherwise a preset only sets the limits.");

        // Both panes use a bounded, scrollable height. A zero-height child would fill the
        // remaining parent space and made the auto-sized vault card grow without a limit.
        var panelHeight = Theme.Px(280f);
        var listWidth = Theme.Px(220f);
        ImGui.BeginChild("###cammyPresetList", new Vector2(listWidth, panelHeight), true);
        try
        {
            for (var i = 0; i < _settings.Presets.Count; i++)
            {
                var preset = _settings.Presets[i];
                ImGui.PushID(i);

                // Only the preset that is actually in effect is marked. An override takes
                // precedence over the automatically applied preset, so the underlying active
                // preset must not stay green while another preset is overriding it.
                var isCurrent = preset == _presetManager.CurrentPreset;
                var isOverride = preset == _presetManager.PresetOverride;
                if (isCurrent)
                    ImGui.PushStyleColor(ImGuiCol.Text, isOverride ? new Vector4(1f, 0.7f, 0f, 1f) : new Vector4(0f, 1f, 0f, 1f));

                if (ImGui.Selectable(preset.Name, _selectedPreset == i))
                    _selectedPreset = i;

                if (isCurrent)
                    ImGui.PopStyleColor();

                if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    SetPresetOverride(isOverride ? null : preset);

                ImGui.PopID();
            }
        }
        finally
        {
            ImGui.EndChild();
        }

        if (currentPreset is null)
        {
            ImGui.TextDisabled("Select a preset to edit it.");
            return;
        }

        ImGui.SameLine();
        ImGui.BeginChild("###cammyPresetEditor", new Vector2(0f, panelHeight), true);
        try
        {
            DrawPresetEditor(currentPreset);
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    private void DrawPresetEditor(CammyPresetSettings preset)
    {
        var name = preset.Name;
        if (ImGui.InputText("Name", ref name, 64))
        {
            preset.Name = name;
            SyncPresetOverrideIdentity();
        }

        if (preset != _presetManager.CurrentPreset)
            ImGui.TextDisabled("This preset is not active. Apply it in the list to see edits live.");

        ImGui.Separator();

        var changed = false;
        changed |= ImGui.Checkbox("Use starting zoom", ref preset.UseStartZoom);
        changed |= ImGui.Checkbox("Use starting FoV", ref preset.UseStartFoV);
        if (preset.UseStartZoom || preset.UseStartFoV)
            changed |= ImGui.Checkbox("Apply starting values only on login", ref preset.UseStartOnLogin);

        ImGui.Separator();
        ImGui.TextUnformatted("Zoom");
        changed |= AddSubtractAction("Zoom values", 0.1f, value =>
        {
            preset.StartZoom += value;
            preset.MinZoom += value;
            preset.MaxZoom += value;
        });

        if (preset.UseStartZoom)
            changed |= ResetSlider("Starting zoom", ref preset.StartZoom, preset.MinZoom, preset.MaxZoom, 6f, "%.2f");
        changed |= ResetSlider("Minimum zoom", ref preset.MinZoom, 1f, preset.MaxZoom, 1.5f, "%.2f");
        changed |= ResetSlider("Maximum zoom", ref preset.MaxZoom, preset.MinZoom, 100f, 20f, "%.2f");
        changed |= ResetSlider("Zoom delta", ref preset.ZoomDelta, 0f, 5f, 0.75f, "%.2f");

        ImGui.Separator();
        ImGui.TextUnformatted("Field of view");
        changed |= AddSubtractAction("FoV values", 0.01f, value =>
        {
            preset.StartFoV += value;
            preset.MinFoV += value;
            preset.MaxFoV += value;
        });

        if (preset.UseStartFoV)
            changed |= ResetSlider("Starting FoV", ref preset.StartFoV, preset.MinFoV, preset.MaxFoV, 0.78f, "%f");
        changed |= ResetSlider("Minimum FoV", ref preset.MinFoV, 0.01f, preset.MaxFoV, 0.69f, "%f");
        changed |= ResetSlider("Maximum FoV", ref preset.MaxFoV, preset.MinFoV, 3f, 0.78f, "%f");
        changed |= ResetSlider("FoV delta", ref preset.FoVDelta, 0f, 0.5f, 0.08726646751f, "%f");
        ImGui.TextDisabled("Warning: a total FoV near 3.14 may cause lag or a crash in some weather.");

        ImGui.Separator();
        changed |= ResetSlider("Minimum V rotation", ref preset.MinVRotation, -1.569f, preset.MaxVRotation, -1.483530f, "%f");
        changed |= ResetSlider("Maximum V rotation", ref preset.MaxVRotation, preset.MinVRotation, 1.569f, 0.785398f, "%f");
        changed |= ResetSlider("Camera height offset", ref preset.HeightOffset, -1f, 1f, 0f, "%.2f");
        changed |= ResetSlider("Camera side offset", ref preset.SideOffset, -1f, 1f, 0f, "%.2f");
        changed |= ResetSlider("Tilt", ref preset.Tilt, -MathF.PI, MathF.PI, 0f, "%f");
        changed |= ResetSlider(
            "Look-at height offset",
            ref preset.LookAtHeightOffset,
            -10f,
            10f,
            _game.GetDefaultLookAtHeightOffset() ?? 0f,
            "%f");

        changed |= EnumCombo("View bobbing", preset.ViewBobMode, value => preset.ViewBobMode = value);

        if (changed && preset == _presetManager.CurrentPreset)
            _presetManager.ApplyPreset(preset);
    }

    private void DrawCameraSettings()
    {
        if (_game.IsCameraCollisionPatchAvailable)
        {
            var collisionDisabled = _settings.EnableCameraNoClippy;
            if (ImGui.Checkbox("Disable camera collision", ref collisionDisabled))
            {
                _settings.EnableCameraNoClippy = collisionDisabled;
                if (!_freeCam.Enabled)
                    _game.SetCameraCollisionDisabled(collisionDisabled);
            }
        }
        else
        {
            ImGui.TextDisabled("The camera-collision patch is unavailable in the current game build.");
        }

        EnumCombo(
            "Death camera mode",
            _settings.DeathCamMode,
            value => _settings.DeathCamMode = value);

        ImGui.Separator();
        var spectate = _game.EnableSpectating;
        if (ImGui.Checkbox("Spectate focus / soft target", ref spectate))
            _game.EnableSpectating = spectate;

        var camera = _game.WorldCamera;
        if (camera is null)
            return;

        ImGui.Separator();
        var tilt = camera->Tilt;
        if (ResetSlider("Live camera tilt", ref tilt, -MathF.PI, MathF.PI, 0f, "%f"))
            camera->Tilt = tilt;
    }

    private void DrawFreeCamSettings()
    {
        var enabled = _freeCam.Enabled;
        if (ImGui.Checkbox("Enable Free Cam", ref enabled))
        {
            if (!_freeCam.Toggle())
                ImGui.TextColored(new Vector4(1f, 0.7f, 0.2f, 1f),
                    "Free Cam is not ready because the camera is unavailable or pending cleanup could not be completed.");

            enabled = _freeCam.Enabled;
        }

        ImGui.TextWrapped(CammyFreeCam.ControlsString);

        var advancedControls = _settings.EnableAdvancedFreeCamControls;
        if (ImGui.Checkbox("Show advanced Free Cam controls", ref advancedControls))
            _settings.EnableAdvancedFreeCamControls = advancedControls;

        var fadeControls = _settings.FadeOutAdvancedFreeCamControls;
        if (ImGui.Checkbox("Fade advanced controls when inactive", ref fadeControls))
            _settings.FadeOutAdvancedFreeCamControls = fadeControls;

        if (!_freeCam.Enabled)
            return;

        ImGui.Separator();
        _freeCam.DrawControls();
    }

    private CammyPresetSettings? SelectedPreset
        => _selectedPreset >= 0 && _selectedPreset < _settings.Presets.Count
            ? _settings.Presets[_selectedPreset]
            : null;

    private void SetPresetOverride(CammyPresetSettings? preset)
    {
        _presetManager.SetCurrentPreset(preset);
        SyncPresetOverrideIdentity();
    }

    private void SyncPresetOverrideIdentity()
    {
        var preset = _presetManager.PresetOverride;
        if (preset is null || !_settings.Presets.Contains(preset))
        {
            _settings.PresetOverrideIndex = -1;
            _settings.PresetOverrideName = string.Empty;
            return;
        }

        _settings.PresetOverrideIndex = _settings.Presets.IndexOf(preset);
        _settings.PresetOverrideName = preset.Name;
    }

    private static bool ResetSlider(
        string label,
        ref float value,
        float minimum,
        float maximum,
        float resetValue,
        string format)
    {
        var changed = false;
        ImGui.PushID(label);
        try
        {
            // Fixed label and button columns keep every slider at the same x position and the
            // same width, regardless of how long the individual label is.
            if (ImGui.BeginTable("##sliderRow", 3))
            {
                try
                {
                    ImGui.TableSetupColumn("##label", ImGuiTableColumnFlags.WidthFixed, Theme.Px(190f));
                    ImGui.TableSetupColumn("##reset", ImGuiTableColumnFlags.WidthFixed, Theme.Px(52f));
                    ImGui.TableSetupColumn("##slider", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableNextRow();

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(label);

                    ImGui.TableNextColumn();
                    if (ImGui.Button("Reset"))
                    {
                        value = resetValue;
                        changed = true;
                    }

                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(-1f);

                    // ImGui asserts when a slider receives inverted or non-finite bounds and clamps
                    // the edited value to that range even when the user did not interact with it.
                    // Include the current value without changing the underlying preset during drawing.
                    var range = GetSafeSliderRange(value, minimum, maximum, resetValue);
                    var sliderValue = range.Value;
                    if (ImGui.SliderFloat("##value", ref sliderValue, range.Minimum, range.Maximum, format))
                    {
                        value = sliderValue;
                        changed = true;
                    }
                }
                finally
                {
                    ImGui.EndTable();
                }
            }
        }
        finally
        {
            ImGui.PopID();
        }

        return changed;
    }

    internal static CammySliderRange GetSafeSliderRange(
        float value,
        float minimum,
        float maximum,
        float resetValue)
    {
        var fallback = float.IsFinite(resetValue) ? resetValue : 0f;
        var sliderValue = float.IsFinite(value) ? value : fallback;

        // A bound may come from a different imported preset field than the value itself.
        // Sanitize both inputs before MathF.Min/Max so NaN cannot propagate into ImGui.
        if (!float.IsFinite(minimum))
            minimum = sliderValue;
        if (!float.IsFinite(maximum))
            maximum = sliderValue;

        var safeMinimum = MathF.Min(MathF.Min(minimum, maximum), sliderValue);
        var safeMaximum = MathF.Max(MathF.Max(minimum, maximum), sliderValue);
        if (!float.IsFinite(safeMinimum) || !float.IsFinite(safeMaximum))
        {
            safeMinimum = MathF.Min(sliderValue, fallback);
            safeMaximum = MathF.Max(sliderValue, fallback);
        }

        // SliderFloat requires a non-empty range. BitIncrement preserves finite values even
        // where adding a fixed epsilon would be rounded away; handle the upper endpoint too.
        if (safeMaximum <= safeMinimum)
        {
            if (safeMinimum < float.MaxValue)
            {
                safeMaximum = MathF.BitIncrement(safeMinimum);
            }
            else
            {
                safeMaximum = float.MaxValue;
                safeMinimum = MathF.BitDecrement(safeMaximum);
            }
        }

        return new CammySliderRange(sliderValue, safeMinimum, safeMaximum);
    }

    private static bool AddSubtractAction(string label, float step, Action<float> action)
    {
        var changed = false;
        ImGui.PushID(label);
        try
        {
            ImGui.PushButtonRepeat(true);
            try
            {
                if (ImGui.ArrowButton("##subtract", ImGuiDir.Down))
                {
                    action(-step);
                    changed = true;
                }

                ImGui.SameLine();
                if (ImGui.ArrowButton("##add", ImGuiDir.Up))
                {
                    action(step);
                    changed = true;
                }
            }
            finally
            {
                ImGui.PopButtonRepeat();
            }

            ImGui.SameLine();
            ImGui.TextUnformatted(label);
        }
        finally
        {
            ImGui.PopID();
        }

        return changed;
    }

    private static bool EnumCombo<T>(
        string label,
        T current,
        Action<T> onChanged)
        where T : struct, Enum
    {
        // BeginCombo only opens the popup when it returns true. Calling EndCombo for a closed
        // combo corrupts ImGui's popup and ID stacks and can trigger an assertion dialog.
        if (!ImGui.BeginCombo(label, current.ToString()))
            return false;

        var changed = false;
        try
        {
            foreach (T value in Enum.GetValues<T>())
            {
                if (!ImGui.Selectable(value.ToString(), value.Equals(current)))
                    continue;

                onChanged(value);
                changed = true;
            }
        }
        finally
        {
            ImGui.EndCombo();
        }

        return changed;
    }
}
