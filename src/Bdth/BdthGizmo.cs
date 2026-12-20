using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Dalamud.Interface.Utility;
using System;
using System.Numerics;

namespace AzusSecretVault.Bdth;

/// <summary>Instance-owned movement gizmo overlay adapted from BDTHPlugin's Gizmo.cs.</summary>
internal sealed unsafe class BdthGizmo
{
    private readonly ModuleContext _context;
    private readonly BdthMemory _memory;
    private readonly BdthSettings _settings;
    private Vector3 _translate;
    private Vector3 _rotation;
    private Vector3 _scale = Vector3.One;
    private Matrix4x4 _matrix = Matrix4x4.Identity;

    public BdthGizmo(ModuleContext context, BdthMemory memory, BdthSettings settings)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(settings);
        _context = context;
        _memory = memory;
        _settings = settings;
    }

    public ImGuizmoMode Mode { get; set; } = ImGuizmoMode.Local;

    private bool CanEdit
    {
        get
        {
            var structure = _memory.HousingStructure;
            return _settings.UseGizmo
                && _memory.CanEditItem()
                && structure != null
                && structure->ActiveItem != null;
        }
    }

    public void Draw()
    {
        if (!CanEdit)
            return;

        ImGuiHelpers.ForceNextWindowMainViewport();
        ImGuiHelpers.SetNextWindowPosRelativeMainViewport(Vector2.Zero);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        try
        {
            const ImGuiWindowFlags windowFlags = ImGuiWindowFlags.NoBackground
                | ImGuiWindowFlags.NoDocking
                | ImGuiWindowFlags.NoNavFocus
                | ImGuiWindowFlags.NoNavInputs
                | ImGuiWindowFlags.NoTitleBar
                | ImGuiWindowFlags.NoInputs;

            // ImGui requires a matching End() for every Begin(), even when Begin returns false.
            var visible = ImGui.Begin("###AzusSecretVaultBdthGizmo", windowFlags);
            try
            {
                if (visible)
                {
                    var io = ImGui.GetIO();
                    ImGui.SetWindowSize(io.DisplaySize);
                    var windowPosition = ImGui.GetWindowPos();
                    DrawGizmo(windowPosition, new Vector2(io.DisplaySize.X, io.DisplaySize.Y));
                }
            }
            finally
            {
                ImGui.End();
            }
        }
#pragma warning disable CA1031 // Gizmo drawing must never take down Dalamud's UI thread.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "BDTH could not draw the movement gizmo.");
        }
#pragma warning restore CA1031
        finally
        {
            ImGui.PopStyleVar();
        }
    }

    private void DrawGizmo(Vector2 position, Vector2 size)
    {
        ImGuizmo.BeginFrame();

        var camera = BdthMemory.GetActiveSceneCamera();
        if (camera == null || camera->RenderCamera == null)
            return;

        var view = camera->ViewMatrix;
        var projection = camera->RenderCamera->ProjectionMatrix;
        var far = camera->RenderCamera->FarPlane;
        var near = camera->RenderCamera->NearPlane;
        var clip = far / (far - near);

        projection.M43 = -(clip * near);
        projection.M33 = -((far + near) / (far - near));
        view.M44 = 1.0f;

        ImGuizmo.SetDrawlist();
        var structure = _memory.HousingStructure;
        if (structure == null)
            return;

        ImGuizmo.Enable(structure->Rotating);
        ImGuizmo.SetID((int)ImGui.GetID("AzusSecretVaultBDTH"));
        try
        {
            ImGuizmo.SetOrthographic(false);
            ImGuizmo.SetRect(position.X, position.Y, size.X, size.Y);

            ComposeMatrix();
            var snap = _settings.DoSnap
                ? new Vector3(_settings.Drag, _settings.Drag, _settings.Drag)
                : Vector3.Zero;

            if (Manipulate(ref view.M11, ref projection.M11, ImGuizmoOperation.Translate, Mode, ref _matrix.M11, ref snap.X))
                WriteMatrix();
        }
        finally
        {
            ImGuizmo.SetID(-1);
        }
    }

    private void ComposeMatrix()
    {
#pragma warning disable CA1031 // A selected item can disappear while the overlay is drawn.
        try
        {
            _translate = _memory.ReadPosition();
            _rotation = _memory.ReadRotation();
            ImGuizmo.RecomposeMatrixFromComponents(
                ref _translate.X,
                ref _rotation.X,
                ref _scale.X,
                ref _matrix.M11);
        }
        catch (Exception)
        {
            // Keep the previous matrix for this frame.
        }
#pragma warning restore CA1031
    }

    private void WriteMatrix()
    {
        ImGuizmo.DecomposeMatrixToComponents(
            ref _matrix.M11,
            ref _translate.X,
            ref _rotation.X,
            ref _scale.X);
        _memory.WritePosition(_translate);
    }

    private static bool Manipulate(
        ref float view,
        ref float projection,
        ImGuizmoOperation operation,
        ImGuizmoMode mode,
        ref float matrix,
        ref float snap)
    {
        fixed (float* nativeView = &view)
        fixed (float* nativeProjection = &projection)
        fixed (float* nativeMatrix = &matrix)
        fixed (float* nativeSnap = &snap)
        {
            return ImGuizmo.Manipulate(
                nativeView,
                nativeProjection,
                operation,
                mode,
                nativeMatrix,
                null,
                nativeSnap,
                null,
                null) != false;
        }
    }
}
