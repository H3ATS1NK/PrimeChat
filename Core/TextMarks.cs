// 0.2.1 (the owner, 2026-12-11: "the same formatting in our chat as discord"). Pure; display only.
using System;
using System.Collections.Generic;
using System.Text;

namespace PrimeChat.Core;

/// <summary>How a piece of a chat line is drawn. Flags combine (bold italic, underline strikethrough...).</summary>
[Flags]
public enum MarkStyle : byte
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
    Strike = 8,
    /// <summary>`Backticks` and what they hold: drawn as typed, backticks kept, nothing inside styled.</summary>
    Code = 16,
}

/// <summary>
/// A piece of a chat line ready to draw: Text is a run of consecutive characters of the message's PlainText starting at
/// RawStart (hidden marks are never inside a piece), from segment Seg, with the style the marks give it.
/// </summary>
public readonly record struct MarkPiece(Segment Seg, int RawStart, string Text, MarkStyle Style);

/// <summary>
/// Discord's text marks, shown as styling. The message itself (store, history, search, copy, what was sent) keeps the
/// marks: this only decides how a line is drawn.
///
/// Rules (Discord's published formatting help, with the owner's words where they differ):
///  - `code`: shown as typed, backticks and all, and nothing inside is styled (players type a backtick for an
///    apostrophe: "don`t" never loses a letter). Runs of backticks close with a run of the same length.
///  - *x*, **x**, ***x***: bold (the owner: one star is bold here). A closer must be the same run length. 4+ stars: as typed.
///  - _x_ italic, __x__ underline, ~~x~~ strikethrough. A single ~ and 3+ underscores or tildes: as typed.
///  - An opener is followed by a non-space, a closer follows a non-space: "2 * 3" stays as typed. An underscore opens
///    only before a letter, a digit or another mark, closes only after one (or after . ! ?), and never inside a word
///    (snake_case_name), so kaomoji keep their underscores: >_< ^_^ -_- ;_; ._.
///  - A span with no letter or digit inside prints as typed ("omg *_*").
///  - The first fitting closer wins; marks of another kind opened in between and not closed print as typed. Different
///    marks nest (**_x_** is bold italic). Unmatched marks print as typed.
///  - "x" and “x”: italic, the quotation marks kept (the owner: what a character says). Unclosed: nothing.
///  - \* (backslash before a mark) shows the mark itself, the backslash hidden. A backslash before anything that would
///    not have been a mark stays (the shrug's arm in ¯\_(ツ)_/¯, "\\(^o^)//").
///  - Links (items, maps, players, auto-translate, web addresses) end a stretch: no mark pairs into, out of or across one,
///    and a link's own text is never styled or hidden.
/// </summary>
public static class TextMarks
{
    private const string Escapable = "*_~`\"";

    private enum Kind : byte { Star, Under, Tilde, Quote, CurlyQuote }

    private struct Token
    {
        public Kind Kind;
        public int Pos;
        public int Len;
        public bool CanOpen;
        public bool CanClose;
    }

    /// <summary>
    /// The visible pieces of a whole message. A link segment is one piece, unstyled. Consecutive non-link segments are
    /// parsed together (a colour change inside a line does not stop a mark), then cut back at segment boundaries.
    /// </summary>
    public static List<MarkPiece> Apply(IReadOnlyList<Segment>? segments)
    {
        var result = new List<MarkPiece>();
        if (segments == null) return result;
        var raw = 0;
        var i = 0;
        while (i < segments.Count)
        {
            var seg = segments[i];
            if (seg.Link != null || seg.InlineIcon != 0)
            {
                if (seg.Text.Length > 0 || seg.InlineIcon != 0) result.Add(new MarkPiece(seg, raw, seg.Text, GameItalic(seg)));
                raw += seg.Text.Length;
                i++;
                continue;
            }
            // a stretch of text segments
            var j = i;
            var sb = new StringBuilder();
            while (j < segments.Count && segments[j].Link == null && segments[j].InlineIcon == 0) { sb.Append(segments[j].Text); j++; }
            var text = sb.ToString();
            var spans = Parse(text);
            // cut each span at segment boundaries
            var segStart = 0;
            var k = i;
            foreach (var (start, length, style) in spans)
            {
                var pos = start;
                var end = start + length;
                while (pos < end)
                {
                    while (k < j && segStart + segments[k].Text.Length <= pos) { segStart += segments[k].Text.Length; k++; }
                    if (k >= j) break;
                    var segEnd = segStart + segments[k].Text.Length;
                    var take = Math.Min(end, segEnd) - pos;
                    result.Add(new MarkPiece(segments[k], raw + pos, text.Substring(pos, take), style | GameItalic(segments[k])));
                    pos += take;
                }
            }
            raw += text.Length;
            i = j;
        }
        return result;
    }

    /// <summary>
    /// Parses one stretch of plain text. Returns the visible spans (start, length in the text, style) in order; hidden
    /// marks are the gaps between them. A text without marks returns one span with MarkStyle.None.
    /// </summary>
    public static List<(int Start, int Length, MarkStyle Style)> Parse(string? text)
    {
        var spans = new List<(int, int, MarkStyle)>();
        if (string.IsNullOrEmpty(text)) return spans;
        var n = text.Length;
        if (text.IndexOfAny(MarkChars) < 0) { spans.Add((0, n, MarkStyle.None)); return spans; }

        var hidden = new bool[n];
        var literal = new bool[n]; // escaped or inside code: never a mark
        var style = new MarkStyle[n];

        // 1. code spans and escapes, left to right
        for (var i = 0; i < n; i++)
        {
            var c = text[i];
            if (literal[i]) continue;
            if (c == '\\' && i + 1 < n && Escapable.IndexOf(text[i + 1]) >= 0 && CouldMark(text, i + 1))
            {
                hidden[i] = true;
                literal[i] = true;
                literal[i + 1] = true;
                i++;
                continue;
            }
            if (c == '`')
            {
                var run = RunLength(text, i, '`');
                var close = FindBacktickRun(text, i + run, run);
                if (close > i + run)
                {
                    // shown as typed, backticks kept: a backtick typed for an apostrophe ("don`t") never hides a letter
                    for (var p = i; p < close + run; p++) { literal[p] = true; style[p] |= MarkStyle.Code; }
                    i = close + run - 1;
                }
                else
                {
                    for (var p = i; p < i + run; p++) literal[p] = true; // unmatched backticks print as typed
                    i += run - 1;
                }
            }
        }

        // 2. delimiter tokens
        var tokens = new List<Token>();
        for (var i = 0; i < n; i++)
        {
            if (literal[i]) continue;
            var c = text[i];
            if (c == '*' || c == '_' || c == '~')
            {
                var run = 1;
                while (i + run < n && text[i + run] == c && !literal[i + run]) run++;
                var ok = c switch { '*' => run <= 3, '_' => run <= 2, _ => run == 2 };
                if (ok)
                {
                    var prev = i > 0 ? text[i - 1] : ' ';
                    var next = i + run < n ? text[i + run] : ' ';
                    var canOpen = i + run < n && !char.IsWhiteSpace(next);
                    var canClose = i > 0 && !char.IsWhiteSpace(prev);
                    // a line written as one star span may have a space before its closing star ("*She would walk away *", the
                    // owner's own example): a star run that ends the text closes when the text starts with a star
                    if (c == '*' && !canClose && i > 0 && OnlySpaceFrom(text, i + run) && StartsWithStar(text)) canClose = true;
                    if (c == '_')
                    {
                        // never inside a word (snake_case_name); opens only before a letter, a digit or another mark and
                        // closes only after one (or after . ! ?), so kaomoji keep their underscores: >_< ^_^ -_- ;_;
                        if (char.IsLetterOrDigit(prev) && i > 0) canOpen = false;
                        if (char.IsLetterOrDigit(next) && i + run < n) canClose = false;
                        if (!UnderMayOpenBefore(next)) canOpen = false;
                        if (!UnderMayCloseAfter(prev)) canClose = false;
                    }
                    if (canOpen || canClose)
                        tokens.Add(new Token { Kind = c == '*' ? Kind.Star : c == '_' ? Kind.Under : Kind.Tilde, Pos = i, Len = run, CanOpen = canOpen, CanClose = canClose });
                }
                i += run - 1;
                continue;
            }
            if (c == '"')
            {
                var prev = i > 0 ? text[i - 1] : ' ';
                var next = i + 1 < n ? text[i + 1] : ' ';
                var canOpen = i + 1 < n && !char.IsWhiteSpace(next) && !char.IsLetterOrDigit(prev);
                var canClose = i > 0 && !char.IsWhiteSpace(prev) && !char.IsLetterOrDigit(next);
                if (canOpen || canClose) tokens.Add(new Token { Kind = Kind.Quote, Pos = i, Len = 1, CanOpen = canOpen, CanClose = canClose });
                continue;
            }
            if (c == '“' && i + 1 < n && !char.IsWhiteSpace(text[i + 1]))
                tokens.Add(new Token { Kind = Kind.CurlyQuote, Pos = i, Len = 1, CanOpen = true });
            else if (c == '”' && i > 0 && !char.IsWhiteSpace(text[i - 1]))
                tokens.Add(new Token { Kind = Kind.CurlyQuote, Pos = i, Len = 1, CanClose = true });
        }

        // 3. pair them: a closer takes the nearest open token of its kind and length; openers above it are dropped
        var stack = new List<Token>();
        foreach (var t in tokens)
        {
            if (t.CanClose)
            {
                var found = -1;
                for (var s = stack.Count - 1; s >= 0; s--)
                {
                    var o = stack[s];
                    if (o.Kind == t.Kind && o.Len == t.Len && t.Pos > o.Pos + o.Len) { found = s; break; }
                }
                if (found >= 0 && (t.Kind is Kind.Quote or Kind.CurlyQuote || HasLetterOrDigit(text, stack[found].Pos + stack[found].Len, t.Pos)))
                {
                    var o = stack[found];
                    stack.RemoveRange(found, stack.Count - found);
                    Mark(o, t, hidden, style);
                    continue;
                }
            }
            if (t.CanOpen) stack.Add(t);
        }

        // 4. visible spans
        var startIdx = -1;
        var cur = MarkStyle.None;
        for (var i = 0; i < n; i++)
        {
            if (hidden[i])
            {
                if (startIdx >= 0) { spans.Add((startIdx, i - startIdx, cur)); startIdx = -1; }
                continue;
            }
            if (startIdx >= 0 && style[i] != cur) { spans.Add((startIdx, i - startIdx, cur)); startIdx = -1; }
            if (startIdx < 0) { startIdx = i; cur = style[i]; }
        }
        if (startIdx >= 0) spans.Add((startIdx, n - startIdx, cur));
        return spans;
    }

    private static bool OnlySpaceFrom(string text, int from)
    {
        for (var p = from; p < text.Length; p++) if (!char.IsWhiteSpace(text[p])) return false;
        return true;
    }

    private static bool StartsWithStar(string text)
    {
        foreach (var ch in text) if (!char.IsWhiteSpace(ch)) return ch == '*';
        return false;
    }

    /// <summary>The game's own italics (EmphasisItalic in the message), drawn the same way as _italic_.</summary>
    private static MarkStyle GameItalic(Segment s) => s.Italic ? MarkStyle.Italic : MarkStyle.None;

    /// <summary>The message as typed, marks and all: one piece per segment (the "text marks" setting off).</summary>
    public static List<MarkPiece> AsTyped(IReadOnlyList<Segment>? segments)
    {
        var result = new List<MarkPiece>();
        if (segments == null) return result;
        var raw = 0;
        foreach (var s in segments)
        {
            if (s.Text.Length > 0 || s.InlineIcon != 0) result.Add(new MarkPiece(s, raw, s.Text, GameItalic(s)));
            raw += s.Text.Length;
        }
        return result;
    }

    private static readonly char[] MarkChars = { '*', '_', '~', '`', '\\', '"', '“', '”' };

    private static void Mark(Token open, Token close, bool[] hidden, MarkStyle[] style)
    {
        var add = open.Kind switch
        {
            Kind.Star => MarkStyle.Bold,
            Kind.Under => open.Len == 2 ? MarkStyle.Underline : MarkStyle.Italic,
            Kind.Tilde => MarkStyle.Strike,
            _ => MarkStyle.Italic,
        };
        if (open.Kind is Kind.Quote or Kind.CurlyQuote)
        {
            // speech: the quotation marks stay and are italic with the words
            for (var p = open.Pos; p <= close.Pos; p++) style[p] |= add;
            return;
        }
        for (var p = open.Pos; p < open.Pos + open.Len; p++) hidden[p] = true;
        for (var p = close.Pos; p < close.Pos + close.Len; p++) hidden[p] = true;
        for (var p = open.Pos + open.Len; p < close.Pos; p++) style[p] |= add;
    }

    /// <summary>Could the character at j start or end a mark if no backslash stood before it? Only then does a backslash
    /// before it hide itself ("\*" shows "*"; the shrug's "\_(" keeps its backslash).</summary>
    private static bool CouldMark(string text, int j)
    {
        var c = text[j];
        if (c == '~') return j + 1 < text.Length && text[j + 1] == '~';
        if (c != '_') return true; // a star, backtick or quotation mark after a backslash can always pair
        var r = RunLength(text, j, '_');
        // as an opener (a letter after it) or as a closer (a letter before the backslash)
        return r <= 2 && ((j + r < text.Length && UnderMayOpenBefore(text[j + r])) || (j >= 2 && UnderMayCloseAfter(text[j - 2])));
    }

    private const string MarkNeighbours = "*~\"“”";

    private static bool UnderMayOpenBefore(char next) => char.IsLetterOrDigit(next) || MarkNeighbours.IndexOf(next) >= 0;

    private static bool UnderMayCloseAfter(char prev) => char.IsLetterOrDigit(prev) || MarkNeighbours.IndexOf(prev) >= 0 || prev is '.' or '!' or '?';

    private static bool HasLetterOrDigit(string text, int from, int to)
    {
        for (var i = from; i < to; i++) if (char.IsLetterOrDigit(text[i])) return true;
        return false;
    }

    private static int RunLength(string s, int i, char c)
    {
        var r = 0;
        while (i + r < s.Length && s[i + r] == c) r++;
        return r;
    }

    /// <summary>Start of the next run of exactly 'len' backticks at or after 'from', or -1.</summary>
    private static int FindBacktickRun(string s, int from, int len)
    {
        var i = from;
        while (i < s.Length)
        {
            if (s[i] == '`')
            {
                var r = RunLength(s, i, '`');
                if (r == len) return i;
                i += r;
            }
            else i++;
        }
        return -1;
    }

    /// <summary>The visible text of a stretch (what a reader sees once the marks are hidden). For tests and plain copies of the look.</summary>
    public static string Visible(string text)
    {
        var sb = new StringBuilder();
        foreach (var (s, l, _) in Parse(text)) sb.Append(text, s, l);
        return sb.ToString();
    }
}

/// <summary>
/// 2026-12-11 (the owner: "* would indicate an emote without character name first"; at 13:37, after seeing the name after
/// it: "It puts character name behind asterix emotes all the time"). An action line is a player's say, party, alliance,
/// FC, linkshell, novice or tell line that is wholly one star span ("*She would walk away*", also "*She would walk away *"):
/// Prime Chat draws it in bold with no name, before it or after it, and never folds it under an earlier line. In the chat
/// window the line's right-click menu carries the player's menu; in the desktop window pointing at it names the player. A line that only starts with a star ("*waves* see you") holds speech too and
/// keeps its name. A custom emote (/em, also /me in say) is not an action line: it reads "Name text".
/// </summary>
public static class ActionLines
{
    public static bool IsAction(ChatMessage? m)
    {
        if (m == null || m.SenderName.Length == 0 || !IsActionChannel(m.Channel)) return false;
        foreach (var s in m.Segments) if (s.Link != null) return false;
        return IsActionText(m.PlainText);
    }

    /// <summary>The speech channels where a line in single stars is the emote itself: say, party, alliance, FC, linkshells, PvP
    /// team, the novice network, tells. Not shout or yell (a crowd needs the name), not GM lines, not the game's own emotes (they read
    /// "Name text"). Hydra 3's decision from the owner's words (2026-12-11), which were about asterisk emotes only.</summary>
    public static bool IsActionChannel(ChatChannel c) =>
        Channels.IsPlayerChat(c) && (ushort)c is not (>= 80 and <= 94)
        && c is not (ChatChannel.CustomEmote or ChatChannel.StandardEmote or ChatChannel.Shout or ChatChannel.Yell);

    /// <summary>True when a window leaves the name off this line: an action line, with text marks on (off, every line shows
    /// as typed, name first). Both windows ask this one rule.</summary>
    public static bool HidesName(ChatMessage m, bool textMarks) => textMarks && m.IsActionLine;

    /// <summary>True when the trimmed text is wholly one span in single stars: every visible letter bold, the first and last
    /// star hidden. "**bold**" and "***bold***" lines are bold text, not emotes: they keep the name.</summary>
    public static bool IsActionText(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length < 3 || t[0] != '*' || t[1] == '*' || t[^1] != '*' || t[^2] == '*') return false;
        var spans = TextMarks.Parse(t);
        if (spans.Count == 0) return false;
        foreach (var (_, _, style) in spans) if ((style & MarkStyle.Bold) == 0) return false;
        var (s0, _, _) = spans[0];
        var (sl, ll, _) = spans[^1];
        return s0 > 0 && sl + ll < t.Length;
    }
}

