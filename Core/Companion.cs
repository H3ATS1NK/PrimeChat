// Pure. The companion window link: framing, the versioned message set, validation, and how a line the
// player typed in the companion becomes an OutgoingLine. Shared (linked source) by the plugin, the companion app and the
// tests. See docs/dev/DESIGN.md §10.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PrimeChat.Core;

/// <summary>Length-prefixed frames: 4 bytes little-endian length, then that many bytes of UTF-8 JSON.</summary>
public static class CompanionFraming
{
    /// <summary>Largest payload either side accepts (a backlog is sent in chunks well below this).</summary>
    public const int MaxPayload = 1 << 20;

    public static byte[] Frame(ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0 || payload.Length > MaxPayload)
            throw new ArgumentOutOfRangeException(nameof(payload), "frame payload must be 1.." + MaxPayload + " bytes");
        var buf = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buf, payload.Length);
        payload.CopyTo(buf.AsSpan(4));
        return buf;
    }

    /// <summary>
    /// Reads one frame's payload. Null when the stream ended cleanly before a new frame. Throws InvalidDataException on a
    /// bad length (0, negative, over MaxPayload) or a stream that ends inside a frame.
    /// </summary>
    public static async Task<byte[]?> ReadAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[4];
        var got = await FillAsync(stream, header, ct).ConfigureAwait(false);
        if (got == 0) return null;
        if (got < 4) throw new InvalidDataException("stream ended inside a frame header");
        var len = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (len <= 0 || len > MaxPayload) throw new InvalidDataException("bad frame length " + len);
        var payload = new byte[len];
        if (await FillAsync(stream, payload, ct).ConfigureAwait(false) < len)
            throw new InvalidDataException("stream ended inside a frame");
        return payload;
    }

    private static async Task<int> FillAsync(Stream stream, byte[] buf, CancellationToken ct)
    {
        var total = 0;
        while (total < buf.Length)
        {
            var n = await stream.ReadAsync(buf.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}

public enum CompanionClientKind : byte { Hello, Send, Ping }

/// <summary>A message from the companion app to the plugin, already validated.</summary>
public sealed record CompanionClientMessage(
    CompanionClientKind Kind,
    int Version = 0,
    string App = "",
    int SendId = 0,
    SendChannel Channel = SendChannel.Say,
    string? Target = null,
    string Text = "");

public enum CompanionServerKind : byte { Welcome, Refuse, State, Tabs, Colours, Messages, Sent, Pong }

/// <summary>A message from the plugin to the companion app, already validated. Only the fields of its Kind are set.</summary>
public sealed class CompanionServerMessage
{
    public CompanionServerKind Kind { get; init; }
    public int Version { get; init; }
    public string PluginVersion { get; init; } = "";
    public string Why { get; init; } = "";
    public bool LoggedIn { get; init; }
    public string Me { get; init; } = "";
    public string World { get; init; } = "";
    /// <summary>State: PrimeChat's history folder ("" when not sent).</summary>
    public string HistoryFolder { get; init; } = "";
    /// <summary>Messages: records in the frame this build could not read (skipped).</summary>
    public int Skipped { get; init; }
    public List<TabDefinition> Tabs { get; init; } = new();
    public Dictionary<SpamCategory, SpamMode> Spam { get; init; } = new();
    public List<string> LootKeywords { get; init; } = new();
    public List<(ChatChannel Channel, uint Rgba)> Colours { get; init; } = new();
    public bool Backlog { get; init; }
    public List<ChatMessage> Messages { get; init; } = new();
    public int SendId { get; init; }
    public bool Ok { get; init; }
    public string Text { get; init; } = "";
}

/// <summary>
/// The versioned message set (JSON objects with a "t" type). Writers return framed bytes ready for the pipe; parsers
/// validate every field and return false with a reason for anything unexpected (the caller then drops the connection).
/// </summary>
public static class CompanionProtocol
{
    /// <summary>Bump on any incompatible change (the HistoryCodec record format included); both sides refuse a different
    /// version in the hello.</summary>
    public const int Version = 1;
    public const int MaxTextChars = 1000;     // the game allows 500 bytes; OutgoingBuilder gives the real verdict
    public const int MaxTargetChars = 64;
    // what the parser accepts at all; a send over MaxTextChars / MaxTargetChars (but within these) is a valid message that
    // CompanionInput refuses with an answer, so a long paste never costs the connection
    public const int MaxTextWire = 8000;
    public const int MaxTargetWire = 512;
    /// <summary>Byte budget for one "msgs" frame (well under CompanionFraming.MaxPayload).</summary>
    public const int MaxMessagesPayload = 256 * 1024;
    public const int MaxFolderChars = 400;
    public const int MaxAppChars = 100;
    public const int MaxBacklogChunk = 200;   // messages per "msgs" frame
    public const int MaxBacklogLines = 5000;  // newest lines sent on connect (the companion keeps this many)
    public const int MaxTabs = 64;

    /// <summary>The pipe name for one Windows user (the SID keeps users on a shared PC apart).</summary>
    public static string PipeName(string userSid) => "PrimeChat.Companion.v" + Version + "." + userSid;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    private static readonly JsonSerializerOptions TabJson = new() { IncludeFields = false, MaxDepth = 16 };

    /// <summary>Runs the tab serialiser once on a throw-away tab (warm-up thread), so the first connection is not cold on the game thread.</summary>
    public static void WarmUp()
    {
        try { Tabs(new[] { new TabDefinition { Channels = { ChatChannel.Say }, Rules = { new FilterRule { Pattern = "x" } } } }, null, null); } catch (Exception) { }
    }

    private static byte[] Write(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        return CompanionFraming.Frame(buffer.WrittenSpan);
    }

    // ------------------------------------------------------------------ companion -> plugin

    public static byte[] Hello(string app) => Write(w =>
    {
        w.WriteString("t", "hello");
        w.WriteNumber("v", Version);
        w.WriteString("app", Cap(app, MaxAppChars));
    });

    public static byte[] Send(int id, SendChannel channel, string? target, string text) => Write(w =>
    {
        w.WriteString("t", "send");
        w.WriteNumber("id", id);
        w.WriteNumber("ch", (int)channel);
        if (target != null) w.WriteString("to", target);
        w.WriteString("text", text ?? "");
    });

    public static byte[] Ping() => Write(w => w.WriteString("t", "ping"));

    /// <summary>Plugin side: parses and validates one message from the companion.</summary>
    public static bool TryParseClient(ReadOnlySpan<byte> payload, out CompanionClientMessage? msg, out string error)
    {
        msg = null;
        try
        {
            var reader = new Utf8JsonReader(payload, new JsonReaderOptions { MaxDepth = 4 });
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = "not an object"; return false; }
            if (!Str(root, "t", 16, out var t)) { error = "no type"; return false; }
            switch (t)
            {
                case "hello":
                    if (!Int(root, "v", out var v)) { error = "hello without a version"; return false; }
                    if (!OptStr(root, "app", MaxAppChars, out var app)) { error = "bad app name"; return false; }
                    if (!OnlyKeys(root, "t", "v", "app")) { error = "unknown field in hello"; return false; }
                    msg = new CompanionClientMessage(CompanionClientKind.Hello, Version: v, App: app ?? "");
                    break;
                case "send":
                    if (!Int(root, "id", out var id) || id <= 0) { error = "send without a valid id"; return false; }
                    if (!Int(root, "ch", out var ch) || ch < 0 || ch > 255 || !Enum.IsDefined(typeof(SendChannel), (byte)ch))
                    { error = "send with an unknown channel"; return false; }
                    if (!OptStr(root, "to", MaxTargetWire, out var to)) { error = "bad tell target"; return false; }
                    if (!Str(root, "text", MaxTextWire, out var text)) { error = "send without text (or far too long)"; return false; }
                    if (!OnlyKeys(root, "t", "id", "ch", "to", "text")) { error = "unknown field in send"; return false; }
                    msg = new CompanionClientMessage(CompanionClientKind.Send, SendId: id, Channel: (SendChannel)ch, Target: to, Text: text);
                    break;
                case "ping":
                    if (!OnlyKeys(root, "t")) { error = "unknown field in ping"; return false; }
                    msg = new CompanionClientMessage(CompanionClientKind.Ping);
                    break;
                default:
                    error = "unknown type";
                    return false;
            }
            error = "";
            return true;
        }
        catch (JsonException) { error = "not valid JSON"; return false; }
        catch (Exception) { error = "unreadable"; return false; }
    }

    // ------------------------------------------------------------------ plugin -> companion

    public static byte[] Welcome(string pluginVersion) => Write(w =>
    {
        w.WriteString("t", "welcome");
        w.WriteNumber("v", Version);
        w.WriteString("plugin", Cap(pluginVersion, 40));
    });

    public static byte[] Refuse(string why) => Write(w =>
    {
        w.WriteString("t", "refuse");
        w.WriteNumber("v", Version);
        w.WriteString("why", Cap(why, 300));
    });

    /// <summary>historyFolder: where PrimeChat keeps its history files, so the companion can search them (read-only).</summary>
    public static byte[] State(bool loggedIn, string me, string world, string? historyFolder = null) => Write(w =>
    {
        w.WriteString("t", "state");
        w.WriteBoolean("in", loggedIn);
        w.WriteString("me", Cap(me, 64));
        w.WriteString("world", Cap(world, 32));
        if (!string.IsNullOrEmpty(historyFolder) && historyFolder.Length <= MaxFolderChars) w.WriteString("hist", historyFolder);
    });

    public static byte[] Tabs(IReadOnlyList<TabDefinition> tabs, IReadOnlyDictionary<SpamCategory, SpamMode>? spam, IReadOnlyList<string>? loot) => Write(w =>
    {
        w.WriteString("t", "tabs");
        w.WritePropertyName("tabs");
        w.WriteStartArray();
        var n = 0;
        foreach (var tab in tabs)
        {
            if (tab == null || ++n > MaxTabs) continue;
            JsonSerializer.Serialize(w, tab, TabJson);
        }
        w.WriteEndArray();
        w.WritePropertyName("spam");
        w.WriteStartArray();
        if (spam != null)
            foreach (var kv in spam)
            {
                w.WriteStartArray();
                w.WriteNumberValue((int)kv.Key);
                w.WriteNumberValue((int)kv.Value);
                w.WriteEndArray();
            }
        w.WriteEndArray();
        w.WritePropertyName("loot");
        w.WriteStartArray();
        if (loot != null) foreach (var k in loot) if (k != null) w.WriteStringValue(Cap(k, 100));
        w.WriteEndArray();
    });

    public static byte[] Colours(IReadOnlyList<(ChatChannel Channel, uint Rgba)> colours) => Write(w =>
    {
        w.WriteString("t", "colours");
        w.WritePropertyName("c");
        w.WriteStartArray();
        foreach (var (c, rgba) in colours)
        {
            w.WriteStartArray();
            w.WriteNumberValue((int)c);
            w.WriteNumberValue(rgba);
            w.WriteEndArray();
        }
        w.WriteEndArray();
    });

    /// <summary>
    /// The writer's path: messages (oldest first) as one or more "msgs" frames, each at most maxPayload bytes and
    /// MaxBacklogChunk messages. Each record is encoded and checked on its own; one that fails (or is larger than a frame)
    /// is skipped and counted, so a single odd line can never break the link or make it loop on reconnect.
    /// </summary>
    public static List<byte[]> MessageFrames(IReadOnlyList<ChatMessage> messages, bool backlog, out int skipped, int maxPayload = MaxMessagesPayload)
    {
        const int frameOverhead = 64;   // {"t":"msgs","backlog":false,"m":[]}
        const int recordOverhead = 40;  // {"id":<long>,"r":},
        var frames = new List<byte[]>();
        var batch = new List<(long Id, string Raw)>();
        var bytes = frameOverhead;
        skipped = 0;
        foreach (var m in messages)
        {
            if (m == null) continue;
            string raw;
            try
            {
                raw = HistoryCodec.Encode(m);
                using var check = JsonDocument.Parse(raw);
                if (check.RootElement.ValueKind != JsonValueKind.Object) { skipped++; continue; }
            }
            catch (Exception) { skipped++; continue; }
            var size = Encoding.UTF8.GetByteCount(raw) + recordOverhead;
            if (frameOverhead + size > maxPayload) { skipped++; continue; }
            if (batch.Count > 0 && (bytes + size > maxPayload || batch.Count >= MaxBacklogChunk))
            {
                frames.Add(WriteMessages(batch, backlog));
                batch.Clear();
                bytes = frameOverhead;
            }
            batch.Add((m.Id, raw));
            bytes += size;
        }
        if (batch.Count > 0) frames.Add(WriteMessages(batch, backlog));
        return frames;
    }

    private static byte[] WriteMessages(List<(long Id, string Raw)> batch, bool backlog) => Write(w =>
    {
        w.WriteString("t", "msgs");
        w.WriteBoolean("backlog", backlog);
        w.WritePropertyName("m");
        w.WriteStartArray();
        foreach (var (id, raw) in batch)
        {
            w.WriteStartObject();
            w.WriteNumber("id", id);
            w.WritePropertyName("r");
            w.WriteRawValue(raw, skipInputValidation: true); // checked in MessageFrames
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });

    /// <summary>Messages with their plugin-side ids, oldest first, in the history file format (HistoryCodec), as one
    /// frame. Throws on a record that does not encode; the plugin's writer uses MessageFrames instead.</summary>
    public static byte[] Messages(IReadOnlyList<ChatMessage> messages, bool backlog) => Write(w =>
    {
        w.WriteString("t", "msgs");
        w.WriteBoolean("backlog", backlog);
        w.WritePropertyName("m");
        w.WriteStartArray();
        foreach (var m in messages)
        {
            if (m == null) continue;
            w.WriteStartObject();
            w.WriteNumber("id", m.Id);
            w.WritePropertyName("r");
            w.WriteRawValue(HistoryCodec.Encode(m), skipInputValidation: false);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });

    public static byte[] Sent(int id, bool ok, string text) => Write(w =>
    {
        w.WriteString("t", "sent");
        w.WriteNumber("id", id);
        w.WriteBoolean("ok", ok);
        w.WriteString("text", Cap(text, 300));
    });

    public static byte[] Pong() => Write(w => w.WriteString("t", "pong"));

    /// <summary>Companion side: parses and validates one message from the plugin.</summary>
    public static bool TryParseServer(ReadOnlySpan<byte> payload, out CompanionServerMessage? msg, out string error)
    {
        msg = null;
        try
        {
            var reader = new Utf8JsonReader(payload, new JsonReaderOptions { MaxDepth = 32 });
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = "not an object"; return false; }
            if (!Str(root, "t", 16, out var t)) { error = "no type"; return false; }
            switch (t)
            {
                case "welcome":
                    if (!Int(root, "v", out var v)) { error = "welcome without a version"; return false; }
                    OptStr(root, "plugin", 40, out var pv);
                    msg = new CompanionServerMessage { Kind = CompanionServerKind.Welcome, Version = v, PluginVersion = pv ?? "" };
                    break;
                case "refuse":
                    Int(root, "v", out var rv);
                    OptStr(root, "why", 300, out var why);
                    msg = new CompanionServerMessage { Kind = CompanionServerKind.Refuse, Version = rv, Why = why ?? "" };
                    break;
                case "state":
                    if (!Bool(root, "in", out var loggedIn)) { error = "state without in"; return false; }
                    OptStr(root, "me", 64, out var me);
                    OptStr(root, "world", 32, out var world);
                    if (!OptStr(root, "hist", MaxFolderChars, out var hist)) hist = null;
                    msg = new CompanionServerMessage { Kind = CompanionServerKind.State, LoggedIn = loggedIn, Me = me ?? "", World = world ?? "", HistoryFolder = hist ?? "" };
                    break;
                case "tabs":
                    msg = ParseTabs(root, out error);
                    if (msg == null) return false;
                    break;
                case "colours":
                {
                    if (!root.TryGetProperty("c", out var arr) || arr.ValueKind != JsonValueKind.Array) { error = "colours without c"; return false; }
                    var list = new List<(ChatChannel, uint)>();
                    foreach (var e in arr.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() != 2
                            || !e[0].TryGetInt32(out var ch) || ch < 0 || ch > ushort.MaxValue || !e[1].TryGetUInt32(out var rgba))
                        { error = "bad colour"; return false; }
                        list.Add(((ChatChannel)ch, rgba));
                    }
                    msg = new CompanionServerMessage { Kind = CompanionServerKind.Colours, Colours = list };
                    break;
                }
                case "msgs":
                {
                    if (!Bool(root, "backlog", out var backlog)) { error = "msgs without backlog"; return false; }
                    var skippedRecords = 0;
                    if (!root.TryGetProperty("m", out var arr) || arr.ValueKind != JsonValueKind.Array) { error = "msgs without m"; return false; }
                    var list = new List<ChatMessage>();
                    foreach (var e in arr.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out var id)
                            || !e.TryGetProperty("r", out var r) || r.ValueKind != JsonValueKind.Object)
                        { error = "bad message entry"; return false; }
                        // a record this build cannot read (e.g. a newer history format) is skipped, not the whole frame
                        var m = HistoryCodec.Decode(r.GetRawText());
                        if (m == null) { skippedRecords++; continue; }
                        m.Id = id;
                        list.Add(m);
                    }
                    msg = new CompanionServerMessage { Kind = CompanionServerKind.Messages, Backlog = backlog, Messages = list, Skipped = skippedRecords };
                    break;
                }
                case "sent":
                    if (!Int(root, "id", out var sid) || !Bool(root, "ok", out var ok)) { error = "bad sent"; return false; }
                    OptStr(root, "text", 300, out var stext);
                    msg = new CompanionServerMessage { Kind = CompanionServerKind.Sent, SendId = sid, Ok = ok, Text = stext ?? "" };
                    break;
                case "pong":
                    msg = new CompanionServerMessage { Kind = CompanionServerKind.Pong };
                    break;
                default:
                    error = "unknown type";
                    return false;
            }
            error = "";
            return true;
        }
        catch (JsonException) { error = "not valid JSON"; return false; }
        catch (Exception) { error = "unreadable"; return false; }
    }

    private static CompanionServerMessage? ParseTabs(JsonElement root, out string error)
    {
        if (!root.TryGetProperty("tabs", out var arr) || arr.ValueKind != JsonValueKind.Array) { error = "tabs without tabs"; return null; }
        var tabs = new List<TabDefinition>();
        foreach (var e in arr.EnumerateArray())
        {
            if (tabs.Count >= MaxTabs) break;
            var tab = e.Deserialize<TabDefinition>(TabJson);
            if (tab == null || string.IsNullOrEmpty(tab.Id)) { error = "bad tab"; return null; }
            tab.Channels ??= new HashSet<ChatChannel>();
            tab.Rules ??= new List<FilterRule>();
            tabs.Add(tab);
        }
        var spam = new Dictionary<SpamCategory, SpamMode>();
        if (root.TryGetProperty("spam", out var sp) && sp.ValueKind == JsonValueKind.Array)
            foreach (var e in sp.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() != 2
                    || !e[0].TryGetInt32(out var cat) || !e[1].TryGetInt32(out var mode)
                    || cat is < 0 or > 255 || !Enum.IsDefined(typeof(SpamCategory), (byte)cat)
                    || mode is < 0 or > 255 || !Enum.IsDefined(typeof(SpamMode), (byte)mode))
                { error = "bad spam rule"; return null; }
                spam[(SpamCategory)cat] = (SpamMode)mode;
            }
        var loot = new List<string>();
        if (root.TryGetProperty("loot", out var lt) && lt.ValueKind == JsonValueKind.Array)
            foreach (var e in lt.EnumerateArray())
                if (e.ValueKind == JsonValueKind.String) loot.Add(Cap(e.GetString() ?? "", 100));
        error = "";
        return new CompanionServerMessage { Kind = CompanionServerKind.Tabs, Tabs = tabs, Spam = spam, LootKeywords = loot };
    }

    // ------------------------------------------------------------------ helpers

    private static string Cap(string? s, int max) => s == null ? "" : s.Length <= max ? s : s.Substring(0, max);

    private static bool Str(JsonElement root, string name, int max, out string value)
    {
        value = "";
        if (!root.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.String) return false;
        value = e.GetString() ?? "";
        return value.Length <= max;
    }

    /// <summary>Missing or null = ok with null; a string within max = ok; anything else = false.</summary>
    private static bool OptStr(JsonElement root, string name, int max, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var e) || e.ValueKind == JsonValueKind.Null) return true;
        if (e.ValueKind != JsonValueKind.String) return false;
        value = e.GetString() ?? "";
        return value.Length <= max;
    }

    private static bool Int(JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out value);
    }

    private static bool Bool(JsonElement root, string name, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(name, out var e)) return false;
        if (e.ValueKind == JsonValueKind.True) { value = true; return true; }
        return e.ValueKind == JsonValueKind.False;
    }

    private static bool OnlyKeys(JsonElement root, params string[] allowed)
    {
        foreach (var p in root.EnumerateObject())
            if (Array.IndexOf(allowed, p.Name) < 0) return false;
        return true;
    }
}

/// <summary>
/// Plugin side: what happens to a line the player typed in the companion and confirmed with Enter. The same steps as the
/// in-game input (OutgoingBuilder.Prepare: /tell world completion, then Build); the plugin then calls IChatHost.Send on
/// the framework thread, with its rate limit. Nothing is ever kept for later: a request that waited too long is refused.
/// </summary>
public static class CompanionInput
{
    /// <summary>A send request older than this when the framework gets to it is refused, never sent late.</summary>
    public const long MaxWaitMs = 2000;

    public readonly record struct Verdict(bool Ok, OutgoingLine? Line, string Message);

    public static Verdict Prepare(CompanionClientMessage? req, bool loggedIn, long receivedAtMs, long nowMs,
                                  Func<string, string?>? knownWorld, string? localWorld)
    {
        if (req == null || req.Kind != CompanionClientKind.Send) return new Verdict(false, null, "Not a send request: nothing was sent.");
        if (nowMs - receivedAtMs > MaxWaitMs) return new Verdict(false, null, "The game was busy: not sent. Press Enter again.");
        if (!loggedIn) return new Verdict(false, null, "Not logged in: nothing was sent.");
        if (req.Text.Trim().Length == 0) return new Verdict(false, null, "Nothing to send.");
        if (req.Text.Length > CompanionProtocol.MaxTextChars) return new Verdict(false, null, "That line is too long: nothing was sent.");
        if (req.Target != null && req.Target.Length > CompanionProtocol.MaxTargetChars)
            return new Verdict(false, null, "That name is too long: nothing was sent.");
        // the companion cannot attach item links: none are passed
        var line = OutgoingBuilder.Prepare(req.Text, req.Channel, req.Target, null, knownWorld, localWorld);
        if (!line.Ok) return new Verdict(false, line, OutgoingBuilder.Describe(line.Reject));
        return new Verdict(true, line, "");
    }
}
