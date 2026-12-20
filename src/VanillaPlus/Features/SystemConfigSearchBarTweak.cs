using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Controllers;
using KamiToolKit.Nodes;
using KamiToolKit.Nodes.Simplified;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.RegularExpressions;

namespace AzusSecretVault.VanillaPlus.Features;

/// <summary>Adds a search field to the game's system configuration window.</summary>
internal sealed unsafe class SystemConfigSearchBarTweak : TweakDefinition
{
    private AddonController<AtkUnitBase>? _controller;
    private SearchInputNode? _input;
    private List<ConfigTabEntry>? _tabs;
    private bool _configured;

    public SystemConfigSearchBarTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "SystemConfigSearchBar";

    public override string Name => "System config search bar";

    public override string Description =>
        "Adds a search field to the system configuration window and highlights matching tabs and settings.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        if (!KamiToolKitHost.IsReady)
        {
            Track(Context.SubscribeFrameworkUpdate(TryEnableController));
            return;
        }

        EnableController();
    }

    private void TryEnableController()
    {
        if (_controller is not null || !KamiToolKitHost.IsReady)
            return;

        EnableController();
    }

    private void EnableController()
    {
        _controller = new AddonController<AtkUnitBase>
        {
            AddonName = "ConfigSystem",
            OnSetup = SetupConfigSystem,
            OnFinalize = FinalizeConfigSystem,
        };
        Track(_controller);
        _controller.Enable();
    }

    protected override void OnDisable()
    {
        FinalizeNodes();
    }

    public override void DrawSettings()
    {
        var tabColor = ReadColor("TabColor", new Vector4(0.196f, 0.804f, 0.196f, 1f));
        if (ImGui.ColorEdit4("Tab highlight", ref tabColor, ImGuiColorEditFlags.NoInputs))
        {
            WriteColor("TabColor", tabColor);
            SaveConfig();
        }

        var highlightColor = ReadColor("HighlightColor", new Vector4(0.78f, 0.082f, 0.522f, 1f));
        if (ImGui.ColorEdit4("Text highlight", ref highlightColor, ImGuiColorEditFlags.NoInputs))
        {
            WriteColor("HighlightColor", highlightColor);
            SaveConfig();
        }
    }

    private void SetupConfigSystem(AtkUnitBase* addon)
    {
        if (addon is null || _configured)
            return;

        _configured = true;

        var tabColor = ReadColor("TabColor", new Vector4(0.196f, 0.804f, 0.196f, 1f));
        var highlightColor = ReadColor("HighlightColor", new Vector4(0.78f, 0.082f, 0.522f, 1f));

        addon->GetTextNodeById(3)->AtkResNode.Y -= 28f;

#pragma warning disable CA2000 // Ownership moves into the tab list and is released in FinalizeNodes.
        _tabs =
        [
            new ConfigTabEntry(addon, 7, 16, tabColor, highlightColor),
            new ConfigTabEntry(addon, 8, 88, tabColor, highlightColor),
            new ConfigTabEntry(addon, 9, 280, tabColor, highlightColor),
            new ConfigTabEntry(addon, 10, 444, tabColor, highlightColor),
            new ConfigTabEntry(addon, 11, 464, tabColor, highlightColor),
            new ConfigTabEntry(addon, 12, 495, tabColor, highlightColor),
            new ConfigTabEntry(addon, 13, 506, tabColor, highlightColor),
            new ConfigTabEntry(addon, 14, 553, tabColor, highlightColor),
        ];
#pragma warning restore CA2000

        var size = new Vector2(addon->RootNode->Width / 2f, 28f);
        var headerSize = new Vector2(
            addon->WindowHeaderCollisionNode->Width,
            addon->WindowHeaderCollisionNode->Height);
        _input = new SearchInputNode
        {
            Position = (headerSize / 2f) - (size / 2f) + new Vector2(25f, 5f),
            Size = size,
            OnInputReceived = searchString =>
            {
                foreach (var tab in _tabs)
                    tab.TryMatchString(searchString.ToString());
            },
        };

        _input.AttachNode(addon);
    }

    private void FinalizeConfigSystem(AtkUnitBase* addon)
    {
        if (!_configured)
            return;

        _configured = false;
        if (addon is not null)
            addon->GetTextNodeById(3)->AtkResNode.Y += 28f;

        FinalizeNodes();
    }

    private void FinalizeNodes()
    {
        foreach (var tab in _tabs ?? [])
            tab.Dispose();
        _tabs?.Clear();
        _tabs = null;

        _input?.Dispose();
        _input = null;
    }

    private Vector4 ReadColor(string key, Vector4 fallback)
    {
        if (Config[key] is not JObject color)
            return fallback;

        try
        {
            return new Vector4(
                color.Value<float>("X"),
                color.Value<float>("Y"),
                color.Value<float>("Z"),
                color.Value<float>("W"));
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return fallback;
        }
    }

    private void WriteColor(string key, Vector4 value) => Config[key] = new JObject
    {
        ["X"] = value.X,
        ["Y"] = value.Y,
        ["Z"] = value.Z,
        ["W"] = value.W,
    };
}

/// <summary>One configuration tab with its highlight node and matching text entries.</summary>
internal sealed unsafe class ConfigTabEntry : IDisposable
{
    private readonly Vector4 _tabColor;
    private readonly SimpleImageNode? _highlightNode;
    private readonly List<ConfigTextEntry> _textEntries = [];

    public ConfigTabEntry(
        AtkUnitBase* addon,
        uint tabNodeId,
        uint settingsContainerNodeId,
        Vector4 tabColor,
        Vector4 highlightColor)
    {
        _tabColor = tabColor;

        var dropDownComponentNode = (AtkComponentNode*)addon->GetNodeById(tabNodeId);
        if (dropDownComponentNode is null)
            return;

        _highlightNode = new SimpleImageNode
        {
            TexturePath = "ui/uld/IconA_Frame.tex",
            TextureCoordinates = new Vector2(240f, 0f),
            TextureSize = new Vector2(72f, 72f),
            Position = new Vector2(-14f, -12f)
                       + new Vector2(dropDownComponentNode->AtkResNode.X, dropDownComponentNode->AtkResNode.Y),
            Size = new Vector2(72f, 72f),
            IsVisible = false,
        };
        _highlightNode.AttachNode(dropDownComponentNode);

        var settingsContainerNode = addon->GetNodeById(settingsContainerNodeId);
        if (settingsContainerNode is null)
            return;

        _textEntries = GetTextEntries(settingsContainerNode->ChildNode, highlightColor);
    }

    public void Dispose()
    {
        foreach (var entry in _textEntries)
            entry.ClearHighlight();
        _textEntries.Clear();
        _highlightNode?.Dispose();
    }

    public void TryMatchString(string searchString)
    {
        if (string.IsNullOrEmpty(searchString))
        {
            if (_highlightNode is not null)
                _highlightNode.IsVisible = false;

            foreach (var entry in _textEntries)
                entry.ClearHighlight();
            return;
        }

        Regex regex;
        try
        {
            regex = new Regex(
                searchString,
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
                TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException)
        {
            return;
        }

        var anyEntries = false;
        foreach (var entry in _textEntries)
        {
            if (entry.IsMatch(regex))
            {
                anyEntries = true;
                entry.ApplyHighlight();
            }
            else
            {
                entry.ClearHighlight();
            }
        }

        if (_highlightNode is not null)
        {
            _highlightNode.IsVisible = anyEntries;
            _highlightNode.MultiplyColor = new Vector3(_tabColor.X, _tabColor.Y, _tabColor.Z);
        }
    }

    private static List<ConfigTextEntry> GetTextEntries(
        AtkResNode* node,
        Vector4 highlightColor,
        List<ConfigTextEntry>? entries = null)
    {
        entries ??= [];

        var current = node;
        while (current is not null)
        {
            switch (current->GetNodeType())
            {
                case NodeType.Text:
                    var textNode = current->GetAsAtkTextNode();
                    if (textNode is not null && textNode->IsVisible())
                    {
                        entries.Add(new ConfigTextEntry
                        {
                            Text = textNode->GetText().ToString(),
                            TextNode = textNode,
                            HighlightColor = highlightColor,
                        });
                    }

                    break;

                case NodeType.Component:
                    var component = current->GetComponent();
                    if (component is not null && component->GetComponentType() == ComponentType.CheckBox)
                        entries.AddRange(GetTextEntries(component->UldManager.RootNode, highlightColor));
                    break;

                case NodeType.Res:
                    entries.AddRange(GetTextEntries(current->ChildNode, highlightColor));
                    break;
            }

            current = current->PrevSiblingNode;
        }

        return entries;
    }
}

/// <summary>A text node inside a configuration tab that can be highlighted on a match.</summary>
internal sealed unsafe class ConfigTextEntry
{
    public required string Text { get; init; }

    public required AtkTextNode* TextNode { get; init; }

    public required Vector4 HighlightColor { get; init; }

    public bool IsMatch(Regex regex) => regex.IsMatch(Text);

    public void ApplyHighlight()
    {
        var color = new Vector3(HighlightColor.X, HighlightColor.Y, HighlightColor.Z);
        if (TextNode->ParentNode->GetNodeType() is NodeType.Component)
            SetMultiplyColor(TextNode->ParentNode, color);
        else
            SetMultiplyColor(&TextNode->AtkResNode, color);
    }

    public void ClearHighlight()
    {
        if (TextNode->ParentNode->GetNodeType() is NodeType.Component)
            SetMultiplyColor(TextNode->ParentNode, Vector3.One);
        else
            SetMultiplyColor(&TextNode->AtkResNode, Vector3.One);
    }

    private static void SetMultiplyColor(AtkResNode* node, Vector3 color)
    {
        if (node is null)
            return;

        node->MultiplyRed = (byte)(Math.Clamp(color.X, 0f, 1f) * 255f);
        node->MultiplyGreen = (byte)(Math.Clamp(color.Y, 0f, 1f) * 255f);
        node->MultiplyBlue = (byte)(Math.Clamp(color.Z, 0f, 1f) * 255f);
    }
}
