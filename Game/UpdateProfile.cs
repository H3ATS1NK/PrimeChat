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
        on = Ms(Stopwatch.GetTimestamp() - loadedTs) < WatchMs;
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
        if (total <= WorstMs) return;
        WorstMs = total;
        WorstAtS = Ms(frameTs - loadedTs) / 1000.0;
        WorstGcMs = (GC.GetTotalPauseDuration() - gcAtFrame).TotalMilliseconds;
        WorstFrame = frame;
        for (var i = 0; i < parts.Length; i++) worstParts[i] = Ms(parts[i]);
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
          .Append(WorstFrame.ToString(c)).Append("), GC pause in it ").Append(WorstGcMs.ToString("0.0", c)).Append(" ms, frames over 50 ms: ")
          .AppendLine(SlowFrames.ToString(c));
        sb.Append("parts:");
        for (var i = 0; i < Names.Length; i++)
            sb.Append(i == 0 ? " " : ", ").Append(Names[i]).Append(' ').Append(worstParts[i].ToString("0.0", c));
        sb.AppendLine();
    }
}
