using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>
/// Native UI helpers ported from the upstream <c>UiHelper</c>/<c>Common</c> utilities. They only
/// touch game memory, so they work the same inside a Vault tweak.
/// </summary>
internal static unsafe class SimpleTweaksUi
{
    public static nint Alloc(ulong size) => (nint)IMemorySpace.GetUISpace()->Malloc(size, 8);

    public static nint Alloc(int size)
    {
        if (size <= 0)
            throw new ArgumentOutOfRangeException(nameof(size), "Allocation size must be positive.");

        return Alloc((ulong)size);
    }

    public static void SetSize(AtkResNode* node, int? width, int? height)
    {
        if (node is null)
            return;

        if (width is >= ushort.MinValue and <= ushort.MaxValue)
            node->Width = (ushort)width.Value;
        if (height is >= ushort.MinValue and <= ushort.MaxValue)
            node->Height = (ushort)height.Value;
        node->DrawFlags |= 0x1;
    }

    public static void SetPosition(AtkResNode* node, float? x, float? y)
    {
        if (node is null)
            return;

        if (x is not null)
            node->X = x.Value;
        if (y is not null)
            node->Y = y.Value;
        node->DrawFlags |= 0x1;
    }

    public static AtkTextNode* MakeTextNode(uint id)
    {
        var node = IMemorySpace.GetUISpace()->Create<AtkTextNode>();
        if (node is null)
            return null;

        node->AtkResNode.Type = NodeType.Text;
        node->AtkResNode.NodeId = id;
        return node;
    }

    public static AtkImageNode* MakeImageNode(uint id, PartInfo partInfo)
    {
        var imageNode = IMemorySpace.GetUISpace()->Create<AtkImageNode>();
        if (imageNode is null)
            return null;

        imageNode->AtkResNode.Type = NodeType.Image;
        imageNode->AtkResNode.NodeId = id;

        var partsList = (AtkUldPartsList*)Alloc((ulong)sizeof(AtkUldPartsList));
        if (partsList is null)
        {
            imageNode->AtkResNode.Destroy(false);
            IMemorySpace.Free(imageNode, (ulong)sizeof(AtkImageNode));
            return null;
        }

        partsList->Id = 0;
        partsList->PartCount = 1;

        var part = (AtkUldPart*)Alloc((ulong)sizeof(AtkUldPart));
        if (part is null)
        {
            IMemorySpace.Free(partsList, (ulong)sizeof(AtkUldPartsList));
            imageNode->AtkResNode.Destroy(false);
            IMemorySpace.Free(imageNode, (ulong)sizeof(AtkImageNode));
            return null;
        }

        part->U = partInfo.U;
        part->V = partInfo.V;
        part->Width = partInfo.Width;
        part->Height = partInfo.Height;

        var asset = (AtkUldAsset*)Alloc((ulong)sizeof(AtkUldAsset));
        if (asset is null)
        {
            IMemorySpace.Free(part, (ulong)sizeof(AtkUldPart));
            IMemorySpace.Free(partsList, (ulong)sizeof(AtkUldPartsList));
            imageNode->AtkResNode.Destroy(false);
            IMemorySpace.Free(imageNode, (ulong)sizeof(AtkImageNode));
            return null;
        }

        asset->Id = 0;
        asset->AtkTexture.Ctor();
        part->UldAsset = asset;

        partsList->Parts = part;
        imageNode->PartsList = partsList;
        return imageNode;
    }

    public static void LinkNodeAtEnd(AtkResNode* node, AtkUnitBase* parent)
    {
        if (node is null || parent is null || parent->RootNode is null)
            return;

        var endNode = parent->RootNode->ChildNode;
        if (endNode is null)
        {
            parent->RootNode->ChildNode = node;
            node->ParentNode = parent->RootNode;
            node->PrevSiblingNode = null;
            node->NextSiblingNode = null;
        }
        else
        {
            while (endNode->PrevSiblingNode is not null)
                endNode = endNode->PrevSiblingNode;

            endNode->PrevSiblingNode = node;
            node->NextSiblingNode = endNode;
            node->PrevSiblingNode = null;
            node->ParentNode = endNode->ParentNode;
        }

        parent->UldManager.UpdateDrawNodeList();
    }

    public static void LinkNodeAtEnd(AtkResNode* node, AtkComponentBase* parent)
    {
        if (node is null || parent is null || parent->UldManager.RootNode is null)
            return;

        var endNode = parent->UldManager.RootNode;
        while (endNode->PrevSiblingNode is not null)
            endNode = endNode->PrevSiblingNode;

        endNode->PrevSiblingNode = node;
        node->NextSiblingNode = endNode;
        node->PrevSiblingNode = null;
        node->ParentNode = endNode->ParentNode;

        parent->UldManager.UpdateDrawNodeList();
    }

    /// <summary>Frees an image node created by <see cref="MakeImageNode"/> including its parts.</summary>
    public static void DestroyImageNode(AtkImageNode* node)
    {
        if (node is null)
            return;

        var partsList = node->PartsList;
        if (partsList is not null)
        {
            if (partsList->Parts is not null)
            {
                for (var i = 0; i < partsList->PartCount; i++)
                {
                    if (partsList->Parts[i].UldAsset is not null)
                        IMemorySpace.Free(partsList->Parts[i].UldAsset, (ulong)sizeof(AtkUldAsset));
                }

                IMemorySpace.Free(partsList->Parts, (ulong)sizeof(AtkUldPart) * partsList->PartCount);
            }

            IMemorySpace.Free(partsList, (ulong)sizeof(AtkUldPartsList));
        }

        node->AtkResNode.Destroy(true);
    }

    public static void ExpandNodeList(AtkComponentNode* componentNode, ushort addSize)
    {
        if (componentNode is null || componentNode->Component is null)
            return;

        var manager = componentNode->Component->UldManager;
        manager.NodeList = ExpandNodeList(manager.NodeList, manager.NodeListCount, (ushort)(manager.NodeListCount + addSize));
    }

    public static void ExpandNodeList(AtkUnitBase* unitBase, ushort addSize)
    {
        if (unitBase is null)
            return;

        unitBase->UldManager.NodeList = ExpandNodeList(
            unitBase->UldManager.NodeList,
            unitBase->UldManager.NodeListCount,
            (ushort)(unitBase->UldManager.NodeListCount + addSize));
    }

    private static AtkResNode** ExpandNodeList(AtkResNode** originalList, ushort originalSize, ushort newSize = 0)
    {
        if (newSize <= originalSize)
            newSize = (ushort)(originalSize + 1);

        var oldListPtr = (nint)originalList;
        var newListPtr = Alloc((ulong)((newSize + 1) * 8));
        var clone = new nint[originalSize];
        Marshal.Copy(oldListPtr, clone, 0, originalSize);
        Marshal.Copy(clone, 0, newListPtr, originalSize);
        return (AtkResNode**)newListPtr;
    }

    public static AtkResNode* CloneNode(AtkResNode* original)
    {
        if (original is null)
            return null;

        var size = original->Type switch
        {
            NodeType.Res => sizeof(AtkResNode),
            NodeType.Image => sizeof(AtkImageNode),
            NodeType.Text => sizeof(AtkTextNode),
            NodeType.NineGrid => sizeof(AtkNineGridNode),
            NodeType.Counter => sizeof(AtkCounterNode),
            NodeType.Collision => sizeof(AtkCollisionNode),
            _ => 0,
        };

        if (size == 0)
            throw new NotSupportedException($"Unsupported node type: {original->Type}");

        var allocation = Alloc((ulong)size);
        var bytes = new byte[size];
        Marshal.Copy((nint)original, bytes, 0, bytes.Length);
        Marshal.Copy(bytes, 0, allocation, bytes.Length);

        var newNode = (AtkResNode*)allocation;
        newNode->ParentNode = null;
        newNode->ChildNode = null;
        newNode->ChildCount = 0;
        newNode->PrevSiblingNode = null;
        newNode->NextSiblingNode = null;
        return newNode;
    }

    public static string ReadString(byte* value, int maxLength = 0, bool nullIsEmpty = true)
    {
        if (value is null)
            return nullIsEmpty ? string.Empty : null!;

        if (maxLength > 0)
            return System.Text.Encoding.UTF8.GetString(value, maxLength).Split('\0')[0];

        var length = 0;
        while (value[length] != 0)
            length++;
        return System.Text.Encoding.UTF8.GetString(value, length);
    }

    public static void GenerateCallback(AtkUnitBase* unitBase, params object[] values)
    {
        if (unitBase is null)
            return;

        var atkValues = CreateAtkValueArray(values);
        if (atkValues is null)
            return;

        try
        {
            unitBase->FireCallback((uint)values.Length, atkValues);
        }
        finally
        {
            for (var i = 0; i < values.Length; i++)
            {
                if (atkValues[i].Type == AtkValueType.String && atkValues[i].String.Value is not null)
                    Marshal.FreeHGlobal((nint)atkValues[i].String.Value);
            }

            Marshal.FreeHGlobal((nint)atkValues);
        }
    }

    private static AtkValue* CreateAtkValueArray(object[] values)
    {
        var atkValues = (AtkValue*)Marshal.AllocHGlobal(values.Length * sizeof(AtkValue));
        if (atkValues is null)
            return null;

        for (var i = 0; i < values.Length; i++)
        {
            switch (values[i])
            {
                case uint uintValue:
                    atkValues[i].Type = AtkValueType.UInt;
                    atkValues[i].UInt = uintValue;
                    break;
                case int intValue:
                    atkValues[i].Type = AtkValueType.Int;
                    atkValues[i].Int = intValue;
                    break;
                case float floatValue:
                    atkValues[i].Type = AtkValueType.Float;
                    atkValues[i].Float = floatValue;
                    break;
                case bool boolValue:
                    atkValues[i].Type = AtkValueType.Bool;
                    atkValues[i].Byte = (byte)(boolValue ? 1 : 0);
                    break;
                case string stringValue:
                {
                    atkValues[i].Type = AtkValueType.String;
                    var stringBytes = System.Text.Encoding.UTF8.GetBytes(stringValue);
                    var stringAlloc = Marshal.AllocHGlobal(stringBytes.Length + 1);
                    Marshal.Copy(stringBytes, 0, stringAlloc, stringBytes.Length);
                    Marshal.WriteByte(stringAlloc, stringBytes.Length, 0);
                    atkValues[i].SetString((byte*)stringAlloc);
                    break;
                }

                default:
                    Marshal.FreeHGlobal((nint)atkValues);
                    throw new ArgumentException($"Unable to convert type {values[i].GetType()} to AtkValue");
            }
        }

        return atkValues;
    }

    /// <summary>Texture coordinates and size of one image part.</summary>
    public readonly record struct PartInfo(ushort U, ushort V, ushort Width, ushort Height);
}

/// <summary>Stable node ids for the nodes the ports create themselves.</summary>
internal static class SimpleTweaksNodeIds
{
    public const uint TargetHp = 0x53540001;
    public const uint SlideCastMarker = 0x53540002;
    public const uint PartyListStatusTimer = 0x53540005;
    public const uint ClassicSlideCast = 0x53540009;

    private static readonly Dictionary<string, uint> Ids = new(StringComparer.Ordinal);
    private static readonly Lock SyncRoot = new();
    private static uint _nextId = 0x53541000;

    public static uint Get(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (SyncRoot)
        {
            if (Ids.TryGetValue(name, out var id))
                return id;

            id = _nextId;
            _nextId += 16;
            Ids.Add(name, id);
            return id;
        }
    }
}
