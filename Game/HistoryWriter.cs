// See docs/dev/DESIGN.md §6.9.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Owns the history store and its background loop: startup retention + restore into the ChatStore, a Flush every
/// 2 s, retention every hour, a final Flush on unload. ALL file work runs on that loop, never on the game's main
/// thread: an options change (the store is replaced: the old one is flushed and disposed first, so two writers never
/// share a file) and "delete all history" are only requested from the main thread and carried out by the loop.
/// Local files only.
/// </summary>
internal sealed class HistoryWriter : IDisposable
{
    private static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetentionEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan DisposeLockWait = TimeSpan.FromSeconds(2);

    /// <summary>Held by the loop while it works on files, and by Dispose for the final flush.</summary>
    private readonly object gate = new();
    /// <summary>Append vs. store swap: after a swap no line can land in the old (already flushed) store. Held for O(1) only.</summary>
    private readonly object swapLock = new();
    private readonly Func<HistoryOptions, IHistoryStore> factory;
    private readonly CancellationTokenSource cts = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private volatile IHistoryStore current;
    // Remains visible while the worker opens a store, even if opening it fails.
    private volatile HistoryOptions requested;
    private int deleteRequested;            // Interlocked
    private volatile bool deleting;
    private Task? loop;
    private volatile bool disposed;

    public HistoryWriter(IHistoryStore initial, Func<HistoryOptions, IHistoryStore> factory)
    {
        current = initial;
        requested = initial.Options;
        this.factory = factory;
    }

    public IHistoryStore Current => current;

    private volatile bool restoreDone;
    /// <summary>The startup restore has finished (or failed, or there was nothing to restore).</summary>
    public bool RestoreDone => restoreDone;

    /// <summary>A delete was requested and has not finished yet.</summary>
    public bool DeletePending => Volatile.Read(ref deleteRequested) != 0 || deleting;

    /// <summary>Queue a line (any thread; O(1), no I/O).</summary>
    public void Append(ChatMessage message)
    {
        if (message == null || disposed) return;
        lock (swapLock)
        {
            // Apply stricter privacy choices before the worker can finish replacing the old store.
            var policy = requested;
            if (disposed || !policy.Enabled || policy.ExcludedChannels.Contains(message.Channel)) return;
            current.Append(message);
        }
    }

    /// <summary>Starts the loop. restoreCount messages are put back into the store (oldest first) if &gt; 0.</summary>
    public void Start(ChatStore store, int restoreCount)
    {
        if (loop != null) return;
        var ct = cts.Token;
        loop = Task.Run(() => Loop(store, restoreCount, ct), ct);
    }

    private async Task Loop(ChatStore store, int restoreCount, CancellationToken ct)
    {
        try
        {
            lock (gate)
            {
                ProcessRequests();
                current.ApplyRetention(DateTimeOffset.UtcNow);
            }
            // Restore without the gate: it only reads files and can be cancelled (unload) part-way.
            var src = current;
            if (restoreCount > 0 && src.Options.Enabled)
            {
                var recent = src.ReadRecent(restoreCount, ct);
                ct.ThrowIfCancellationRequested();
                if (recent.Count > 0) store.AddHistory(WithoutLive(store, recent));
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { BridgeLog.Warn(ex, "history startup restore"); }
        finally { restoreDone = true; }

        var lastRetention = DateTimeOffset.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            try { await wake.WaitAsync(FlushEvery, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            try
            {
                lock (gate)
                {
                    ProcessRequests();
                    current.Flush();
                    var now = DateTimeOffset.UtcNow;
                    if (now - lastRetention >= RetentionEvery)
                    {
                        lastRetention = now;
                        current.ApplyRetention(now);
                    }
                }
            }
            catch (Exception ex) { BridgeLog.Warn(ex, "history flush"); }
        }
    }

    // Called under gate. File work must stay outside the lock used by Append.
    private void ReplaceStore(HistoryOptions wanted)
    {
        IHistoryStore fresh;
        try { fresh = factory(wanted); }
        catch (Exception ex) { BridgeLog.Warn(ex, "history options change"); return; }

        IHistoryStore? old = null;
        lock (swapLock)
        {
            if (ReferenceEquals(wanted, requested))
            {
                old = current;
                current = fresh;
            }
        }
        if (old == null)
        {
            // A later click superseded this change. Do not apply stale retention limits.
            try { fresh.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "history discard unused store"); }
            return;
        }
        try { old.Flush(); } catch (Exception ex) { BridgeLog.Warn(ex, "history flush before options change"); }
        try { old.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "history dispose on options change"); }
        try { fresh.ApplyRetention(DateTimeOffset.UtcNow); } catch (Exception ex) { BridgeLog.Warn(ex, "history retention"); }
    }

    /// <summary>Loop thread, under gate: options change (store swap + retention), then a requested delete.</summary>
    private void ProcessRequests()
    {
        var wanted = requested;
        if (!ReferenceEquals(current.Options, wanted) && !SameOptions(current.Options, wanted))
            ReplaceStore(wanted);

        if (Volatile.Read(ref deleteRequested) != 0)
        {
            deleting = true;
            Interlocked.Exchange(ref deleteRequested, 0);
            try { current.DeleteAll(); }
            catch (Exception ex) { BridgeLog.Warn(ex, "history delete all"); }
            finally { deleting = false; }
        }
    }

    /// <summary>
    /// Lines captured live since load may already sit in the history queue (ReadRecent includes queued messages):
    /// those are in the feed already, so they are not restored a second time.
    /// </summary>
    private static IReadOnlyList<ChatMessage> WithoutLive(ChatStore store, IReadOnlyList<ChatMessage> restored)
    {
        var live = new List<ChatMessage>();
        store.CopyAll(live);
        if (live.Count == 0) return restored;
        var seen = new HashSet<(long, ChatChannel, string, string)>();
        foreach (var m in live) seen.Add((m.Time.ToUnixTimeSeconds(), m.Channel, m.SenderDisplay, m.PlainText));
        var keep = new List<ChatMessage>(restored.Count);
        foreach (var m in restored)
            if (!seen.Contains((m.Time.ToUnixTimeSeconds(), m.Channel, m.SenderDisplay, m.PlainText))) keep.Add(m);
        return keep;
    }

    /// <summary>Main thread: remember the wanted options; the loop swaps the store (no file work here, no waiting).</summary>
    public void ApplyOptions(HistoryOptions wanted)
    {
        if (disposed || wanted == null) return;
        lock (swapLock)
        {
            if (SameOptions(requested, wanted)) return;
            requested = wanted;
        }
        Wake();
    }

    /// <summary>Main thread: ask the loop to delete every history file and the queue.</summary>
    public void RequestDeleteAll()
    {
        if (disposed) return;
        Interlocked.Exchange(ref deleteRequested, 1);
        Wake();
    }

    private void Wake()
    {
        try { if (wake.CurrentCount == 0) wake.Release(); }
        catch (SemaphoreFullException) { /* already signalled */ }
        catch (ObjectDisposedException) { /* unloading */ }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { cts.Cancel(); } catch { }
        try { loop?.Wait(TimeSpan.FromSeconds(2)); } catch { /* cancelled or faulted: final flush below */ }
        // Never wait without a limit on unload: if the loop is stuck in file work, skip the final flush.
        if (Monitor.TryEnter(gate, DisposeLockWait))
        {
            try
            {
                try { ProcessRequests(); } catch (Exception ex) { BridgeLog.Warn(ex, "history final requests"); }
                try { current.Flush(); } catch (Exception ex) { BridgeLog.Warn(ex, "history final flush"); }
                try { current.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "history dispose"); }
            }
            finally
            {
                Monitor.Exit(gate);
            }
        }
        else
        {
            BridgeLog.Info("history final flush skipped (background work still running)");
        }
        if (loop == null || loop.IsCompleted)
        {
            try { cts.Dispose(); } catch { }
            try { wake.Dispose(); } catch { }
        }
    }

    internal static bool SameOptions(HistoryOptions a, HistoryOptions b)
    {
        if (!string.Equals(a.Directory, b.Directory, StringComparison.OrdinalIgnoreCase)) return false;
        if (a.Enabled != b.Enabled || a.MaxFileBytes != b.MaxFileBytes || a.MaxTotalBytes != b.MaxTotalBytes || a.RetentionDays != b.RetentionDays) return false;
        if (a.ExcludedChannels.Count != b.ExcludedChannels.Count) return false;
        foreach (var c in a.ExcludedChannels) if (!b.ExcludedChannels.Contains(c)) return false;
        return true;
    }
}
