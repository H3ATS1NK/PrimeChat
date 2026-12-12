// Reads failed-tell LogMessage templates in the client's language once off-thread.
using System;
using System.Collections.Generic;
using System.Text;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using PrimeChat.Core;

namespace PrimeChat.Game;

internal static class TellErrorSheet
{
    public static TellErrorTemplates Build()
    {
        var sheet = Svc.Data.GetExcelSheet<LogMessage>();
        var list = new List<IReadOnlyList<string>>(TellErrorTemplates.LogMessageIds.Length);
        foreach (var id in TellErrorTemplates.LogMessageIds)
        {
            if (!sheet.TryGetRow(id, out var row)) continue;
            var runs = new List<string>();
            var cur = new StringBuilder();
            foreach (var p in row.Text)
            {
                if (p.Type == ReadOnlySePayloadType.Text)
                {
                    cur.Append(Encoding.UTF8.GetString(p.Body.Span));
                }
                else
                {
                    if (cur.Length > 0) { runs.Add(cur.ToString()); cur.Clear(); }
                }
            }
            if (cur.Length > 0) runs.Add(cur.ToString());
            if (runs.Count > 0) list.Add(runs);
        }
        return TellErrorTemplates.From(list);
    }
}
