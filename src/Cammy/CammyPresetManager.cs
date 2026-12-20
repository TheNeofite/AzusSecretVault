using AzusSecretVault.Core;
using Dalamud.Game.ClientState.Conditions;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.Cammy;

/// <summary>Validated native camera bounds derived from a preset.</summary>
internal readonly record struct CammyPresetBounds(
    float MinZoom,
    float MaxZoom,
    float MinFoV,
    float MaxFoV,
    float MinVRotation,
    float MaxVRotation);

/// <summary>The instance-owned preset controller adapted from Cammy v2.1.1.2.</summary>
internal sealed unsafe class CammyPresetManager
{
    private readonly ModuleContext _context;
    private readonly CammyGame _game;
    private readonly CammySettings _settings;
    private bool _lastBetweenAreas;
    private bool _overrideApplied;

    public CammyPresetManager(
        ModuleContext context,
        CammyGame game,
        CammySettings settings)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(settings);

        _context = context;
        _game = game;
        _settings = settings;
        DefaultPreset = CreateDefaultPreset();
    }

    public CammyPresetSettings DefaultPreset { get; private set; }

    public CammyPresetSettings? ActivePreset { get; private set; }

    public CammyPresetSettings? PresetOverride { get; private set; }

    public CammyDeathCamSetting DeathCamMode => _settings.DeathCamMode;

    public CammyPresetSettings CurrentPreset
        => PresetOverride ?? ActivePreset ?? DefaultPreset;

    public bool SetCurrentPreset(CammyPresetSettings? preset)
    {
        PresetOverride = preset;
        if (preset is null)
        {
            ActivePreset = null;
            _overrideApplied = false;
            return true;
        }

        _overrideApplied = ApplyPreset(preset);
        return _overrideApplied;
    }

    public bool ApplyPreset(CammyPresetSettings preset, bool isLoggingIn = false)
        => ApplyPreset(preset, _game.WorldCamera, isLoggingIn);

    public bool ApplyPreset(
        CammyPresetSettings preset,
        CammyGameCamera* camera,
        bool isLoggingIn = false)
    {
        ArgumentNullException.ThrowIfNull(preset);

        if (camera is null)
            return false;

        var bounds = GetValidatedBounds(preset);

        if (preset.UseStartZoom && (!preset.UseStartOnLogin || isLoggingIn))
        {
            camera->CurrentZoom = GetValidatedStartValue(
                preset.StartZoom,
                camera->CurrentZoom,
                bounds.MinZoom,
                bounds.MaxZoom);
        }
        else
        {
            camera->CurrentZoom = ClampToBounds(
                camera->CurrentZoom,
                bounds.MinZoom,
                bounds.MaxZoom);
        }

        camera->MinZoom = bounds.MinZoom;
        camera->MaxZoom = bounds.MaxZoom;

        if (preset.UseStartFoV && (!preset.UseStartOnLogin || isLoggingIn))
        {
            camera->CurrentFoV = GetValidatedStartValue(
                preset.StartFoV,
                camera->CurrentFoV,
                bounds.MinFoV,
                bounds.MaxFoV);
        }
        else
        {
            camera->CurrentFoV = ClampToBounds(
                camera->CurrentFoV,
                bounds.MinFoV,
                bounds.MaxFoV);
        }

        camera->MinFoV = bounds.MinFoV;
        camera->MaxFoV = bounds.MaxFoV;
        _game.FoVDelta = float.IsFinite(preset.FoVDelta) ? preset.FoVDelta : 0.08726646751f;
        camera->MinVRotation = bounds.MinVRotation;
        camera->MaxVRotation = bounds.MaxVRotation;
        camera->Tilt = float.IsFinite(preset.Tilt) ? preset.Tilt : 0f;
        camera->LookAtHeightOffset = float.IsFinite(preset.LookAtHeightOffset)
            ? preset.LookAtHeightOffset
            : 0f;
        return true;
    }

    public bool ApplyDefaultPreset() => ApplyPreset(DefaultPreset);

    /// <summary>
    /// Applies the first preset whose imported condition metadata does not restrict activation.
    /// </summary>
    /// <returns>
    /// True when there is nothing pending or the preset was applied; false when a matching preset
    /// could not be applied because the live camera is not available yet.
    /// </returns>
    public bool ApplyFirstUnconditionalPreset(bool isLoggingIn)
    {
        var preset = FindFirstMatchingPreset();
        if (preset is null || preset == ActivePreset)
            return true;

        if (!ApplyPreset(preset, isLoggingIn))
            return false;

        ActivePreset = preset;
        return true;
    }

    public void Update()
    {
        if (!_context.IsLoggedIn || _game.FreeCam?.Enabled == true)
            return;

        var isBetweenAreas = _context.Condition[ConditionFlag.BetweenAreas]
            || _context.Condition[ConditionFlag.BetweenAreas51];
        if (isBetweenAreas)
        {
            _lastBetweenAreas = true;
            return;
        }

        if (_lastBetweenAreas)
        {
            _lastBetweenAreas = false;
            if (PresetOverride is not null)
                _overrideApplied = ApplyPreset(PresetOverride);
            else
                ActivePreset = null;
        }

        if (PresetOverride is not null)
        {
            if (!_overrideApplied)
                _overrideApplied = ApplyPreset(PresetOverride);
            return;
        }

        ApplyFirstUnconditionalPreset(false);
    }

    public void DisableCameraPresets(bool keepOverride = false)
    {
        ActivePreset = null;
        if (!keepOverride)
            PresetOverride = null;
        _overrideApplied = false;
    }

    /// <summary>
    /// Resolves the persisted override. The name wins because it survives reordering; the
    /// index is only a fallback for renamed or older presets.
    /// </summary>
    public static CammyPresetSettings? ResolveSavedOverride(
        IReadOnlyList<CammyPresetSettings> presets,
        int index,
        string? name)
    {
        ArgumentNullException.ThrowIfNull(presets);

        if (!string.IsNullOrEmpty(name))
        {
            foreach (var preset in presets)
            {
                if (string.Equals(preset.Name, name, StringComparison.Ordinal))
                    return preset;
            }
        }

        return index >= 0 && index < presets.Count ? presets[index] : null;
    }

    /// <summary>
    /// Captures the default preset once zoning has completed and the local player exists.
    /// Capture deliberately does not mutate the camera.
    /// </summary>
    public bool TryCaptureDefaultPresetWhenReady()
    {
        if (!_context.IsLoggedIn
            || _context.Condition[ConditionFlag.BetweenAreas]
            || _context.Condition[ConditionFlag.BetweenAreas51]
            || _context.ObjectTable.LocalPlayer is null
            || _game.WorldCamera is null)
        {
            return false;
        }

        return CaptureDefaultPreset();
    }

    public void RestorePresetState(
        CammyPresetSettings? activePreset,
        CammyPresetSettings? presetOverride)
    {
        ActivePreset = activePreset;
        PresetOverride = presetOverride;
        _overrideApplied = presetOverride is not null;
    }

    private bool CaptureDefaultPreset()
    {
        var lookAtHeightOffset = _game.GetDefaultLookAtHeightOffset();
        if (lookAtHeightOffset is null)
            return false;

        DefaultPreset = CreateDefaultPreset(lookAtHeightOffset.Value);
        return true;
    }

    internal static float GetValidatedStartValue(
        float startValue,
        float currentValue,
        float minimum,
        float maximum)
        => ClampToBounds(float.IsFinite(startValue) ? startValue : currentValue, minimum, maximum);

    internal static float ClampToBounds(float value, float minimum, float maximum)
    {
        if (!float.IsFinite(value))
            value = minimum;

        return Math.Clamp(value, minimum, maximum);
    }

    internal static CammyPresetBounds GetValidatedBounds(CammyPresetSettings preset)
    {
        ArgumentNullException.ThrowIfNull(preset);

        var (minZoom, maxZoom) = NormalizeBounds(preset.MinZoom, preset.MaxZoom, 1.5f, 20f);
        var (minFoV, maxFoV) = NormalizeBounds(preset.MinFoV, preset.MaxFoV, 0.69f, 0.78f);
        var (minRotation, maxRotation) = NormalizeBounds(
            preset.MinVRotation,
            preset.MaxVRotation,
            -1.483530f,
            1.569f);

        return new CammyPresetBounds(
            minZoom,
            maxZoom,
            minFoV,
            maxFoV,
            minRotation,
            maxRotation);
    }

    private static (float Minimum, float Maximum) NormalizeBounds(
        float minimum,
        float maximum,
        float fallbackMinimum,
        float fallbackMaximum)
    {
        if (!float.IsFinite(minimum))
            minimum = fallbackMinimum;
        if (!float.IsFinite(maximum))
            maximum = fallbackMaximum;

        return minimum <= maximum
            ? (minimum, maximum)
            : (maximum, minimum);
    }

    private CammyPresetSettings? FindFirstMatchingPreset()
    {
        foreach (var preset in _settings.Presets)
        {
            // The upstream condition-set feature belongs to the QoL Bar integration, which is
            // intentionally not part of this module. Conditional presets remain in the imported
            // JSON for lossless migration, but are never activated implicitly.
            if (preset.ConditionSet < 0)
                return preset;
        }

        return null;
    }

    private static CammyPresetSettings CreateDefaultPreset(float lookAtHeightOffset = 0f)
        => new()
        {
            Name = "Default",
            LookAtHeightOffset = lookAtHeightOffset,
        };
}
