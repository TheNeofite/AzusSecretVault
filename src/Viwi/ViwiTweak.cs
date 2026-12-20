using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.Viwi;

/// <summary>Shared base for the ported XA Slave options.</summary>
internal abstract class ViwiTweak : TweakDefinition
{
    protected ViwiTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    protected bool GetBool(string key, bool fallback = false)
        => Config[key]?.Type == JTokenType.Boolean ? Config.Value<bool>(key) : fallback;

    protected int GetInt(string key, int fallback = 0)
        => Config[key]?.Type == JTokenType.Integer ? Config.Value<int>(key) : fallback;

    protected string GetString(string key, string fallback = "")
        => Config[key]?.Type == JTokenType.String ? Config.Value<string>(key) ?? fallback : fallback;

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

    protected void SetValue(string key, bool value) => Config[key] = value;
    protected void SetValue(string key, int value) => Config[key] = value;
    protected void SetValue(string key, string value) => Config[key] = value;

    protected Hook<T>? AddHook<T>(string signature, T detour)
        where T : Delegate
    {
        if (!Context.SigScanner.TryScanText(signature, out var address) || address == nint.Zero)
        {
            Context.PluginLog.Warning($"{Id}: the signature '{signature}' was not found in this game version.");
            return null;
        }

        var hook = Context.GameInteropProvider.HookFromAddress(address, detour);
        Track(hook);
        hook.Enable();
        return hook;
    }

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

    /// <summary>
    /// Resolves a signature to a function address. Some upstream signatures point at the
    /// call instruction instead of the function, so a leading E8 is followed.
    /// </summary>
    protected unsafe nint? ResolveFunction(string signature)
    {
        if (!Context.SigScanner.TryScanText(signature, out var address) || address == nint.Zero)
        {
            Context.PluginLog.Warning($"{Id}: the signature '{signature}' was not found in this game version.");
            return null;
        }

        if (*(byte*)address != 0xE8)
            return address;

        var displacement = *(int*)(address + 1);
        return address + 5 + displacement;
    }

    protected void OnFramework(Action callback) => Track(Context.SubscribeFrameworkUpdate(callback));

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

    protected static unsafe AtkUnitBase* GetAddon(string name, int index = 1)
        => (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name, index).Address;

    protected void Notify(string message) => Context.ChatGui.Print($"[{Plugin.DisplayName}] {message}");
}
