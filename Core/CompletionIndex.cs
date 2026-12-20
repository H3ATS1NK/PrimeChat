// Pure.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>
/// One auto-translate phrase. Group and Key are what the game sends for it: the Completion group, and the row id of the
/// phrase (in the Completion sheet, or in the category's own sheet such as ClassJob). GroupTitle is the category name.
/// </summary>
public sealed record CompletionEntry(uint Group, uint Key, string Text, string GroupTitle);

/// <summary>
/// Searchable index of auto-translate phrases from the game's Completion sheet.
/// Ranks exact match, then prefix match, then substring match (case-insensitive). Pure and immutable.
/// </summary>
public sealed class CompletionIndex
{
    public static readonly CompletionIndex Empty = new(Array.Empty<CompletionEntry>());

    private readonly CompletionEntry[] entries;
    private readonly Dictionary<string, CompletionEntry> byText = new(StringComparer.Ordinal);
    private readonly (uint Group, string Title, int Count)[] groups;

    public CompletionIndex(IEnumerable<CompletionEntry>? items)
    {
        if (items == null)
        {
            entries = Array.Empty<CompletionEntry>();
            groups = Array.Empty<(uint, string, int)>();
            return;
        }
        var list = new List<CompletionEntry>();
        var groupMap = new Dictionary<uint, (string Title, int Count)>();
        foreach (var e in items)
        {
            if (e == null || string.IsNullOrWhiteSpace(e.Text)) continue;
            list.Add(e);
            byText.TryAdd(e.Text, e);
            if (!string.IsNullOrWhiteSpace(e.GroupTitle))
            {
                groupMap[e.Group] = groupMap.TryGetValue(e.Group, out var cur)
                    ? (cur.Title, cur.Count + 1)
                    : (e.GroupTitle, 1);
            }
        }
        entries = list.ToArray();
        var gs = new List<(uint Group, string Title, int Count)>(groupMap.Count);
        foreach (var kv in groupMap) gs.Add((kv.Key, kv.Value.Title, kv.Value.Count));
        gs.Sort((a, b) => a.Group.CompareTo(b.Group));
        groups = gs.ToArray();
    }

    public int Count => entries.Length;
    public IReadOnlyList<(uint Group, string Title, int Count)> Groups => groups;

    /// <summary>Fills <paramref name="into"/> with up to <paramref name="max"/> phrases belonging to <paramref name="group"/>.</summary>
    public void InGroup(uint group, List<CompletionEntry> into, int max = 200)
    {
        into.Clear();
        if (entries.Length == 0 || max <= 0) return;
        for (var i = 0; i < entries.Length && into.Count < max; i++)
            if (entries[i].Group == group)
                into.Add(entries[i]);
    }

    /// <summary>
    /// Fills <paramref name="into"/> with up to <paramref name="max"/> matching entries (exact, prefix, contains), from
    /// every category or only from <paramref name="group"/>.
    /// </summary>
    public void Search(string? query, List<CompletionEntry> into, int max = 20, uint? group = null)
    {
        into.Clear();
        if (entries.Length == 0 || max <= 0) return;
        var q = (query ?? "").Trim();
        if (q.Length == 0)
        {
            for (var i = 0; i < entries.Length && into.Count < max; i++)
                if (group == null || entries[i].Group == group) into.Add(entries[i]);
            return;
        }

        // Exact matches first
        for (var i = 0; i < entries.Length && into.Count < max; i++)
        {
            if (group != null && entries[i].Group != group) continue;
            if (string.Equals(entries[i].Text, q, StringComparison.OrdinalIgnoreCase))
                into.Add(entries[i]);
        }
        if (into.Count >= max) return;

        // Prefix matches next
        for (var i = 0; i < entries.Length && into.Count < max; i++)
        {
            if (group != null && entries[i].Group != group) continue;
            var t = entries[i].Text;
            if (!string.Equals(t, q, StringComparison.OrdinalIgnoreCase) && t.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                into.Add(entries[i]);
        }
        if (into.Count >= max) return;

        // Substring matches last
        for (var i = 0; i < entries.Length && into.Count < max; i++)
        {
            if (group != null && entries[i].Group != group) continue;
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

    /// <summary>The phrase whose text is exactly <paramref name="text"/> (case-sensitive; the first one in sheet order), or null.</summary>
    public CompletionEntry? Find(string? text) =>
        text != null && byText.TryGetValue(text, out var e) ? e : null;

    /// <summary>
    /// A category name as shown in the picker, from its heading row: the title without its full stop ("Greetings." is
    /// "Greetings"), or the heading text without its brackets when there is no title. "" when there is neither.
    /// </summary>
    public static string GroupName(string? groupTitle, string? headingText)
    {
        var t = (groupTitle ?? "").Trim().TrimEnd('.').Trim();
        if (t.Length > 0 && t != "-") return t;
        return (headingText ?? "").Trim().TrimStart('\u3010').TrimEnd('\u3011').Trim();
    }

    /// <summary>
    /// Bracketed phrases in <paramref name="text"/> that nothing in <paramref name="pending"/> accounts for (a line
    /// brought back from history, or pasted), looked up by their exact text so they are sent as real auto-translate
    /// phrases again. Returns the phrases to add to the pending list; a bracketed text that is no phrase is left as typed.
    /// </summary>
    public static List<PendingAutoTranslate> Reclaim(string? text, IReadOnlyList<PendingAutoTranslate>? pending, Func<string, CompletionEntry?> find)
    {
        var found = new List<PendingAutoTranslate>();
        if (string.IsNullOrEmpty(text) || find == null) return found;
        // how many of each token the pending list already covers
        Dictionary<string, int>? covered = null;
        if (pending != null)
            foreach (var p in pending)
            {
                if (p == null || string.IsNullOrEmpty(p.Token)) continue;
                covered ??= new(StringComparer.Ordinal);
                covered[p.Token] = covered.TryGetValue(p.Token, out var n) ? n + 1 : 1;
            }
        var pos = 0;
        while (pos < text.Length)
        {
            var open = text.IndexOf(SegmentBuilder.AutoTranslateOpen, pos);
            if (open < 0) break;
            var close = text.IndexOf(SegmentBuilder.AutoTranslateClose, open + 1);
            if (close < 0) break;
            var nested = text.LastIndexOf(SegmentBuilder.AutoTranslateOpen, close - 1, close - open - 1);
            if (nested > open) open = nested;
            var token = text.Substring(open, close - open + 1);
            pos = close + 1;
            if (covered != null && covered.TryGetValue(token, out var left) && left > 0)
            {
                covered[token] = left - 1;
                continue;
            }
            var entry = find(token.Substring(1, token.Length - 2));
            if (entry != null) found.Add(new PendingAutoTranslate(token, entry.Group, entry.Key, entry.Text));
        }
        return found;
    }
}
