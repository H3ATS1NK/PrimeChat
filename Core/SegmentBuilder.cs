// Pure. See docs/dev/DESIGN.md §4.3.
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace PrimeChat.Core;

/// <summary>
/// Turns a flat stream of "payload events" into Segments. The bridge (B) walks the SeString payloads and calls
/// these methods in order; all the state-machine logic (colour stack, link spans, URL detection) lives here so it is
/// testable offline. Not thread-safe; use one instance per message (or Reset()).
///
/// Rules (A implements, tests cover):
///  - Text() appends to the current run; a run is split whenever colour, italic or link changes.
///  - PushColor/PopColor form one stack, as the game's own: UIForeground (&lt;colortype&gt;) on/off and the game's
///    &lt;color&gt; chunk (Chunk(), Core.SeColors) push and pop the same stack. PushChannelColor pushes "the line's channel
///    colour" for a colour that cannot be read, so the pop that closes it stays balanced. PopColor on an empty stack is
///    ignored.
///  - BeginLink starts a link; every Text until EndLink belongs to it (same LinkInfo instance).
///    BeginLink while a link is open closes the previous one first. EndLink without a link is ignored.
///    A link with no text at all produces no segment. Unterminated links end at Build().
///  - URL detection runs on text that is NOT inside another link: http(s)://… and www.… become LinkKind.Url
///    segments (www. gets "https://" prepended in LinkInfo.Url; the display text is unchanged). Trailing
///    punctuation ".,;:!?)]}'\"" is not part of the URL. Only http and https are ever produced.
///  - Icon(id): an icon that means something in a chat line becomes a muted word in brackets ("[Tank]", Core.IconWords);
///    any other icon is dropped. NewLine() appends "\n".
///  - Empty-text segments are never emitted; adjacent runs with identical style are merged.
/// All members never throw.
/// </summary>
public sealed class SegmentBuilder
{
    private readonly struct Run
    {
        public Run(string text, uint? color, bool italic, LinkInfo? link, uint inlineIcon = 0)
        { Text = text; Color = color; Italic = italic; Link = link; InlineIcon = inlineIcon; }
        public readonly string Text;
        public readonly uint? Color;
        public readonly bool Italic;
        public readonly LinkInfo? Link;
        public readonly uint InlineIcon;
    }

    /// <summary>When true, preserves graphic icon ids (Core.GfdAtlas) on emitted segments alongside fallback text.</summary>
    public bool KeepGraphicIcons { get; set; }

    private readonly List<Run> runs = new();
    private readonly List<uint?> colors = new(); // null: the line's channel colour
    private readonly StringBuilder current = new();
    private uint? curColor;
    private bool curItalic;
    private LinkInfo? curLink;
    private bool italic;
    private LinkInfo? link;

    public void Reset()
    {
        runs.Clear();
        colors.Clear();
        current.Clear();
        curColor = null; curItalic = false; curLink = null;
        italic = false; link = null;
    }

    public void Text(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        uint? color = colors.Count > 0 ? colors[^1] : null;
        if (current.Length > 0 && (curColor != color || curItalic != italic || !ReferenceEquals(curLink, link)))
            FlushCurrent();
        if (current.Length == 0) { curColor = color; curItalic = italic; curLink = link; }
        current.Append(text);
    }

    public void PushColor(uint rgba) => colors.Add(rgba);

    /// <summary>A colour Prime Chat cannot read: the text under it keeps the line's channel colour, and the stack stays
    /// balanced for the pop that closes it.</summary>
    public void PushChannelColor() => colors.Add(null);

    /// <summary>
    /// A raw chunk the bridge has no payload class for (Dalamud's RawPayload.Data). The game's &lt;color&gt; chunk pushes or
    /// pops the colour stack (<see cref="SeColors"/>); anything else is ignored. True when it was a colour chunk.
    /// </summary>
    public bool Chunk(ReadOnlySpan<byte> chunk)
    {
        switch (SeColors.Read(chunk, out var rgba))
        {
            case ColorChange.Push: colors.Add(rgba); return true;
            case ColorChange.PushChannel: colors.Add(null); return true;
            case ColorChange.PushSame: colors.Add(colors.Count > 0 ? colors[^1] : null); return true;
            case ColorChange.Pop: PopColor(); return true;
            default: return false;
        }
    }

    public void PopColor()
    {
        if (colors.Count > 0) colors.RemoveAt(colors.Count - 1);
    }

    public void Italic(bool on) => italic = on;

    public void BeginLink(LinkInfo link)
    {
        // A new link (or a "None" link such as another plugin's) ends the previous one. Kind None = plain text.
        this.link = link is { Kind: not LinkKind.None } ? link : null;
    }

    public void EndLink() => link = null;

    /// <summary>A game icon in the text: a muted word in brackets when it means something in a chat line (<see cref="IconWords"/>),
    /// else nothing.</summary>
    public void Icon(uint iconId)
    {
        if (KeepGraphicIcons)
        {
            if (iconId == 0 || iconId > 255) return;
            FlushCurrent();
            var w = IconWords.For(iconId);
            var fallback = w != null ? "[" + w + "]" : "";
            var col = w != null ? IconWords.Rgba : (colors.Count > 0 ? colors[^1] : null);
            runs.Add(new Run(fallback, col, italic, link, iconId));
            return;
        }
        var word = IconWords.For(iconId);
        if (word == null) return;
        PushColor(IconWords.Rgba);
        Text("[" + word + "]");
        PopColor();
    }

    /// <summary>The game's auto-translate open/close brackets (E040 green, E041 red) matching FFXIV chat.</summary>
    public const char AutoTranslateOpen = '\uE040';
    public const char AutoTranslateClose = '\uE041';
    public const uint AutoTranslateOpenColor = 0x38D65EFF;
    public const uint AutoTranslateCloseColor = 0xFF5252FF;
    private const string AutoTranslateIconOpen = "<icon(54)>";
    private const string AutoTranslateIconClose = "<icon(55)>";

    /// <summary>An auto-translate phrase: green open bracket, body text in current colour, red close bracket.</summary>
    public void AutoTranslate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var span = text.AsSpan();
        if (span.Length > 0 && span[0] == AutoTranslateOpen) span = span.Slice(1);
        if (span.Length > 0 && span[^1] == AutoTranslateClose) span = span.Slice(0, span.Length - 1);
        // Dalamud hands the phrase over as "<open> text <close>": the spaces are not part of the phrase
        span = span.Trim();
        // A phrase from another sheet (a job, a place, an action) can arrive with the game's bracket icons written out
        // as "<icon(54)>text<icon(55)>": the brackets are drawn here, so those words are dropped
        if (span.StartsWith(AutoTranslateIconOpen, StringComparison.Ordinal)) span = span.Slice(AutoTranslateIconOpen.Length);
        if (span.EndsWith(AutoTranslateIconClose, StringComparison.Ordinal)) span = span.Slice(0, span.Length - AutoTranslateIconClose.Length);
        var inner = span.Trim().ToString();
        if (inner.Length == 0) return;
        PushColor(AutoTranslateOpenColor);
        Text(AutoTranslateOpen.ToString());
        PopColor();
        Text(inner);
        PushColor(AutoTranslateCloseColor);
        Text(AutoTranslateClose.ToString());
        PopColor();
    }

    public void NewLine() => Text("\n");

    /// <summary>Returns the finished segments (a new list) and resets the builder.</summary>
    public IReadOnlyList<Segment> Build()
    {
        List<Segment> result;
        try
        {
            FlushCurrent();
            result = new List<Segment>(runs.Count + 2);
            foreach (var r in runs)
            {
                if (r.InlineIcon != 0)
                {
                    result.Add(new Segment { Text = r.Text, Color = r.Color, Italic = r.Italic, Link = r.Link, InlineIcon = r.InlineIcon });
                    continue;
                }
                if (r.Link != null) { Emit(result, r.Text, r.Color, r.Italic, r.Link); continue; }
                var urls = UrlDetector.Find(r.Text);
                if (urls.Count == 0) { Emit(result, r.Text, r.Color, r.Italic, null); continue; }
                var pos = 0;
                foreach (var u in urls)
                {
                    if (u.Start > pos) Emit(result, r.Text.Substring(pos, u.Start - pos), r.Color, r.Italic, null);
                    Emit(result, r.Text.Substring(u.Start, u.Length), r.Color, r.Italic, LinkInfo.ForUrl(u.Url));
                    pos = u.Start + u.Length;
                }
                if (pos < r.Text.Length) Emit(result, r.Text.Substring(pos), r.Color, r.Italic, null);
            }
        }
        catch (Exception)
        {
            // Never throw into the chat handler: fall back to the plain text.
            var sb = new StringBuilder();
            foreach (var r in runs) sb.Append(r.Text);
            result = new List<Segment>();
            if (sb.Length > 0) result.Add(Segment.Plain(sb.ToString()));
        }
        Reset();
        return result;
    }

    private static void Emit(List<Segment> into, string text, uint? color, bool italic, LinkInfo? link)
    {
        if (text.Length == 0) return;
        if (into.Count > 0)
        {
            var last = into[^1];
            if (last.InlineIcon == 0 && last.Color == color && last.Italic == italic && ReferenceEquals(last.Link, link))
            {
                into[^1] = new Segment { Text = last.Text + text, Color = color, Italic = italic, Link = link };
                return;
            }
        }
        into.Add(new Segment { Text = text, Color = color, Italic = italic, Link = link });
    }

    private void FlushCurrent()
    {
        if (current.Length == 0) return;
        var text = current.ToString();
        current.Clear();
        if (runs.Count > 0)
        {
            var last = runs[^1];
            if (last.InlineIcon == 0 && last.Color == curColor && last.Italic == curItalic && ReferenceEquals(last.Link, curLink))
            {
                runs[^1] = new Run(last.Text + text, curColor, curItalic, curLink);
                return;
            }
        }
        runs.Add(new Run(text, curColor, curItalic, curLink));
    }
}

/// <summary>URL finder used by SegmentBuilder; exposed for tests and for the UI's "copy link".</summary>
public static class UrlDetector
{
    /// <summary>A found URL: [Start, Start+Length) in the input; Url is normalised (scheme added for www.).</summary>
    public readonly record struct Match(int Start, int Length, string Url);

    // Start: "http://", "https://" or "www." not preceded by a letter/digit. Body: anything but whitespace, quotes,
    // angle brackets and the game's private-use glyphs (U+E000..U+F8FF).
    private static readonly Regex Pattern = new(
        @"(?<![\p{L}\p{N}_])(?:https?://|www\.)[^\s<>""「」『』【】〔〕《》〈〉" + (char)0xE000 + "-" + (char)0xF8FF + "]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    private const string TrailingPunctuation = ".,;:!?)]}'\"。、！？）］｝";

    /// <summary>All URLs in text, left to right, non-overlapping. Never throws; returns empty on null/empty.</summary>
    public static IReadOnlyList<Match> Find(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<Match>();
        // Cheap pre-check: most chat lines have no URL at all.
        if (text.IndexOf("http", StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf("www.", StringComparison.OrdinalIgnoreCase) < 0)
            return Array.Empty<Match>();
        List<Match>? found = null;
        try
        {
            for (var m = Pattern.Match(text); m.Success; m = m.NextMatch())
            {
                var len = TrimTrailing(text, m.Index, m.Length);
                if (len <= 0) continue;
                var raw = text.Substring(m.Index, len);
                var url = raw.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + raw : raw;
                if (!IsSafeToOpen(url)) continue;
                // "http://" alone, or "www." with nothing usable after it, is not a link.
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Host.Length == 0) continue;
                (found ??= new List<Match>()).Add(new Match(m.Index, len, url));
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Keep what was found so far.
        }
        catch (Exception)
        {
            return Array.Empty<Match>();
        }
        return found is null ? Array.Empty<Match>() : found;
    }

    private static int TrimTrailing(string text, int start, int length)
    {
        while (length > 0)
        {
            var c = text[start + length - 1];
            if (TrailingPunctuation.IndexOf(c) < 0) break;
            // Keep a closing bracket that closes one opened inside the URL: https://en.wikipedia.org/wiki/Foo_(bar)
            if (c is ')' or ']' or '}' or '）' or '］' or '｝')
            {
                var open = c switch
                {
                    ')' => '(',
                    ']' => '[',
                    '}' => '{',
                    '）' => '（',
                    '］' => '［',
                    _ => '｛',
                };
                int opens = 0, closes = 0;
                for (var i = start; i < start + length; i++)
                {
                    if (text[i] == open) opens++;
                    else if (text[i] == c) closes++;
                }
                if (opens >= closes) break;
            }
            length--;
        }
        return length;
    }

    /// <summary>True only for absolute http/https URLs with a host (the only kind the UI will offer to open).</summary>
    public static bool IsSafeToOpen(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && u.Host.Length > 0;

    /// <summary>
    /// What the confirm popup shows and what is opened. asciiHost is the punycode form (IdnHost: "xn--pple-43d.com" for
    /// a lookalike "аpple.com" with a Cyrillic а), unicodeHost the form the text showed; IsInternational when they
    /// differ. openUrl is the normalised absolute URL with the punycode host (never the raw chat text). False when the
    /// URL is not safe to open. Never throws.
    /// </summary>
    public static bool TryPrepare(string? url, out string openUrl, out string asciiHost, out string unicodeHost)
    {
        openUrl = asciiHost = unicodeHost = "";
        try
        {
            if (!IsSafeToOpen(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
            unicodeHost = u.Host;
            asciiHost = u.IdnHost;
            if (string.IsNullOrEmpty(asciiHost)) return false;
            var b = new UriBuilder(u) { Host = asciiHost };
            openUrl = b.Uri.AbsoluteUri;
            return IsSafeToOpen(openUrl);
        }
        catch (Exception)
        {
            openUrl = asciiHost = unicodeHost = "";
            return false;
        }
    }

    /// <summary>True when the host contains non-ASCII characters (shown differently from what will be visited).</summary>
    public static bool IsInternational(string asciiHost, string unicodeHost) =>
        !string.Equals(asciiHost, unicodeHost, StringComparison.OrdinalIgnoreCase);
}
