using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Shared base for the Bundle of Tweaks ports. It adds the small convenience layer of the
/// upstream tweak system on top of the Vault's <see cref="TweakDefinition"/>: JSON backed
/// settings, signature hooks, and addon/framework/condition/chat subscriptions that are all
/// released when the tweak is disabled.
/// </summary>
internal abstract class BundleTweak : TweakDefinition
{
    protected BundleTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    // ---------------------------------------------------------------------
    // Settings helpers. The keys are the upstream config field names so a
    // one-time import can copy the original values without a mapping table.
    // ---------------------------------------------------------------------

    protected bool GetBool(string key, bool fallback = false)
        => Config[key]?.Type == JTokenType.Boolean ? Config.Value<bool>(key) : fallback;

    protected int GetInt(string key, int fallback = 0)
        => Config[key]?.Type == JTokenType.Integer ? Config.Value<int>(key) : fallback;

    protected string GetString(string key, string fallback = "")
        => Config[key]?.Type == JTokenType.String ? Config.Value<string>(key) ?? fallback : fallback;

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

    protected HashSet<uint> GetUIntSet(string key)
    {
        var result = new HashSet<uint>();
        if (Config[key] is not JArray array)
            return result;

        foreach (var token in array)
        {
            if (token.Type == JTokenType.Integer)
                result.Add(token.Value<uint>());
        }

        return result;
    }

    protected void SetValue(string key, JToken? value) => Config[key] = value ?? JValue.CreateNull();

    protected void SetValue(string key, bool value) => Config[key] = value;

    protected void SetValue(string key, int value) => Config[key] = value;

    protected void SetValue(string key, uint value) => Config[key] = value;

    protected void SetValue(string key, string value) => Config[key] = value;

    protected void SetValue(string key, Vector4 value) => Config[key] = new JObject
    {
        ["X"] = value.X,
        ["Y"] = value.Y,
        ["Z"] = value.Z,
        ["W"] = value.W,
    };

    protected void SetUIntSet(string key, IEnumerable<uint> values) => Config[key] = new JArray(values);

    protected void SetStringList(string key, IEnumerable<string> values) => Config[key] = new JArray(values);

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

    /// <summary>Whether the player is in a condition that prevents inventory or menu actions.</summary>
    protected bool IsPlayerBusy
        => Context.Condition[ConditionFlag.Occupied]
        || Context.Condition[ConditionFlag.Occupied30]
        || Context.Condition[ConditionFlag.Occupied33]
        || Context.Condition[ConditionFlag.Occupied38]
        || Context.Condition[ConditionFlag.Occupied39]
        || Context.Condition[ConditionFlag.OccupiedInEvent]
        || Context.Condition[ConditionFlag.OccupiedInQuestEvent]
        || Context.Condition[ConditionFlag.OccupiedSummoningBell]
        || Context.Condition[ConditionFlag.BetweenAreas]
        || Context.Condition[ConditionFlag.BetweenAreas51]
        || Context.Condition[ConditionFlag.Unconscious];

    protected void Notify(string message) => Context.ChatGui.Print($"[{Plugin.DisplayName}] {message}");
}
