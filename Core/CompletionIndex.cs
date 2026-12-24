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
    private readonly Dictionary<(uint Group, uint Key), string> byId = new();
    private readonly HashSet<string> ambiguous = new(StringComparer.Ordinal);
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
            if (!byText.TryAdd(e.Text, e))
            {
                var old = byText[e.Text];
                if (old.Key != e.Key || old.Group != e.Group) ambiguous.Add(e.Text);
            }
            if (!byId.TryAdd((e.Group, e.Key), e.Text) && byId[(e.Group, e.Key)] != e.Text)
                byId[(e.Group, e.Key)] = ""; // conflicting data must not be encoded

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

    // A translated label can refer to several different phrases. Only restore an unambiguous one.
    public CompletionEntry? Find(string? text) =>
        text != null && !ambiguous.Contains(text) && byText.TryGetValue(text, out var e) ? e : null;

    public bool Contains(PendingAutoTranslate phrase) =>
        phrase.Group != 0 && byId.TryGetValue((phrase.Group, phrase.Key), out var label) &&
        label.Length != 0 && label == phrase.DisplayText && FormatToken(label) == phrase.Token;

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

    /// <summary>
    /// A phrase in the input box is one unit, as in the game's own chat box: an edit that breaks one (Backspace on its
    /// closing bracket, Delete on its opening one, typing or pasting inside it, a selection that covers part of it)
    /// takes the rest of that phrase out as well, so no half phrase with a stray bracket is left to be sent as text.
    /// <paramref name="before"/> is the box before the edit, <paramref name="after"/> after it; returns what the box
    /// should hold and moves <paramref name="cursor"/> (in chars) with it. Phrases the edit did not touch, and a line
    /// that was replaced as a whole, come back unchanged.
    /// </summary>
    public static string RepairEdit(string? before, string? after, IReadOnlyList<PendingAutoTranslate>? pending, ref int cursor)
    {
        before ??= "";
        after ??= "";
        if (pending == null || pending.Count == 0 || before.Length == 0 || string.Equals(before, after, StringComparison.Ordinal)) return after;
        int bl = before.Length, al = after.Length;
        var p = 0;
        while (p < bl && p < al && before[p] == after[p]) p++;
        var q = 0;
        while (q < bl - p && q < al - p && before[bl - 1 - q] == after[al - 1 - q]) q++;
        // the edit replaced before[p .. bl-q) with after[p .. al-q)

        List<(int Start, int End)>? claimed = null;
        List<(int Start, int End)>? cuts = null; // pieces of 'after' that are what is left of a broken phrase
        foreach (var t in pending)
        {
            if (t == null || string.IsNullOrEmpty(t.Token)) continue;
            var len = t.Token.Length;
            int from = 0, s = -1;
            while (from <= bl - len)
            {
                var i = before.IndexOf(t.Token, from, StringComparison.Ordinal);
                if (i < 0) break;
                var taken = false;
                if (claimed != null)
                    foreach (var c in claimed)
                        if (i < c.End && c.Start < i + len) { taken = true; break; }
                if (!taken) { s = i; break; }
                from = i + 1;
            }
            if (s < 0) continue;
            var e = s + len;
            (claimed ??= new()).Add((s, e));
            if (e <= p || s >= bl - q) continue; // the edit did not reach into this phrase
            var leftEnd = Math.Min(e, p); // its start survived in front of the edit
            if (leftEnd > s) (cuts ??= new()).Add((s, leftEnd));
            var rightStart = Math.Max(s, bl - q); // its end survived behind the edit
            if (e > rightStart) (cuts ??= new()).Add((rightStart + al - bl, e + al - bl));
        }
        if (cuts == null) return after;

        cuts.Sort((a, b) => a.Start.CompareTo(b.Start));
        var sb = new System.Text.StringBuilder(al);
        var pos = 0;
        var newCursor = Math.Clamp(cursor, 0, al);
        foreach (var (cs, ce) in cuts)
        {
            var start = Math.Clamp(cs, pos, al);
            var end = Math.Clamp(ce, start, al);
            sb.Append(after, pos, start - pos);
            var c0 = Math.Clamp(cursor, 0, al);
            if (c0 > start) newCursor -= Math.Min(end, c0) - start;
            pos = end;
        }
        sb.Append(after, pos, al - pos);
        cursor = Math.Clamp(newCursor, 0, sb.Length);
        return sb.ToString();
    }

    /// <summary>
    /// Drops pending phrases whose token is no longer in <paramref name="text"/>: for each token, at most as many
    /// entries stay as the text holds (the later ones go), so deleting one of two equal phrases forgets one.
    /// </summary>
    public static void Prune(string? text, List<PendingAutoTranslate> pending)
    {
        if (pending == null || pending.Count == 0) return;
        text ??= "";
        Dictionary<string, int>? room = null;
        for (var i = 0; i < pending.Count; i++)
        {
            var token = pending[i]?.Token;
            if (string.IsNullOrEmpty(token)) { pending.RemoveAt(i--); continue; }
            room ??= new(StringComparer.Ordinal);
            if (!room.TryGetValue(token, out var left))
            {
                left = 0;
                for (var at = text.IndexOf(token, StringComparison.Ordinal); at >= 0; at = text.IndexOf(token, at + token.Length, StringComparison.Ordinal)) left++;
            }
            if (left > 0) room[token] = left - 1;
            else { room[token] = 0; pending.RemoveAt(i--); }
        }
    }
}
