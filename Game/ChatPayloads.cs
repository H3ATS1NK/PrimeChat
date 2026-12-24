using System;
using Lumina.Excel.Sheets;
using PrimeChat.Core;

namespace PrimeChat.Game;

// This lookup is intentionally independent of the tooltip cache. The selector and sender
// both resolve the localised row, including its allowed variants, against current game data.
internal static class ChatPayloads
{
    internal static PendingItemLink? Resolve(uint id, bool hq, bool collectible)
    {
        try
        {
            if (id >= 2_000_000)
            {
                if (!Svc.Data.GetExcelSheet<EventItem>().TryGetRow(id, out var e)) return null;
                var name = (e.Name.IsEmpty ? e.Singular : e.Name).ExtractText().Trim();
                return PendingItemLink.FromRow(id, name, hq, collectible, false, false, false);
            }
            if (!Svc.Data.GetExcelSheet<Item>().TryGetRow(id, out var row)) return null;
            return PendingItemLink.FromRow(id, row.Name.ExtractText().Trim(), hq, collectible,
                row.CanBeHq, row.IsCollectable, row.AlwaysCollectable);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "resolve item link");
            return null;
        }
    }
}
