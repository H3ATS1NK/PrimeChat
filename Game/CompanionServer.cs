// The plugin end of the companion window link. See docs/dev/DESIGN.md §10.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// A named pipe only this Windows user can open (network logons denied), one companion at a time. Off unless
/// ChatSettings.CompanionEnabled. All pipe I/O runs on background tasks with bounded queues; the framework thread only
/// copies snapshots in, and takes at most one send request per tick, which goes through OutgoingBuilder.Prepare and
/// IChatHost.Send like the in-game input (rate limit included). Nothing is kept for later; nothing is sent that the
/// player did not type in the companion and confirm with Enter there. Never throws to the caller.
/// </summary>
internal sealed class CompanionServer : IDisposable
{
    private const int OutboundCapacity = 2048;  // frames or live messages waiting for the writer
    private const int InboundCapacity = 16;     // requests from the companion waiting for the framework thread
    private const long HelloTimeoutMs = 5000;
    private const long RefreshEveryMs = 1000;
    private const long RestoreWaitMs = 10_000; // the backlog waits this long at most for the history restore

    private readonly object gate = new();
    private CancellationTokenSource? cts;
    private Task? loop;
    private volatile Connection? current;
    private readonly ConcurrentQueue<(Connection Conn, CompanionClientMessage Msg, long At)> inbound = new();
    private int inboundCount;
    private long nextRefreshAt;
    private byte[]? lastState, lastTabs, lastColours;
    private Connection? fed; // the connection lastState/lastTabs/lastColours were sent to (framework thread)

    // diag (plain counters and states; never chat text)
    internal int Connections;
    internal int SendsOk;
    internal int SendsRefused;
    internal int Dropped;
    internal string LastEvent { get; private set; } = "";
    internal long LastEventAt { get; private set; }
    internal bool Running => cts != null;
    internal bool Connected => current is { Ready: true };
    internal string ClientApp => current?.App ?? "";
    internal int SkippedLines => current?.Skipped ?? 0;

    private void Note(string what)
    {
        LastEvent = what;
        LastEventAt = Environment.TickCount64;
    }

    // ------------------------------------------------------------------ framework thread

    /// <summary>Framework tick: start/stop with the setting, answer requests, feed a fresh connection, refresh state.</summary>
    public void Tick(ChatHost host)
    {
        if (disposed) return;
        var want = ReleaseGates.CompanionLink && (host.Settings.CompanionEnabled || host.PopoutWantsLink); // release build: never
        if (want && cts == null) Start();
        else if (!want && cts != null) Stop("turned off in the settings", waitForLoop: false);

        var c = current;
        if (c == null || !c.Ready) { DropInbound(); return; }

        var now = Environment.TickCount64;
        if (!ReferenceEquals(fed, c))
        {
            // a new connection: state, tabs and colours go out first, whatever was sent to an earlier one
            fed = c;
            lastState = lastTabs = lastColours = null;
            nextRefreshAt = 0;
        }

        // requests first, so an answer to a send never waits behind a backlog queued in the same tick.
        // At most one send per tick; anything else waiting is answered, never kept.
        var handledSend = false;
        while (inbound.TryDequeue(out var item))
        {
            Interlocked.Decrement(ref inboundCount);
            if (!ReferenceEquals(item.Conn, c)) continue; // from a connection that has gone: nobody to answer
            var req = item.Msg;
            if (req.Kind == CompanionClientKind.Ping) { c.Enqueue(new Outbound(CompanionProtocol.Pong(), null, false)); continue; }
            if (req.Kind != CompanionClientKind.Send) continue;
            if (handledSend)
            {
                SendsRefused++;
                c.Enqueue(new Outbound(CompanionProtocol.Sent(req.SendId, false, "One line at a time: not sent. Press Enter again."), null, false));
                continue;
            }
            handledSend = true;
            HandleSend(host, c, req, item.At, now);
        }

        // after a plugin reload the history restore runs in the background: wait for it (at most RestoreWaitMs) so the
        // restored lines are part of the backlog; live lines follow only after the backlog
        if (!c.BacklogSent && (host.HistoryRestored || now - c.ReadyAt >= RestoreWaitMs))
        {
            // everything up to now in one snapshot, then live lines from OnCaptured (same thread: nothing in between).
            // Only the newest MaxBacklogLines: the companion keeps no more than that.
            var all = new List<ChatMessage>();
            host.Store.CopyAll(all);
            if (all.Count > CompanionProtocol.MaxBacklogLines) all.RemoveRange(0, all.Count - CompanionProtocol.MaxBacklogLines); // Id order: the newest are the tail; sort only those
            all.Sort((a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : a.Id.CompareTo(b.Id));
            var from = Math.Max(0, all.Count - CompanionProtocol.MaxBacklogLines);
            Refresh(host, c);
            for (var i = from; i < all.Count; i += CompanionProtocol.MaxBacklogChunk)
                c.Enqueue(new Outbound(null, all.GetRange(i, Math.Min(CompanionProtocol.MaxBacklogChunk, all.Count - i)), true));
            c.BacklogSent = true;
            Note("connected: sent " + (all.Count - from) + " lines");
        }
        if (now >= nextRefreshAt)
        {
            nextRefreshAt = now + RefreshEveryMs;
            Refresh(host, c);
        }
    }

    private void HandleSend(ChatHost host, Connection c, CompanionClientMessage req, long receivedAt, long now)
    {
        var verdict = CompanionInput.Prepare(req, host.IsLoggedIn, receivedAt, now, host.KnownWorld, host.LocalWorldName);
        if (!verdict.Ok || verdict.Line == null) { Reply(c, req.SendId, false, verdict.Message); return; }
        var id = req.SendId;
        // the companion's only way to send: the same call the input bar makes. The answer waits until the game took the
        // line or it was dropped (logout), so the companion never says "sent" for a line the game did not get.
        var result = host.Send(verdict.Line, (sent, why) => Reply(c, id, sent, sent ? "" : why));
        if (!result.Ok) Reply(c, id, false, result.Message);
    }

    private void Reply(Connection c, int sendId, bool ok, string text)
    {
        if (ok) SendsOk++; else SendsRefused++;
        c.Enqueue(new Outbound(CompanionProtocol.Sent(sendId, ok, text), null, false));
    }

    private static readonly ChatChannel[] AllChannels = (ChatChannel[])Enum.GetValues(typeof(ChatChannel));
    private readonly List<(ChatChannel, uint)> colourScratch = new(AllChannels.Length);

    /// <summary>State, tabs and colours: sent again only when they changed.</summary>
    private void Refresh(ChatHost host, Connection c)
    {
        var state = CompanionProtocol.State(host.IsLoggedIn, host.LocalPlayerName, host.LocalWorldName, host.HistoryFolder);
        if (!Same(state, lastState)) { lastState = state; c.Enqueue(new Outbound(state, null, false)); }

        var s = host.Settings;
        var tabs = CompanionProtocol.Tabs(host.Store.TabsSnapshot(), s.Spam, s.LootKeywords);
        if (!Same(tabs, lastTabs)) { lastTabs = tabs; c.Enqueue(new Outbound(tabs, null, false)); }

        colourScratch.Clear();
        foreach (var ch in AllChannels)
        {
            var v = host.ChannelColour(ch);
            colourScratch.Add((ch, Rgba(v.X, v.Y, v.Z, v.W)));
        }
        var colours = CompanionProtocol.Colours(colourScratch);
        if (!Same(colours, lastColours)) { lastColours = colours; c.Enqueue(new Outbound(colours, null, false)); }
    }

    private static uint Rgba(float r, float g, float b, float a)
    {
        static uint B(float f) => (uint)Math.Clamp((int)MathF.Round(f * 255f), 0, 255);
        return (B(r) << 24) | (B(g) << 16) | (B(b) << 8) | B(a);
    }

    private static bool Same(byte[] a, byte[]? b) => b != null && a.AsSpan().SequenceEqual(b);

    /// <summary>Capture (framework thread): a new line for the companion, once its backlog went out.</summary>
    public void OnCaptured(ChatMessage msg)
    {
        var c = current;
        if (c is { Ready: true, BacklogSent: true }) c.Enqueue(new Outbound(null, new List<ChatMessage>(1) { msg }, false));
    }

    private void DropInbound()
    {
        while (inbound.TryDequeue(out _)) Interlocked.Decrement(ref inboundCount);
    }

    // ------------------------------------------------------------------ start / stop

    private void Start()
    {
        if (!ReleaseGates.CompanionLink) return; // release build: the pipe is never opened
        lock (gate)
        {
            if (cts != null || disposed) return;
            cts = new CancellationTokenSource();
            var token = cts.Token;
            loop = Task.Run(() => AcceptLoop(token));
            Note("waiting for the companion");
        }
    }

    private volatile bool disposed;

    /// <summary>waitForLoop: only on unload (a short bounded wait); a switch-off in game never waits on the framework thread.</summary>
    private void Stop(string why, bool waitForLoop)
    {
        CancellationTokenSource? old;
        Task? oldLoop;
        lock (gate)
        {
            old = cts;
            oldLoop = loop;
            cts = null;
            loop = null;
        }
        if (old == null) return;
        try { old.Cancel(); } catch { }
        try { current?.Abort(); } catch { }
        // the loop ends by itself once cancelled; on unload wait for it briefly so the pipe name is free for the next load
        if (waitForLoop)
        {
            try { oldLoop?.Wait(300); } catch { }
            try { old.Dispose(); } catch { }
        }
        else if (oldLoop != null)
        {
            _ = oldLoop.ContinueWith(_ => { try { old.Dispose(); } catch { } }, TaskScheduler.Default);
        }
        else
        {
            try { old.Dispose(); } catch { }
        }
        current = null;
        fed = null;
        DropInbound();
        Note("stopped: " + why);
    }

    public void Dispose()
    {
        disposed = true; // a Tick running at the same moment can no longer start a new server
        Stop("plugin unloading", waitForLoop: true);
    }

    // ------------------------------------------------------------------ background

    internal static string PipeName()
    {
        using var id = WindowsIdentity.GetCurrent();
        return CompanionProtocol.PipeName(id.User?.Value ?? "unknown");
    }

    private static NamedPipeServerStream CreatePipe()
    {
        using var id = WindowsIdentity.GetCurrent();
        var me = id.User ?? throw new InvalidOperationException("no user SID");
        var sec = new PipeSecurity();
        sec.SetOwner(me);
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        sec.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        // a pipe is reachable over the network by default: refuse every network logon
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(CompanionProtocol.PipeName(me.Value), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 64 * 1024, 64 * 1024, sec);
    }

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try { pipe = CreatePipe(); }
            catch (Exception ex)
            {
                // e.g. another PrimeChat (a second game client) already has the pipe
                Note("could not open the link (" + ex.GetType().Name + "); retrying");
                try { await Task.Delay(5000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                continue;
            }
            Connection? c = null;
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                c = new Connection(pipe);
                await RunConnection(c, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Note("link closed (" + ex.GetType().Name + ")"); }
            finally
            {
                if (ReferenceEquals(current, c)) current = null;
                c?.Abort();
                try { pipe.Dispose(); } catch { }
            }
        }
    }

    private async Task RunConnection(Connection c, CancellationToken outer)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(outer, c.Token);
        var ct = linked.Token;

        // 1) hello first, within a few seconds, with our protocol version
        byte[]? first;
        using (var helloCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            helloCts.CancelAfter(TimeSpan.FromMilliseconds(HelloTimeoutMs));
            try { first = await CompanionFraming.ReadAsync(c.Pipe, helloCts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!outer.IsCancellationRequested) { Note("companion did not say hello"); return; }
        }
        if (first == null) return;
        if (!CompanionProtocol.TryParseClient(first, out var hello, out var err) || hello!.Kind != CompanionClientKind.Hello)
        {
            await c.WriteDirect(CompanionProtocol.Refuse("Expected hello first."), ct).ConfigureAwait(false);
            Note("refused: no hello (" + err + ")");
            return;
        }
        if (hello.Version != CompanionProtocol.Version)
        {
            await c.WriteDirect(CompanionProtocol.Refuse("Prime Chat speaks version " + CompanionProtocol.Version
                + "; this companion speaks " + hello.Version + ". Update the one that is older."), ct).ConfigureAwait(false);
            Note("refused: protocol version " + hello.Version);
            return;
        }
        var ver = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "?";
        await c.WriteDirect(CompanionProtocol.Welcome(ver), ct).ConfigureAwait(false);
        c.App = hello.App;
        Connections++;
        current = c;
        c.ReadyAt = Environment.TickCount64;
        c.Ready = true; // the framework thread sends the backlog once the history restore is done

        // 2) writer and reader until either side stops
        var writer = Task.Run(() => c.WriteLoop(ct), ct);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var payload = await CompanionFraming.ReadAsync(c.Pipe, ct).ConfigureAwait(false);
                if (payload == null) { Note("companion closed"); break; }
                if (!CompanionProtocol.TryParseClient(payload, out var msg, out var why) || msg!.Kind == CompanionClientKind.Hello)
                {
                    Note("dropped the companion: bad message (" + (msg == null ? why : "second hello") + ")");
                    c.Enqueue(new Outbound(CompanionProtocol.Refuse("Bad message: " + (msg == null ? why : "second hello")), null, false));
                    await Task.Delay(100, CancellationToken.None).ConfigureAwait(false); // let the refusal out
                    break;
                }
                if (Interlocked.Increment(ref inboundCount) > InboundCapacity)
                {
                    Interlocked.Decrement(ref inboundCount);
                    Dropped++;
                    if (msg.Kind == CompanionClientKind.Send)
                        c.Enqueue(new Outbound(CompanionProtocol.Sent(msg.SendId, false, "The game is busy: not sent."), null, false));
                    continue;
                }
                inbound.Enqueue((c, msg, Environment.TickCount64));
            }
        }
        catch (InvalidDataException ex) { Note("dropped the companion: " + ex.Message); }
        catch (IOException) { Note("companion closed"); }
        finally
        {
            c.Abort();
            try { await writer.ConfigureAwait(false); } catch { }
            c.DisposeStop();
        }
    }

    // ------------------------------------------------------------------ one connection

    /// <summary>A ready frame, or messages the writer encodes off the framework thread.</summary>
    private readonly record struct Outbound(byte[]? Frame, List<ChatMessage>? Messages, bool Backlog);

    private sealed class Connection
    {
        private readonly CancellationTokenSource stop = new();
        private int stopDisposed;
        private readonly Channel<Outbound> outbound = Channel.CreateBounded<Outbound>(new BoundedChannelOptions(OutboundCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait, // TryWrite fails when full; we then drop the connection
        });

        public Connection(NamedPipeServerStream pipe) => Pipe = pipe;

        public NamedPipeServerStream Pipe { get; }
        public CancellationToken Token => stop.Token;
        public volatile bool Ready;
        public bool BacklogSent; // framework thread only
        public long ReadyAt;
        public int Skipped; // Interlocked: lines the writer could not encode
        public string App = "";

        /// <summary>Never blocks: a companion that cannot keep up is disconnected (it reconnects and gets a fresh backlog).</summary>
        public void Enqueue(Outbound o)
        {
            if (!outbound.Writer.TryWrite(o)) Abort();
        }

        public async Task WriteDirect(byte[] frame, CancellationToken ct)
        {
            await Pipe.WriteAsync(frame, ct).ConfigureAwait(false);
            await Pipe.FlushAsync(ct).ConfigureAwait(false);
        }

        public async Task WriteLoop(CancellationToken ct)
        {
            var live = new List<ChatMessage>();
            try
            {
                while (await outbound.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (outbound.Reader.TryRead(out var o))
                    {
                        if (o.Frame != null) await Pipe.WriteAsync(o.Frame, ct).ConfigureAwait(false);
                        if (o.Messages == null) continue;
                        if (o.Backlog) { await WriteMessages(o.Messages, true, ct).ConfigureAwait(false); continue; }
                        // live lines: batch what is waiting (keeps order: frames in between are written first)
                        live.Clear();
                        live.AddRange(o.Messages);
                        while (live.Count < CompanionProtocol.MaxBacklogChunk && outbound.Reader.TryPeek(out var next)
                               && next.Frame == null && next.Messages != null && !next.Backlog && outbound.Reader.TryRead(out next))
                            live.AddRange(next.Messages!);
                        await WriteMessages(live, false, ct).ConfigureAwait(false);
                    }
                    await Pipe.FlushAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (Exception) { } // anything else ends this connection only; the next one starts clean
            finally { Abort(); }
        }

        /// <summary>Lines as byte-limited frames; a line that will not encode is skipped and counted, never fatal.</summary>
        private async Task WriteMessages(List<ChatMessage> messages, bool backlog, CancellationToken ct)
        {
            var frames = CompanionProtocol.MessageFrames(messages, backlog, out var skipped);
            if (skipped > 0) Interlocked.Add(ref Skipped, skipped);
            foreach (var f in frames) await Pipe.WriteAsync(f, ct).ConfigureAwait(false);
        }

        public void Abort()
        {
            Ready = false;
            outbound.Writer.TryComplete();
            try { stop.Cancel(); } catch (ObjectDisposedException) { }
            try { Pipe.Dispose(); } catch { }
        }

        public void DisposeStop()
        {
            if (Interlocked.Exchange(ref stopDisposed, 1) == 0)
                try { stop.Dispose(); } catch { }
        }
    }

    // ------------------------------------------------------------------ open the app

    /// <summary>
    /// Where the companion said it lives: it writes its own full path to %LOCALAPPDATA%\PrimeChat.Companion\location.txt
    /// each time it starts. Only a file named PrimeChat.Companion.exe that exists counts. Null when unknown.
    /// </summary>
    internal static string? FindApp()
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrimeChat.Companion", "location.txt");
            if (!File.Exists(file) || new FileInfo(file).Length > 1024) return null;
            var path = File.ReadAllText(file).Trim();
            if (!Path.IsPathFullyQualified(path)) return null;
            if (!string.Equals(Path.GetFileName(path), "PrimeChat.Companion.exe", StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(path) ? path : null;
        }
        catch { return null; }
    }

    /// <summary>Starts the companion (it closes itself when this game process ends). False when it is not found.</summary>
    internal bool OpenApp()
    {
        var path = FindApp();
        if (path == null) return false;
        // ShellExecute can take tens of ms (more with antivirus): never on the game thread. The result is only noted.
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo(path)
                {
                    UseShellExecute = true, // a separate process with nothing inherited from the game
                    Arguments = "--game-pid " + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    WorkingDirectory = Path.GetDirectoryName(path) ?? "",
                };
                using var _ = Process.Start(psi);
                Note("opened the companion app");
            }
            catch (Exception ex) { Note("could not open the companion app (" + ex.GetType().Name + ")"); }
        });
        return true;
    }
}
