using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Disables left/right click targeting, optionally only in combat or for players.</summary>
internal sealed unsafe class DisableClickTargeting : SimpleTweak
{
    private const int LeftMouse = 11;
    private const int RightMouse = 4;

    private Hook<GetInputStatusDelegate>? _getInputStatusHook;
    private Hook<GetMouseOverObjectDelegate>? _getMouseOverObjectHook;
    private string _nameFilterNew = string.Empty;

    public DisableClickTargeting(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "DisableClickTargeting";

    public override string Name => "Disable Click Targeting";

    public override string Description =>
        "Allows disabling of the target function on left and right mouse clicks.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _getInputStatusHook = AddHook<GetInputStatusDelegate>(
            "E8 ?? ?? ?? ?? 84 C0 44 8B C3",
            GetInputStatusDetour);

        _getMouseOverObjectHook = AddHook<GetMouseOverObjectDelegate>(
            "E8 ?? ?? ?? ?? 48 8B D8 48 85 C0 74 50 48 8B CB",
            GetMouseOverObjectDetour);
    }

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        var useNameFilter = GetBool("UseNameFilter");
        if (!useNameFilter)
        {
            DrawBool("DisableRightClick", "Disable Right Click Targeting", true);
            DrawBool("DisableLeftClick", "Disable Left Click Targeting");
            DrawBool("OnlyDisableInCombat", "Only disable in combat");
            DrawBool("OnlyDisablePlayers", "Only disable targeting players");
        }

        if (ImGui.Checkbox("Enable Name Filtering##clickTargetingNameFiltering", ref useNameFilter))
        {
            SetValue("UseNameFilter", useNameFilter);
            SaveConfig();
        }

        if (!GetBool("DisableLeftClick") && !GetBool("DisableRightClick") && !useNameFilter)
            ImGui.TextUnformatted("It is doing nothing if everything is disabled...");

        if (!useNameFilter)
            return;

        ImGui.TextUnformatted("Name Filters:");
        ImGui.SameLine();
        ImGui.TextDisabled("Per actor options");

        var filters = NameFilters();
        if (ImGui.BeginTable("##nameFilterTable", 6))
        {
            ImGui.TableSetupColumn(string.Empty, ImGuiTableColumnFlags.WidthFixed, 28f);
            ImGui.TableSetupColumn("Name");
            ImGui.TableSetupColumn("Disable\nLeft", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoClip, 50f);
            ImGui.TableSetupColumn("Disable\nRight", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoClip, 50f);
            ImGui.TableSetupColumn("Only in\nCombat", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoClip, 50f);
            ImGui.TableSetupColumn("Only\nPlayers", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoClip, 50f);
            ImGui.TableHeadersRow();

            var index = 0;
            JObject? delete = null;
            foreach (var filter in filters.OfType<JObject>())
            {
                index++;
                ImGui.TableNextColumn();
                if (ImGui.Button("X##namefilterDelete" + index.ToString(CultureInfo.InvariantCulture)))
                    delete = filter;

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(ReadString(filter, "Name", string.Empty));
                ImGui.TableNextColumn();
                DrawFilterBool(filter, "DisableLeft", index);
                ImGui.TableNextColumn();
                DrawFilterBool(filter, "DisableRight", index);
                ImGui.TableNextColumn();
                DrawFilterBool(filter, "OnlyInCombat", index);
                ImGui.TableNextColumn();
            }

            if (delete is not null)
            {
                filters.Remove(delete);
                SaveConfig();
            }

            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(-1f);
            ImGui.InputTextWithHint("##nameFilterName", "Name", ref _nameFilterNew, 30);
            ImGui.TableNextColumn();
            if (ImGui.Button("Add##nameFilterAdd"))
            {
                var exists = filters
                    .OfType<JObject>()
                    .Any(filter => ReadString(filter, "Name", string.Empty) == _nameFilterNew);
                if (!exists)
                {
                    filters.Add(new JObject
                    {
                        [nameof(Name)] = _nameFilterNew,
                        ["DisableLeft"] = false,
                        ["DisableRight"] = false,
                        ["OnlyInCombat"] = false,
                    });
                    SaveConfig();
                }

                _nameFilterNew = string.Empty;
            }

            ImGui.TableNextColumn();
            var targetManager = Context.TargetManager;
            var target = targetManager.SoftTarget ?? targetManager.Target;
            if (target is not null && ImGui.Button("Target##nameFilterTarget"))
                _nameFilterNew = target.Name.TextValue;

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted("Default (Unmatched Names)");
            ImGui.TableNextColumn();
            DrawBool("DisableLeftClick", "##defaultDisableLeft");
            ImGui.TableNextColumn();
            DrawBool("DisableRightClick", "##defaultDisableRight", true);
            ImGui.TableNextColumn();
            DrawBool("OnlyDisableInCombat", "##defaultOnlyCombat");
            ImGui.TableNextColumn();
            DrawBool("OnlyDisablePlayers", "##defaultOnlyPlayers");

            ImGui.EndTable();
        }
    }

    private void DrawBool(string key, string label, bool fallback = false)
    {
        var value = GetBool(key, fallback);
        if (!ImGui.Checkbox(label, ref value))
            return;

        SetValue(key, value);
        SaveConfig();
    }

    private void DrawFilterBool(JObject filter, string key, int index)
    {
        var value = filter[key]?.Type == JTokenType.Boolean && filter.Value<bool>(key);
        if (!ImGui.Checkbox("##nameFilter" + key + index.ToString(CultureInfo.InvariantCulture), ref value))
            return;

        filter[key] = value;
        SaveConfig();
    }

    private JArray NameFilters()
    {
        if (Config["NameFilters"] is JArray array)
            return array;

        array = new JArray();
        Config["NameFilters"] = array;
        return array;
    }

    private static string ReadString(JObject entry, string key, string fallback)
        => entry[key]?.Type == JTokenType.String ? entry.Value<string>(key) ?? fallback : fallback;

    private bool NameFilterCheck(JObject filter, int key)
        => (ReadBool(filter, "OnlyInCombat") && !Context.Condition[ConditionFlag.InCombat])
           || (key != LeftMouse && key != RightMouse)
           || (!ReadBool(filter, "DisableLeft") && key == LeftMouse)
           || (!ReadBool(filter, "DisableRight") && key == RightMouse);

    private static bool ReadBool(JObject entry, string key)
        => entry[key]?.Type == JTokenType.Boolean && entry.Value<bool>(key);

    private bool NonNameFilterCheck(GameObject* actor, int key)
        => actor is null
           || (GetBool("OnlyDisableInCombat") && !Context.Condition[ConditionFlag.InCombat])
           || (key != LeftMouse && key != RightMouse)
           || (!GetBool("DisableLeftClick") && key == LeftMouse)
           || (!GetBool("DisableRightClick", true) && key == RightMouse)
           || (GetBool("OnlyDisablePlayers") && actor->GetObjectKind() != ObjectKind.Pc);

    private byte GetInputStatusDetour(InputManager* a1, int a2)
    {
        var status = _getInputStatusHook!.Original(a1, a2);
        if (status == 0 || (a2 != LeftMouse && a2 != RightMouse))
            return status;

        var actor = TargetSystem.Instance()->MouseOverNameplateTarget;
        if (actor == TargetSystem.Instance()->GetTargetObject())
            return status;

        if (actor is not null && GetBool("UseNameFilter"))
        {
            var actorName = actor->NameString;
            foreach (var filter in NameFilters().OfType<JObject>())
            {
                if (ReadString(filter, "Name", string.Empty) != actorName)
                    continue;

                return NameFilterCheck(filter, a2) ? status : (byte)0;
            }
        }

        return NonNameFilterCheck(actor, a2) ? status : (byte)0;
    }

    private GameObject* GetMouseOverObjectDetour(TargetSystem* a1, int a2, int a3, GameObjectArray* a4, Camera* a5)
    {
        var actor = _getMouseOverObjectHook!.Original(a1, a2, a3, a4, a5);
        if (actor is null || actor == TargetSystem.Instance()->GetTargetObject())
            return actor;

        var pressed = 0;
        if (_getInputStatusHook!.Original(InputManager.Instance(), LeftMouse) != 0)
            pressed = LeftMouse;
        if (_getInputStatusHook!.Original(InputManager.Instance(), RightMouse) != 0)
            pressed = RightMouse;
        if (pressed == 0)
            return actor;

        if (GetBool("UseNameFilter"))
        {
            var actorName = actor->NameString;
            foreach (var filter in NameFilters().OfType<JObject>())
            {
                if (ReadString(filter, "Name", string.Empty) != actorName)
                    continue;

                return NameFilterCheck(filter, pressed) ? actor : null;
            }
        }

        return NonNameFilterCheck(actor, pressed) ? actor : null;
    }

    private delegate byte GetInputStatusDelegate(InputManager* a1, int a2);

    private delegate GameObject* GetMouseOverObjectDelegate(TargetSystem* a1, int a2, int a3, GameObjectArray* a4, Camera* a5);
}
