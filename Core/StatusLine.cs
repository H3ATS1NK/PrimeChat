// Pure. 0.2.1 review fix: a note set while the window is not drawn (title screen, logout) is still seen.
using System.Threading;

namespace PrimeChat.Core;

public enum StatusKind : byte { Info, Warning, Error }

/// <summary>
/// The chat window's one status line. A note's time on screen (5 s for info, 10 s for a warning, 15 s for an error)
/// starts when the window first draws it, not when it is set, so a note set while the window is hidden (at the title
/// screen, at logout) waits for the next draw instead of running out unseen. A newer note replaces an older one.
/// Set from any thread; read from the draw thread.
/// </summary>
public sealed class StatusLine
{
    private const long NotShown = long.MinValue;

    private sealed record Entry(string Text, StatusKind Kind, long ShownAt);

    private Entry? entry;

    /// <summary>Shows text (replacing the current note); "" or null clears the line.</summary>
    public void Set(string? text, StatusKind kind) =>
        Volatile.Write(ref entry, string.IsNullOrEmpty(text) ? null : new Entry(text, kind, NotShown));

    /// <summary>How long a note of this kind stays once drawn (ms).</summary>
    public static long Life(StatusKind kind) => kind == StatusKind.Info ? 5000 : kind == StatusKind.Warning ? 10000 : 15000;

    /// <summary>The note to draw now (empty when none or expired). The first call for a note starts its time on screen.
    /// nowMs: a millisecond clock (Environment.TickCount64).</summary>
    public (string Text, StatusKind Kind) Current(long nowMs)
    {
        var cur = Volatile.Read(ref entry);
        if (cur == null) return ("", StatusKind.Info);
        if (cur.ShownAt == NotShown)
        {
            var shown = cur with { ShownAt = nowMs };
            // a note set meanwhile on another thread wins; it starts its own time at its first draw
            if (Interlocked.CompareExchange(ref entry, shown, cur) != cur) return Current(nowMs);
            cur = shown;
        }
        if (nowMs - cur.ShownAt > Life(cur.Kind))
        {
            Interlocked.CompareExchange(ref entry, null, cur);
            return ("", StatusKind.Info);
        }
        return (cur.Text, cur.Kind);
    }
}
