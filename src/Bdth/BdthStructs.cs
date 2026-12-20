using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using System.Runtime.InteropServices;

namespace AzusSecretVault.Bdth;

internal enum BdthHousingLayoutMode
{
    None,
    Move,
    Rotate,
    Store,
    Place,
    Remove = 6,
}

internal enum BdthItemState
{
    None = 0,
    Hover,
    SoftSelect,
    Active,
}

internal enum BdthItemState2
{
    None = 0,
    SoftSelect = 3,
    Active = 5,
    Invalid = 6,
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct BdthHousingObjectManager
{
    [FieldOffset(0x11260)] public fixed ulong Objects[600];
    [FieldOffset(0x12620)] public GameObject* IndoorActiveObject2;
    [FieldOffset(0x12628)] public GameObject* IndoorHoverObject;
    [FieldOffset(0x12630)] public GameObject* IndoorActiveObject;
    [FieldOffset(0x12638)] public GameObject* OutdoorActiveObject2;
    [FieldOffset(0x12640)] public GameObject* OutdoorHoverObject;
    [FieldOffset(0x12648)] public GameObject* OutdoorActiveObject;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct BdthHousingModule
{
    [FieldOffset(0x0)] public BdthHousingObjectManager* CurrentTerritory;
    [FieldOffset(0x8)] public BdthHousingObjectManager* OutdoorTerritory;
    [FieldOffset(0x10)] public BdthHousingObjectManager* IndoorTerritory;

    public BdthHousingObjectManager* GetCurrentManager()
        => OutdoorTerritory != null ? OutdoorTerritory : IndoorTerritory;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct BdthLayoutWorld
{
    [FieldOffset(0x40)] public BdthHousingStructure* HousingStruct;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct BdthHousingStructure
{
    [FieldOffset(0x0)] public BdthHousingLayoutMode Mode;
    [FieldOffset(0x4)] public BdthHousingLayoutMode LastMode;
    [FieldOffset(0x8)] public BdthItemState State;
    [FieldOffset(0xC)] public BdthItemState2 State2;
    [FieldOffset(0x10)] public SharedGroupLayoutInstance* HoverItem;
    [FieldOffset(0x18)] public SharedGroupLayoutInstance* ActiveItem;
    [FieldOffset(0xB8)] public bool Rotating;
}
