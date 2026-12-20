using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.ReActionEx;

/// <summary>Shared configuration helpers for the ported ReActionEX options.</summary>
internal abstract class ReActionExTweak : TweakDefinition
{
    protected ReActionExTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, config)
    {
        ArgumentNullException.ThrowIfNull(core);
        Core = core;
    }

    protected ReActionExCore Core { get; }

    protected bool GetBool(string key, bool fallback = false)
        => Config[key]?.Type == JTokenType.Boolean ? Config.Value<bool>(key) : fallback;

    protected int GetInt(string key, int fallback = 0)
        => Config[key]?.Type == JTokenType.Integer ? Config.Value<int>(key) : fallback;

    protected uint GetUInt(string key, uint fallback = 0)
        => Config[key]?.Type == JTokenType.Integer ? Config.Value<uint>(key) : fallback;

    protected float GetFloat(string key, float fallback = 0f)
        => Config[key]?.Type == JTokenType.Float || Config[key]?.Type == JTokenType.Integer
            ? Config.Value<float>(key)
            : fallback;

    protected void SetValue(string key, bool value) => Config[key] = value;

    protected void SetValue(string key, int value) => Config[key] = value;

    protected void SetValue(string key, uint value) => Config[key] = value;

    protected void SetValue(string key, float value) => Config[key] = value;

    /// <summary>Resolves a signature and creates an owned byte patch for it.</summary>
    protected ReActionExAsmPatch CreatePatch(string name, string signature, byte[] bytes, int offset = 0)
    {
        if (!Context.SigScanner.TryScanText(signature, out var address) || address == nint.Zero)
            throw new InvalidOperationException($"ReActionEX: the {name} signature was not found in this game version.");

        return new ReActionExAsmPatch(name, address + offset, bytes, Context.PluginLog);
    }
}
