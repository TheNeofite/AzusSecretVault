using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>
/// Shared base for the Simple Tweaks ports. It adds the small convenience layer the upstream
/// <c>BaseTweak</c> provided on top of the Vault's <see cref="TweakDefinition"/>: JSON backed
/// settings, signature hooks, and addon/framework/condition/chat subscriptions that are all
/// released when the tweak is disabled.
/// </summary>
internal abstract class SimpleTweak : TweakDefinition
{
    protected SimpleTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    // ---------------------------------------------------------------------
    // Settings helpers. The keys are the upstream config field names so the
    // one-time import can copy the original JSON without a mapping table.
    // ---------------------------------------------------------------------

    protected bool GetBool(string key, bool fallback = false)
        => Config[key]?.Type == JTokenType.Boolean ? Config.Value<bool>(key) : fallback;

    protected int GetInt(string key, int fallback = 0)
        => Config[key]?.Type == JTokenType.Integer ? Config.Value<int>(key) : fallback;

    protected uint GetUInt(string key, uint fallback = 0)
        => Config[key]?.Type == JTokenType.Integer ? Config.Value<uint>(key) : fallback;

    protected byte GetByte(string key, byte fallback = 0)
        => Config[key]?.Type == JTokenType.Integer ? (byte)Math.Clamp(Config.Value<int>(key), byte.MinValue, byte.MaxValue) : fallback;

    protected float GetFloat(string key, float fallback = 0f)
        => Config[key]?.Type == JTokenType.Float || Config[key]?.Type == JTokenType.Integer ? Config.Value<float>(key) : fallback;

    protected string GetString(string key, string fallback = "")
        => Config[key]?.Type == JTokenType.String ? Config.Value<string>(key) ?? fallback : fallback;

    protected TEnum GetEnum<TEnum>(string key, TEnum fallback)
        where TEnum : struct, Enum
    {
        if (Config[key]?.Type != JTokenType.Integer)
            return fallback;

        var value = Config.Value<int>(key);
        var candidate = (TEnum)Enum.ToObject(typeof(TEnum), value);
        return Enum.IsDefined(candidate) ? candidate : fallback;
    }

    protected Vector2 GetVector2(string key, Vector2 fallback)
    {
        if (Config[key] is not JObject value)
            return fallback;

        return new Vector2(
            value["X"]?.Type == JTokenType.Float || value["X"]?.Type == JTokenType.Integer ? value.Value<float>("X") : fallback.X,
            value["Y"]?.Type == JTokenType.Float || value["Y"]?.Type == JTokenType.Integer ? value.Value<float>("Y") : fallback.Y);
    }

    protected Vector3 GetVector3(string key, Vector3 fallback)
    {
        if (Config[key] is not JObject value)
            return fallback;

        return new Vector3(
            ReadFloat(value, "X", fallback.X),
            ReadFloat(value, "Y", fallback.Y),
            ReadFloat(value, "Z", fallback.Z));
    }

    protected Vector4 GetVector4(string key, Vector4 fallback)
    {
        if (Config[key] is not JObject value)
            return fallback;

        return new Vector4(
            ReadFloat(value, "X", fallback.X),
            ReadFloat(value, "Y", fallback.Y),
            ReadFloat(value, "Z", fallback.Z),
            ReadFloat(value, "W", fallback.W));
    }

    protected List<string> GetStringList(string key)
    {
        var result = new List<string>();
        if (Config[key] is not JArray array)
            return result;

        foreach (var token in array)
        {
            if (token.Type == JTokenType.String && token.Value<string>() is { } value)
                result.Add(value);
        }

        return result;
    }

    protected List<uint> GetUIntList(string key)
    {
        var result = new List<uint>();
        if (Config[key] is not JArray array)
            return result;

        foreach (var token in array)
        {
            if (token.Type == JTokenType.Integer)
                result.Add(token.Value<uint>());
        }

        return result;
    }

    protected HashSet<uint> GetUIntSet(string key)
    {
        var result = new HashSet<uint>();
        foreach (var value in GetUIntList(key))
            result.Add(value);
        return result;
    }

    protected JArray GetOrCreateArray(string key)
    {
        if (Config[key] is JArray array)
            return array;

        array = new JArray();
        Config[key] = array;
        return array;
    }

    protected void SetValue(string key, JToken? value) => Config[key] = value ?? JValue.CreateNull();

    protected void SetValue(string key, bool value) => Config[key] = value;

    protected void SetValue(string key, int value) => Config[key] = value;

    protected void SetValue(string key, uint value) => Config[key] = value;

    protected void SetValue(string key, float value) => Config[key] = value;

    protected void SetValue(string key, string value) => Config[key] = value;

    protected void SetEnum<TEnum>(string key, TEnum value)
        where TEnum : struct, Enum
        => Config[key] = Convert.ToInt32(value, CultureInfo.InvariantCulture);

    protected void SetValue(string key, Vector2 value) => Config[key] = new JObject
    {
        ["X"] = value.X,
        ["Y"] = value.Y,
    };

    protected void SetValue(string key, Vector3 value) => Config[key] = new JObject
    {
        ["X"] = value.X,
        ["Y"] = value.Y,
        ["Z"] = value.Z,
    };

    protected void SetValue(string key, Vector4 value) => Config[key] = new JObject
    {
        ["X"] = value.X,
        ["Y"] = value.Y,
        ["Z"] = value.Z,
        ["W"] = value.W,
    };

    protected void SetStringList(string key, IEnumerable<string> values) => Config[key] = new JArray(values);

    protected void SetUIntList(string key, IEnumerable<uint> values) => Config[key] = new JArray(values);

    private static float ReadFloat(JObject value, string name, float fallback)
        => value[name]?.Type is JTokenType.Float or JTokenType.Integer ? value.Value<float>(name) : fallback;

    // ---------------------------------------------------------------------
    // Hooks
    // ---------------------------------------------------------------------

    /// <summary>
    /// Creates and enables a hook from a signature. The hook is owned by this tweak and is
    /// disposed when the tweak is disabled. Returns null when the signature is unavailable.
    /// </summary>
    protected Hook<T>? AddHook<T>(string signature, T detour)
        where T : Delegate
    {
        if (!Context.SigScanner.TryScanText(signature, out var address) || address == nint.Zero)
        {
            Context.PluginLog.Warning($"{Id}: the signature '{signature}' was not found in this game version.");
            return null;
        }

        return AddHook(address, detour);
    }

    /// <summary>Creates and enables a hook at one address, owned by this tweak.</summary>
    protected Hook<T>? AddHook<T>(nint address, T detour)
        where T : Delegate
    {
        if (address == nint.Zero)
            return null;

        var hook = Context.GameInteropProvider.HookFromAddress(address, detour);
        Track(hook);
        hook.Enable();
        return hook;
    }

    // ---------------------------------------------------------------------
    // Game events
    // ---------------------------------------------------------------------

    protected void OnFramework(Action callback) => Track(Context.SubscribeFrameworkUpdate(callback));

    protected void OnCondition(Action<ConditionFlag, bool> callback) => Track(Context.SubscribeConditionChange(callback));

    protected void OnTerritory(Action<uint> callback) => Track(Context.SubscribeTerritoryChanged(callback));

    protected void OnAddon(AddonEvent eventType, string addonName, Action<AddonEvent, AddonArgs> callback)
        => Track(Context.SubscribeAddonEvent(eventType, addonName, callback));

    protected void OnAddon(AddonEvent eventType, IEnumerable<string> addonNames, Action<AddonEvent, AddonArgs> callback)
    {
        ArgumentNullException.ThrowIfNull(addonNames);
        foreach (var name in addonNames)
            OnAddon(eventType, name, callback);
    }

    protected void OnChatMessage(Action<IHandleableChatMessage> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        IChatGui.OnHandleableChatMessageDelegate handler = message => callback(message);
        Context.ChatGui.ChatMessage += handler;
        OnCleanup(() => Context.ChatGui.ChatMessage -= handler);
    }

    // ---------------------------------------------------------------------
    // Native helpers
    // ---------------------------------------------------------------------

    protected static unsafe AtkUnitBase* GetAddon(string name, int index = 1)
        => (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name, index).Address;

    protected static unsafe AtkUnitBase* GetAddon(string name)
        => GetAddon(name, 1);

    protected void Notify(string message) => Context.ChatGui.Print($"[{Plugin.DisplayName}] {message}");

    protected void NotifyError(string message) => Context.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");
}
