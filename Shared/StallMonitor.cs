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
using System.Diagnostics.Tracing;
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
    /// <summary>For a gen 2 stall: sizes per generation after the last full blocking GC (LOH and POH included), fragmentation, pinned objects, memory load. Empty otherwise.</summary>
    public readonly string FullGcDetail;

    public StallRecord(DateTime at, double gap, double baseline, double own, double gc, int g0, int g1, int g2, int asm,
                       int lastGen, bool compacted, bool concurrent, double lastPause, long lastIndex, double lastHeap, double managed, string fullGcDetail)
    {
        At = at; GapMs = gap; BaselineMs = baseline; OwnMs = own; GcPauseMs = gc; Gen0 = g0; Gen1 = g1; Gen2 = g2; AssembliesLoaded = asm;
        LastGcGeneration = lastGen; LastGcCompacted = compacted; LastGcConcurrent = concurrent; LastGcPauseMs = lastPause;
        LastGcIndex = lastIndex; LastGcHeapMiB = lastHeap; ManagedMiB = managed; FullGcDetail = fullGcDetail ?? "";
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
            + " pause " + LastGcPauseMs.ToString("0.0", c) + " ms, heap " + LastGcHeapMiB.ToString("0", c) + " MiB; managed now " + ManagedMiB.ToString("0", c) + " MiB" + (FullGcDetail.Length > 0 ? "; " + FullGcDetail : "");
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
    private readonly GcEventLog gcLog = new();

    // ---- allocation share, per-minute process sample, full blocking pauses per hour (numbers only, diag) ----
    private long ownAllocBytes, ownAllocAtMinute;
    private readonly long createdTs = Stopwatch.GetTimestamp();
    private long nextMinuteTs, lastFullIndex, lastMinuteTs;
    private long prevAllocated = -1;
    private int prevMin0, prevMin1, prevMin2;
    private readonly MinuteSample[] minutes = new MinuteSample[60];
    private int minuteCount, minuteNext;
    private readonly System.Collections.Generic.List<HourTally> hours = new();

    private struct MinuteSample { public DateTime At; public double ProcessAllocMiBPerS, OwnAllocKiBPerS, HeapMiB; public int Gen0, Gen1, Gen2; }
    private sealed class HourTally { public DateTime Start; public int FullBlocking; public double PauseMs; }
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
        try { lastFullIndex = GC.GetGCMemoryInfo(GCKind.FullBlocking).Index; } catch (Exception) { } // collections from before this monitor existed are not ours to tally
    }

    public static long Stamp() => Stopwatch.GetTimestamp();

    /// <summary>Adds the time since <paramref name="startTs"/> (from <see cref="Stamp"/>) to the plugin's own time of this frame.</summary>
    public void NoteOwn(long startTs) => ownTicks += Stopwatch.GetTimestamp() - startTs;

    /// <summary>Bytes allocated on this thread so far; pass to <see cref="NoteOwnAlloc"/> after your own update or draw work (same thread).</summary>
    public static long AllocStamp() => GC.GetAllocatedBytesForCurrentThread();

    /// <summary>Adds the bytes this thread allocated since <paramref name="startBytes"/> to the plugin's own allocation total.</summary>
    public void NoteOwnAlloc(long startBytes)
    {
        var d = GC.GetAllocatedBytesForCurrentThread() - startBytes;
        if (d > 0) ownAllocBytes += d;
    }

    /// <summary>Call first thing in every Framework.Update, on the game thread.</summary>
    public void Tick()
    {
        gcLog.SetGameThread();
        gcLog.Drain(log);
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
        if (prev != 0 && g2 > lastG2) NoteFullBlocking();
        if (now >= nextMinuteTs) MinuteTick(now);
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
        var rec = new StallRecord(DateTime.Now, gapMs, baseline, ownMs, gcPause.TotalMilliseconds, g0, g1, g2, asm, gen, compacted, concurrent, lastPause, index, heap, managed, gen == 2 && !concurrent ? FullGcText() : "");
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

    // The runtime does not say WHY a collection ran (no reason in GCMemoryInfo); what it does say is how big each
    // generation was, how fragmented, how much was pinned and how loaded the machine's memory was. Never forces a GC.
    private static string FullGcText()
    {
        try
        {
            var f = GC.GetGCMemoryInfo(GCKind.FullBlocking);
            if (f.Index == 0) return "";
            var c = CultureInfo.InvariantCulture;
            var g = f.GenerationInfo;
            string Mi(long b) => (b / 1048576.0).ToString("0", c);
            return "last full blocking GC #" + f.Index + " (MiB before->after): " + Gen(g, 0, "gen0") + ", " + Gen(g, 1, "gen1") + ", " + Gen(g, 2, "gen2") + ", " + Gen(g, 3, "LOH") + ", " + Gen(g, 4, "POH")
                + "; fragmented " + Mi(f.FragmentedBytes) + " MiB, pinned objects " + f.PinnedObjectsCount + ", promoted " + Mi(f.PromotedBytes) + " MiB, committed " + Mi(f.TotalCommittedBytes)
                + " MiB; memory load " + Mi(f.MemoryLoadBytes) + " of " + Mi(f.TotalAvailableMemoryBytes) + " MiB (high-load line " + Mi(f.HighMemoryLoadThresholdBytes) + ")";
        }
        catch (Exception) { return ""; }
    }

    private static string Gen(ReadOnlySpan<GCGenerationInfo> g, int i, string n)
    {
        var c = CultureInfo.InvariantCulture;
        return n + " " + (i < g.Length ? (g[i].SizeBeforeBytes / 1048576.0).ToString("0", c) + "->" + (g[i].SizeAfterBytes / 1048576.0).ToString("0", c) : "n/a");
    }

    // A gen 2 count went up: if it was a full BLOCKING collection (background ones do not stop the game), tally it for the hour.
    private void NoteFullBlocking()
    {
        try
        {
            var f = GC.GetGCMemoryInfo(GCKind.FullBlocking);
            if (f.Index == 0 || f.Index == lastFullIndex) return;
            lastFullIndex = f.Index;
            var p = f.PauseDurations;
            double ms = 0;
            for (var i = 0; i < p.Length; i++) ms += p[i].TotalMilliseconds;
            var now = DateTime.Now;
            var start = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
            lock (ringLock)
            {
                if (hours.Count == 0 || hours[^1].Start != start)
                {
                    hours.Add(new HourTally { Start = start });
                    if (hours.Count > 24) hours.RemoveAt(0);
                }
                var h = hours[^1];
                h.FullBlocking++;
                h.PauseMs += ms;
            }
        }
        catch (Exception) { }
    }

    // Once a minute: the process' allocation rate, collections, heap, and the plugin's own allocation rate (allocates a little, rarely).
    private void MinuteTick(long now)
    {
        nextMinuteTs = now + 60L * Stopwatch.Frequency;
        // a long gap (loading screen) makes this sample cover more than a minute: divide by the real time, not by 60
        var secs = lastMinuteTs == 0 ? 60.0 : Math.Max(1.0, (now - lastMinuteTs) / (double)Stopwatch.Frequency);
        lastMinuteTs = now;
        try
        {
            var allocated = GC.GetTotalAllocatedBytes(false);
            var g0 = GC.CollectionCount(0); var g1 = GC.CollectionCount(1); var g2 = GC.CollectionCount(2);
            var own = ownAllocBytes;
            if (prevAllocated >= 0)
            {
                var s = new MinuteSample
                {
                    At = DateTime.Now,
                    ProcessAllocMiBPerS = (allocated - prevAllocated) / 1048576.0 / secs,
                    OwnAllocKiBPerS = (own - ownAllocAtMinute) / 1024.0 / secs,
                    HeapMiB = GC.GetTotalMemory(false) / 1048576.0,
                    Gen0 = g0 - prevMin0, Gen1 = g1 - prevMin1, Gen2 = g2 - prevMin2,
                };
                lock (ringLock)
                {
                    minutes[minuteNext] = s;
                    minuteNext = (minuteNext + 1) % minutes.Length;
                    if (minuteCount < minutes.Length) minuteCount++;
                }
            }
            prevAllocated = allocated; ownAllocAtMinute = own;
            prevMin0 = g0; prevMin1 = g1; prevMin2 = g2;
        }
        catch (Exception) { }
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
        DescribeAllocation(sb);
        gcLog.Describe(sb, Math.Max(1.0 / 60, (Stopwatch.GetTimestamp() - createdTs) / (double)Stopwatch.Frequency / 60.0));
    }

    private void DescribeAllocation(StringBuilder sb)
    {
        var c = CultureInfo.InvariantCulture;
        var secs = Math.Max(1, (Stopwatch.GetTimestamp() - createdTs) / (double)Stopwatch.Frequency);
        sb.Append("own allocation on the game thread (inside own update and draw): ").Append((ownAllocBytes / 1024.0 / secs).ToString("0", c)).Append(" KiB/s over ")
          .Append((secs / 60).ToString("0", c)).AppendLine(" min");
        lock (ringLock)
        {
            sb.AppendLine("per minute, newest first (process allocation MiB/s, own KiB/s, collections gen0/1/2, managed heap MiB):");
            for (var i = 0; i < Math.Min(minuteCount, 15); i++)
            {
                var m = minutes[(minuteNext - 1 - i + minutes.Length * 2) % minutes.Length];
                sb.Append("  ").Append(m.At.ToString("HH:mm", c)).Append(' ').Append(m.ProcessAllocMiBPerS.ToString("0.0", c)).Append(" MiB/s, own ").Append(m.OwnAllocKiBPerS.ToString("0", c))
                  .Append(" KiB/s, GCs ").Append(m.Gen0).Append('/').Append(m.Gen1).Append('/').Append(m.Gen2).Append(", heap ").Append(m.HeapMiB.ToString("0", c)).AppendLine(" MiB");
            }
            sb.AppendLine("full blocking collections per hour (count, total pause ms), newest first:");
            for (var i = hours.Count - 1; i >= 0 && i >= hours.Count - 6; i--)
                sb.Append("  ").Append(hours[i].Start.ToString("MM-dd HH:00", c)).Append(' ').Append(hours[i].FullBlocking).Append(", ").AppendLine(hours[i].PauseMs.ToString("0", c));
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { gcLog.Dispose(); } catch (Exception) { } // first: a listener left alive in an unloaded plugin would leak
        try { AppDomain.CurrentDomain.AssemblyLoad -= loadHandler; } catch (Exception) { }
    }
}

/// <summary>
/// Why and how the runtime collected: an in-process EventListener on the runtime's own event source
/// ("Microsoft-Windows-DotNETRuntime"), GC keyword (0x1) at Informational level only (never Verbose, no other keyword).
/// GCStart carries Count, Depth (generation), Reason and Type; the pause is measured from the suspension start to the end of
/// the restart (the stop-the-world time). The handler allocates nothing of its own and builds no strings (the runtime
/// allocates the event arguments); text is made when the diag is written or a line is logged from the game thread.
/// Reads only this process' own runtime events: nothing about other plugins' code, names or state.
/// </summary>
internal sealed class GcEventLog : IDisposable
{
    public const int KeepLast = 50;
    private const int Depths = 3, Reasons = 16, Types = 4;

    public struct Entry
    {
        public DateTime At;
        public uint Count, Depth, Reason, Type;
        public long OsThread;
        public bool OnGameThread, PauseKnown, Logged;
        public double PauseMs;
    }

    private readonly object gate = new();
    private readonly Listener listener;
    private readonly int[,,] tally = new int[Depths, Reasons, Types];
    private readonly double[,,] pauseTally = new double[Depths, Reasons, Types];
    private readonly Entry[] ring = new Entry[KeepLast];
    private int ringCount, ringNext, curEntry = -1;
    private long suspendTicks;
    private int curDepth = -1, curReason, curType;
    private long gameThreadOs;
    private long eventsSeen;
    private volatile bool disposed;
    private int pendingLog;

    /// <summary>All runtime events received (any id), for the cost line.</summary>
    public long EventsSeen => Interlocked.Read(ref eventsSeen);
    public bool Available { get; }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    public GcEventLog()
    {
        try
        {
            listener = new Listener(this);
            Available = true;
        }
        catch (Exception) { listener = null!; Available = false; }
    }

    /// <summary>Call from the game thread (first tick): events from this OS thread are marked as the game thread's.</summary>
    public void SetGameThread()
    {
        if (Volatile.Read(ref gameThreadOs) != 0) return;
        try { Interlocked.Exchange(ref gameThreadOs, GetCurrentThreadId()); } catch (Exception) { }
    }

    private void OnRuntimeEvent(EventWrittenEventArgs e)
    {
        if (disposed) return;
        Interlocked.Increment(ref eventsSeen);
        try
        {
            switch (e.EventId)
            {
                case 9: // GCSuspendEEBegin
                    Volatile.Write(ref suspendTicks, e.TimeStamp.Ticks);
                    break;
                case 1: // GCStart: Count, Depth, Reason, Type
                {
                    var p = e.Payload;
                    if (p == null || p.Count < 4) break;
                    var count = Convert.ToUInt32(p[0]); var depth = Convert.ToUInt32(p[1]);
                    var reason = Convert.ToUInt32(p[2]); var type = Convert.ToUInt32(p[3]);
                    var d = (int)Math.Min(depth, Depths - 1u); var r = (int)Math.Min(reason, Reasons - 1u); var t = (int)Math.Min(type, Types - 1u);
                    lock (gate)
                    {
                        tally[d, r, t]++;
                        curDepth = d; curReason = r; curType = t; curEntry = -1;
                        if (depth >= 2)
                        {
                            ring[ringNext] = new Entry
                            {
                                At = e.TimeStamp.ToLocalTime(), Count = count, Depth = depth, Reason = reason, Type = type,
                                OsThread = e.OSThreadId, OnGameThread = e.OSThreadId == Volatile.Read(ref gameThreadOs),
                            };
                            curEntry = ringNext;
                            ringNext = (ringNext + 1) % KeepLast;
                            if (ringCount < KeepLast) ringCount++;
                        }
                    }
                    break;
                }
                case 3: // GCRestartEEEnd: the world runs again
                {
                    var start = Volatile.Read(ref suspendTicks);
                    if (start == 0) break;
                    var ms = (e.TimeStamp.Ticks - start) / (double)TimeSpan.TicksPerMillisecond;
                    Volatile.Write(ref suspendTicks, 0); // used once: a later restart without its own suspend cannot pair with this one
                    lock (gate)
                    {
                        if (curDepth >= 0) pauseTally[curDepth, curReason, curType] += ms;
                        if (curEntry >= 0)
                        {
                            ring[curEntry].PauseMs = ms;
                            ring[curEntry].PauseKnown = true;
                            if (ring[curEntry].Type != 1) Interlocked.Increment(ref pendingLog); // blocking: log it from the game thread
                        }
                        curDepth = -1; curEntry = -1;
                    }
                    break;
                }
            }
        }
        catch (Exception) { }
    }

    /// <summary>Game thread: logs each finished blocking gen 2 collection once (formatting happens here, not in the handler).</summary>
    public void Drain(Action<string>? log)
    {
        if (log == null || Volatile.Read(ref pendingLog) == 0) return;
        string[] lines;
        lock (gate)
        {
            var list = new System.Collections.Generic.List<string>();
            for (var i = 0; i < ringCount; i++)
            {
                ref var en = ref ring[(ringNext - 1 - i + KeepLast * 2) % KeepLast];
                if (en.Logged || !en.PauseKnown || en.Type == 1) continue;
                en.Logged = true;
                list.Add("gc event: " + Describe(in en));
                if (list.Count >= 5) break;
            }
            lines = list.ToArray();
            // more than 5 waiting: leave the flag set so the next frame logs the rest
            var more = false;
            for (var i = 0; i < ringCount; i++) { ref var e2 = ref ring[(ringNext - 1 - i + KeepLast * 2) % KeepLast]; if (!e2.Logged && e2.PauseKnown && e2.Type != 1) { more = true; break; } }
            if (!more) Interlocked.Exchange(ref pendingLog, 0);
        }
        foreach (var l in lines) { try { log(l); } catch (Exception) { } }
    }

    public static string TypeName(uint t) => t switch { 0 => "blocking", 1 => "background", 2 => "blocking during a background GC", _ => "type " + t };

    // GCReason in the runtime's own numbering
    public static string ReasonName(uint r) => r switch
    {
        0 => "allocation, small object heap", 1 => "induced (GC.Collect)", 2 => "low memory", 3 => "empty", 4 => "allocation, large object heap",
        5 => "out of space, small heap", 6 => "out of space, large heap", 7 => "induced, not forced", 8 => "internal", 9 => "induced, low memory",
        10 => "induced, compacting", 11 => "low memory (host)", 12 => "memory pressure, full GC", 13 => "low memory (host), blocking", _ => "reason " + r,
    };

    public static string Describe(in Entry en)
    {
        var c = CultureInfo.InvariantCulture;
        return "gen " + en.Depth + " #" + en.Count + " " + TypeName(en.Type) + ", reason: " + ReasonName(en.Reason)
            + ", pause " + (en.PauseKnown ? en.PauseMs.ToString("0.0", c) + (en.Type == 1 ? " ms (first suspension only; a background GC stops the game briefly more than once)" : " ms") : "?") + ", started on OS thread " + en.OsThread + (en.OnGameThread ? " (the game thread: the allocation that triggered it ran there, with workstation GC)" : " (not the game thread; with server GC the collecting thread is not the allocating one)");
    }

    /// <summary>The tally by generation, reason and type, and the last gen 2 collections (newest first).</summary>
    public void Describe(StringBuilder sb, double minutesRunning)
    {
        var c = CultureInfo.InvariantCulture;
        sb.Append("gc events (runtime GC keyword, Informational level): ").Append(Available ? "listening" : "NOT available in this runtime")
          .Append(", events received ").Append(EventsSeen.ToString(c)).Append(" (").Append((EventsSeen / Math.Max(1.0, minutesRunning)).ToString("0", c)).AppendLine(" per minute)");
        lock (gate)
        {
            for (var d = 0; d < Depths; d++)
                for (var r = 0; r < Reasons; r++)
                    for (var t = 0; t < Types; t++)
                        if (tally[d, r, t] > 0)
                            sb.Append("  gen ").Append(d == 2 ? "2" : d.ToString(c)).Append(' ').Append(TypeName((uint)t)).Append(", ").Append(ReasonName((uint)r)).Append(": ")
                              .Append(tally[d, r, t].ToString(c)).Append(", pause total ").Append(pauseTally[d, r, t].ToString("0", c)).AppendLine(" ms");
            sb.AppendLine("last gen 2 collections, newest first:");
            for (var i = 0; i < ringCount; i++)
            {
                var en = ring[(ringNext - 1 - i + KeepLast * 2) % KeepLast];
                sb.Append("  ").Append(en.At.ToString("HH:mm:ss.fff", c)).Append(' ').AppendLine(Describe(in en));
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { listener?.Dispose(); } catch (Exception) { }
    }

    private sealed class Listener : EventListener
    {
        private readonly GcEventLog owner;
        private System.Collections.Generic.List<EventSource>? early = new();
        private readonly object earlyGate = new();

        public Listener(GcEventLog owner)
        {
            this.owner = owner;
            System.Collections.Generic.List<EventSource>? pending;
            lock (earlyGate) { pending = early; early = null; }
            // sources created before this constructor body ran (the base constructor announces the existing ones)
            if (pending != null) foreach (var s in pending) Enable(s);
        }

        private void Enable(EventSource s)
        {
            if (s.Name == "Microsoft-Windows-DotNETRuntime")
                EnableEvents(s, EventLevel.Informational, (EventKeywords)0x1); // GC keyword only, never Verbose
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            lock (earlyGate)
            {
                if (early != null) { early.Add(eventSource); return; }
            }
            Enable(eventSource);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData.EventSource.Name == "Microsoft-Windows-DotNETRuntime") owner.OnRuntimeEvent(eventData);
        }
    }
}
