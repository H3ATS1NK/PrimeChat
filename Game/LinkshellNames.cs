using System;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Caches real Linkshell (1-8) and Cross-World Linkshell (1-8) names from the game's InfoProxy structs.
/// Updated periodically on the framework thread; reads return pre-cached strings with zero per-frame allocations.
/// </summary>
internal sealed unsafe class LinkshellNames
{
    private const long RefreshMs = 5000;

    private readonly string[] ls = new string[8];
    private readonly string[] cwls = new string[8];
    private long lastRefreshAt = long.MinValue / 2;

    public LinkshellNames()
    {
        Clear();
    }

    public void Clear()
    {
        Array.Fill(ls, "");
        Array.Fill(cwls, "");
    }

    public void Update(bool loggedIn, long nowMs)
    {
        if (!loggedIn) { Clear(); return; }
        if (nowMs - lastRefreshAt < RefreshMs) return;
        lastRefreshAt = nowMs;
        try
        {
            var proxy = InfoProxyLinkshell.Instance();
            if (proxy != null)
            {
                var entries = proxy->LinkShells;
                for (var i = 0; i < 8; i++)
                {
                    var name = "";
                    if (i < entries.Length && entries[i].Id != 0)
                    {
                        var ptr = proxy->GetLinkshellName(entries[i].Id);
                        if (ptr.Value != null)
                            name = (Marshal.PtrToStringUTF8((IntPtr)ptr.Value) ?? "").Trim();
                    }
                    ls[i] = name;
                }
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "linkshell names"); }

        try
        {
            var cwProxy = InfoProxyCrossWorldLinkshell.Instance();
            if (cwProxy != null)
            {
                var entries = cwProxy->CrossWorldLinkshells;
                for (var i = 0; i < 8; i++)
                {
                    var name = "";
                    if (i < entries.Length)
                    {
                        var s = cwProxy->GetCrossworldLinkshellName((uint)i);
                        if (s != null) name = s->ToString().Trim();
                    }
                    cwls[i] = name;
                }
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "cwls names"); }
    }

    /// <summary>Returns the character's Linkshell/CWLS name for the given send channel, or null if none.</summary>
    public string? For(SendChannel c)
    {
        if (c is >= SendChannel.Ls1 and <= SendChannel.Ls8)
        {
            var n = ls[c - SendChannel.Ls1];
            return n.Length > 0 ? n : null;
        }
        if (c is >= SendChannel.Cwls1 and <= SendChannel.Cwls8)
        {
            var n = cwls[c - SendChannel.Cwls1];
            return n.Length > 0 ? n : null;
        }
        return null;
    }
}
