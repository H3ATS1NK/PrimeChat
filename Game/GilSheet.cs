// Loot notices split in two (2026-12-12): the gil notices, read from the game's own sheets in the client's language.
using System;
using System.Collections.Generic;
using System.Text;
using Lumina.Excel.Sheets;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Builds <see cref="GilTemplates"/> from the LogMessage sheet: every loot notice row whose literal text names gil (Item
/// row 1's names), as literal pieces and gaps (Core.LootKinds says which rows and why). The sheets are in the client's
/// language, so this works in every language without any English text. Runs once, off the framework thread.
/// </summary>
internal static class GilSheet
{
    public static GilTemplates Build()
    {
        var words = new List<string>(3);
        var items = Svc.Data.GetExcelSheet<Item>();
        if (items.TryGetRow(LootKinds.GilItemId, out var gil))
        {
            foreach (var w in new[] { gil.Name.ExtractText(), gil.Singular.ExtractText(), gil.Plural.ExtractText() })
                if (!string.IsNullOrWhiteSpace(w) && !words.Exists(x => string.Equals(x, w, StringComparison.OrdinalIgnoreCase))) words.Add(w.Trim());
        }
        if (words.Count == 0) return GilTemplates.From(null);

        var rows = new List<IReadOnlyList<GilPart>>();
        var literals = new List<string>();
        foreach (var row in Svc.Data.GetExcelSheet<LogMessage>())
        {
            if (row.LogKind.RowId != LootKinds.LootNoticeKind) continue;
            var parts = new List<GilPart>();
            literals.Clear();
            var amount = false;
            foreach (var p in row.Text)
            {
                if (p.Type == ReadOnlySePayloadType.Text)
                {
                    var s = Encoding.UTF8.GetString(p.Body.Span);
                    literals.Add(s);
                    parts.Add(GilPart.Text(s));
                }
                else if (p.Type == ReadOnlySePayloadType.Macro)
                {
                    var number = p.MacroCode is MacroCode.Kilo or MacroCode.Num;
                    amount |= number;
                    parts.Add(GilPart.Gap(number));
                }
            }
            if (LootKinds.IsGilRow(row.LogKind.RowId, literals, words, amount)) rows.Add(parts);
        }
        return GilTemplates.From(rows);
    }
}
