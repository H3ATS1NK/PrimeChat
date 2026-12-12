// Pure text selection state and extraction for the chat feed.
using System;
using System.Collections.Generic;
using System.Text;

namespace PrimeChat.Core;

/// <summary>One visual-line + UTF-16 character position inside a feed.</summary>
public readonly record struct TextPos(int Line, int Char) : IComparable<TextPos>
{
    public int CompareTo(TextPos other)
    {
        var c = Line.CompareTo(other.Line);
        return c != 0 ? c : Char.CompareTo(other.Char);
    }

    public static bool operator <(TextPos a, TextPos b) => a.CompareTo(b) < 0;
    public static bool operator >(TextPos a, TextPos b) => a.CompareTo(b) > 0;
    public static bool operator <=(TextPos a, TextPos b) => a.CompareTo(b) <= 0;
    public static bool operator >=(TextPos a, TextPos b) => a.CompareTo(b) >= 0;
}

/// <summary>Tracks a click-and-drag text selection across visual lines in the chat feed.</summary>
public sealed class TextSelection
{
    public TextPos Anchor { get; private set; }
    public TextPos Caret { get; private set; }
    public bool Dragging { get; private set; }
    public bool HasSelection => Anchor != Caret;

    public void Begin(int line, int ch)
    {
        var p = new TextPos(Math.Max(0, line), Math.Max(0, ch));
        Anchor = p;
        Caret = p;
        Dragging = true;
    }

    public void Update(int line, int ch)
    {
        if (!Dragging) return;
        Caret = new TextPos(Math.Max(0, line), Math.Max(0, ch));
    }

    public void End() => Dragging = false;

    public void Clear()
    {
        Anchor = default;
        Caret = default;
        Dragging = false;
    }

    public void Normalized(out TextPos start, out TextPos end)
    {
        if (Anchor <= Caret) { start = Anchor; end = Caret; }
        else { start = Caret; end = Anchor; }
    }

    /// <summary>Selected character span [fromChar, toChar) on <paramref name="line"/>, or false if none.</summary>
    public bool LineSpan(int line, int lineLen, out int fromChar, out int toChar)
    {
        fromChar = 0;
        toChar = 0;
        if (!HasSelection || line < 0 || lineLen <= 0) return false;
        Normalized(out var s, out var e);
        if (line < s.Line || line > e.Line) return false;
        fromChar = line == s.Line ? Math.Clamp(s.Char, 0, lineLen) : 0;
        toChar = line == e.Line ? Math.Clamp(e.Char, 0, lineLen) : lineLen;
        return toChar > fromChar;
    }

    /// <summary>Extracts the selected text across visual lines, joining lines with '\n'.</summary>
    public string Extract(IReadOnlyList<string> lineTexts) => Extract(lineTexts, Anchor, Caret);

    /// <summary>Extracts the selected substring range between <paramref name="anchor"/> and <paramref name="caret"/>.</summary>
    public static string Extract(IReadOnlyList<string> lineTexts, TextPos anchor, TextPos caret)
    {
        if (anchor == caret || lineTexts.Count == 0) return "";
        var (s, e) = anchor <= caret ? (anchor, caret) : (caret, anchor);
        if (e.Line < 0 || s.Line >= lineTexts.Count) return "";
        var startLine = Math.Max(0, s.Line);
        var endLine = Math.Min(lineTexts.Count - 1, e.Line);
        var sb = new StringBuilder();
        for (var l = startLine; l <= endLine; l++)
        {
            if (l > startLine) sb.Append('\n');
            var text = lineTexts[l] ?? "";
            var from = l == s.Line ? Math.Clamp(s.Char, 0, text.Length) : 0;
            var to = l == e.Line ? Math.Clamp(e.Char, 0, text.Length) : text.Length;
            if (to > from) sb.Append(text, from, to - from);
        }
        return sb.ToString();
    }
}
