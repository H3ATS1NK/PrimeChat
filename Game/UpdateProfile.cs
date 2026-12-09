// Diag only: where the framework update spends its time in the first minute after load.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PrimeChat.Game;

/// <summary>
/// Times each part of ChatHost.OnUpdate for the first <see cref="WatchMs"/> after the plugin loads and keeps the
/// slowest frame's breakdown, with the time the .NET garbage collector paused everything during that frame. A few
/// timestamps per frame, nothing after the first minute. Shown in diag.txt [startup]; no chat text.
/// </summary>
internal sealed class UpdateProfile
{
    public const long WatchMs = 60_000;

    public static readonly string[] Names =
    {
        "identity", "send", "native chat", "redirect", "controller", "tell tabs", "save", "history options", "companion", "diag",
    };

    private readonly long loadedTs = Stopwatch.GetTimestamp();
    private readonly long[] parts = new long[Names.Length];
    private bool on;
    private long frameTs, lastTs;
    private TimeSpan gcAtFrame;

    public double WorstMs { get; private set; }
    public double WorstAtS { get; private set; }
    public double WorstGcMs { get; private set; }
    public long WorstFrame { get; private set; }
    public int SlowFrames { get; private set; } // over 50 ms (Dalamud's hitch line for OnUpdate)
    private readonly double[] worstParts = new double[Names.Length];

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    public void Begin()
    {
        on = true; // the whole session now: ten timestamps per frame, nothing allocated unless the frame is slow
        if (!on) return;
        frameTs = lastTs = Stopwatch.GetTimestamp();
        gcAtFrame = GC.GetTotalPauseDuration();
        Array.Clear(parts);
    }

    public void Mark(int part)
    {
        if (!on) return;
        var now = Stopwatch.GetTimestamp();
        parts[part] += now - lastTs;
        lastTs = now;
    }

    public void End(long frame)
    {
        if (!on) return;
        on = false;
        var total = Ms(Stopwatch.GetTimestamp() - frameTs);
        if (total > 50) SlowFrames++;
        TicksSeen++;
        if (total > SlowLineMs) NoteSlow(total, frame);
        if (total > SessionWorstMs)
        {
            SessionWorstMs = total;
            SessionWorstFrame = frame;
            SessionWorstAt = DateTime.Now;
        }
        if (Ms(frameTs - loadedTs) >= WatchMs || total <= WorstMs) return; // the startup record covers the first minute only
        WorstMs = total;
        WorstAtS = Ms(frameTs - loadedTs) / 1000.0;
        WorstGcMs = (GC.GetTotalPauseDuration() - gcAtFrame).TotalMilliseconds;
        WorstFrame = frame;
        for (var i = 0; i < parts.Length; i++) worstParts[i] = Ms(parts[i]);
    }

    // The whole session: every tick over SlowLineMs is kept (the newest RingSize) with the part of OnUpdate it spent
    // its time in and the garbage-collector pause during it. Times and part names only: no chat, no names.
    public const double SlowLineMs = 30;
    private const int RingSize = 8;
    private readonly SlowTick[] ring = new SlowTick[RingSize];
    private int ringNext;
    public long TicksSeen { get; private set; }
    public int SlowTicks { get; private set; }
    public double SessionWorstMs { get; private set; }
    public long SessionWorstFrame { get; private set; }
    public DateTime SessionWorstAt { get; private set; }

    private readonly struct SlowTick
    {
        public SlowTick(DateTime at, long frame, double total, double gc, int part, double partMs)
        { At = at; Frame = frame; Total = total; Gc = gc; Part = part; PartMs = partMs; }
        public readonly DateTime At;
        public readonly long Frame;
        public readonly double Total, Gc, PartMs;
        public readonly int Part;
    }

    private void NoteSlow(double total, long frame)
    {
        var big = 0;
        for (var i = 1; i < parts.Length; i++) if (parts[i] > parts[big]) big = i;
        var gc = (GC.GetTotalPauseDuration() - gcAtFrame).TotalMilliseconds;
        ring[ringNext] = new SlowTick(DateTime.Now, frame, total, gc, big, Ms(parts[big]));
        ringNext = (ringNext + 1) % RingSize;
        SlowTicks++;
    }

    /// <summary>[slow ticks]: the whole-session record, newest first. For diag.txt.</summary>
    public void DescribeSlow(StringBuilder sb)
    {
        var c = CultureInfo.InvariantCulture;
        sb.Append("ticks seen: ").Append(TicksSeen.ToString(c)).Append(", over ").Append(SlowLineMs.ToString("0", c)).Append(" ms: ")
          .Append(SlowTicks.ToString(c)).Append(", over 50 ms: ").Append(SlowFrames.ToString(c)).Append(", slowest this session: ")
          .Append(SessionWorstMs.ToString("0.0", c)).Append(" ms");
        if (SessionWorstMs > 0) sb.Append(" at ").Append(SessionWorstAt.ToString("HH:mm:ss", c)).Append(" (frame ").Append(SessionWorstFrame.ToString(c)).Append(')');
        sb.AppendLine();
        var shown = Math.Min(SlowTicks, RingSize);
        for (var k = 0; k < shown; k++)
        {
            var t = ring[(ringNext - 1 - k + 2 * RingSize) % RingSize];
            sb.Append("  ").Append(t.At.ToString("HH:mm:ss", c)).Append("  ").Append(t.Total.ToString("0.0", c)).Append(" ms, mostly ")
              .Append(Names[t.Part]).Append(' ').Append(t.PartMs.ToString("0.0", c)).Append(" ms, GC pause ").Append(t.Gc.ToString("0.0", c)).AppendLine(" ms");
        }
    }

    // the draw (Dalamud times the whole UiBuilder.Draw): fonts prelude and the windows, slowest each in the first minute
    private readonly double[] drawWorst = new double[2];
    private readonly double[] drawAt = new double[2];

    public static long Stamp() => Stopwatch.GetTimestamp();

    /// <summary>part 0 = fonts, 1 = windows; startTs from <see cref="Stamp"/>.</summary>
    public void Drawn(int part, long startTs)
    {
        var now = Stopwatch.GetTimestamp();
        if (Ms(now - loadedTs) >= WatchMs) return;
        var ms = Ms(now - startTs);
        if (ms <= drawWorst[part]) return;
        drawWorst[part] = ms;
        drawAt[part] = Ms(startTs - loadedTs) / 1000.0;
    }

    public void Describe(StringBuilder sb)
    {
        var c = CultureInfo.InvariantCulture;
        sb.Append("slowest draw: fonts ").Append(drawWorst[0].ToString("0.0", c)).Append(" ms at ").Append(drawAt[0].ToString("0.0", c))
          .Append(" s, windows ").Append(drawWorst[1].ToString("0.0", c)).Append(" ms at ").Append(drawAt[1].ToString("0.0", c)).AppendLine(" s");
        if (WorstMs <= 0) { sb.AppendLine("slowest update: not measured yet"); return; }
        sb.Append("slowest update in the first ").Append((WatchMs / 1000).ToString(c)).Append(" s: ")
          .Append(WorstMs.ToString("0.0", c)).Append(" ms at ").Append(WorstAtS.ToString("0.0", c)).Append(" s (frame ")
          .Append(WorstFrame.ToString(c)).Append("), GC pause in it ").Append(WorstGcMs.ToString("0.0", c)).Append(" ms")
          .AppendLine();
        sb.Append("parts:");
        for (var i = 0; i < Names.Length; i++)
            sb.Append(i == 0 ? " " : ", ").Append(Names[i]).Append(' ').Append(worstParts[i].ToString("0.0", c));
        sb.AppendLine();
    }
}
