using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using PrimeChat.Core;

namespace PrimeChat.Desktop;

internal enum LinkState { Waiting, Connected, Refused }

/// <summary>
/// The companion end of the link: connects to the plugin's pipe (only a server owned by this Windows user:
/// PipeOptions.CurrentUserOnly), says hello, then reads validated messages into a bounded queue that the window drains
/// on a timer. Reconnects by itself (plugin reload, game restart). Never sends anything the window did not hand it.
/// </summary>
internal sealed class PopoutLink : IDisposable
{
    private const int InboundCapacity = 4096;
    private const int OutboundCapacity = 16;

    private readonly CancellationTokenSource stop = new();
    private readonly Channel<CompanionServerMessage> inbound = Channel.CreateBounded<CompanionServerMessage>(
        new BoundedChannelOptions(InboundCapacity) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
    private volatile Channel<byte[]>? outbound;
    private readonly Task loop;

    public PopoutLink() => loop = Task.Run(() => Loop(stop.Token));

    public volatile LinkState State = LinkState.Waiting;
    public volatile string StateText = "Waiting for the game...";

    public bool TryRead(out CompanionServerMessage? msg)
    {
        if (inbound.Reader.TryRead(out var m)) { msg = m; return true; }
        msg = null;
        return false;
    }

    /// <summary>Hands one frame to the writer. False when not connected or the queue is full (nothing is kept).</summary>
    public bool TrySend(byte[] frame)
    {
        var o = outbound;
        return State == LinkState.Connected && o != null && o.Writer.TryWrite(frame);
    }

    private static string PipeName()
    {
        using var id = WindowsIdentity.GetCurrent();
        return CompanionProtocol.PipeName(id.User?.Value ?? "unknown");
    }

    private async Task Loop(CancellationToken ct)
    {
        var name = PipeName();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.ConnectAsync(2000, ct).ConfigureAwait(false); }
                catch (TimeoutException)
                {
                    SetState(LinkState.Waiting, "Waiting for the game... (in Prime Chat's settings: Companion window on)");
                    continue;
                }
                await Run(pipe, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception)
            {
                if (State != LinkState.Refused) SetState(LinkState.Waiting, "Waiting for the game...");
            }
            outbound = null;
            try { await Task.Delay(State == LinkState.Refused ? 10_000 : 1500, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task Run(NamedPipeClientStream pipe, CancellationToken ct)
    {
        await pipe.WriteAsync(CompanionProtocol.Hello("PrimeChat.Popout " + typeof(PopoutLink).Assembly.GetName().Version), ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);

        var first = await CompanionFraming.ReadAsync(pipe, ct).ConfigureAwait(false);
        if (first == null) throw new IOException("closed");
        if (!CompanionProtocol.TryParseServer(first, out var hello, out _)) throw new IOException("bad welcome");
        if (hello!.Kind == CompanionServerKind.Refuse)
        {
            SetState(LinkState.Refused, "Prime Chat refused the connection: " + hello.Why);
            return;
        }
        if (hello.Kind != CompanionServerKind.Welcome || hello.Version != CompanionProtocol.Version)
        {
            SetState(LinkState.Refused, "This companion does not match your Prime Chat version. Update the older one.");
            return;
        }

        // the welcome goes into the same queue as the messages: the window clears its lines exactly here, so nothing from
        // the old connection can land after the clear and nothing from the new one before it (before the writer starts,
        // so giving up here leaves nothing running)
        if (!inbound.Writer.TryWrite(hello)) throw new IOException("window not keeping up");

        var o = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(OutboundCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var writer = Task.Run(async () =>
        {
            try
            {
                while (await o.Reader.WaitToReadAsync(connCts.Token).ConfigureAwait(false))
                    while (o.Reader.TryRead(out var f))
                    {
                        await pipe.WriteAsync(f, connCts.Token).ConfigureAwait(false);
                        await pipe.FlushAsync(connCts.Token).ConfigureAwait(false);
                    }
            }
            catch (Exception) { connCts.Cancel(); }
        });
        outbound = o;
        SetState(LinkState.Connected, "Connected to Prime Chat " + hello.PluginVersion);
        try
        {
            while (!connCts.IsCancellationRequested)
            {
                var payload = await CompanionFraming.ReadAsync(pipe, connCts.Token).ConfigureAwait(false);
                if (payload == null) break;
                if (!CompanionProtocol.TryParseServer(payload, out var msg, out _)) break; // unexpected: start over
                if (msg!.Kind == CompanionServerKind.Refuse)
                {
                    SetState(LinkState.Refused, "Prime Chat closed the connection: " + msg.Why);
                    break;
                }
                // a window that cannot keep up: reconnect, which brings a fresh backlog
                if (!inbound.Writer.TryWrite(msg)) break;
            }
        }
        finally
        {
            outbound = null;
            o.Writer.TryComplete();
            connCts.Cancel();
            try { await writer.ConfigureAwait(false); } catch { }
            if (State == LinkState.Connected) SetState(LinkState.Waiting, "Waiting for the game...");
        }
    }

    private void SetState(LinkState s, string text)
    {
        StateText = text;
        State = s;
    }

    public void Dispose()
    {
        try { stop.Cancel(); } catch { }
        try { loop.Wait(500); } catch { }
    }
}
