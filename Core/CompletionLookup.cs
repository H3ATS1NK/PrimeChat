// Pure.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>
/// A Completion row's LookupTable, parsed: "ClassJob[1-43]", "Weather[col-1,1-20,22-23]", "Companion[noun,1-67]", "Race".
/// Such a category's phrases are not in the Completion sheet: they are the named rows of another game sheet, and the
/// key the game sends for one is that sheet's row id.
/// </summary>
public sealed record CompletionLookup(string Sheet, IReadOnlyList<int> Columns, IReadOnlyList<(uint From, uint To)> Ranges)
{
    /// <summary>The most rows one range may name; a wider one is malformed and is dropped, never walked.</summary>
    public const uint MaxRangeRows = 100_000;

    /// <summary>True when no row ranges are given: every row of the sheet is a phrase.</summary>
    public bool AllRows => Ranges.Count == 0;

    /// <summary>
    /// Null for "" (a plain phrase row), "@" (the heading of a category whose phrases are Completion rows) and anything
    /// that does not read as a sheet name. Unrecognised selectors invalidate this lookup rather than opening the whole sheet. Never throws.
    /// </summary>
    public static CompletionLookup? Parse(string? lookup)
    {
        var s = (lookup ?? "").Trim();
        if (s.Length == 0 || s == "@") return null;

        var open = s.IndexOf('[');
        var name = (open < 0 ? s : s.Substring(0, open)).Trim();
        if (name.Length == 0) return null;
        foreach (var c in name)
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '/') return null;

        var columns = new List<int>();
        var ranges = new List<(uint, uint)>();
        if (open >= 0)
        {
            var close = s.IndexOf(']', open + 1);
            if (close != s.Length - 1) return null;
            var inner = s.Substring(open + 1, close - open - 1);
            foreach (var raw in inner.Split(','))
            {
                var part = raw.Trim();
                if (part == "noun") continue;
                if (part.Length == 0) return null;
                if (part.StartsWith("col-", StringComparison.OrdinalIgnoreCase))
                {
                    if (!int.TryParse(part.AsSpan(4), out var col) || col < 0 || col >= 1000) return null;
                    if (!columns.Contains(col)) columns.Add(col);
                    continue;
                }
                var dash = part.IndexOf('-');
                if (dash < 0)
                {
                    if (!uint.TryParse(part, out var one)) return null;
                    ranges.Add((one, one));
                    continue;
                }
                if (uint.TryParse(part.AsSpan(0, dash).Trim(), out var from) && uint.TryParse(part.AsSpan(dash + 1).Trim(), out var to)
                    && from <= to && to - from < MaxRangeRows)
                    ranges.Add((from, to));
                else return null;
            }
        }
        if (columns.Count == 0) columns.Add(0);
        return new CompletionLookup(name, columns, ranges);
    }
}
