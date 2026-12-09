// StallMonitor: tells apart "my own code was slow" from "the whole game thread stopped" (a blocking garbage collection,
// a loader lock during an assembly load, something outside the plugin). Self-contained: base class library only,
// internal types in namespace PrimeShared, so several plugins can compile the file in without clashing.
//
// It reads only the runtime's own counters (GC pause time and collection counts, the last GC's description, the managed
// heap size, an assembly-load counter) and one Stopwatch. It never looks at other plugins' code, names or state.
//
// Use: create once, call Tick() first thing in every Framework.Update, and NoteOwn(Stamp()) around your own update and draw
// work. Cost per tick when nothing is wrong: one Stopwatch read, one GC pause read, three collection counts, no allocation.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Text;
using System.Threading;

namespace PrimeShared;

/// <summary>One recorded stall (a gap between two framework updates over the threshold and well over the usual gap).</summary>
internal readonly struct StallRecord
{
    public readonly DateTime At;
    public readonly double GapMs, OwnMs, GcPauseMs;
    /// <summary>The usual gap just before this one (a slow frame rate is not a stall).</summary>
    public readonly double BaselineMs;
    public readonly int Gen0, Gen1, Gen2, AssembliesLoaded;
    public readonly int LastGcGeneration;
    public readonly bool LastGcCompacted, LastGcConcurrent;
    public readonly double LastGcPauseMs;
    public readonly long LastGcIndex;
    public readonly double LastGcHeapMiB, ManagedMiB;

    public StallRecord(DateTime at, double gap, double baseline, double own, double gc, int g0, int g1, int g2, int asm,
                       int lastGen, bool compacted, bool concurrent, double lastPause, long lastIndex, double lastHeap, double managed)
    {
        At = at; GapMs = gap; BaselineMs = baseline; OwnMs = own; GcPauseMs = gc; Gen0 = g0; Gen1 = g1; Gen2 = g2; AssembliesLoaded = asm;
        LastGcGeneration = lastGen; LastGcCompacted = compacted; LastGcConcurrent = concurrent; LastGcPauseMs = lastPause;
        LastGcIndex = lastIndex; LastGcHeapMiB = lastHeap; ManagedMiB = managed;
    }

    /// <summary>The plugin's own update and draw, minus any GC pause inside them, account for at least half of the gap (checked after MostlyGc).</summary>
    public bool MostlyOwn => OwnMs - Math.Min(OwnMs, GcPauseMs) >= GapMs * 0.5;

    /// <summary>The GC paused the game for most of the gap.</summary>
    public bool MostlyGc => GcPauseMs >= GapMs * 0.5;

    public string Describe()
    {
        var c = CultureInfo.InvariantCulture;
        return "gap " + GapMs.ToString("0.0", c) + " ms (usual " + BaselineMs.ToString("0.0", c) + " ms; " + (MostlyGc ? "mostly GC pause" : MostlyOwn ? "mostly own code" : "outside own code, GC pause not the main part")
            + "): own " + OwnMs.ToString("0.0", c) + " ms, GC pause in process inside " + GcPauseMs.ToString("0.0", c)
            + " ms, collections inside gen0/1/2 " + Gen0 + "/" + Gen1 + "/" + Gen2 + ", assemblies loaded in process inside " + AssembliesLoaded
            + "; last GC #" + LastGcIndex + " gen " + LastGcGeneration + (LastGcCompacted ? " compacted" : "") + (LastGcConcurrent ? " concurrent" : " blocking")
            + " pause " + LastGcPauseMs.ToString("0.0", c) + " ms, heap " + LastGcHeapMiB.ToString("0", c) + " MiB; managed now " + ManagedMiB.ToString("0", c) + " MiB";
    }
}

internal sealed class StallMonitor : IDisposable
{
    public const int KeepLast = 20;
    /// <summary>A gap is a stall only when it is this many times the usual gap (and over the threshold).</summary>
    public const double BaselineFactor = 2.0;
    /// <summary>This many similar high gaps in a row (within 25% of each other) become the new usual gap.</summary>
    public const int SettleGaps = 10;
    private int runCount;
    private double runSum;

    private readonly double thresholdMs;
    private readonly long minLogGapTicks;
    private readonly Action<string>? log;

    private long lastTickTs;
    private TimeSpan lastGcPause;
    private int lastG0, lastG1, lastG2;
    private long ownTicks;       // own update + draw time since the previous tick
    private int assembliesLoaded; // incremented by the runtime's AssemblyLoad event (any thread)
    private int lastAssemblies;
    private long nextLogTs;
    private readonly StallRecord[] ring = new StallRecord[KeepLast];
    private int ringCount, ringNext;
    private readonly object ringLock = new();
    private readonly AssemblyLoadEventHandler loadHandler;
    private bool disposed;

    /// <summary>Gaps over the threshold AND well over the usual gap, since creation (all of them, also the ones not logged).</summary>
    public int Stalls { get; private set; }
    /// <summary>Gaps over the threshold that were normal for the current frame rate (not counted as stalls).</summary>
    public int SlowFrameRateGaps { get; private set; }
    /// <summary>The usual gap between updates now (a running average that ignores the outliers), ms.</summary>
    public double BaselineMs { get; private set; }
    /// <summary>Of those, how many were mostly the plugin's own code / mostly a GC pause.</summary>
    public int StallsOwn { get; private set; }
    public int StallsGc { get; private set; }
    public int StallsOutside { get; private set; }
    public double WorstGapMs { get; private set; }
    public long Ticks { get; private set; }

    /// <param name="log">Receives one Information-level line per logged stall (at most one per <paramref name="minLogGapMs"/>).</param>
    public StallMonitor(Action<string>? log, double thresholdMs = 50, int minLogGapMs = 2000)
    {
        this.log = log;
        this.thresholdMs = thresholdMs;
        minLogGapTicks = (long)(minLogGapMs / 1000.0 * Stopwatch.Frequency);
        loadHandler = (_, _) => Interlocked.Increment(ref assembliesLoaded);
        try { AppDomain.CurrentDomain.AssemblyLoad += loadHandler; } catch (Exception) { }
    }

    public static long Stamp() => Stopwatch.GetTimestamp();

    /// <summary>Adds the time since <paramref name="startTs"/> (from <see cref="Stamp"/>) to the plugin's own time of this frame.</summary>
    public void NoteOwn(long startTs) => ownTicks += Stopwatch.GetTimestamp() - startTs;

    /// <summary>Call first thing in every Framework.Update, on the game thread.</summary>
    public void Tick()
    {
        var now = Stopwatch.GetTimestamp();
        var pause = GC.GetTotalPauseDuration();
        var g0 = GC.CollectionCount(0);
        var g1 = GC.CollectionCount(1);
        var g2 = GC.CollectionCount(2);
        var asm = Volatile.Read(ref assembliesLoaded);
        Ticks++;
        var prev = lastTickTs;
        var gapMs = prev == 0 ? 0 : (now - prev) * 1000.0 / Stopwatch.Frequency;
        if (gapMs > 0)
        {
            var baseline = BaselineMs;
            // a stall is a gap well over the usual one: at 17 frames per second every gap is 58 ms and none of them is a stall
            if (baseline > 0 && gapMs > thresholdMs && gapMs > baseline * BaselineFactor) Record(now, gapMs, baseline, pause - lastGcPause, g0 - lastG0, g1 - lastG1, g2 - lastG2, asm - lastAssemblies);
            else if (baseline > 0 && gapMs > thresholdMs) SlowFrameRateGaps++;
            if (baseline == 0) BaselineMs = gapMs;
            else if (gapMs < baseline * BaselineFactor) { BaselineMs = baseline * 0.95 + gapMs * 0.05; runCount = 0; runSum = 0; }
            else
            {
                // a frame rate that dropped and stays down (60 to 17 fps, a loading screen): after SettleGaps similar gaps in a row
                // that is the new usual gap, not a series of stalls
                if (runCount > 0 && Math.Abs(gapMs - runSum / runCount) > 0.25 * (runSum / runCount)) { runCount = 0; runSum = 0; }
                runCount++; runSum += gapMs;
                if (runCount >= SettleGaps) { BaselineMs = runSum / runCount; runCount = 0; runSum = 0; }
            }
        }
        lastTickTs = now;
        lastGcPause = pause;
        lastG0 = g0; lastG1 = g1; lastG2 = g2;
        lastAssemblies = asm;
        ownTicks = 0;
    }

    // Only on a stall: allocation is fine here.
    private void Record(long now, double gapMs, double baseline, TimeSpan gcPause, int g0, int g1, int g2, int asm)
    {
        var ownMs = ownTicks * 1000.0 / Stopwatch.Frequency;
        int gen = 0; bool compacted = false, concurrent = false; double lastPause = 0, heap = 0; long index = 0;
        try
        {
            var info = GC.GetGCMemoryInfo(GCKind.Any);
            gen = info.Generation; compacted = info.Compacted; concurrent = info.Concurrent; index = info.Index;
            heap = info.HeapSizeBytes / 1048576.0;
            var pauses = info.PauseDurations;
            for (var i = 0; i < pauses.Length; i++) lastPause += pauses[i].TotalMilliseconds;
        }
        catch (Exception) { }
        double managed = 0;
        try { managed = GC.GetTotalMemory(false) / 1048576.0; } catch (Exception) { }
        var rec = new StallRecord(DateTime.Now, gapMs, baseline, ownMs, gcPause.TotalMilliseconds, g0, g1, g2, asm, gen, compacted, concurrent, lastPause, index, heap, managed);
        Stalls++;
        if (rec.MostlyGc) StallsGc++; else if (rec.MostlyOwn) StallsOwn++; else StallsOutside++;
        if (gapMs > WorstGapMs) WorstGapMs = gapMs;
        lock (ringLock)
        {
            ring[ringNext] = rec;
            ringNext = (ringNext + 1) % KeepLast;
            if (ringCount < KeepLast) ringCount++;
        }
        if (log != null && now >= nextLogTs)
        {
            nextLogTs = now + minLogGapTicks;
            try { log("stall monitor: " + rec.Describe()); } catch (Exception) { }
        }
    }

    /// <summary>The last stalls, newest first.</summary>
    public StallRecord[] Last()
    {
        lock (ringLock)
        {
            var r = new StallRecord[ringCount];
            for (var i = 0; i < ringCount; i++) r[i] = ring[(ringNext - 1 - i + KeepLast * 2) % KeepLast];
            return r;
        }
    }

    /// <summary>Diag text: the counters and the last stalls (numbers only).</summary>
    public void Describe(StringBuilder sb)
    {
        var c = CultureInfo.InvariantCulture;
        sb.Append("stall monitor (gap between framework updates over ").Append(thresholdMs.ToString("0", c)).Append(" ms): ticks ").Append(Ticks.ToString(c))
          .Append(", gaps over the threshold that matched the frame rate ").Append(SlowFrameRateGaps.ToString(c)).Append(" (usual gap ").Append(BaselineMs.ToString("0.0", c)).Append(" ms), stalls ").Append(Stalls.ToString(c)).Append(" (mostly own code ").Append(StallsOwn.ToString(c)).Append(", mostly GC pause ").Append(StallsGc.ToString(c))
          .Append(", outside ").Append(StallsOutside.ToString(c)).Append("), worst ").Append(WorstGapMs.ToString("0.0", c)).Append(" ms; GC ")
          .Append(GCSettings.IsServerGC ? "server" : "workstation").Append(", latency ").Append(GCSettings.LatencyMode.ToString())
          .Append(", total pause so far ").Append(GC.GetTotalPauseDuration().TotalMilliseconds.ToString("0", c)).AppendLine(" ms");
        foreach (var r in Last()) sb.Append("  ").Append(r.At.ToString("HH:mm:ss.fff", c)).Append(' ').AppendLine(r.Describe());
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { AppDomain.CurrentDomain.AssemblyLoad -= loadHandler; } catch (Exception) { }
    }
}
