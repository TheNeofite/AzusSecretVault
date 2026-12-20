using AzusSecretVault.Core;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Adds thousands separators to damage/healing, party HP and ability cost numbers.</summary>
internal sealed unsafe class AddNumberSeparators : SimpleTweak
{
    private static readonly byte[] ThirdArgOne = [0x41, 0xB0, 0x01];

    private static class Signatures
    {
        internal const string ShowFlyText = "E8 ?? ?? ?? ?? FF C7 41 D1 C7";
        internal const string SprintfNumber = "E8 ?? ?? ?? ?? EB ?? ?? ?? ?? 48 8B CB FF 50 ?? 48 8B F0";
        internal const string FlyTextStringify = "45 33 C0 C6 44 24 ?? ?? 41 8B D7 E8 ?? ?? ?? ?? 48 8B 5E";
        internal const string HotbarManaStringify = "45 33 C0 C6 44 24 ?? ?? ?? ?? ?? ?? E8 ?? ?? ?? ?? EB";
        internal const string PartyListStringify = "45 33 C0 C6 44 24 20 00 41 8B D6 E8 ?? ?? ?? ?? 49 8B";
        internal const string Separator = "44 0F B6 05 ?? ?? ?? ?? 45 84 C0 74 36 F6 87";
        internal const string SetSeparatorCharacter = "E8 ?? ?? ?? ?? 49 8B 4E ?? E8 ?? ?? ?? ?? 48 8B C8 E8";
    }

    private readonly Dictionary<nint, byte[]> _oldBytes = [];

    private Hook<ShowFlyTextDelegate>? _showFlyTextHook;
    private Hook<SprintfNumberDelegate>? _sprintfNumberHook;
    private Hook<SetSeparatorDelegate>? _setSeparatorHook;
    private nint _separatorPtr;

    public AddNumberSeparators(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@AddNumberSeparators";

    public override string Name => "Add Number Separators";

    public override string Description => "Add separators for various numbers shown in the UI.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        if (Context.SigScanner.TryGetStaticAddressFromSig(Signatures.Separator, out var separatorPtr))
            _separatorPtr = separatorPtr;

        _showFlyTextHook = AddHook<ShowFlyTextDelegate>(Signatures.ShowFlyText, ShowFlyTextDetour);
        _sprintfNumberHook = AddHook<SprintfNumberDelegate>(Signatures.SprintfNumber, SprintfNumberDetour);
        _setSeparatorHook = AddHook<SetSeparatorDelegate>(Signatures.SetSeparatorCharacter, SetSeparatorDetour);

        ConfigureInstructions();
        ApplySeparatorCharacter();
    }

    protected override void OnDisable()
    {
        RestoreAllBytes();

        if (_setSeparatorHook is null)
            return;

        var languageCode = stackalloc uint[1];
        languageCode[0] = (uint)Plugin.ClientState.ClientLanguage;
        _setSeparatorHook.Original(languageCode);
    }

    public override void DrawSettings()
    {
        var changed = false;
        changed |= DrawBool("FlyText", "Add separators to damage/healing numbers", true);
        changed |= DrawBool("PartyList", "Add separators to party list HP", true);
        changed |= DrawBool("AbilityCost", "Add separators to ability costs on hotbars");
        changed |= DrawBool("AbilityTooltip", "Add separators to ability costs in tooltips");

        var custom = GetString("CustomSeparator");
        ImGui.SetNextItemWidth(80f);
        if (ImGui.InputText("Custom separator##numberSeparatorsCustom", ref custom, 2))
        {
            SetValue("CustomSeparator", custom);
            changed = true;
        }

        if (changed)
        {
            ConfigureInstructions();
            ApplySeparatorCharacter();
            SaveConfig();
        }
    }

    private bool DrawBool(string key, string label, bool fallback = false)
    {
        var value = GetBool(key, fallback);
        if (!ImGui.Checkbox(label + "##numberSeparators" + key, ref value))
            return false;

        SetValue(key, value);
        return true;
    }

    private void ConfigureInstructions()
    {
        ConfigureInstruction("Fly Text", Signatures.FlyTextStringify, GetBool("FlyText", true));
        ConfigureInstruction("Hotbar Resource Cost", Signatures.HotbarManaStringify, GetBool("AbilityCost"));
        ConfigureInstruction("Party List HP", Signatures.PartyListStringify, GetBool("PartyList", true));
    }

    private void ConfigureInstruction(string name, string signature, bool enabled)
    {
        if (!Context.SigScanner.TryScanText(signature, out var ptr))
        {
            Context.PluginLog.Warning($"{Id}: the signature for '{name}' was not found in this game version.");
            return;
        }

        if (enabled)
            ReplaceBytes(ptr);
        else
            RestoreBytes(ptr);
    }

    private void ApplySeparatorCharacter()
    {
        if (_setSeparatorHook is null)
            return;

        SetSeparatorDetour(null);
    }

    private void ReplaceBytes(nint ptr)
    {
        if (_oldBytes.ContainsKey(ptr))
            return;

        if (!SafeMemory.ReadBytes(ptr, ThirdArgOne.Length, out var oldBytes))
            return;

        SafeMemory.WriteBytes(ptr, ThirdArgOne);
        _oldBytes[ptr] = oldBytes;
    }

    private void RestoreBytes(nint ptr)
    {
        if (!_oldBytes.TryGetValue(ptr, out var oldBytes))
            return;

        SafeMemory.WriteBytes(ptr, oldBytes);
        _oldBytes.Remove(ptr);
    }

    private void RestoreAllBytes()
    {
        foreach (var ptr in _oldBytes.Keys.ToList())
            RestoreBytes(ptr);
    }

    private byte SetSeparatorDetour(uint* languageCode)
    {
        if (languageCode is null)
        {
            var code = stackalloc uint[1];
            code[0] = (uint)Plugin.ClientState.ClientLanguage;
            return SetSeparatorDetour(code);
        }

        var separator = ParseCustomSeparator();
        if (_separatorPtr == nint.Zero || separator is null or 0)
            return _setSeparatorHook!.Original(languageCode);

        *(byte*)_separatorPtr = separator.Value;
        return separator.Value;
    }

    private byte? ParseCustomSeparator()
    {
        var value = GetString("CustomSeparator");
        if (string.IsNullOrEmpty(value) || !char.IsAscii(value[0]) || char.IsControl(value[0]))
            return null;

        return (byte)value[0];
    }

    private void ShowFlyTextDetour(
        nint addon,
        uint actorIndex,
        uint messageMax,
        nint numbers,
        int offsetNum,
        int offsetNumMax,
        nint strings,
        int offsetStr,
        int offsetStrMax,
        int a10)
    {
        _showFlyTextHook!.Original(addon, actorIndex, messageMax, numbers, offsetNum, offsetNumMax, strings, offsetStr, offsetStrMax, a10);

        if (!GetBool("FlyText", true))
            return;

        void ChangeFont(nint ptr)
        {
            var node = (AtkResNode*)ptr;
            if (node->Type != NodeType.Text)
                return;

            var text = (AtkTextNode*)node;
            var font = (text->AlignmentFontType & 0xF0) >> 4;
            if (font is not (> 4 and < 8))
                return;

            var stringPtr = text->NodeText.StringPtr;
            if (stringPtr.Value is null || !char.IsDigit((char)*stringPtr.Value))
                return;

            text->AlignmentFontType = (byte)((text->AlignmentFontType & 0xF) | (4 << 4));
        }

        var unit = (AtkUnitBase*)addon;
        if (unit->RootNode is not null)
            TraverseNodes(unit->RootNode, ChangeFont);

        for (var i = 0; i < unit->UldManager.NodeListCount; i++)
            TraverseNodes(unit->UldManager.NodeList[i], ChangeFont);
    }

    private static void TraverseNodes(AtkResNode* node, System.Action<nint> action, bool siblings = true)
    {
        if (node is null)
            return;

        action((nint)node);

        if ((int)node->Type < 1000)
        {
            TraverseNodes(node->ChildNode, action);
        }
        else
        {
            var component = ((AtkComponentNode*)node)->Component;
            if (component is not null)
            {
                for (var i = 0; i < component->UldManager.NodeListCount; i++)
                    TraverseNodes(component->UldManager.NodeList[i], action);
            }
        }

        if (!siblings)
            return;

        var previous = node;
        while ((previous = previous->PrevSiblingNode) is not null)
            TraverseNodes(previous, action, false);

        var next = node;
        while ((next = next->NextSiblingNode) is not null)
            TraverseNodes(next, action, false);
    }

    private nint SprintfNumberDetour(uint number)
    {
        var ret = (byte*)_sprintfNumberHook!.Original(number);
        if (!GetBool("AbilityTooltip"))
            return (nint)ret;

        var numberFormat = (NumberFormatInfo)NumberFormatInfo.CurrentInfo.Clone();
        var separator = ParseCustomSeparator();
        if (separator is not null)
            numberFormat.NumberGroupSeparator = ((char)separator.Value).ToString();

        var text = number.ToString("N0", numberFormat);
        var textBytes = Encoding.UTF8.GetBytes(text);
        fixed (byte* bytesPtr = textBytes)
        {
            Buffer.MemoryCopy(bytesPtr, ret, 0x40, textBytes.Length);
        }

        *(ret + textBytes.Length) = 0;
        return (nint)ret;
    }

    private delegate void ShowFlyTextDelegate(
        nint addon,
        uint actorIndex,
        uint messageMax,
        nint numbers,
        int offsetNum,
        int offsetNumMax,
        nint strings,
        int offsetStr,
        int offsetStrMax,
        int a10);

    private delegate nint SprintfNumberDelegate(uint number);

    private delegate byte SetSeparatorDelegate(uint* languageCode);
}
