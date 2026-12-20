using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Loads the game's auto-translate phrases off the framework thread: the Completion sheet's own phrases, and the
/// categories that point at another sheet (Classes &amp; Jobs, Places, Actions, Mounts and so on).
///
/// What the game sends for a phrase is (group, key). For a phrase in the Completion sheet the key is that row's ROW ID.
/// The sheet's own Key column is only the order inside the category: sending it names a different phrase, or none.
/// For a category that points at another sheet, the key is the row id in that sheet.
/// </summary>
internal static class CompletionSheet
{
    /// <summary>Most phrases taken from one category's sheet, so a surprising table cannot flood the picker.</summary>
    private const int MaxPerLookup = 6000;

    public static CompletionIndex Build()
    {
        var sheet = Svc.Data.GetExcelSheet<Completion>();
        if (sheet == null) return CompletionIndex.Empty;

        // Pass 1: every category's name, from its heading row (the row that has a LookupTable).
        var names = new Dictionary<uint, string>();
        var order = new List<uint>();
        foreach (var row in sheet)
        {
            uint group = row.Group;
            if (group == 0) continue;
            if (!names.ContainsKey(group)) { names[group] = ""; order.Add(group); }
            if (LookupText(row.LookupTable).Length == 0) continue;
            var name = CompletionIndex.GroupName(row.GroupTitle.ExtractText(), row.Text.ExtractText());
            if (name.Length > 0 && names[group].Length == 0) names[group] = name;
        }

        // Pass 2: the phrases of each category.
        var direct = new Dictionary<uint, List<(uint SortKey, CompletionEntry Entry)>>();
        var looked = new Dictionary<uint, List<CompletionEntry>>();
        foreach (var row in sheet)
        {
            uint group = row.Group;
            if (group == 0) continue;
            var title = names.TryGetValue(group, out var n) ? n : "";
            var lookup = LookupText(row.LookupTable);
            if (lookup.Length == 0)
            {
                var text = row.Text.ExtractText().Trim();
                if (text.Length == 0) continue;
                if (!direct.TryGetValue(group, out var list)) direct[group] = list = new();
                list.Add((row.Key, new CompletionEntry(group, row.RowId, text, title)));
                continue;
            }
            var spec = CompletionLookup.Parse(lookup);
            if (spec == null) continue; // "@": a heading, not a phrase ("#": a table this cannot read)
            try
            {
                if (!looked.TryGetValue(group, out var list)) looked[group] = list = new();
                ReadLookup(spec, group, title, list);
            }
            catch (Exception ex) { BridgeLog.Warn(ex, "completion sheet: " + spec.Sheet); } // this category only
        }

        var all = new List<CompletionEntry>();
        foreach (var group in order)
        {
            if (direct.TryGetValue(group, out var d))
            {
                d.Sort((a, b) => a.SortKey != b.SortKey ? a.SortKey.CompareTo(b.SortKey) : a.Entry.Key.CompareTo(b.Entry.Key));
                foreach (var e in d) all.Add(e.Entry);
            }
            if (looked.TryGetValue(group, out var l)) all.AddRange(l);
        }
        return new CompletionIndex(all);
    }

    /// <summary>
    /// A LookupTable as text. It is plain text today, but the game may write a number in it as a macro: that number is
    /// put in as digits. Any other macro makes the table unreadable ("#"), so that category is left out, not misread.
    /// </summary>
    private static string LookupText(ReadOnlySeString table)
    {
        if (table.IsEmpty) return "";
        var sb = new StringBuilder();
        foreach (var p in table)
        {
            if (p.Type == ReadOnlySePayloadType.Text) sb.Append(Encoding.UTF8.GetString(p.Body.Span));
            else if (p.MacroCode == MacroCode.Num && p.TryGetExpression(out var e) && e.TryGetInt(out var v)) sb.Append(v.ToString(CultureInfo.InvariantCulture));
            else return "#";
        }
        return sb.ToString().Trim();
    }

    private static void ReadLookup(CompletionLookup spec, uint group, string title, List<CompletionEntry> into)
    {
        var sheet = Svc.Data.GetExcelSheet<RawRow>(name: spec.Sheet); // the client's language, as for the Completion sheet
        var columnCount = sheet.Columns.Count;
        var seen = new HashSet<uint>();
        var start = into.Count;

        void Take(RawRow row)
        {
            if (into.Count - start >= MaxPerLookup || !seen.Add(row.RowId)) return;
            foreach (var col in spec.Columns)
            {
                if (col >= columnCount) continue;
                var text = row.ReadStringColumn(col).ExtractText().Trim();
                if (text.Length == 0) continue;
                into.Add(new CompletionEntry(group, row.RowId, text, title));
                return; // one phrase per row: the first column that has text
            }
        }

        if (spec.AllRows)
        {
            foreach (var row in sheet) Take(row);
            return;
        }
        foreach (var (from, to) in spec.Ranges)
            for (var id = from; id <= to && into.Count - start < MaxPerLookup; id++)
            {
                if (sheet.TryGetRow(id, out var row)) Take(row);
                if (id == uint.MaxValue) break;
            }
    }
}
