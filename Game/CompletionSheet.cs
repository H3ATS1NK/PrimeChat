using System;
using System.Collections.Generic;
using Lumina.Excel.Sheets;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>Loads direct auto-translate phrases from Lumina's Completion sheet off the framework thread.</summary>
internal static class CompletionSheet
{
    public static CompletionIndex Build()
    {
        var sheet = Svc.Data.GetExcelSheet<Completion>();
        if (sheet == null) return CompletionIndex.Empty;
        var list = new List<CompletionEntry>();
        var seen = new HashSet<(uint, uint)>();
        foreach (var row in sheet)
        {
            var text = row.Text.ExtractText().Trim();
            if (text.Length == 0) continue;
            if (!seen.Add((row.Group, row.Key))) continue;
            var groupTitle = row.GroupTitle.ExtractText().Trim();
            list.Add(new CompletionEntry(row.Group, row.Key, text, groupTitle));
        }
        return new CompletionIndex(list);
    }
}
