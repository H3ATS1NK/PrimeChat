// Pure. 0.2.1 review fix (bold text must never lose characters).
using System;

namespace PrimeChat.Core;

/// <summary>
/// Which text the bold font can draw. In the default font choice the bold font holds only <see cref="Ranges"/> (it was
/// made for names and headings), so a bold piece with any other character (kana, kanji, fullwidth forms, symbols) is
/// drawn in the regular font instead: the piece keeps every character and only loses the weight.
/// </summary>
public static class BoldGlyphs
{
    /// <summary>The bold font's glyph ranges in the default font choice (pairs, 0-terminated, as the font atlas wants them):
    /// Latin, Latin Extended, Greek, Cyrillic, general punctuation, currency, letterlike symbols.</summary>
    public static readonly ushort[] Ranges =
    {
        0x0020, 0x024F, 0x0370, 0x03FF, 0x0400, 0x04FF, 0x2000, 0x206F, 0x20A0, 0x20CF, 0x2100, 0x218F, 0,
    };

    /// <summary>The game's own symbols (private use area), merged into every Prime Chat font.</summary>
    private const char GameSymbolsFirst = '', GameSymbolsLast = '';

    /// <summary>True when c is in <see cref="Ranges"/> or is a game symbol.</summary>
    public static bool InRanges(char c)
    {
        if (c >= GameSymbolsFirst && c <= GameSymbolsLast) return true;
        for (var i = 0; i + 1 < Ranges.Length && Ranges[i] != 0; i += 2)
            if (c >= Ranges[i] && c <= Ranges[i + 1]) return true;
        return false;
    }

    /// <summary>
    /// True when every character of text can be drawn with the bold font: has(c) for each character that is not the
    /// ASCII space. A surrogate pair (an emoji) never counts as covered. has: the real font's lookup in the chat window,
    /// <see cref="InRanges"/> where no font is at hand.
    /// </summary>
    public static bool Covers(ReadOnlySpan<char> text, Func<char, bool> has)
    {
        foreach (var c in text)
        {
            if (c == ' ') continue; // the layout's word break, in every font; any other space (U+3000 ...) is asked of the font
            if (char.IsSurrogate(c) || !has(c)) return false;
        }
        return true;
    }
}
