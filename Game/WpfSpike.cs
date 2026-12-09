// The WPF pop-out (opt-in: /pchat popout wpf). Named "spike" for its counters, which decide whether it becomes a setting.
// A real Windows window with Prime Chat's chat, on its own STA thread; the game thread never creates or touches it:
// the game thread only starts the thread, posts a close request and hands over the saved place before the thread starts
// and takes it back after it ended. Its data comes through the same local pipe the companion app uses (CompanionServer,
// started for as long as the window is open), so there is one data path and one send path: Enter in its box ->
// CompanionInput.Prepare -> ChatHost.Send on the framework thread. Nothing here sends by itself.
using System;
using System.Diagnostics;
using System.Runtime.Loader;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using PrimeChat.Core;
using PrimeChat.Desktop;

namespace PrimeChat.Game;

internal sealed class WpfSpike : IDisposable
{
    private readonly object gate = new();
    private Thread? thread;
    private Dispatcher? dispatcher;
    private PopoutWindow? window;
    private bool disposed;
    private long lastUpdateTs;
    private volatile PopoutPlace? closedPlace;

    public int Opens, Closes, DispatcherErrors, ThreadsStarted, ThreadsEnded, OpenFailures;
    public string LastErrorType { get; private set; } = "";
    public string LoadedFrom { get; private set; } = "not loaded yet";
    public int ThreadId { get; private set; }
    public int GameThreadId { get; private set; }
    public double ToggleMsSlowest { get; private set; }   // game thread: the most one /pchat popout wpf took here
    public double HooksMsSlowest { get; private set; }    // game thread: the most NoteUpdate took in one tick
    public double BuildMs { get; private set; }           // WPF thread: from thread start until the window was shown
    public bool IsOpen { get { lock (gate) return window != null; } }
    public bool ThreadAlive { get { lock (gate) return thread?.IsAlive == true; } }
    /// <summary>The server keeps the local link open while this is true (window open or opening).</summary>
    public bool WantsLink { get { lock (gate) return !disposed && thread?.IsAlive == true; } }

    // Frame marks: the gap between two framework updates, while the window is open and while it is closed (ms).
    private double openSum, closedSum, openMax, closedMax;
    private long openN, closedN;
    public string FrameMarks =>
        $"closed avg {(closedN > 0 ? closedSum / closedN : 0):0.0} ms max {closedMax:0.0} ({closedN}), open avg {(openN > 0 ? openSum / openN : 0):0.0} ms max {openMax:0.0} ({openN})";

    /// <summary>Called once per framework update (game thread): the gap since the previous update, and the place of a closed window.</summary>
    public void NoteUpdate(Action<PopoutPlace> keepPlace)
    {
        var t0 = Stopwatch.GetTimestamp();
        GameThreadId = Environment.CurrentManagedThreadId;
        var prev = lastUpdateTs;
        lastUpdateTs = t0;
        if (prev != 0)
        {
            var ms = (t0 - prev) * 1000.0 / Stopwatch.Frequency;
            if (ms <= 1000) // a pause (loading screen) is not a frame
            {
                if (IsOpen) { openSum += ms; openN++; if (ms > openMax) openMax = ms; }
                else { closedSum += ms; closedN++; if (ms > closedMax) closedMax = ms; }
            }
        }
        var p = Interlocked.Exchange(ref closedPlace, null);
        if (p != null) { try { keepPlace(p); } catch { } }
        var took = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        if (took > HooksMsSlowest) HooksMsSlowest = took;
    }

    /// <summary>Game thread: open the window (on its own thread), or ask an open one to close.</summary>
    public void Toggle(PopoutPlace place)
    {
        var t0 = Stopwatch.GetTimestamp();
        try { ToggleCore(place); }
        finally
        {
            var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (ms > ToggleMsSlowest) ToggleMsSlowest = ms;
        }
    }

    private void ToggleCore(PopoutPlace place)
    {
        PopoutWindow? w;
        Dispatcher? d;
        lock (gate)
        {
            if (disposed) return;
            w = window;
            d = dispatcher;
            if (w == null && (thread?.IsAlive != true))
            {
                var t = new Thread(() => Run(place)) { IsBackground = true, Name = "Prime Chat pop-out (WPF)" };
                t.SetApartmentState(ApartmentState.STA);
                thread = t;
                ThreadsStarted++;
                t.Start();
                return;
            }
        }
        if (w == null) return; // opening or ending: ignored, run the command again in a moment
        // open (or still opening): close it on its own thread; the request is a flag the window reads
        try { w?.RequestClose(); } catch { }
        try { d?.BeginInvoke(() => { try { w?.Close(); } catch { } }); } catch { }
    }

    private void Run(PopoutPlace place)
    {
        PopoutWindow? built = null;
        var started = Stopwatch.GetTimestamp();
        try
        {
            ThreadId = Environment.CurrentManagedThreadId;
            var d = Dispatcher.CurrentDispatcher;
            d.UnhandledException += (_, e) =>
            {
                Interlocked.Increment(ref DispatcherErrors);
                LastErrorType = e.Exception.GetType().Name;
                BridgeLog.Info("wpf pop-out: dispatcher error " + LastErrorType);
                e.Handled = true;
                try { window?.Close(); } catch { }
            };
            lock (gate) { dispatcher = d; if (disposed) return; } // unloaded while starting: end here, nothing left running
            try { LoadedFrom = AssemblyLoadContext.GetLoadContext(typeof(Window).Assembly)?.Name ?? "?"; } catch { LoadedFrom = "?"; }

            built = new PopoutWindow(place, p => closedPlace = p);
            var w = built;
            w.Closed += (_, _) =>
            {
                lock (gate) window = null;
                Interlocked.Increment(ref Closes);
                try { d.BeginInvokeShutdown(DispatcherPriority.Normal); } catch { }
            };
            lock (gate) { if (disposed) return; window = w; } // re-checked right before Show
            w.Show();
            BuildMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            Interlocked.Increment(ref Opens);
            BridgeLog.Info("wpf pop-out: opened");
            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref OpenFailures);
            LastErrorType = ex.GetType().Name;
            BridgeLog.Info("wpf pop-out: failed " + LastErrorType);
        }
        finally
        {
            try { built?.DisposeLink(); } catch { } // always: also after an early return or a failed open
            lock (gate) { window = null; dispatcher = null; }
            Interlocked.Increment(ref ThreadsEnded);
            BridgeLog.Info("wpf pop-out: thread ended");
        }
    }

    public void Dispose()
    {
        Thread? t;
        Dispatcher? d;
        PopoutWindow? w;
        lock (gate) { disposed = true; t = thread; d = dispatcher; w = window; }
        try { w?.RequestClose(); } catch { }
        // close the window first (its Closed handler ends the dispatcher and Closing stops the link), then make sure it ends
        try { if (w != null) d?.BeginInvoke(() => { try { w.Close(); } catch { } }); } catch { }
        try { d?.BeginInvokeShutdown(DispatcherPriority.Normal); } catch { }
        try { if (t != null && t != Thread.CurrentThread && t.IsAlive && !t.Join(3000)) BridgeLog.Info("wpf pop-out: thread did not end in 3 s"); } catch { }
    }
}
