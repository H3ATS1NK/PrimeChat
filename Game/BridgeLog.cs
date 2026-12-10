// See docs/dev/DESIGN.md §6.
using System;
using System.Collections.Generic;

namespace PrimeChat.Game;

/// <summary>
/// Rate-limited plugin log (same "where" at most once per 10 s). Hard rule: callers pass a fixed place name only,
/// never chat text or player names (docs/dev/DESIGN.md §2).
/// </summary>
internal static class BridgeLog
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, long> Last = new();
    private const long QuietMs = 10_000;
    private static (string Where, string Type, long At) lastError = ("", "", 0);

    /// <summary>The newest warning: place, exception type name and time (TickCount64). Set before the rate limit. For diag.txt.</summary>
    public static (string Where, string Type, long At) LastError { get { lock (Gate) return lastError; } }

    public static void Warn(Exception ex, string where)
    {
        try
        {
            lock (Gate) lastError = (where ?? "", ex?.GetType().Name ?? "", Environment.TickCount64);
            if (!Allowed(where ?? "")) return;
            Svc.Log.Warning(ex, "PrimeChat: " + where);
        }
        catch { /* logging must never throw */ }
    }

    public static void Info(string where)
    {
        try
        {
            if (!Allowed(where)) return;
            Svc.Log.Information("PrimeChat: " + where);
        }
        catch { }
    }

    /// <summary>Developer detail (Dalamud log at Debug level, hidden from players by default).</summary>
    public static void Debug(string where)
    {
        try
        {
            if (!Allowed(where)) return;
            Svc.Log.Debug("PrimeChat: " + where);
        }
        catch { }
    }

    private static bool Allowed(string where)
    {
        var now = Environment.TickCount64;
        lock (Gate)
        {
            if (Last.TryGetValue(where, out var t) && now - t < QuietMs) return false;
            if (Last.Count > 256) Last.Clear();
            Last[where] = now;
            return true;
        }
    }
}
