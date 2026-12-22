// Pure (System.IO + System.Text.Json only). See docs/dev/DESIGN.md §4.9.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;

namespace PrimeChat.Core;

public sealed class HistoryOptions
{
    /// <summary>Folder for the .jsonl files: {PluginConfigDirectory}/history. Created on first write. Must be an absolute path, else no I/O happens.</summary>
    public string Directory { get; init; } = "";
    public bool Enabled { get; init; } = true;
    /// <summary>A file rotates when it would exceed this size, and always at the UTC day change.</summary>
    public long MaxFileBytes { get; init; } = 4L * 1024 * 1024;
    /// <summary>Oldest files are deleted while the folder total is above this.</summary>
    public long MaxTotalBytes { get; init; } = 256L * 1024 * 1024;
    /// <summary>Files whose day is older than this many days are deleted. 0 = keep until MaxTotalBytes.</summary>
    public int RetentionDays { get; init; } = 60;
    /// <summary>Channels never written (default: combat 41..49, they are huge and rarely searched).</summary>
    public IReadOnlySet<ChatChannel> ExcludedChannels { get; init; } = new HashSet<ChatChannel>();
}

public readonly record struct HistoryStats(int Files, long TotalBytes, DateTimeOffset? Oldest, DateTimeOffset? Newest, int Pending);

/// <summary>
/// Local chat history. Nothing here touches the network. Thread-safety: Append may be called from any thread
/// (it only enqueues); Flush/ApplyRetention/Enumerate/ReadRecent/DeleteAll are called from ONE background worker
/// at a time (the bridge's HistoryWriter) or from a search task; implementations lock file access internally.
/// </summary>
public interface IHistoryStore : IDisposable
{
    HistoryOptions Options { get; }
    /// <summary>Queue a message for writing (no I/O; O(1)). Ignored when disabled or channel excluded.</summary>
    void Append(ChatMessage message);
    /// <summary>Write all queued messages (rotating files as needed). Returns how many were written. Swallows and reports I/O errors via LastError.</summary>
    int Flush();
    /// <summary>Delete files past RetentionDays, then oldest files while over MaxTotalBytes. Never deletes the file being written.</summary>
    void ApplyRetention(DateTimeOffset nowUtc);
    /// <summary>
    /// The newest maxCount stored messages, returned OLDEST first (to seed the feed at startup). Reads files from their
    /// end (never decodes more than needed). Throws OperationCanceledException when ct is cancelled.
    /// </summary>
    IReadOnlyList<ChatMessage> ReadRecent(int maxCount, CancellationToken ct = default);
    /// <summary>Stored + still-queued messages in [from, to], newest first, streaming file by file. Corrupt lines are skipped.</summary>
    IEnumerable<ChatMessage> Enumerate(DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct);
    HistoryStats GetStats();
    /// <summary>Deletes every history file and the queue (the settings window asks the player first).</summary>
    void DeleteAll();
    /// <summary>Last I/O error message (no chat content in it), or null.</summary>
    string? LastError { get; }
}

/// <summary>
/// JSON-lines implementation. Files: "chat-yyyyMMdd-NNN.jsonl" (UTC day of the message, NNN = 000.. per rotation),
/// UTF-8, one HistoryCodec record per line, append-only, opened with FileShare.Read. A partially written last line
/// (crash) is skipped on read, and the next append starts on a fresh line. The clock is injectable for tests (used for
/// messages without a timestamp and for the stats cache).
///
/// Queue: Append adds to an in-memory queue (capped at MaxPending; the oldest are dropped if Flush keeps failing).
/// Flush removes messages from the queue only after they were written, so Enumerate may briefly see a line twice
/// (queue + file); SearchEngine de-duplicates. ReadRecent reads files only.
/// All public members never throw (Enumerate throws OperationCanceledException on cancellation only).
/// </summary>
public sealed class JsonlHistoryStore : IHistoryStore
{
    /// <summary>Upper bound of the write queue.</summary>
    public const int MaxPending = 50_000;

    private readonly Func<DateTimeOffset> clock;
    private readonly object queueLock = new();
    private readonly object fileLock = new();
    private readonly List<(long Seq, ChatMessage Msg)> queue = new();
    private long nextSeq = 1;
    private long deleteGeneration; // bumped by DeleteAll (under queueLock)
    private volatile string? lastError;
    private volatile bool disposed;
    private readonly bool ioAllowed;

    // Active file (under fileLock)
    private string? currentPath;
    private int currentDay;    // yyyyMMdd
    private int currentIndex;
    private long currentSize;

    // Stats cache (under fileLock)
    private HistoryStats? statsCache;
    private DateTimeOffset statsAt;

    public JsonlHistoryStore(HistoryOptions options, Func<DateTimeOffset>? clock = null)
    {
        Options = options ?? new HistoryOptions();
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        var dir = Options.Directory;
        ioAllowed = !string.IsNullOrWhiteSpace(dir) && SafeIsRooted(dir);
        if (!ioAllowed) lastError = "History folder is not set.";
    }

    private static bool SafeIsRooted(string dir)
    {
        try { return Path.IsPathFullyQualified(dir); }
        catch (Exception) { return false; }
    }

    public HistoryOptions Options { get; }
    public string? LastError => lastError;

    public void Append(ChatMessage message)
    {
        if (message == null || disposed || !Options.Enabled || !ioAllowed) return;
        // Old configurations can have an empty exclusion list. Enforce this before queueing
        // so battle messages (including battle system events) stay in the live feed only.
        if (Channels.GroupOf(message.Channel) == ChannelGroup.Combat) return;
        if (Options.ExcludedChannels != null && Options.ExcludedChannels.Contains(message.Channel)) return;
        lock (queueLock)
        {
            queue.Add((nextSeq++, message));
            if (queue.Count > MaxPending)
            {
                queue.RemoveRange(0, queue.Count - MaxPending);
                lastError = "History queue overflow: oldest unsaved lines were dropped.";
            }
        }
    }

    public int Flush()
    {
        if (!ioAllowed) return 0;
        (long Seq, ChatMessage Msg)[] batch;
        long gen;
        lock (queueLock)
        {
            if (queue.Count == 0) return 0;
            batch = queue.ToArray();
            gen = deleteGeneration;
        }

        var written = 0;
        long lastWrittenSeq = 0;
        lock (fileLock)
        {
            // DeleteAll ran between taking the batch and getting the file lock: these lines were deleted, drop them.
            if (Volatile.Read(ref deleteGeneration) != gen) return 0;
            FileStream? fs = null;
            string? fsPath = null;
            try
            {
                System.IO.Directory.CreateDirectory(Options.Directory);
                foreach (var (seq, msg) in batch)
                {
                    var line = HistoryCodec.Encode(msg);
                    if (line.Length <= 2) { lastWrittenSeq = seq; continue; } // "{}" = could not encode; drop it
                    var bytes = Encoding.UTF8.GetBytes(line + "\n");
                    var day = DayKey(msg.Time == default ? clock() : msg.Time);

                    if (currentPath == null || currentDay != day) OpenDay(day);
                    if (currentSize > 0 && currentSize + bytes.Length > Math.Max(1, Options.MaxFileBytes))
                    {
                        currentIndex++;
                        currentPath = PathFor(day, currentIndex);
                        currentSize = SafeLength(currentPath);
                    }

                    if (fs == null || fsPath != currentPath)
                    {
                        fs?.Dispose();
                        fs = new FileStream(currentPath!, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 1); // unbuffered: a write fails at Write, nothing is written again on Dispose
                        fsPath = currentPath;
                        var existing = fs.Length;
                        currentSize = existing;
                        if (existing > 0 && !EndsWithNewline(currentPath!))
                        {
                            // A crash left a partial last line: start ours on a fresh line so it stays readable.
                            fs.WriteByte((byte)'\n');
                            currentSize = existing + 1;
                        }
                    }
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(); // on disk (or failing here) before the line counts as written: a full disk must not lose it silently
                    currentSize += bytes.Length;
                    written++;
                    lastWrittenSeq = seq;
                }
                if (lastError != null && lastError.StartsWith("History write", StringComparison.Ordinal)) lastError = null;
            }
            catch (Exception ex)
            {
                lastError = "History write failed: " + ex.GetType().Name;
                currentPath = null; // re-scan next time
            }
            finally
            {
                try { fs?.Dispose(); } catch (Exception) { /* ignore */ }
                statsCache = null;
            }
        }

        if (lastWrittenSeq > 0)
        {
            lock (queueLock)
            {
                var k = 0;
                while (k < queue.Count && queue[k].Seq <= lastWrittenSeq) k++;
                if (k > 0) queue.RemoveRange(0, k);
            }
        }
        return written;
    }

    private static bool EndsWithNewline(string path)
    {
        try
        {
            using var r = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (r.Length == 0) return true;
            r.Seek(-1, SeekOrigin.End);
            return r.ReadByte() == '\n';
        }
        catch (Exception)
        {
            return true;
        }
    }

    private void OpenDay(int day)
    {
        currentDay = day;
        var maxIndex = -1;
        foreach (var f in ListFiles())
            if (f.Day == day && f.Index > maxIndex) maxIndex = f.Index;
        currentIndex = Math.Max(0, maxIndex);
        currentPath = PathFor(day, currentIndex);
        currentSize = SafeLength(currentPath);
    }

    private static long SafeLength(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists ? fi.Length : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private string PathFor(int day, int index) =>
        Path.Combine(Options.Directory, "chat-" + day.ToString("D8", CultureInfo.InvariantCulture) + "-" + index.ToString("D3", CultureInfo.InvariantCulture) + ".jsonl");

    private static int DayKey(DateTimeOffset t)
    {
        var u = t.UtcDateTime;
        return u.Year * 10000 + u.Month * 100 + u.Day;
    }

    private static DateTime DayStart(int day) =>
        new(day / 10000, day / 100 % 100, day % 100, 0, 0, 0, DateTimeKind.Utc);

    private readonly record struct FileEntry(string Path, int Day, int Index, long Size);

    /// <summary>History files sorted oldest first (day, then rotation index).</summary>
    private List<FileEntry> ListFiles()
    {
        var list = new List<FileEntry>();
        if (!ioAllowed) return list;
        try
        {
            if (!System.IO.Directory.Exists(Options.Directory)) return list;
            foreach (var path in System.IO.Directory.EnumerateFiles(Options.Directory, "chat-*.jsonl"))
            {
                if (!TryParseName(System.IO.Path.GetFileName(path), out var day, out var index)) continue;
                list.Add(new FileEntry(path, day, index, SafeLength(path)));
            }
        }
        catch (Exception ex)
        {
            lastError = "History folder could not be read: " + ex.GetType().Name;
        }
        list.Sort((a, b) => a.Day != b.Day ? a.Day.CompareTo(b.Day) : a.Index.CompareTo(b.Index));
        return list;
    }

    /// <summary>Parses "chat-yyyyMMdd-NNN.jsonl". Public for tests.</summary>
    public static bool TryParseName(string? name, out int day, out int index)
    {
        day = 0; index = 0;
        if (name == null || !name.StartsWith("chat-", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return false;
        var core = name.Substring(5, name.Length - 5 - 6);
        var dash = core.IndexOf('-');
        if (dash != 8) return false;
        if (!int.TryParse(core.AsSpan(0, 8), NumberStyles.None, CultureInfo.InvariantCulture, out day)) return false;
        if (!int.TryParse(core.AsSpan(9), NumberStyles.None, CultureInfo.InvariantCulture, out index)) return false;
        var y = day / 10000; var mo = day / 100 % 100; var d = day % 100;
        if (y < 2000 || y > 9999 || mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) return false;
        return core.Length - 9 >= 3;
    }

    public void ApplyRetention(DateTimeOffset nowUtc)
    {
        if (!ioAllowed) return;
        lock (fileLock)
        {
            try
            {
                var files = ListFiles();
                var keep = new List<FileEntry>(files.Count);
                if (Options.RetentionDays > 0)
                {
                    var cutoff = DayKey(nowUtc.UtcDateTime.Date.AddDays(-Options.RetentionDays));
                    foreach (var f in files)
                    {
                        if (f.Day < cutoff && !IsActive(f.Path)) { if (!TryDelete(f.Path)) keep.Add(f); }
                        else keep.Add(f);
                    }
                }
                else keep.AddRange(files);

                long total = 0;
                foreach (var f in keep) total += f.Size;
                var max = Math.Max(0, Options.MaxTotalBytes);
                for (var i = 0; i < keep.Count && total > max; i++)
                {
                    var f = keep[i];
                    if (IsActive(f.Path)) continue;
                    if (TryDelete(f.Path)) total -= f.Size;
                }
            }
            catch (Exception ex)
            {
                lastError = "History cleanup failed: " + ex.GetType().Name;
            }
            finally
            {
                statsCache = null;
            }
        }
    }

    private bool IsActive(string path) =>
        currentPath != null && string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(currentPath), StringComparison.OrdinalIgnoreCase);

    private bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            lastError = "History file could not be deleted: " + ex.GetType().Name;
            return false;
        }
    }

    public IReadOnlyList<ChatMessage> ReadRecent(int maxCount, CancellationToken ct = default)
    {
        if (maxCount <= 0 || !ioAllowed) return Array.Empty<ChatMessage>();
        maxCount = Math.Min(maxCount, 100_000);
        ct.ThrowIfCancellationRequested();
        List<FileEntry> files;
        lock (fileLock) files = ListFiles();

        // Newest files first; take from the end of each file until we have enough.
        var chunks = new List<List<ChatMessage>>();
        var total = 0;
        for (var i = files.Count - 1; i >= 0 && total < maxCount; i--)
        {
            ct.ThrowIfCancellationRequested();
            var msgs = ReadFileTail(files[i].Path, maxCount - total, ct);
            if (msgs.Count == 0) continue;
            chunks.Add(msgs);
            total += msgs.Count;
        }

        var result = new List<ChatMessage>(total);
        for (var i = chunks.Count - 1; i >= 0; i--) result.AddRange(chunks[i]);
        return result;
    }

    private const int TailChunk = 64 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(false, false);

    /// <summary>
    /// The last 'need' decodable lines of a file (file order), reading backwards in 64 KB chunks so a big file is not
    /// decoded whole. I/O errors -> what was read so far. Throws OperationCanceledException on cancellation.
    /// </summary>
    private static List<ChatMessage> ReadFileTail(string path, int need, CancellationToken ct)
    {
        var newestFirst = new List<ChatMessage>();
        if (need <= 0) return newestFirst;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var pos = fs.Length;
            var buf = new byte[TailChunk];
            byte[] carry = Array.Empty<byte>(); // bytes of a line cut at the start of the previous chunk
            var carryLen = 0;
            while (pos > 0 && newestFirst.Count < need)
            {
                ct.ThrowIfCancellationRequested();
                var take = (int)Math.Min(TailChunk, pos);
                pos -= take;
                fs.Seek(pos, SeekOrigin.Begin);
                var read = 0;
                while (read < take)
                {
                    var r = fs.Read(buf, read, take - read);
                    if (r <= 0) break;
                    read += r;
                }
                if (read < take) break; // file shrank (deleted / rotated): keep what we have

                // block = this chunk + the carried partial line after it
                var block = new byte[take + carryLen];
                Buffer.BlockCopy(buf, 0, block, 0, take);
                if (carryLen > 0) Buffer.BlockCopy(carry, 0, block, take, carryLen);

                var end = block.Length;
                for (var k = block.Length - 1; k >= 0 && newestFirst.Count < need; k--)
                {
                    if (block[k] != (byte)'\n') continue;
                    DecodeInto(block, k + 1, end - (k + 1), newestFirst);
                    end = k;
                }
                if (newestFirst.Count >= need) break;
                if (pos == 0)
                {
                    DecodeInto(block, 0, end, newestFirst); // first line of the file
                    break;
                }
                carry = block;
                carryLen = end; // block[0..end) is an incomplete line; keep it for the next (earlier) chunk
                if (carryLen > 16 * 1024 * 1024) break; // a "line" this long is not ours: stop
                if (carry.Length != carryLen)
                {
                    var c = new byte[carryLen];
                    Buffer.BlockCopy(carry, 0, c, 0, carryLen);
                    carry = c;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Missing/locked file: keep what we have.
        }
        newestFirst.Reverse();
        return newestFirst;
    }

    private static void DecodeInto(byte[] block, int start, int length, List<ChatMessage> into)
    {
        // skip a UTF-8 BOM and a trailing '\r'
        if (start == 0 && length >= 3 && block[0] == 0xEF && block[1] == 0xBB && block[2] == 0xBF) { start = 3; length -= 3; }
        if (length > 0 && block[start + length - 1] == (byte)'\r') length--;
        if (length < 2) return;
        string line;
        try { line = Utf8NoBom.GetString(block, start, length); }
        catch (Exception) { return; }
        var m = HistoryCodec.Decode(line);
        if (m != null) into.Add(m);
    }

    public IEnumerable<ChatMessage> Enumerate(DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // 1. Still-queued messages (newest of all), newest first.
        ChatMessage[] pending;
        lock (queueLock)
        {
            pending = new ChatMessage[queue.Count];
            for (var i = 0; i < queue.Count; i++) pending[i] = queue[i].Msg;
        }
        for (var i = pending.Length - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            var m = pending[i];
            if (InRange(m.Time, from, to)) yield return m;
        }

        // 2. Files, newest first; skip files whose UTC day is outside the range.
        List<FileEntry> files;
        lock (fileLock) files = ListFiles();
        for (var i = files.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            var f = files[i];
            var start = DayStart(f.Day);
            if (from.HasValue && start.AddDays(1) <= from.Value.UtcDateTime) continue;
            if (to.HasValue && start > to.Value.UtcDateTime) continue;
            var msgs = ReadFile(f.Path, from, to, ct);
            for (var k = msgs.Count - 1; k >= 0; k--)
            {
                ct.ThrowIfCancellationRequested();
                yield return msgs[k];
            }
        }
    }

    private static bool InRange(DateTimeOffset t, DateTimeOffset? from, DateTimeOffset? to) =>
        (!from.HasValue || t >= from.Value) && (!to.HasValue || t <= to.Value);

    /// <summary>All decodable lines of a file in [from, to], file order. I/O errors -> what was read so far.</summary>
    private List<ChatMessage> ReadFile(string path, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var list = new List<ChatMessage>();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: true);
            string? line;
            var n = 0;
            while ((line = reader.ReadLine()) != null)
            {
                if ((++n & 1023) == 0) ct.ThrowIfCancellationRequested();
                if (line.Length < 2) continue;
                var m = HistoryCodec.Decode(line);
                if (m == null || !InRange(m.Time, from, to)) continue;
                list.Add(m);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Missing/locked file: keep what we have.
        }
        return list;
    }

    public HistoryStats GetStats()
    {
        int pending;
        lock (queueLock) pending = queue.Count;
        if (!ioAllowed) return new HistoryStats(0, 0, null, null, pending);

        // Called from the UI: never wait for a running flush; serve the cached value instead.
        if (!Monitor.TryEnter(fileLock)) return (statsCache ?? default) with { Pending = pending };
        try
        {
            var now = clock();
            if (statsCache.HasValue && (now - statsAt).Duration() < TimeSpan.FromSeconds(5))
                return statsCache.Value with { Pending = pending };

            var files = ListFiles();
            long total = 0;
            foreach (var f in files) total += f.Size;
            DateTimeOffset? oldest = null, newest = null;
            if (files.Count > 0)
            {
                oldest = FirstTime(files[0].Path) ?? new DateTimeOffset(DayStart(files[0].Day));
                newest = LastTime(files[^1].Path) ?? new DateTimeOffset(DayStart(files[^1].Day));
            }
            statsCache = new HistoryStats(files.Count, total, oldest, newest, 0);
            statsAt = now;
            return statsCache.Value with { Pending = pending };
        }
        catch (Exception)
        {
            return new HistoryStats(0, 0, null, null, pending);
        }
        finally
        {
            Monitor.Exit(fileLock);
        }
    }

    private static DateTimeOffset? FirstTime(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, new UTF8Encoding(false, false));
            for (var i = 0; i < 50; i++)
            {
                var line = reader.ReadLine();
                if (line == null) break;
                var m = HistoryCodec.Decode(line);
                if (m != null) return m.Time;
            }
        }
        catch (Exception) { /* ignore */ }
        return null;
    }

    private static DateTimeOffset? LastTime(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var len = fs.Length;
            var take = (int)Math.Min(len, 64 * 1024);
            fs.Seek(len - take, SeekOrigin.Begin);
            var buf = new byte[take];
            var read = 0;
            while (read < take)
            {
                var r = fs.Read(buf, read, take - read);
                if (r <= 0) break;
                read += r;
            }
            var text = Encoding.UTF8.GetString(buf, 0, read);
            var lines = text.Split('\n');
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var m = HistoryCodec.Decode(lines[i]);
                if (m != null) return m.Time;
            }
        }
        catch (Exception) { /* ignore */ }
        return null;
    }

    public void DeleteAll()
    {
        lock (queueLock)
        {
            queue.Clear();
            Interlocked.Increment(ref deleteGeneration); // a Flush that already copied the old queue drops its batch
        }
        if (!ioAllowed) return;
        lock (fileLock)
        {
            foreach (var f in ListFiles()) TryDelete(f.Path);
            currentPath = null;
            statsCache = null;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        try { Flush(); } catch (Exception) { /* never throw on unload */ }
        disposed = true;
    }
}

/// <summary>
/// One message &lt;-&gt; one JSON line. Versioned ("v":1). Short property names; nulls/defaults omitted.
/// Shape (A owns; documented in docs/dev/DESIGN.md §4.9):
/// {"v":1,"t":unixMs,"c":channel,"s":src,"g":tgt,"n":"Sender","w":worldId,"W":"World","me":true,"j":senderJob,
///  "seg":[{"x":"text","col":rgba,"it":true,"l":{"k":kind,...link fields...}}]}
/// Link fields (only non-default ones): "i" item id, "hq", "co" collectible, "tt" territory, "m" map, "rx"/"ry" raw
/// coords, "x"/"y" map coords, "pn" place name, "pl" player name, "wi" world id, "wn" world name, "u" url, "r" row id.
/// Links spanning several segments are written once per segment and re-joined on decode by value equality of
/// consecutive link objects. Unknown fields are ignored; a line that fails to decode returns null.
/// Never throws (Encode returns "{}" if the message cannot be encoded).
/// </summary>
public static class HistoryCodec
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keeps é/ü/ß/CJK readable; still escapes quotes and control chars
        Indented = false,
        SkipValidation = false,
    };

    public static string Encode(ChatMessage m)
    {
        if (m == null) return "{}";
        try
        {
            var buffer = new ArrayBufferWriter<byte>(256);
            using (var w = new Utf8JsonWriter(buffer, WriterOptions))
            {
                w.WriteStartObject();
                w.WriteNumber("v", 1);
                w.WriteNumber("t", m.Time.ToUnixTimeMilliseconds());
                w.WriteNumber("c", (ushort)m.Channel);
                if (m.Source != RelationKind.None) w.WriteNumber("s", (byte)m.Source);
                if (m.Target != RelationKind.None) w.WriteNumber("g", (byte)m.Target);
                if (!string.IsNullOrEmpty(m.SenderName)) w.WriteString("n", Clean(m.SenderName));
                if (m.SenderWorldId != 0) w.WriteNumber("w", m.SenderWorldId);
                if (!string.IsNullOrEmpty(m.SenderWorld)) w.WriteString("W", Clean(m.SenderWorld));
                if (!string.IsNullOrEmpty(m.SenderHomeWorld) && m.SenderHomeWorld != m.SenderWorld) w.WriteString("H", Clean(m.SenderHomeWorld));
                if (m.FromLocalPlayer) w.WriteBoolean("me", true);
                if (m.SenderIconId != 0) w.WriteNumber("si", m.SenderIconId);
                if (m.SenderJob != 0) w.WriteNumber("j", m.SenderJob);
                if (m.SenderAlliance != 0) w.WriteNumber("al", m.SenderAlliance);
                if (m.Segments != null && m.Segments.Count > 0)
                {
                    w.WriteStartArray("seg");
                    foreach (var s in m.Segments)
                    {
                        if (s == null) continue;
                        w.WriteStartObject();
                        w.WriteString("x", Clean(s.Text ?? ""));
                        if (s.Color.HasValue) w.WriteNumber("col", s.Color.Value);
                        if (s.Italic) w.WriteBoolean("it", true);
                        if (s.InlineIcon != 0) w.WriteNumber("ic", s.InlineIcon);
                        if (s.Link is { Kind: not LinkKind.Plugin }) WriteLink(w, s.Link); // another plugin's link: this session only
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        catch (Exception)
        {
            return "{}";
        }
    }

    private static void WriteLink(Utf8JsonWriter w, LinkInfo l)
    {
        w.WriteStartObject("l");
        w.WriteNumber("k", (byte)l.Kind);
        if (l.ItemId != 0) w.WriteNumber("i", l.ItemId);
        if (l.Hq) w.WriteBoolean("hq", true);
        if (l.Collectible) w.WriteBoolean("co", true);
        if (l.TerritoryId != 0) w.WriteNumber("tt", l.TerritoryId);
        if (l.MapId != 0) w.WriteNumber("m", l.MapId);
        if (l.RawX != 0) w.WriteNumber("rx", l.RawX);
        if (l.RawY != 0) w.WriteNumber("ry", l.RawY);
        if (l.X != 0 && float.IsFinite(l.X)) w.WriteNumber("x", l.X);
        if (l.Y != 0 && float.IsFinite(l.Y)) w.WriteNumber("y", l.Y);
        if (!string.IsNullOrEmpty(l.PlaceName)) w.WriteString("pn", Clean(l.PlaceName));
        if (!string.IsNullOrEmpty(l.PlayerName)) w.WriteString("pl", Clean(l.PlayerName));
        if (l.WorldId != 0) w.WriteNumber("wi", l.WorldId);
        if (!string.IsNullOrEmpty(l.WorldName)) w.WriteString("wn", Clean(l.WorldName));
        if (!string.IsNullOrEmpty(l.Url)) w.WriteString("u", Clean(l.Url));
        if (l.RowId != 0) w.WriteNumber("r", l.RowId);
        if (l.Kind == LinkKind.PartyFinder && l.ListingWhole) w.WriteNumber("lh", l.ListingHigh); // written even when 0: marks a whole id
        w.WriteEndObject();
    }

    /// <summary>Replaces lone surrogates (which the JSON writer rejects) with U+FFFD. Allocates only when needed.</summary>
    private static string Clean(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c)) return CleanSlow(s);
        }
        return s;
    }

    private static string CleanSlow(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(c).Append(s[i + 1]); i++; continue; }
            sb.Append(char.IsSurrogate(c) ? (char)0xFFFD : c);
        }
        return sb.ToString();
    }

    public static ChatMessage? Decode(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("t", out var tEl) || !tEl.TryGetInt64(out var ms)) return null;
            if (root.TryGetProperty("v", out var vEl) && (!vEl.TryGetInt32(out var v) || v < 1)) return null;

            var segments = new List<Segment>();
            if (root.TryGetProperty("seg", out var segEl) && segEl.ValueKind == JsonValueKind.Array)
            {
                LinkInfo? prevLink = null;
                foreach (var s in segEl.EnumerateArray())
                {
                    if (s.ValueKind != JsonValueKind.Object) continue;
                    var text = Str(s, "x");
                    var inlineIcon = Num(s, "ic");
                    if (text.Length == 0 && inlineIcon == 0) continue;
                    uint? col = s.TryGetProperty("col", out var c) && c.TryGetUInt32(out var cv) ? cv : null;
                    LinkInfo? link = null;
                    if (s.TryGetProperty("l", out var l) && l.ValueKind == JsonValueKind.Object)
                    {
                        link = ReadLink(l);
                        if (link != null && prevLink != null && LinkEquals(prevLink, link)) link = prevLink;
                    }
                    prevLink = link;
                    segments.Add(new Segment { Text = text, Color = col, Italic = Bool(s, "it"), Link = link, InlineIcon = inlineIcon });
                }
            }

            return new ChatMessage
            {
                Time = DateTimeOffset.FromUnixTimeMilliseconds(ms),
                Channel = (ChatChannel)(ushort)Num(root, "c"),
                Source = (RelationKind)(byte)Num(root, "s"),
                Target = (RelationKind)(byte)Num(root, "g"),
                SenderName = Str(root, "n"),
                SenderWorldId = Num(root, "w"),
                SenderWorld = Str(root, "W"),
                SenderHomeWorld = Str(root, "H") is { Length: > 0 } home ? home : Str(root, "W"),
                FromLocalPlayer = Bool(root, "me"),
                SenderIconId = Num(root, "si"),
                SenderJob = (byte)Math.Min(255u, Num(root, "j")),
                SenderAlliance = Num(root, "al") is var al && al <= AllianceLetters.MaxGroups ? (byte)al : (byte)0,
                Segments = segments.ToArray(),
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static LinkInfo? ReadLink(JsonElement l)
    {
        var kind = (LinkKind)(byte)Num(l, "k");
        if (kind is LinkKind.None or LinkKind.Plugin) return null;
        return new LinkInfo
        {
            Kind = kind,
            ItemId = Num(l, "i"),
            Hq = Bool(l, "hq"),
            Collectible = Bool(l, "co"),
            TerritoryId = Num(l, "tt"),
            MapId = Num(l, "m"),
            RawX = Int(l, "rx"),
            RawY = Int(l, "ry"),
            X = Flt(l, "x"),
            Y = Flt(l, "y"),
            PlaceName = Str(l, "pn"),
            PlayerName = Str(l, "pl"),
            WorldId = Num(l, "wi"),
            WorldName = Str(l, "wn"),
            Url = Str(l, "u"),
            RowId = Num(l, "r"),
            ListingHigh = Num(l, "lh"),
            ListingWhole = kind == LinkKind.PartyFinder && l.TryGetProperty("lh", out _),
        };
    }

    /// <summary>Field-by-field equality of two links (used to re-join multi-segment links).</summary>
    public static bool LinkEquals(LinkInfo a, LinkInfo b) =>
        a.Kind == b.Kind && a.ItemId == b.ItemId && a.Hq == b.Hq && a.Collectible == b.Collectible
        && a.TerritoryId == b.TerritoryId && a.MapId == b.MapId && a.RawX == b.RawX && a.RawY == b.RawY
        && a.X.Equals(b.X) && a.Y.Equals(b.Y) && a.PlaceName == b.PlaceName && a.PlayerName == b.PlayerName
        && a.WorldId == b.WorldId && a.WorldName == b.WorldName && a.Url == b.Url && a.RowId == b.RowId && a.PluginName == b.PluginName && a.ListingHigh == b.ListingHigh && a.ListingWhole == b.ListingWhole;

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    private static uint Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetUInt32(out var v) ? v : 0;

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v) ? v : 0;

    private static float Flt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetSingle(out var v) ? v : 0f;
}
