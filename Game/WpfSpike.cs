// Step 1 of the WPF pop-out (design note primechat-popout-wpf-design.md): a spike, counters only.
// A bare WPF window on its own STA thread, to measure whether WPF runs inside Dalamud's plugin context, whether the
// thread is gone after close and after a plugin reload, and what the game's update interval does while it is open.
// It shows no chat, reads no chat, sends nothing. Nothing here touches Application (there is none), XAML or the pipe.
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace PrimeChat.Game;

internal sealed class WpfSpike : IDisposable
{
    private readonly object gate = new();
    private Thread? thread;
    private Dispatcher? dispatcher;
    private Window? window;
    private bool disposed;
    private long lastUpdateTs;

    public int Opens, Closes, DispatcherErrors, ThreadsStarted, ThreadsEnded, OpenFailures;
    public string LastErrorType { get; private set; } = "";
    public string LoadedFrom { get; private set; } = "not loaded yet";
    public int ThreadId { get; private set; }
    public bool IsOpen { get { lock (gate) return window != null; } }
    public bool ThreadAlive { get { lock (gate) return thread?.IsAlive == true; } }
    public string RenderInfo { get; private set; } = "-";

    // Frame marks: the gap between two framework updates, while the window is open and while it is closed (ms).
    private double openSum, closedSum, openMax, closedMax;
    private long openN, closedN;
    public string FrameMarks =>
        $"closed avg {(closedN > 0 ? closedSum / closedN : 0):0.0} ms max {closedMax:0.0} ({closedN}), open avg {(openN > 0 ? openSum / openN : 0):0.0} ms max {openMax:0.0} ({openN})";

    /// <summary>Called once per framework update (game thread): the gap since the previous update.</summary>
    public void NoteUpdate()
    {
        var now = Stopwatch.GetTimestamp();
        var prev = lastUpdateTs;
        lastUpdateTs = now;
        if (prev == 0) return;
        var ms = (now - prev) * 1000.0 / Stopwatch.Frequency;
        if (ms > 1000) return; // a pause (loading screen), not a frame
        if (IsOpen) { openSum += ms; openN++; if (ms > openMax) openMax = ms; }
        else { closedSum += ms; closedN++; if (ms > closedMax) closedMax = ms; }
    }

    public void Toggle()
    {
        Window? w;
        Dispatcher? d;
        lock (gate)
        {
            if (disposed) return;
            w = window;
            d = dispatcher;
            if (w == null && (thread?.IsAlive != true))
            {
                var t = new Thread(Run) { IsBackground = true, Name = "Prime Chat WPF spike" };
                t.SetApartmentState(ApartmentState.STA);
                thread = t;
                ThreadsStarted++;
                t.Start();
                return;
            }
        }
        // open: close it on its own thread
        try { d?.BeginInvoke(() => { try { w?.Close(); } catch { } }); } catch { }
    }

    private void Run()
    {
        try
        {
            ThreadId = Environment.CurrentManagedThreadId;
            var d = Dispatcher.CurrentDispatcher;
            d.UnhandledException += (_, e) =>
            {
                DispatcherErrors++;
                LastErrorType = e.Exception.GetType().Name;
                BridgeLog.Info("wpf spike: dispatcher error " + LastErrorType);
                e.Handled = true;
                try { window?.Close(); } catch { }
            };
            lock (gate) { dispatcher = d; if (disposed) return; } // unloaded while starting: end here, nothing left running

            var w = new Window
            {
                Title = "Prime Chat WPF spike (nothing is sent from here)",
                Width = 420,
                Height = 220,
                Topmost = true,
                ShowActivated = false,
                Content = new TextBlock
                {
                    Text = "Prime Chat WPF spike.\nThis window only measures; close it with the X or /pchat popout wpf.",
                    Margin = new Thickness(14),
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            w.SourceInitialized += (_, _) =>
            {
                try
                {
                    var src = (HwndSource?)PresentationSource.FromVisual(w);
                    if (src?.CompositionTarget is { } ct) { ct.RenderMode = RenderMode.SoftwareOnly; RenderInfo = "software (HwndTarget)"; }
                }
                catch (Exception ex) { LastErrorType = ex.GetType().Name; RenderInfo = "set failed"; }
            };
            w.Closed += (_, _) =>
            {
                lock (gate) window = null;
                Interlocked.Increment(ref Closes);
                try { d.BeginInvokeShutdown(DispatcherPriority.Normal); } catch { }
            };
            try
            {
                var asm = typeof(Window).Assembly;
                LoadedFrom = AssemblyLoadContext.GetLoadContext(asm)?.Name ?? "?";
            }
            catch { LoadedFrom = "?"; }
            lock (gate) { if (disposed) return; window = w; } // re-checked right before Show
            w.Show();
            Interlocked.Increment(ref Opens);
            BridgeLog.Info("wpf spike: opened");
            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            OpenFailures++;
            LastErrorType = ex.GetType().Name;
            BridgeLog.Info("wpf spike: failed " + LastErrorType);
        }
        finally
        {
            lock (gate) { window = null; dispatcher = null; }
            Interlocked.Increment(ref ThreadsEnded);
            BridgeLog.Info("wpf spike: thread ended");
        }
    }

    public void Dispose()
    {
        Thread? t;
        Dispatcher? d;
        lock (gate) { disposed = true; t = thread; d = dispatcher; }
        try { d?.BeginInvokeShutdown(DispatcherPriority.Normal); } catch { }
        try { if (t != null && t != Thread.CurrentThread && t.IsAlive && !t.Join(3000)) BridgeLog.Info("wpf spike: thread did not end in 3 s"); } catch { }
    }
}
