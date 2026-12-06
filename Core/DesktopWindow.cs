// 2026-12-06: the desktop window (an OS window inside the plugin, works with one monitor; not the ImGui pop-out).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PrimeChat.Core;

/// <summary>A line typed in the desktop window and confirmed with Enter, waiting for the framework thread.</summary>
public sealed record DesktopSend(int Id, SendChannel Channel, string? Target, string Text, long QueuedAtMs);

/// <summary>
/// Sends from the desktop window's thread to the framework thread: one line at a time (a second Enter while one is
/// waiting is refused, never queued), the framework thread sends it with the same checks as the companion
/// (CompanionInput.Prepare: too old, logged out, empty, too long) and posts the result back. Thread-safe.
/// </summary>
public sealed class DesktopSendQueue
{
    private readonly object gate = new();
    private readonly Queue<(int Id, bool Ok, string Message)> results = new();
    private DesktopSend? pending;
    private int nextId;

    /// <summary>A line is waiting to be sent.</summary>
    public bool Busy { get { lock (gate) return pending != null; } }

    /// <summary>Window thread: queue a confirmed line. False (nothing queued) while the previous one is still waiting.</summary>
    public bool TryQueue(SendChannel channel, string? target, string text, long nowMs, out int id)
    {
        lock (gate)
        {
            id = 0;
            if (pending != null) return false;
            id = ++nextId;
            pending = new DesktopSend(id, channel, target, text ?? "", nowMs);
            return true;
        }
    }

    /// <summary>Framework thread: send the waiting line (if any) with <paramref name="send"/> and keep its result.</summary>
    public bool Drain(Func<DesktopSend, (bool Ok, string Message)> send)
    {
        DesktopSend? p;
        lock (gate) p = pending;
        if (p == null) return false;
        (bool Ok, string Message) r;
        try { r = send(p); }
        catch (Exception) { r = (false, "Something went wrong: not sent."); }
        lock (gate)
        {
            if (ReferenceEquals(pending, p))
            {
                pending = null;
                if (results.Count < 16) results.Enqueue((p.Id, r.Ok, r.Message ?? ""));
            }
        }
        return true;
    }

    /// <summary>Window thread: the next result, if any.</summary>
    public bool TryTakeResult(out int id, out bool ok, out string message)
    {
        lock (gate)
        {
            if (results.Count == 0) { id = 0; ok = false; message = ""; return false; }
            (id, ok, message) = results.Dequeue();
            return true;
        }
    }

    /// <summary>The window closed: a line still waiting is dropped (never sent later).</summary>
    public void Clear()
    {
        lock (gate)
        {
            pending = null;
            results.Clear();
        }
    }
}

/// <summary>The desktop window's feed as RTF (fast to put into a RichTextBox in one go): time, tag, sender, text.</summary>
public static class DesktopRtf
{
    // colour table: 1 time (grey), 2 sender (gold), 3 text (light), 4 tag (muted), 5 own lines / tells (accent)
    private const string Header = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}{\colortbl;\red150\green142\blue128;\red230\green196\blue120;\red236\green232\blue224;\red170\green160\blue140;\red240\green150\blue190;}\f0";

    public static string Build(IReadOnlyList<ChatMessage> lines, int from, float fontPt, bool showTags)
    {
        var sb = new StringBuilder(64 + (lines.Count - from) * 80);
        sb.Append(Header).Append(@"\fs").Append(((int)Math.Round(fontPt * 2)).ToString(CultureInfo.InvariantCulture)).Append(' ');
        for (var i = Math.Max(0, from); i < lines.Count; i++)
        {
            var m = lines[i];
            var tell = m.Channel is ChatChannel.TellIncoming or ChatChannel.TellOutgoing;
            sb.Append(@"\cf1 ").Append(Escape(m.Time.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture))).Append(' ');
            if (showTags) sb.Append(@"\cf4 [").Append(Escape(Channels.ShortTag(m.Channel))).Append("] ");
            if (m.SenderName.Length > 0) sb.Append(@"\cf2 ").Append(Escape(m.SenderName)).Append(": ");
            sb.Append(tell ? @"\cf5 " : @"\cf3 ").Append(Escape(m.PlainText)).Append(@"\par ");
        }
        return sb.Append('}').ToString();
    }

    /// <summary>RTF-safe text: \ { } escaped, line breaks as \line, everything past ASCII as \uN? (signed 16-bit).</summary>
    public static string Escape(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length + 8);
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '\\': sb.Append(@"\\"); break;
                case '{': sb.Append(@"\{"); break;
                case '}': sb.Append(@"\}"); break;
                case '\n': sb.Append(@"\line "); break;
                case '\r': break;
                default:
                    if (ch < 0x20) break; // other control characters: dropped
                    if (ch < 0x80) sb.Append(ch);
                    else sb.Append(@"\u").Append(((short)ch).ToString(CultureInfo.InvariantCulture)).Append('?');
                    break;
            }
        }
        return sb.ToString();
    }
}
