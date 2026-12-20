using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.VanillaPlus.Features;

/// <summary>Suppresses selected seasonal-event banners by intercepting their image.</summary>
internal sealed unsafe class HideUnwantedBannersTweak : TweakDefinition
{
    private Hook<AddonImage.Delegates.SetImage>? _setImageHook;

    public HideUnwantedBannersTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "HideUnwantedBanners";

    public override string Name => "Hide unwanted banners";

    public override string Description =>
        "Suppresses selected seasonal-event banners and remembers newly seen banner ids.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _setImageHook = Context.GameInteropProvider.HookFromAddress<AddonImage.Delegates.SetImage>(
            AddonImage.Addresses.SetImage.Value,
            OnSetImage);
        Track(_setImageHook);
        _setImageHook.Enable();
    }

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        var banners = BannerArray();
        ImGui.TextWrapped($"{banners.Count} known banner(s). Checked banners are suppressed.");
        if (ImGui.Button("Suppress all##bannerAll"))
        {
            foreach (var banner in banners)
                SetSuppressed(banner, true);
            SaveConfig();
        }

        ImGui.SameLine();
        if (ImGui.Button("Show all##bannerNone"))
        {
            foreach (var banner in banners)
                SetSuppressed(banner, false);
            SaveConfig();
        }

        if (!ImGui.BeginTable("##bannerTable", 2, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
            return;

        ImGui.TableSetupColumn("Banner", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Suppressed", ImGuiTableColumnFlags.WidthFixed, 90f);
        ImGui.TableHeadersRow();

        var changed = false;
        foreach (var banner in banners)
        {
            if (banner is not JObject entry)
                continue;

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(GetBannerId(entry).ToString(System.Globalization.CultureInfo.InvariantCulture));

            ImGui.TableNextColumn();
            var suppressed = IsSuppressed(entry);
            if (ImGui.Checkbox("##suppressed", ref suppressed))
            {
                SetSuppressed(entry, suppressed);
                changed = true;
            }
        }

        ImGui.EndTable();

        if (changed)
            SaveConfig();
    }

    private void OnSetImage(AddonImage* addon, int bannerId, IconSubFolder iconFolder, int soundEffectId)
    {
        try
        {
            var banner = FindBanner(bannerId);
            if (banner is null)
            {
                BannerArray().Add(new JObject
                {
                    ["BannerId"] = bannerId,
                    ["IsSuppressed"] = false,
                });
                SaveConfig();
            }
            else if (IsSuppressed(banner))
            {
                bannerId = 0;
                soundEffectId = 0;
            }
        }
#pragma warning disable CA1031 // Banner handling must never block the original UI call.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "VanillaPlus: banner suppression failed.");
        }
#pragma warning restore CA1031

        _setImageHook!.Original(addon, bannerId, iconFolder, soundEffectId);
    }

    private JArray BannerArray()
    {
        if (Config["BannerSettings"] is JArray banners)
            return banners;

        // Same defaults as the original configuration: the known seasonal banners start
        // suppressed even when no original config file was imported.
        banners = new JArray();
        foreach (var bannerId in DefaultBannerIds)
        {
            banners.Add(new JObject
            {
                ["BannerId"] = bannerId,
                ["IsSuppressed"] = true,
            });
        }

        Config["BannerSettings"] = banners;
        return banners;
    }

    private static readonly int[] DefaultBannerIds =
    [
        120031, 120032, 120055, 120081, 120082, 120083, 120084, 120085, 120086,
        120093, 120094, 120095, 120096, 120141, 120142, 121081, 121082,
        121561, 121562, 121563, 128370, 128371, 128372, 128373,
    ];

    private JObject? FindBanner(int bannerId)
    {
        foreach (var token in BannerArray())
        {
            if (token is JObject entry && GetBannerId(entry) == bannerId)
                return entry;
        }

        return null;
    }

    private static int GetBannerId(JObject entry)
        => entry["BannerId"]?.Type == JTokenType.Integer ? entry.Value<int>("BannerId") : 0;

    private static bool IsSuppressed(JToken entry)
        => entry["IsSuppressed"]?.Type == JTokenType.Boolean && entry.Value<bool>("IsSuppressed");

    private static void SetSuppressed(JToken entry, bool suppressed) => entry["IsSuppressed"] = suppressed;
}
