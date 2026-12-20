using AzusSecretVault.Core;
using Dalamud;
using Dalamud.Game.NativeWrapper;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using CameraManager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager;

namespace AzusSecretVault.Bdth;

/// <summary>
/// Instance-owned counterpart of BDTHPlugin's PluginMemory. Every native address, delegate,
/// selection and visibility state belongs to one started module instance.
/// </summary>
internal sealed unsafe class BdthMemory
{
    private readonly ModuleContext _context;
    private readonly BdthSettings _settings;
    private readonly BdthAtkManager _atk;
    private readonly nint _layoutWorldAddress;
    private readonly nint _housingModuleAddress;
    private readonly SelectItemDelegate _selectItem;
    private readonly HousingLayoutModelUpdateDelegate _housingLayoutModelUpdate;
    private bool _isHousingOpen;
    private bool _updateErrorLogged;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SelectItemDelegate(nint housingStruct, nint item);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void HousingLayoutModelUpdateDelegate(nint item);

    public BdthMemory(ModuleContext context, BdthSettings settings, BdthAtkManager atk)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(atk);

        _context = context;
        _settings = settings;
        _atk = atk;

        _layoutWorldAddress = context.SigScanner.GetStaticAddressFromSig(
            "48 8B D1 48 8B 0D ?? ?? ?? ?? 48 85 C9 74 0A", 3);
        _housingModuleAddress = context.SigScanner.GetStaticAddressFromSig(
            "48 8B 05 ?? ?? ?? ?? 8B 52");

        if (_layoutWorldAddress == nint.Zero || _housingModuleAddress == nint.Zero)
            throw new InvalidOperationException("The BDTH housing memory addresses could not be resolved.");

        var selectItemAddress = context.SigScanner.ScanText(
            "48 85 D2 0F 84 ?? ?? ?? ?? 53 41 ?? 48 83 ?? ?? 48 89");
        var housingLayoutModelUpdateAddress = context.SigScanner.ScanText(
            "48 89 6C 24 ?? 48 89 74 24 ?? 48 89 7C 24 ?? 41 56 48 83 EC 50 48 8B E9 48 8B 49");

        _selectItem = Marshal.GetDelegateForFunctionPointer<SelectItemDelegate>(selectItemAddress);
        _housingLayoutModelUpdate = Marshal.GetDelegateForFunctionPointer<HousingLayoutModelUpdateDelegate>(
            housingLayoutModelUpdateAddress);
    }

    public Vector3 Position;

    public Vector3 Rotation;

    public BdthHousingLayoutMode Mode => HousingStructure is var structure && structure != null
        ? structure->Mode
        : BdthHousingLayoutMode.None;

    public nint LayoutWorldPointer => Marshal.ReadIntPtr(_layoutWorldAddress);

    public BdthLayoutWorld* Layout => (BdthLayoutWorld*)LayoutWorldPointer;

    public BdthHousingStructure* HousingStructure
    {
        get
        {
            var layout = Layout;
            return layout == null ? null : layout->HousingStruct;
        }
    }

    public BdthHousingModule* HousingModule => _housingModuleAddress == nint.Zero
        ? null
        : (BdthHousingModule*)Marshal.ReadIntPtr(_housingModuleAddress);

    public bool GamepadMode
    {
        get
        {
            var housingLayout = _context.GameGui.GetAddonByName("HousingLayout", 1);
            return !(housingLayout != null && housingLayout.IsVisible);
        }
    }

    public bool IsHousingOpen()
    {
        try
        {
            var structure = HousingStructure;
            return structure != null && structure->Mode != BdthHousingLayoutMode.None;
        }
#pragma warning disable CA1031 // A stale native pointer must not escape into the frame loop.
        catch (Exception)
        {
            return false;
        }
#pragma warning restore CA1031
    }

    public bool IsOutdoors()
    {
        var housingModule = HousingModule;
        return housingModule != null && housingModule->OutdoorTerritory != null;
    }

    public bool CanEditItem()
    {
        try
        {
            var structure = HousingStructure;
            return structure != null && structure->Mode == BdthHousingLayoutMode.Rotate;
        }
#pragma warning disable CA1031 // A stale native pointer must not escape into the frame loop.
        catch (Exception)
        {
            return false;
        }
#pragma warning restore CA1031
    }

    public Vector3 ReadPosition()
    {
        var structure = HousingStructure;
        if (structure == null)
            throw new InvalidOperationException("The housing structure is unavailable.");
        var item = structure->ActiveItem;
        if (item == null)
            throw new InvalidOperationException("No housing item is selected.");
        return item->Transform.Translation;
    }

    public Vector3 ReadRotation()
    {
        var structure = HousingStructure;
        if (structure == null)
            throw new InvalidOperationException("The housing structure is unavailable.");
        var item = structure->ActiveItem;
        if (item == null)
            throw new InvalidOperationException("No housing item is selected.");
        return BdthUtil.FromQuaternion(item->Transform.Rotation);
    }

    public bool TryReadPosition(out Vector3 position)
    {
#pragma warning disable CA1031 // The UI must stay responsive if a selection disappears mid-frame.
        try
        {
            position = ReadPosition();
            return true;
        }
        catch (Exception)
        {
            position = Vector3.Zero;
            return false;
        }
#pragma warning restore CA1031
    }

    public void WritePosition(Vector3 newPosition)
    {
        if (!CanEditItem())
            return;

#pragma warning disable CA1031 // Writing native memory is an isolated per-frame operation.
        try
        {
            var structure = HousingStructure;
            var item = structure == null ? null : structure->ActiveItem;
            if (item == null)
                return;

            // The controls rewrite the position every frame, so only a real change should pick
            // up the item.
            if (item->Transform.Translation == newPosition)
                return;

            PickUpSoftSelectedItem(structure!, item);
            item->Transform.Translation = newPosition;
        }
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "BDTH could not write a housing item position.");
        }
#pragma warning restore CA1031
    }

    public void WriteRotation(Vector3 newRotationDegrees)
    {
        if (!CanEditItem())
            return;

#pragma warning disable CA1031 // Writing native memory is an isolated per-frame operation.
        try
        {
            var structure = HousingStructure;
            var item = structure == null ? null : structure->ActiveItem;
            if (item == null)
                return;

            PickUpSoftSelectedItem(structure!, item);
            item->Transform.Rotation = BdthUtil.ToQuaternion(newRotationDegrees);
        }
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "BDTH could not write a housing item rotation.");
        }
#pragma warning restore CA1031
    }

    public void Update()
    {
#pragma warning disable CA1031 // Frame memory updates must never escape into Dalamud's frame loop.
        try
        {
            var lastIsHousingOpen = _isHousingOpen;
            _isHousingOpen = IsHousingOpen();

            // Apply the display preferences once when the housing menu opens.
            if (lastIsHousingOpen != _isHousingOpen && _isHousingOpen)
            {
                if (!_settings.DisplayFurnishingList)
                    _atk.ShowFurnishingList(false);
                if (!_settings.DisplayInventory)
                    _atk.ShowInventory(false);
            }

            if (!CanEditItem())
            {
                _updateErrorLogged = false;
                return;
            }

            var structure = HousingStructure;
            if (structure == null)
                return;

            Position = ReadPosition();
            Rotation = ReadRotation();

            // Update the model of the active item. The game does not do this for wall-mounted
            // and outdoor items while in rotate mode.
            var item = structure->ActiveItem;
            if (item != null)
                _housingLayoutModelUpdate((nint)item + 0x80);

            _updateErrorLogged = false;
        }
        catch (InvalidOperationException)
        {
            Position = Vector3.Zero;
            Rotation = Vector3.Zero;
        }
        catch (Exception ex)
        {
            Position = Vector3.Zero;
            Rotation = Vector3.Zero;
            if (!_updateErrorLogged)
            {
                _updateErrorLogged = true;
                _context.PluginLog.Error(ex, "BDTH encountered an error while updating housing memory.");
            }
        }
#pragma warning restore CA1031
    }

    public bool GetFurnishings(out List<GameObject> objects, Vector3 point, bool sortByDistance = false)
    {
        objects = [];

        var housingModule = HousingModule;
        if (housingModule == null)
            return false;

        var manager = housingModule->GetCurrentManager();
        if (manager == null)
            return false;

        var furnishings = new List<(GameObject GameObject, float Distance)>();
        for (var i = 0; i < 600; i++)
        {
            var objectAddress = manager->Objects[i];
            if (objectAddress == 0)
                continue;

            var gameObject = *(GameObject*)objectAddress;
            furnishings.Add((gameObject, BdthUtil.DistanceFromPlayer(gameObject, point)));
        }

        if (sortByDistance)
            furnishings.Sort((left, right) => left.Distance.CompareTo(right.Distance));

        objects = furnishings.Select(entry => entry.GameObject).ToList();
        return true;
    }

    public void SelectItem(BdthHousingStructure* structure, SharedGroupLayoutInstance* item)
    {
        if (structure == null || item == null)
            return;

#pragma warning disable CA1031 // A failed native selection must not escape the UI callback.
        try
        {
            _selectItem((nint)structure, (nint)item);
        }
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "BDTH could not select a housing item.");
        }
#pragma warning restore CA1031
    }

    public void ResetTransientState()
    {
        _isHousingOpen = false;
        _updateErrorLogged = false;
        Position = Vector3.Zero;
        Rotation = Vector3.Zero;
    }

    private void PickUpSoftSelectedItem(BdthHousingStructure* structure, SharedGroupLayoutInstance* item)
    {
        if (structure->State != BdthItemState.SoftSelect)
            return;

        SelectItem(structure, item);
    }

    public static Camera* GetActiveSceneCamera()
    {
        var manager = CameraManager.Instance();
        if (manager == null)
            return null;

        var activeCamera = manager->GetActiveCamera();
        if (activeCamera == null)
            return null;

        return &activeCamera->CameraBase.SceneCamera;
    }
}
