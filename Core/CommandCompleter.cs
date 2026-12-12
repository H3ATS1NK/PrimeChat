// Pure.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

public sealed record CommandEntry(string Command, string ShortCommand, string Alias, string Description, bool IsPlugin);

/// <summary>
/// Searchable slash-command index (game TextCommand sheet + installed plugin commands).
/// Ranks exact match, then prefix match on command/short/alias, then substring match. Pure and immutable.
/// </summary>
public sealed class CommandCompleter
{
    public static readonly CommandCompleter Empty = new(Array.Empty<CommandEntry>());

    private readonly CommandEntry[] entries;

    public CommandCompleter(IEnumerable<CommandEntry>? items)
    {
        if (items == null) { entries = Array.Empty<CommandEntry>(); return; }
        var list = new List<CommandEntry>();
        foreach (var e in items)
            if (e != null && !string.IsNullOrWhiteSpace(e.Command)) list.Add(e);
        entries = list.ToArray();
    }

    public int Count => entries.Length;

    /// <summary>Fills <paramref name="into"/> with up to <paramref name="max"/> matching commands.</summary>
    public void Search(string? query, List<CommandEntry> into, int max = 20)
    {
        into.Clear();
        if (entries.Length == 0 || max <= 0) return;
        var q = (query ?? "").Trim();
        if (q.Length == 0 || q == "/")
        {
            var n = Math.Min(max, entries.Length);
            for (var i = 0; i < n; i++) into.Add(entries[i]);
            return;
        }
        if (!q.StartsWith('/')) q = "/" + q;

        // 1. Exact command / short / alias
        for (var i = 0; i < entries.Length && into.Count < max; i++)
            if (MatchesExact(entries[i], q)) into.Add(entries[i]);
        if (into.Count >= max) return;

        // 2. Prefix on command / short / alias
        for (var i = 0; i < entries.Length && into.Count < max; i++)
        {
            var e = entries[i];
            if (!MatchesExact(e, q) && MatchesPrefix(e, q)) into.Add(e);
        }
        if (into.Count >= max) return;

        // 3. Contains in command / short / alias / description
        var bare = q.Substring(1);
        for (var i = 0; i < entries.Length && into.Count < max; i++)
        {
            var e = entries[i];
            if (MatchesExact(e, q) || MatchesPrefix(e, q)) continue;
            if (e.Command.IndexOf(bare, StringComparison.OrdinalIgnoreCase) >= 0
                || e.ShortCommand.IndexOf(bare, StringComparison.OrdinalIgnoreCase) >= 0
                || e.Alias.IndexOf(bare, StringComparison.OrdinalIgnoreCase) >= 0
                || e.Description.IndexOf(bare, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                into.Add(e);
            }
        }
    }

    private static bool MatchesExact(CommandEntry e, string q) =>
        string.Equals(e.Command, q, StringComparison.OrdinalIgnoreCase)
        || (e.ShortCommand.Length > 0 && string.Equals(e.ShortCommand, q, StringComparison.OrdinalIgnoreCase))
        || (e.Alias.Length > 0 && string.Equals(e.Alias, q, StringComparison.OrdinalIgnoreCase));

    private static bool MatchesPrefix(CommandEntry e, string q) =>
        e.Command.StartsWith(q, StringComparison.OrdinalIgnoreCase)
        || (e.ShortCommand.Length > 0 && e.ShortCommand.StartsWith(q, StringComparison.OrdinalIgnoreCase))
        || (e.Alias.Length > 0 && e.Alias.StartsWith(q, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True when <paramref name="cursorChar"/> is inside the leading "/command" word (before any space after '/').
    /// </summary>
    public static (bool IsLeadingCommand, int Start, int Length, string Query) ExtractLeadingCommand(string? text, int cursorChar)
    {
        if (string.IsNullOrEmpty(text)) return (false, 0, 0, "");
        var cursor = Math.Clamp(cursorChar, 0, text.Length);
        var lead = 0;
        while (lead < text.Length && char.IsWhiteSpace(text[lead])) lead++;
        if (lead >= text.Length || text[lead] != '/' || cursor <= lead) return (false, 0, 0, "");
        var end = lead;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        if (cursor > end) return (false, 0, 0, "");
        return (true, lead, end - lead, text.Substring(lead, cursor - lead));
    }

    /// <summary>One-line summary for description tooltips or popup rows (first line, trimmed).</summary>
    public static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var t = text.Trim();
        var nl = t.IndexOfAny(new[] { '\r', '\n' });
        return nl < 0 ? t : t.Substring(0, nl).TrimEnd();
    }
}
