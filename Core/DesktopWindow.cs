// 2026-12-06: the desktop window (an OS window inside the plugin, works with one monitor; not the ImGui pop-out).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PrimeChat.Core;

/// <summary>A line typed in the desktop window and confirmed with Enter, waiting for the framework thread.</summary>
public sealed record DesktopSend(int Id, SendChannel Channel, string? Target, string Text, long QueuedAtMs, long Revision = 0, long? Reply = null);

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
    private bool inFlight; // handed to the game's send queue; waiting for Complete
    private int nextId;

    /// <summary>A line is waiting to be sent.</summary>
    public bool Busy { get { lock (gate) return pending != null; } }

    /// <summary>Window thread: queue a confirmed line. False (nothing queued) while the previous one is still waiting.</summary>
    public bool TryQueue(SendChannel channel, string? target, string text, long nowMs, out int id, long revision = 0, long? reply = null)
    {
        lock (gate)
        {
            id = 0;
            if (pending != null) return false;
            id = ++nextId;
            pending = new DesktopSend(id, channel, target, text ?? "", nowMs, revision, reply);
            return true;
        }
    }

    /// <summary>
    /// Framework thread: hand the waiting line (if any) to <paramref name="send"/>. A result it returns is final (refused
    /// before the game saw it). Null means the line was queued for the game: it stays "in flight" (never handed over
    /// again) until <see cref="Complete"/> says whether the game took it or it was dropped (e.g. logout).
    /// </summary>
    public bool Drain(Func<DesktopSend, (bool Ok, string Message)?> send)
    {
        DesktopSend? p;
        lock (gate)
        {
            p = pending;
            if (p == null || inFlight) return false;
            inFlight = true;
        }
        (bool Ok, string Message)? r;
        try { r = send(p); }
        catch (Exception) { r = (false, "Something went wrong: not sent."); }
        if (r is { } final) Finish(p.Id, final.Ok, final.Message);
        return true;
    }

    /// <summary>Framework thread: the game took the in-flight line, or it was dropped. Ignored for a cleared line.</summary>
    public void Complete(int id, bool ok, string message) => Finish(id, ok, message);

    private void Finish(int id, bool ok, string message)
    {
        lock (gate)
        {
            if (pending == null || pending.Id != id) return; // cleared meanwhile (window closed): nobody to tell
            pending = null;
            inFlight = false;
            if (results.Count < 16) results.Enqueue((id, ok, message ?? ""));
        }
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
            inFlight = false;
            results.Clear();
        }
    }
}

/// <summary>Formatting options for <see cref="DesktopRtf.BuildFeed"/>.</summary>
public sealed class DesktopFeedStyle
{
    public float FontPt { get; init; } = 10f;
    public bool ShowTags { get; init; } = true;
    public bool ShowTimestamps { get; init; } = true;
    public bool Use24HourClock { get; init; } = true;
    public bool ShowSeconds { get; init; }
    /// <summary>Discord's text marks drawn as styling (bold, italic, underline, strikethrough), like the chat window.</summary>
    public bool TextMarks { get; init; } = true;
    public bool RpMode { get; init; }
    /// <summary>Colours the player picked for their own say and tell lines and for tell partners (null = none).</summary>
    public OwnColours? Own { get; init; }
    public IReadOnlyDictionary<ChatChannel, uint>? ColourOverrides { get; init; }
    /// <summary>Party and alliance members' names in their role colour, with the job's short name (Core.PartyTags). The
    /// box draws text only, so the icon choice shows the short name here.</summary>
    public PartyTagMode PartyTags { get; init; }
    public JobTable? Jobs { get; init; }
    /// <summary>Alliance lines show the sender's alliance ("(B) ", Core.AllianceLetters).</summary>
    public bool AllianceTags { get; init; }
    /// <summary>The width of a string in the box's font, in twips (the desktop window measures it). With it a grouped line's
    /// text starts right under the first line's text; without it (null) a grouped line is only indented.</summary>
    public Func<string, int>? MeasureTwips { get; init; }
}

/// <summary>The desktop window's feed as RTF (fast to put into a RichTextBox in one go): time, tag, sender, text.</summary>
public static class DesktopRtf
{
    // colour table: 1 time (grey), 2 sender (gold), 3 text (light), 4 tag (muted), 5 own lines / tells (accent)
    private const string Header = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}{\colortbl;\red150\green142\blue128;\red230\green196\blue120;\red236\green232\blue224;\red170\green160\blue140;\red240\green150\blue190;}\f0";
    // extended colour table for BuildFeed: 1 time, 2 sender, 3 fallback text, 4 tag/muted, 5 day divider, 6 unread marker; 7+ dynamic per-channel / segment colours
    private const string FeedHeaderPrefix = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}{\colortbl;\red150\green142\blue128;\red230\green196\blue120;\red236\green232\blue224;\red170\green160\blue140;\red210\green180\blue120;\red230\green175\blue90;";

    /// <summary>Where each line of a RichTextBox's text ends: the index of every '\n'. Measured (11 Dec 2026, the game's .NET
    /// 10.0.14, msftedit 10.0.26100.9949, a box set up as the desktop feed): \par comes back as '\n', \line as a vertical
    /// tab (0x0B), and the last \par as nothing. So a line break inside a message is not a line end here.</summary>
    public static int[] LineBreaks(string? boxText)
    {
        var breaks = new List<int>();
        var t = boxText ?? "";
        for (var i = 0; i < t.Length; i++) if (t[i] == '\n') breaks.Add(i);
        return breaks.ToArray();
    }

    /// <summary>The line a character of the box's text is on: the number of line ends before it (a line's own '\n' counts as
    /// part of that line). Indexes <see cref="BuildFeed"/>'s lineRows.</summary>
    public static int LineAt(int[] lineBreaks, int charIndex)
    {
        var at = Array.BinarySearch(lineBreaks, charIndex);
        return at >= 0 ? at : ~at;
    }

    /// <summary>How many line ends the RTF in <paramref name="rtf"/> from <paramref name="from"/> makes in the box: one per
    /// \par control word (a \line is a vertical tab there, see <see cref="LineBreaks"/>). Escaped backslashes and braces (\\, \{, \}) are text, not control words.</summary>
    private static int LineEnds(StringBuilder rtf, int from)
    {
        var n = 0;
        for (var i = from; i < rtf.Length; i++)
        {
            if (rtf[i] != '\\' || i + 1 >= rtf.Length) continue;
            var c = rtf[i + 1];
            if (!char.IsAsciiLetter(c)) { i++; continue; }   // \\ \{ \} \'xx: text, not a word
            var j = i + 1;
            while (j < rtf.Length && char.IsAsciiLetter(rtf[j])) j++;
            var len = j - i - 1;
            if (len == 3 && rtf[i + 1] == 'p' && rtf[i + 2] == 'a' && rtf[i + 3] == 'r') n++;
            i = j - 1;
        }
        return n;
    }

    /// <summary>The hover over the desktop feed: the sender of the row that ends line <paramref name="line"/> when it leaves its name
    /// off (an action line, <see cref="ActionLines.HidesName"/>, or a grouped line under the same sender's first line), else
    /// null. Who wrote a line without a name is one point of the mouse away.</summary>
    public static string? SenderTip(IReadOnlyList<ChatMessage> messages, IReadOnlyList<DisplayRow> rows, IReadOnlyList<int> lineRows,
        int line, bool textMarks, bool rpMode = false)
    {
        if ((uint)line >= (uint)lineRows.Count) return null;
        var r = lineRows[line];
        if ((uint)r >= (uint)rows.Count) return null;
        var row = rows[r];
        if (row.Kind != RowKind.Message || (uint)row.Index >= (uint)messages.Count) return null;
        var m = messages[row.Index];
        if (m == null || m.SenderName.Length == 0) return null;
        if (!ActionLines.HidesName(m, textMarks, rpMode) && row.ShowHeader) return null;
        return (m.Channel == ChatChannel.TellOutgoing ? ">> " : "") + m.SenderDisplay;
    }

    /// <summary>Where a grouped line's text starts, in twips: the width of its time, tag and sender as the first line of the
    /// group writes them (the same sender, so the same width). At most 5 inches, so a long name never pushes the text out.</summary>
    internal static int GroupIndentTwips(string timeText, string tagText, SenderPrefix who, Func<string, int> measure)
    {
        // measured in parts (time, tag, sender): each part repeats from line to line, so the measurer's cache holds them
        int w;
        try
        {
            w = (timeText.Length > 0 ? measure(timeText + " ") : 0)
                + (tagText.Length > 0 ? measure("[" + tagText + "] ") : 0)
                + measure(who.ToString());
        }
        catch (Exception) { w = 360; }
        return Math.Clamp(w, 0, 7200);
    }

    /// <summary>
    /// Renders <paramref name="rows"/> (built by <see cref="RowBuilder"/>) as RTF with per-channel colours, segment colours,
    /// italics, spam folding/hiding, day dividers, continuation indentation, and timestamp preferences.
    /// </summary>
    /// <param name="lineRows">When given, filled with the row index of each line end the box will show, in order: one per
    /// paragraph (a line break inside a message is not one, see <see cref="LineBreaks"/>). The hover uses it with
    /// <see cref="LineAt"/> to find the row under the mouse, see <see cref="SenderTip"/>.</param>
    public static string BuildFeed(IReadOnlyList<ChatMessage> messages, IReadOnlyList<DisplayRow> rows, int fromRow, DesktopFeedStyle? style = null,
        List<int>? lineRows = null)
    {
        lineRows?.Clear();
        style ??= new DesktopFeedStyle();
        var start = Math.Max(0, fromRow);
        var count = Math.Max(0, rows.Count - start);
        var halfPt = (int)Math.Round(Math.Clamp(style.FontPt, 6f, 48f) * 2f);
        var timeFmt = style.Use24HourClock
            ? (style.ShowSeconds ? "HH:mm:ss" : "HH:mm")
            : (style.ShowSeconds ? "h:mm:ss tt" : "h:mm tt");

        var palette = new Dictionary<uint, int>();
        var dynamicColors = new List<uint>();
        int ColorId(uint rgba)
        {
            var rgb = rgba & 0xFFFFFF00u;
            if (palette.TryGetValue(rgb, out var id)) return id;
            id = 7 + dynamicColors.Count;
            dynamicColors.Add(rgb);
            palette[rgb] = id;
            return id;
        }
        uint ChannelColor(ChatChannel ch) =>
            style.ColourOverrides != null && style.ColourOverrides.TryGetValue(ch, out var ov) && ov != 0
                ? ov
                : Channels.DefaultColor(ch);

        var body = new StringBuilder(64 + count * 96);
        for (var r = start; r < rows.Count; r++)
        {
            var row = rows[r];
            var rowStart = body.Length;
            switch (row.Kind)
            {
                case RowKind.DayDivider:
                    body.Append(@"\pard\cf5 --- ")
                        .Append(Escape(row.Day.ToString("dddd, d MMMM yyyy", CultureInfo.CurrentCulture)))
                        .Append(@" ---\par ");
                    break;

                case RowKind.UnreadMarker:
                    body.Append(@"\pard\cf6 --- New messages ---\par ");
                    break;

                case RowKind.FoldSummary:
                    body.Append(@"\pard\cf4 [")
                        .Append(row.Count.ToString(CultureInfo.InvariantCulture))
                        .Append(' ')
                        .Append(Escape(SpamClassifier.Describe(row.Category, row.Count)))
                        .Append(@"]\par ");
                    break;

                case RowKind.Message:
                {
                    if ((uint)row.Index >= (uint)messages.Count) break;
                    var m = messages[row.Index];
                    if (m == null) break;
                    var who = SenderPrefix.Of(m, style.TextMarks,
                        style.PartyTags == PartyTagMode.ColourAndIcon ? PartyTagMode.ColourAndJob : style.PartyTags, style.Jobs, style.AllianceTags, style.RpMode);
                    var timeText = style.ShowTimestamps ? m.Time.ToLocalTime().ToString(timeFmt, CultureInfo.InvariantCulture) : "";
                    var tagText = style.ShowTags ? Channels.ShortTag(m.Channel) : "";
                    if (row.ShowHeader)
                    {
                        body.Append(@"\pard");
                        if (style.ShowTimestamps) body.Append(@"\cf1 ").Append(Escape(timeText)).Append(' ');
                        if (style.ShowTags) body.Append(@"\cf4 [").Append(Escape(tagText)).Append("] ");
                        if (who.Shown && who.Party.Colour is { } roleRgba)
                        {
                            // a party member: the job in the role colour, the name too unless the player picked a colour
                            // for this line (then the name stays as on any line), then the separator as usual
                            var roleId = ColorId(roleRgba).ToString(CultureInfo.InvariantCulture);
                            body.Append(@"\cf2 ").Append(Escape(who.Lead + who.Alliance));
                            if (PartyTags.NameColour(who.Party, style.Own?.For(m)).HasValue)
                                body.Append(@"\cf").Append(roleId).Append(' ').Append(Escape(who.Job + who.Name));
                            else
                            {
                                if (who.Job.Length > 0) body.Append(@"\cf").Append(roleId).Append(' ').Append(Escape(who.Job));
                                body.Append(@"\cf2 ").Append(Escape(who.Name));
                            }
                            body.Append(@"\cf2 ").Append(Escape(who.Sep));
                        }
                        else if (who.Shown) body.Append(@"\cf2 ").Append(Escape(who.ToString()));
                    }
                    else if (style.MeasureTwips != null && who.Shown)
                    {
                        // a grouped line: time and tag as on the first line, the name left out. A tab stop where the first
                        // line's text starts (time, tag and name measured in the box's font) puts the text under it; wrapped
                        // lines hang there too.
                        var at = GroupIndentTwips(timeText, tagText, who, style.MeasureTwips).ToString(CultureInfo.InvariantCulture);
                        body.Append(@"\pard\fi-").Append(at).Append(@"\li").Append(at).Append(@"\tx").Append(at);
                        if (style.ShowTimestamps) body.Append(@"\cf1 ").Append(Escape(timeText)).Append(' ');
                        if (style.ShowTags) body.Append(@"\cf4 [").Append(Escape(tagText)).Append("] ");
                        body.Append(@"\tab");
                    }
                    else
                    {
                        body.Append(@"\pard\li360");
                    }

                    var chColId = ColorId(style.Own?.For(m) ?? ChannelColor(m.Channel)); // your own colours first (this PC only)
                    if (m.Segments.Count == 0)
                    {
                        body.Append(@"\cf").Append(chColId.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(Escape(m.PlainText));
                    }
                    else
                    {
                        // Discord's marks as RTF styling (Core.TextMarks); the game's own italics too
                        var on = MarkStyle.None;
                        var lastColId = -1;
                        var pieces = style.TextMarks ? TextMarks.Apply(m.Segments) : TextMarks.AsTyped(m.Segments);
                        foreach (var piece in pieces)
                        {
                            var seg = piece.Seg;
                            if (string.IsNullOrEmpty(piece.Text)) continue;
                            var segColId = seg.Color.HasValue && (seg.Color.Value & 0xFFu) > 0 ? ColorId(seg.Color.Value) : chColId;
                            var wrote = false;
                            if (segColId != lastColId)
                            {
                                body.Append(@"\cf").Append(segColId.ToString(CultureInfo.InvariantCulture));
                                lastColId = segColId;
                                wrote = true;
                            }
                            var want = piece.Style & (MarkStyle.Bold | MarkStyle.Italic | MarkStyle.Underline | MarkStyle.Strike);
                            if (want != on)
                            {
                                if ((want & MarkStyle.Bold) != (on & MarkStyle.Bold)) body.Append((want & MarkStyle.Bold) != 0 ? @"\b" : @"\b0");
                                if ((want & MarkStyle.Italic) != (on & MarkStyle.Italic)) body.Append((want & MarkStyle.Italic) != 0 ? @"\i" : @"\i0");
                                if ((want & MarkStyle.Underline) != (on & MarkStyle.Underline)) body.Append((want & MarkStyle.Underline) != 0 ? @"\ul" : @"\ul0");
                                if ((want & MarkStyle.Strike) != (on & MarkStyle.Strike)) body.Append((want & MarkStyle.Strike) != 0 ? @"\strike" : @"\strike0");
                                on = want;
                                wrote = true;
                            }
                            if (wrote) body.Append(' ');
                            body.Append(Escape(piece.Text));
                        }
                        if ((on & MarkStyle.Bold) != 0) body.Append(@"\b0");
                        if ((on & MarkStyle.Italic) != 0) body.Append(@"\i0");
                        if ((on & MarkStyle.Underline) != 0) body.Append(@"\ul0");
                        if ((on & MarkStyle.Strike) != 0) body.Append(@"\strike0");
                    }
                    body.Append(@"\par ");
                    break;
                }
            }
            if (lineRows != null) for (var k = LineEnds(body, rowStart); k > 0; k--) lineRows.Add(r);
        }

        var result = new StringBuilder(FeedHeaderPrefix.Length + dynamicColors.Count * 22 + body.Length + 32);
        result.Append(FeedHeaderPrefix);
        foreach (var rgb in dynamicColors)
        {
            result.Append(@"\red").Append(((rgb >> 24) & 0xFFu).ToString(CultureInfo.InvariantCulture))
                  .Append(@"\green").Append(((rgb >> 16) & 0xFFu).ToString(CultureInfo.InvariantCulture))
                  .Append(@"\blue").Append(((rgb >> 8) & 0xFFu).ToString(CultureInfo.InvariantCulture))
                  .Append(';');
        }
        result.Append(@"}\f0\fs").Append(halfPt.ToString(CultureInfo.InvariantCulture)).Append(' ')
              .Append(body)
              .Append('}');
        return result.ToString();
    }

    public static string Build(IReadOnlyList<ChatMessage> lines, int from, float fontPt, bool showTags)
    {
        var start = Math.Max(0, from);
        var count = Math.Max(0, lines.Count - start);
        var sb = new StringBuilder(64 + count * 80);
        sb.Append(Header).Append(@"\fs").Append(((int)Math.Round(fontPt * 2)).ToString(CultureInfo.InvariantCulture)).Append(' ');
        for (var i = start; i < lines.Count; i++)
        {
            var m = lines[i];
            var tell = Channels.IsTell(m.Channel);
            sb.Append(@"\cf1 ").Append(Escape(m.Time.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture))).Append(' ');
            if (showTags) sb.Append(@"\cf4 [").Append(Escape(Channels.ShortTag(m.Channel))).Append("] ");
            if (m.SenderName.Length > 0)
            {
                var who = Escape(m.SenderDisplay);
                if (m.Channel == ChatChannel.TellOutgoing)
                    sb.Append(@"\cf2 >> ").Append(who).Append(": ");
                else if (m.Channel is ChatChannel.TellIncoming or ChatChannel.GmTell)
                    sb.Append(@"\cf2 ").Append(who).Append(" >> ");
                else if (m.Channel is ChatChannel.CustomEmote or ChatChannel.StandardEmote)
                    sb.Append(@"\cf2 ").Append(who).Append(' ');
                else
                    sb.Append(@"\cf2 ").Append(who).Append(": ");
            }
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

/// <summary>The desktop window's send channel for a tab: a tell tab -> a tell to that person; otherwise the first channel
/// (in picker order: Say, Yell, Shout, Party, ... Free Company, ... LS1 ...) that the tab shows and that can be sent to.
/// Null when the tab shows nothing that can be sent to (a System / Loot tab): the current channel stays.</summary>
public static class DesktopChannels
{
    public static (SendChannel Channel, string? Target)? ForTab(IReadOnlyCollection<ChatChannel>? channels, string? tellPartner, SendChannel? preferred = null)
    {
        if (!string.IsNullOrWhiteSpace(tellPartner)) return (SendChannel.Tell, tellPartner.Trim());
        if (channels == null || channels.Count == 0) return null;
        var have = new HashSet<SendChannel>();
        foreach (var c in channels)
            if (SendChannels.FromIncoming(c) is { } s) have.Add(s);
        if (preferred is { } p && p != SendChannel.Tell && have.Contains(p)) return (p, null);
        foreach (var s in SendChannels.All)
            if (have.Contains(s)) return (s, null);
        return null;
    }
}
