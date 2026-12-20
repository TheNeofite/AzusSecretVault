using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Gives player names a per-player random colour or a manually configured one.</summary>
internal sealed class ChatNameColours : SimpleTweak
{
    private static readonly ushort[] NameColours =
        [9, 25, 32, 35, 37, 39, 41, 42, 45, 48, 52, 56, 57, 65, 500, 502, 504, 506, 508, 517, 522, 524, 527, 541, 573];

    private static readonly XivChatType[] ChatTypes =
    [
        XivChatType.NoviceNetwork, XivChatType.TellIncoming, XivChatType.TellOutgoing, XivChatType.Say,
        XivChatType.Yell, XivChatType.Shout, XivChatType.Echo, XivChatType.Debug, XivChatType.Party,
        XivChatType.Alliance, XivChatType.CrossParty, XivChatType.PvPTeam, XivChatType.Ls1, XivChatType.Ls2,
        XivChatType.Ls3, XivChatType.Ls4, XivChatType.Ls5, XivChatType.Ls6, XivChatType.Ls7, XivChatType.Ls8,
        XivChatType.CrossLinkShell1, XivChatType.CrossLinkShell2, XivChatType.CrossLinkShell3,
        XivChatType.CrossLinkShell4, XivChatType.CrossLinkShell5, XivChatType.CrossLinkShell6,
        XivChatType.CrossLinkShell7, XivChatType.CrossLinkShell8, XivChatType.FreeCompany,
        XivChatType.CustomEmote, XivChatType.StandardEmote,
    ];

    private string _inputNewPlayerName = string.Empty;
    private string _inputServerName = string.Empty;
    private string _addError = string.Empty;

    public ChatNameColours(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "ChatTweaks@ChatNameColours";

    public override string Name => "Chat Name Colours";

    public override string Description =>
        "Gives players a random colour in chat, or lets you set the colour manually.";

    public override bool HasSettings => true;

    protected override void OnEnable() => OnChatMessage(HandleChatMessage);

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        var legacy = GetBool("LegacyColours");
        if (ImGui.Checkbox("Use old colour limits.##chatNameLegacy", ref legacy))
        {
            SetValue("LegacyColours", legacy);
            SaveConfig();
        }

        var random = GetBool("RandomColours", true);
        if (ImGui.Checkbox("Use random colours for unlisted players##chatNameRandom", ref random))
        {
            SetValue("RandomColours", random);
            if (random)
                SetValue("ApplyDefaultColour", false);
            SaveConfig();
        }

        ImGui.Indent();
        ImGui.BeginDisabled(!random || legacy);
        var saturation = (int)(GetFloat("Saturation", 0.6f) * 100f);
        ImGui.SetNextItemWidth(150f);
        if (ImGui.SliderInt("Saturation for random colours##chatNameSaturation", ref saturation, 0, 100, "%d%%"))
        {
            SetValue("Saturation", Math.Clamp(saturation / 100f, 0f, 1f));
            SaveConfig();
        }

        ImGui.EndDisabled();
        ImGui.Unindent();

        var defaultColour = GetBool("ApplyDefaultColour");
        if (ImGui.Checkbox("Use a specific colour for unlisted players##chatNameDefault", ref defaultColour))
        {
            SetValue("ApplyDefaultColour", defaultColour);
            if (defaultColour)
                SetValue("RandomColours", false);
            SaveConfig();
        }

        ImGui.SameLine();
        if (legacy)
        {
            var key = (int)GetUInt("DefaultColourKey", 1);
            ImGui.SetNextItemWidth(80f);
            if (ImGui.InputInt("##chatNameDefaultKey", ref key))
            {
                SetValue("DefaultColourKey", (ushort)Math.Clamp(key, 0, ushort.MaxValue));
                SaveConfig();
            }
        }
        else
        {
            var colour = GetVector3("DefaultColour", Vector3.One);
            if (ImGui.ColorEdit3("##chatNameDefaultColour", ref colour, ImGuiColorEditFlags.NoInputs))
            {
                SetValue("DefaultColour", colour);
                SaveConfig();
            }
        }

        DrawForcedColours();
        DrawChannelConfigs();
    }

    private void DrawForcedColours()
    {
        var forcedColours = ForcedColoursArray();
        if (!ImGui.BeginTable("##forcedPlayerNames", 4))
            return;

        ImGui.TableSetupColumn(string.Empty, ImGuiTableColumnFlags.WidthFixed, 22f);
        ImGui.TableSetupColumn("Player Name", ImGuiTableColumnFlags.WidthFixed, 180f);
        ImGui.TableSetupColumn("Server", ImGuiTableColumnFlags.WidthFixed, 100f);
        ImGui.TableSetupColumn(string.Empty);
        ImGui.TableHeadersRow();

        JObject? delete = null;
        foreach (var entry in forcedColours.OfType<JObject>())
        {
            var playerName = ReadString(entry, "PlayerName", string.Empty);
            var worldName = ReadString(entry, "WorldName", string.Empty);
            ImGui.TableNextColumn();
            if (ImGui.Button("X##forced" + playerName + worldName))
                delete = entry;

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(playerName);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(worldName);
            ImGui.TableNextColumn();

            if (GetBool("LegacyColours"))
            {
                var colourKey = (int)ReadUInt(entry, "ColourKey");
                ImGui.SetNextItemWidth(80f);
                if (ImGui.InputInt("##forcedColourKey", ref colourKey))
                {
                    entry["ColourKey"] = (ushort)Math.Clamp(colourKey, 0, ushort.MaxValue);
                    SaveConfig();
                }
            }
            else
            {
                var colour = entry["Color"] is JObject
                    ? ReadVector3(entry, "Color")
                    : LegacyToNew((ushort)ReadUInt(entry, "ColourKey"));
                if (entry["Color"] is not JObject)
                    WriteVector3(entry, "Color", colour);
                if (ImGui.ColorEdit3("##forcedColour", ref colour, ImGuiColorEditFlags.NoInputs))
                {
                    WriteVector3(entry, "Color", colour);
                    SaveConfig();
                }

                ImGui.SameLine();
                if (entry["Glow"] is not JObject)
                {
                    if (ImGui.SmallButton("add glow##forcedGlowAdd"))
                    {
                        WriteVector3(entry, "Glow", Vector3.One);
                        SaveConfig();
                    }
                }
                else
                {
                    var glow = ReadVector3(entry, "Glow");
                    if (ImGui.ColorEdit3("##forcedGlow", ref glow, ImGuiColorEditFlags.NoInputs))
                    {
                        WriteVector3(entry, "Glow", glow);
                        SaveConfig();
                    }

                    ImGui.SameLine();
                    if (ImGui.SmallButton("remove glow##forcedGlowRemove"))
                    {
                        entry.Remove("Glow");
                        SaveConfig();
                    }
                }
            }
        }

        if (delete is not null)
        {
            delete.Remove();
            SaveConfig();
        }

        ImGui.TableNextColumn();
        if (ImGui.Button("+##addForcedName"))
        {
            _addError = string.Empty;
            if (FindForcedColour(_inputNewPlayerName, _inputServerName) is not null)
            {
                _addError = "Name is already in the list.";
            }
            else
            {
                var colourKey = GetColourKey(_inputNewPlayerName, _inputServerName, forceRandom: true) ?? 0;
                var entry = new JObject
                {
                    ["PlayerName"] = _inputNewPlayerName,
                    ["WorldName"] = _inputServerName,
                    ["ColourKey"] = colourKey,
                };
                if (!GetBool("LegacyColours"))
                    WriteVector3(entry, "Color", ImGui.GetIO().KeyShift
                        ? LegacyToNew((ushort)colourKey)
                        : GetColor(_inputNewPlayerName, _inputServerName, forceRandom: true) ?? Vector3.One);
                forcedColours.Add(entry);
                SaveConfig();
                _inputNewPlayerName = string.Empty;
            }
        }

        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputText("##inputNewPlayerName", ref _inputNewPlayerName, 25);
        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputText("##inputServerName", ref _inputServerName, 32);
        ImGui.TableNextColumn();
        ImGui.TextColored(new Vector4(1f, 0f, 0f, 1f), _addError);

        var target = Context.TargetManager.SoftTarget ?? Context.TargetManager.Target;
        if (target is IPlayerCharacter playerCharacter
            && FindForcedColour(playerCharacter.Name.TextValue, playerCharacter.HomeWorld.Value.Name.ExtractText()) is null)
        {
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            if (ImGui.Button("Add " + playerCharacter.Name.TextValue))
            {
                var world = playerCharacter.HomeWorld.Value.Name.ExtractText();
                var colourKey = GetColourKey(playerCharacter.Name.TextValue, world, forceRandom: true) ?? 0;
                var entry = new JObject
                {
                    ["PlayerName"] = playerCharacter.Name.TextValue,
                    ["WorldName"] = world,
                    ["ColourKey"] = colourKey,
                };
                if (!GetBool("LegacyColours"))
                    WriteVector3(entry, "Color", ImGui.GetIO().KeyShift
                        ? LegacyToNew((ushort)colourKey)
                        : GetColor(playerCharacter.Name.TextValue, world, forceRandom: true) ?? Vector3.One);
                forcedColours.Add(entry);
                SaveConfig();
            }
        }

        ImGui.EndTable();
    }

    private void DrawChannelConfigs()
    {
        if (!ImGui.CollapsingHeader("Chat Channel Config##chatNameChannelConfig"))
            return;

        if (!ImGui.BeginTable("##chatChannelConfig", 3))
            return;

        ImGui.TableSetupColumn("Channel");
        ImGui.TableSetupColumn("Colour Sender Name");
        ImGui.TableSetupColumn("Colour Names in Message");
        ImGui.TableHeadersRow();

        DrawChannelRow(null, DefaultChannelConfig(), canDelete: false);

        var channelConfigs = ChannelConfigsObject();
        string? delete = null;
        foreach (var property in channelConfigs.Properties())
        {
            if (property.Value is not JObject entry)
                continue;

            ImGui.PushID("channel" + property.Name);
            DrawChannelRow(ParseChatType(property.Name), entry, canDelete: true, onDelete: () => delete = property.Name);
            ImGui.PopID();
        }

        if (delete is not null)
        {
            channelConfigs.Remove(delete);
            SaveConfig();
        }

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.BeginCombo("##selectChannel", "Add Channel..."))
        {
            foreach (var type in Enum.GetValues<XivChatType>())
            {
                if (type is XivChatType.None or XivChatType.Debug)
                    continue;
                if (channelConfigs.ContainsKey(type.ToString())
                    || channelConfigs.ContainsKey(((int)type).ToString(CultureInfo.InvariantCulture)))
                    continue;
                if (!ImGui.Selectable(type.ToString()))
                    continue;

                channelConfigs[type.ToString()] = new JObject
                {
                    ["Sender"] = ReadBool(DefaultChannelConfig(), "Sender", true),
                    ["Message"] = ReadBool(DefaultChannelConfig(), "Message", true),
                };
                SaveConfig();
            }

            ImGui.EndCombo();
        }

        ImGui.EndTable();
    }

    private void DrawChannelRow(XivChatType? type, JObject entry, bool canDelete, System.Action? onDelete = null)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        if (type is null)
        {
            ImGui.TextDisabled("All Other Channels");
        }
        else
        {
            if (canDelete && ImGui.Button("X##deleteChannel"))
            {
                onDelete?.Invoke();
                return;
            }

            if (canDelete)
                ImGui.SameLine();
            ImGui.TextUnformatted(type.Value.ToString());
        }

        ImGui.TableNextColumn();
        var sender = ReadBool(entry, "Sender", true);
        if (ImGui.Checkbox("##channelSender", ref sender))
        {
            entry["Sender"] = sender;
            SaveConfig();
        }

        ImGui.TableNextColumn();
        var message = ReadBool(entry, "Message", true);
        if (ImGui.Checkbox("##channelMessage", ref message))
        {
            entry["Message"] = message;
            SaveConfig();
        }
    }

    private void HandleChatMessage(IHandleableChatMessage message)
    {
        if (!ChatTypes.Contains(message.LogKind))
            return;

        var channelConfig = GetChannelConfig(message.LogKind);
        if (channelConfig is null)
            return;

        if (ReadBool(channelConfig, "Sender", true) && TryParse(message.Sender, out var newSender))
            message.Sender = newSender;

        if (ReadBool(channelConfig, "Message", true) && TryParse(message.Message, out var newMessage))
            message.Message = newMessage;
    }

    private JObject? GetChannelConfig(XivChatType type)
    {
        var channelConfigs = ChannelConfigsObject();
        if (channelConfigs[type.ToString()] is JObject named)
            return named;

        var numericKey = ((int)type).ToString(CultureInfo.InvariantCulture);
        if (channelConfigs[numericKey] is JObject numeric)
            return numeric;

        return DefaultChannelConfig();
    }

    private bool TryParse(SeString seString, out SeString newString)
    {
        newString = seString;
        var hasName = false;
        var newPayloads = new List<Payload>();
        PlayerPayload? waitingBegin = null;

        foreach (var payload in seString.Payloads)
        {
            if (payload is PlayerPayload playerPayload)
            {
                newPayloads.Add(playerPayload);
                waitingBegin = playerPayload;
                continue;
            }

            if (payload is TextPayload textPayload
                && waitingBegin is not null
                && textPayload.Text is not null
                && textPayload.Text.Trim().Contains(' ', StringComparison.Ordinal))
            {
                var worldName = waitingBegin.World.Value.Name.ExtractText();
                if (!GetBool("LegacyColours"))
                {
                    var colour = GetColor(waitingBegin.PlayerName, worldName);
                    var glow = GetGlow(waitingBegin.PlayerName, worldName);
                    if (colour is not null)
                    {
                        hasName = true;
                        newPayloads.Add(new ColorPayload(colour.Value).AsRaw());
                        if (glow is not null)
                            newPayloads.Add(new GlowPayload(glow.Value).AsRaw());
                        newPayloads.Add(textPayload);
                        if (glow is not null)
                            newPayloads.Add(new GlowEndPayload().AsRaw());
                        newPayloads.Add(new ColorEndPayload().AsRaw());
                    }
                    else
                    {
                        newPayloads.Add(textPayload);
                    }
                }
                else
                {
                    var colourKey = GetColourKey(waitingBegin.PlayerName, worldName);
                    if (colourKey is not null)
                    {
                        hasName = true;
                        newPayloads.Add(new UIForegroundPayload(colourKey.Value));
                        newPayloads.Add(textPayload);
                        newPayloads.Add(new UIForegroundPayload(0));
                    }
                    else
                    {
                        newPayloads.Add(textPayload);
                    }
                }

                waitingBegin = null;
                continue;
            }

            newPayloads.Add(payload);
        }

        if (!hasName)
            return false;

        newString = new SeString(newPayloads);
        return true;
    }

    private ushort? GetColourKey(string playerName, string worldName, bool forceRandom = false)
    {
        var forced = FindForcedColour(playerName, worldName);
        if (forced is not null)
            return (ushort)ReadUInt(forced, "ColourKey");

        if (!forceRandom && !GetBool("RandomColours", true))
            return GetBool("ApplyDefaultColour") ? (ushort)GetUInt("DefaultColourKey", 1) : null;

        var key = (uint)StableHash($"{playerName}@{worldName}");
        return NameColours[key % NameColours.Length];
    }

    private Vector3? GetColor(string playerName, string worldName, bool forceRandom = false)
    {
        var forced = FindForcedColour(playerName, worldName);
        if (forced is not null)
        {
            if (forced["Color"] is JObject)
                return ReadVector3(forced, "Color");

            // A forced colour imported from the original may only carry the legacy key.
            return forced["ColourKey"]?.Type == JTokenType.Integer
                ? LegacyToNew((ushort)ReadUInt(forced, "ColourKey"))
                : null;
        }

        if (!forceRandom && !GetBool("RandomColours", true))
            return GetBool("ApplyDefaultColour") ? GetVector3("DefaultColour", Vector3.One) : null;

        // Same deterministic generator as upstream, so a player keeps the colour they had
        // before the migration.
        var key = StableHash($"{playerName}@{worldName}");
#pragma warning disable CA5394 // A stable cosmetic hue per player, not a security decision.
        var hue = new Random(key).NextSingle();
#pragma warning restore CA5394
        var colour = new Vector3();
        ImGui.ColorConvertHSVtoRGB(hue, GetFloat("Saturation", 0.6f), 1f, ref colour.X, ref colour.Y, ref colour.Z);
        return colour;
    }

    private Vector3? GetGlow(string playerName, string worldName)
    {
        var forced = FindForcedColour(playerName, worldName);
        return forced?["Glow"] is JObject ? ReadVector3(forced, "Glow") : null;
    }

    private static int StableHash(string value)
    {
        unchecked
        {
            var hash1 = 5381;
            var hash2 = hash1;
            for (var i = 0; i < value.Length && value[i] != '\0'; i += 2)
            {
                hash1 = ((hash1 << 5) + hash1) ^ value[i];
                if (i == value.Length - 1 || value[i + 1] == '\0')
                    break;
                hash2 = ((hash2 << 5) + hash2) ^ value[i + 1];
            }

            return hash1 + (hash2 * 1566083941);
        }
    }

    private JArray ForcedColoursArray()
    {
        if (Config["ForcedColours"] is JArray array)
            return array;

        array = new JArray();
        Config["ForcedColours"] = array;
        return array;
    }

    private JObject? FindForcedColour(string playerName, string worldName)
    {
        foreach (var entry in ForcedColoursArray().OfType<JObject>())
        {
            if (ReadString(entry, "PlayerName", string.Empty) == playerName
                && ReadString(entry, "WorldName", string.Empty) == worldName)
                return entry;
        }

        return null;
    }

    private JObject DefaultChannelConfig()
    {
        if (Config["DefaultChannelConfig"] is JObject config)
            return config;

        config = new JObject { ["Sender"] = true, ["Message"] = true };
        Config["DefaultChannelConfig"] = config;
        return config;
    }

    private JObject ChannelConfigsObject()
    {
        if (Config["ChannelConfigs"] is JObject configs)
            return configs;

        configs = new JObject();
        Config["ChannelConfigs"] = configs;
        return configs;
    }

    private static XivChatType? ParseChatType(string key)
    {
        if (Enum.TryParse<XivChatType>(key, out var type) && Enum.IsDefined(type))
            return type;
        if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            && value is >= ushort.MinValue and <= ushort.MaxValue)
        {
            var candidate = (XivChatType)(ushort)value;
            if (Enum.IsDefined(candidate))
                return candidate;
        }

        return null;
    }

    private Vector3 LegacyToNew(ushort legacyColourId)
    {
        if (!Context.DataManager.GetExcelSheet<UIColor>().TryGetRow(legacyColourId, out var xivCol))
            return Vector3.One;

        var dark = xivCol.Dark;
        var blue = (dark >> 8) & 255;
        var green = (dark >> 16) & 255;
        var red = (dark >> 24) & 255;
        return new Vector3(red / 255f, green / 255f, blue / 255f);
    }

    private static uint ReadUInt(JObject entry, string key)
        => entry[key]?.Type == JTokenType.Integer ? entry.Value<uint>(key) : 0;

    private static string ReadString(JObject entry, string key, string fallback)
        => entry[key]?.Type == JTokenType.String ? entry.Value<string>(key) ?? fallback : fallback;

    private static bool ReadBool(JObject entry, string key, bool fallback)
        => entry[key]?.Type == JTokenType.Boolean ? entry.Value<bool>(key) : fallback;

    private static Vector3 ReadVector3(JObject entry, string key)
    {
        if (entry[key] is not JObject value)
            return Vector3.One;

        return new Vector3(
            value["X"]?.Type is JTokenType.Float or JTokenType.Integer ? value.Value<float>("X") : 1f,
            value["Y"]?.Type is JTokenType.Float or JTokenType.Integer ? value.Value<float>("Y") : 1f,
            value["Z"]?.Type is JTokenType.Float or JTokenType.Integer ? value.Value<float>("Z") : 1f);
    }

    private static void WriteVector3(JObject entry, string key, Vector3 value) => entry[key] = new JObject
    {
        ["X"] = value.X,
        ["Y"] = value.Y,
        ["Z"] = value.Z,
    };
}
