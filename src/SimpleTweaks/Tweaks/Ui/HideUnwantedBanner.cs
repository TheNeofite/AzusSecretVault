using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Suppresses selected information banners such as "Venture Complete".</summary>
internal sealed unsafe class HideUnwantedBanner : SimpleTweak
{
    private readonly List<BannerSetting> _banners =
    [
        new(120031, "Levequest Accepted"),
        new(120032, "Levequest Complete"),
        new(120055, "Delivery Complete"),
        new(120081, "FATE Joined"),
        new(120082, "FATE Complete"),
        new(120083, "FATE Failed"),
        new(120084, "FATE Joined EXP BONUS"),
        new(120085, "FATE Complete EXP BONUS"),
        new(120086, "FATE Failed EXP BONUS"),
        new(120093, "Treasure Obtained!"),
        new(120094, "Treasure Found!"),
        new(120095, "Venture Commenced!"),
        new(120096, "Venture Accomplished!"),
        new(120141, "Voyage Commenced"),
        new(120142, "Voyage Complete"),
        new(121081, "Tribal Quest Accepted"),
        new(121082, "Tribal Quest Complete"),
        new(121561, "GATE Joined"),
        new(121562, "GATE Complete"),
        new(121563, "GATE Failed"),
        new(128370, "Stellar Mission Commenced"),
        new(128371, "Stellar Mission Abandoned"),
        new(128372, "Stellar Mission Failed"),
        new(128373, "Stellar Mission Complete"),
    ];

    private readonly HashSet<int> _seenIds = [];
    private Dalamud.Hooking.Hook<AddonImage.Delegates.SetImage>? _setImageHook;

    public HideUnwantedBanner(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@HideUnwantedBanner";

    public override string Name => "Hide Unwanted Banners";

    public override string Description =>
        "Hide information banners such as 'Venture Complete' or 'Levequest Accepted'.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _setImageHook = AddHook<AddonImage.Delegates.SetImage>(AddonImage.Addresses.SetImage.Value, OnSetImageTexture);
    }

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        var showPreview = GetBool("ShowPreview");
        if (ImGui.Checkbox("Show Preview##bannerPreview", ref showPreview))
        {
            SetValue("ShowPreview", showPreview);
            SaveConfig();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(250f);
        if (ImGui.BeginCombo("##customBannerPicker", "Add Other Banner..."))
        {
            if (_seenIds.Count == 0)
                ImGui.TextWrapped("Banners are listed here once they have been seen. Come back when one appears that you want to block.");

            int? selected = null;
            foreach (var id in _seenIds)
            {
                if (showPreview)
                {
                    DrawBannerIcon(id, 20f);
                    ImGui.SameLine();
                }

                if (ImGui.Selectable(id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "##seenBanner"))
                {
                    selected = id;
                    break;
                }
            }

            if (selected is not null)
            {
                AddHiddenBanner(selected.Value);
                _seenIds.Remove(selected.Value);
                SaveConfig();
            }

            ImGui.EndCombo();
        }

        if (!ImGui.BeginTable("##bannerList", 2, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.BordersOuter))
            return;

        foreach (var banner in KnownBanners())
        {
            var hidden = IsHidden(banner.Id);
            ImGui.TableNextColumn();
            if (ImGui.Checkbox("##bannerToggle" + banner.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ref hidden))
            {
                SetHidden(banner.Id, hidden);
                SaveConfig();
            }

            ImGui.TableNextColumn();
            if (showPreview)
            {
                DrawBannerIcon(banner.Id, 40f);
                ImGui.SameLine();
            }

            ImGui.TextUnformatted(banner.Label);
        }

        ImGui.EndTable();
    }

    private void DrawBannerIcon(int bannerId, float size)
    {
        if (bannerId <= 0)
        {
            ImGui.Dummy(new Vector2(size));
            return;
        }

#pragma warning disable CA1031 // Missing or not-yet-loaded icons must not break the list.
#pragma warning disable CA2000 // GetFromGameIcon returns a shared texture wrapper that is not owned here.
        try
        {
            var iconTexture = Context.TextureProvider.GetFromGameIcon(new GameIconLookup((uint)bannerId));
            if (iconTexture.TryGetWrap(out var wrap, out _))
            {
                ImGui.Image(wrap.Handle, new Vector2(size));
                if (ImGui.IsItemHovered())
                {
                    // Hover instead of click: a much larger preview makes the banner readable.
                    ImGui.BeginTooltip();
                    ImGui.Image(wrap.Handle, new Vector2(384f));
                    ImGui.TextUnformatted($"Banner {bannerId}");
                    ImGui.EndTooltip();
                }

                return;
            }
        }
        catch (Exception)
        {
            // Draw a placeholder below.
        }
#pragma warning restore CA2000
#pragma warning restore CA1031

        ImGui.Dummy(new Vector2(size));
    }

    private IEnumerable<BannerSetting> KnownBanners()
    {
        foreach (var banner in _banners)
            yield return banner;

        foreach (var id in HiddenBannerIds())
        {
            var known = false;
            foreach (var banner in _banners)
            {
                if (banner.Id != id)
                    continue;

                known = true;
                break;
            }

            if (!known)
                yield return new BannerSetting(id, $"Custom Banner#{id}", Custom: true);
        }
    }

    private void OnSetImageTexture(AddonImage* addon, int bannerId, IconSubFolder iconFolder, int soundEffectId)
    {
        var skipOriginal = false;
        try
        {
            skipOriginal = IsHidden(bannerId);
            if (!skipOriginal)
            {
                var known = false;
                foreach (var banner in _banners)
                {
                    if (banner.Id != bannerId)
                        continue;

                    known = true;
                    break;
                }

                if (!known)
                    _seenIds.Add(bannerId);
            }
        }
#pragma warning disable CA1031 // Banner handling must never block the original UI call.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "Simple Tweaks: banner suppression failed.");
        }
#pragma warning restore CA1031

        _setImageHook!.Original(addon, skipOriginal ? 0 : bannerId, iconFolder, skipOriginal ? 0 : soundEffectId);
    }

    private List<int> HiddenBannerIds()
    {
        var result = new List<int>();
        if (Config["HiddenBanners"] is not JArray array)
            return result;

        foreach (var token in array)
        {
            if (token.Type == JTokenType.Integer)
                result.Add(token.Value<int>());
        }

        return result;
    }

    private bool IsHidden(int bannerId) => HiddenBannerIds().Contains(bannerId);

    private void SetHidden(int bannerId, bool hidden)
    {
        var ids = HiddenBannerIds();
        if (hidden)
        {
            if (!ids.Contains(bannerId))
                ids.Add(bannerId);
        }
        else
        {
            ids.Remove(bannerId);
        }

        Config["HiddenBanners"] = new JArray(ids);
    }

    private void AddHiddenBanner(int bannerId) => SetHidden(bannerId, true);

    private sealed record BannerSetting(int Id, string Label, bool Custom = false);
}
