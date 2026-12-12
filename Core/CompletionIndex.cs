// Pure.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

public sealed record CompletionEntry(uint Group, uint Key, string Text, string GroupTitle);

/// <summary>
/// Searchable index of auto-translate phrases from the game's Completion sheet.
/// Ranks exact match, then prefix match, then substring match (case-insensitive). Pure and immutable.
/// </summary>
public sealed class CompletionIndex
{
    public static readonly CompletionIndex Empty = new(Array.Empty<CompletionEntry>());

    private readonly CompletionEntry[] entries;

    public CompletionIndex(IEnumerable<CompletionEntry>? items)
    {
        if (items == null) { entries = Array.Empty<CompletionEntry>(); return; }
        var list = new List<CompletionEntry>();
        foreach (var e in items)
            if (e != null && !string.IsNullOrWhiteSpace(e.Text)) list.Add(e);
        entries = list.ToArray();
    }

    public int Count => entries.Length;

    /// <summary>Fills <paramref name="into"/> with up to <paramref name="max"/> matching entries (exact, prefix, contains).</summary>
    public void Search(string? query, List<CompletionEntry> into, int max = 20)
    {
        into.Clear();
        if (entries.Length == 0 || max <= 0) return;
        var q = (query ?? "").Trim();
        if (q.Length == 0)
        {
            var n = Math.Min(max, entries.Length);
            for (var i = 0; i < n; i++) into.Add(entries[i]);
            return;
        }

        // Exact matches first
        for (var i = 0; i < entries.Length && into.Count < max; i++)
            if (string.Equals(entries[i].Text, q, StringComparison.OrdinalIgnoreCase))
                into.Add(entries[i]);
        if (into.Count >= max) return;

        // Prefix matches next
        for (var i = 0; i < entries.Length && into.Count < max; i++)
        {
            var t = entries[i].Text;
            if (!string.Equals(t, q, StringComparison.OrdinalIgnoreCase) && t.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                into.Add(entries[i]);
        }
        if (into.Count >= max) return;

        // Substring matches last
        for (var i = 0; i < entries.Length && into.Count < max; i++)
        {
            var t = entries[i].Text;
            if (!t.StartsWith(q, StringComparison.OrdinalIgnoreCase) && t.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                into.Add(entries[i]);
        }
    }

    /// <summary>
    /// Returns the word immediately before <paramref name="cursorChar"/> (stopping at whitespace or auto-translate brackets).
    /// </summary>
    public static (int Start, int Length, string Word) ExtractWord(string? text, int cursorChar)
    {
        if (string.IsNullOrEmpty(text)) return (0, 0, "");
        var end = Math.Clamp(cursorChar, 0, text.Length);
        var start = end;
        while (start > 0)
        {
            var c = text[start - 1];
            if (char.IsWhiteSpace(c) || c == SegmentBuilder.AutoTranslateOpen || c == SegmentBuilder.AutoTranslateClose)
                break;
            start--;
        }
        return (start, end - start, text.Substring(start, end - start));
    }

    public static string FormatToken(string text) =>
        SegmentBuilder.AutoTranslateOpen + (text ?? "") + SegmentBuilder.AutoTranslateClose;
}
