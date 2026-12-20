using AzusSecretVault.Core;
using Dalamud;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Retries a market board search when the game answers with "Please wait and try again".</summary>
internal sealed unsafe class RefreshMarketPrices : SimpleTweak
{
    private const string WaitMessageSignature =
        "48 8B 01 FF 50 30 48 8B C8 BA CE 07 00 00 E8";

    private static readonly byte[] WaitMessageOriginal = [0xBA, 0xCE, 0x07, 0x00, 0x00];
    private static readonly byte[] WaitMessageShortened = [0xBA, 0xB9, 0x1A, 0x00, 0x00];

    // Offset of the BA instruction inside WaitMessageSignature.
    private const int WaitMessageInstructionOffset = 9;

    private Hook<InfoProxyItemSearch.Delegates.ProcessRequestResult>? _hook;
    private readonly List<nint> _waitMessageAddresses = [];
    private readonly List<byte[]> _waitMessageOriginalBytes = [];
    private int _failCount;
    private int _maxFailCount;
    private long _retryAt;
    private bool _retryPending;

    public RefreshMarketPrices(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "RefreshMarketPrices";

    public override string Name => "Refresh Market Prices";

    public override string Description =>
        "Retries to get prices upon receiving the 'Please wait and try your search again' message.";

    protected override void OnEnable()
    {
        ApplyWaitMessageShortcut();

        _hook = AddHook<InfoProxyItemSearch.Delegates.ProcessRequestResult>(
            InfoProxyItemSearch.Addresses.ProcessRequestResult.Value,
            HandlePricesDetour);

        OnFramework(OnFrameworkUpdate);
    }

    protected override void OnDisable()
    {
        _retryPending = false;
        RestoreWaitMessage();
    }

    private void ApplyWaitMessageShortcut()
    {
        _waitMessageAddresses.Clear();
        _waitMessageOriginalBytes.Clear();

        if (!TryFindWaitMessageSites(out var sites))
        {
            Context.PluginLog.Warning(
                "Refresh Market Prices: the market wait message was not found; only the retry hook is active.");
            return;
        }

        foreach (var address in sites)
        {
            if (!SafeMemory.ReadBytes(address, WaitMessageOriginal.Length, out var original))
            {
                Context.PluginLog.Warning(
                    $"Refresh Market Prices: the market wait message at 0x{address:X} could not be read.");
                continue;
            }

            if (!original.SequenceEqual(WaitMessageOriginal))
            {
                Context.PluginLog.Warning(
                    $"Refresh Market Prices: unexpected bytes at the market wait message (0x{address:X}).");
                continue;
            }

            if (!SafeMemory.WriteBytes(address, WaitMessageShortened))
            {
                Context.PluginLog.Warning(
                    $"Refresh Market Prices: the market wait message at 0x{address:X} could not be shortened.");
                continue;
            }

            _waitMessageAddresses.Add(address);
            _waitMessageOriginalBytes.Add(original);
        }
    }

    private void RestoreWaitMessage()
    {
        for (var i = 0; i < _waitMessageAddresses.Count; i++)
        {
            if (!SafeMemory.WriteBytes(_waitMessageAddresses[i], _waitMessageOriginalBytes[i]))
            {
                Context.PluginLog.Warning(
                    $"Refresh Market Prices: the market wait message at 0x{_waitMessageAddresses[i]:X} could not be restored.");
            }
        }

        _waitMessageAddresses.Clear();
        _waitMessageOriginalBytes.Clear();
    }

    /// <summary>
    /// Finds every BA CE 07 00 00 site in the text section. The pattern is matched by
    /// hand because the current game has two branches that both set the wait message,
    /// while the signature API only returns the first match.
    /// </summary>
    private bool TryFindWaitMessageSites(out List<nint> addresses)
    {
        addresses = [];

        var size = Context.SigScanner.TextSectionSize;
        var baseAddress = Context.SigScanner.TextSectionBase;
        if (size <= 0 || baseAddress == nint.Zero)
            return false;

        var needle = Convert.FromHexString(
            WaitMessageSignature.Replace(" ", string.Empty, StringComparison.Ordinal));
        var buffer = new byte[size];
        try
        {
            Marshal.Copy(baseAddress, buffer, 0, size);
        }
#pragma warning disable CA1031 // A scan failure must only disable this optional patch.
        catch (Exception ex)
        {
            Context.PluginLog.Warning(ex, "Refresh Market Prices: the text section could not be read.");
            return false;
        }
#pragma warning restore CA1031

        for (var i = 0; i <= buffer.Length - needle.Length; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (buffer[i + j] == needle[j])
                    continue;

                match = false;
                break;
            }

            if (match)
                addresses.Add(baseAddress + i + WaitMessageInstructionOffset);
        }

        return addresses.Count > 0;
    }

    private void HandlePricesDetour(InfoProxyItemSearch* infoProxy, byte resultCount, int errorCode)
    {
        _retryPending = false;
        _hook!.Original(infoProxy, resultCount, errorCode);

        _maxFailCount = Math.Max(++_failCount, _maxFailCount);
        _retryAt = Environment.TickCount64 + (long)((2f + (0.5f * _maxFailCount - 1f)) * 1000f);
        _retryPending = true;
    }

    private void OnFrameworkUpdate()
    {
        if (!_retryPending || Environment.TickCount64 < _retryAt)
            return;

        _retryPending = false;
        var addon = (AddonItemSearchResult*)GetAddon("ItemSearchResult");
        if (addon is null || !IsThrottled(addon))
            return;

        SendRefresh();
    }

    private static void SendRefresh()
    {
        var agent = AgentItemSearch.Instance();
        if (agent is null)
            return;

        var values = stackalloc AtkValue[2];
        values[0].Type = AtkValueType.Int;
        values[0].Int = 0;
        values[1].Type = AtkValueType.Int;
        values[1].Int = 0;

        var eventObject = stackalloc AtkValue[1];
        ((AgentInterface*)agent)->ReceiveEvent(eventObject, values, 2, 2);
    }

    private static bool IsThrottled(AddonItemSearchResult* addon)
        => addon is not null
           && addon->ErrorMessage is not null
           && addon->ErrorMessage->AtkResNode.IsVisible()
           && addon->HitsMessage is not null
           && !addon->HitsMessage->AtkResNode.IsVisible();
}
