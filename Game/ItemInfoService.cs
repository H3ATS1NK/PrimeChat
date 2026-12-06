// See docs/dev/DESIGN.md §6.4.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Utility;
using Lumina.Excel.Sheets;
using PrimeChat.Contracts;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Lumina lookups for link tooltips (Item / EventItem / Quest / Status) and game icons. Cached (bounded). Local game
/// data only. Main thread (draw / context menu).
/// </summary>
internal sealed class ItemInfoService
{
    private const int MaxCache = 2000;
    private const uint EventItemStart = 2_000_000;

    private readonly Dictionary<(uint Id, bool Hq), ItemTooltip?> tips = new();
    private readonly Dictionary<(LinkKind Kind, uint Id), string?> names = new();

    public ItemTooltip? GetItemTooltip(uint itemId, bool hq)
    {
        var key = (itemId, hq);
        if (tips.TryGetValue(key, out var cached)) return cached;
        ItemTooltip? tip = null;
        try { tip = Build(itemId, hq); }
        catch (Exception ex) { BridgeLog.Warn(ex, "item tooltip lookup"); }
        if (tips.Count >= MaxCache) tips.Clear();
        tips[key] = tip;
        return tip;
    }

    public string? GetRowName(LinkKind kind, uint rowId)
    {
        var key = (kind, rowId);
        if (names.TryGetValue(key, out var cached)) return cached;
        string? name = null;
        try
        {
            switch (kind)
            {
                case LinkKind.Item:
                    name = GetItemTooltip(rowId, false)?.Name;
                    break;
                case LinkKind.Quest:
                    if (Svc.Data.GetExcelSheet<Quest>().TryGetRow(rowId, out var q)) name = Clean(q.Name.ExtractText());
                    break;
                case LinkKind.Status:
                    if (Svc.Data.GetExcelSheet<Status>().TryGetRow(rowId, out var st)) name = Clean(st.Name.ExtractText());
                    break;
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "row name lookup"); }
        if (string.IsNullOrEmpty(name)) name = null;
        if (names.Count >= MaxCache) names.Clear();
        names[key] = name;
        return name;
    }

    public bool TryGetIcon(uint iconId, bool hq, out ImTextureID texture, out Vector2 size)
    {
        texture = default;
        size = default;
        if (iconId == 0) return false;
        try
        {
            var lookup = new GameIconLookup(iconId, hq);
            var shared = Svc.Textures.GetFromGameIcon(lookup);
            if (!shared.TryGetWrap(out var wrap, out _) || wrap == null) return false;
            texture = wrap.Handle;
            size = wrap.Size;
            return true; // shared wrap: owned by Dalamud's cache, never disposed here
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "icon lookup");
            return false;
        }
    }

    private static ItemTooltip? Build(uint itemId, bool hq)
    {
        if (itemId == 0) return null;
        if (itemId >= EventItemStart)
        {
            if (!Svc.Data.GetExcelSheet<EventItem>().TryGetRow(itemId, out var e)) return null;
            return new ItemTooltip(itemId, false, Clean(e.Name.ExtractText()), e.Icon, 0, 0, "Key item", 1, "", true, false);
        }
        if (!Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var r)) return null;
        string category = "";
        try { category = r.ItemUICategory.ValueNullable?.Name.ExtractText() ?? ""; } catch { }
        string description = "";
        try { description = Clean(r.Description.ExtractText()); } catch { }
        return new ItemTooltip(
            itemId,
            hq && r.CanBeHq,
            Clean(r.Name.ExtractText()),
            r.Icon,
            (int)r.LevelItem.RowId,
            r.LevelEquip,
            category,
            r.Rarity,
            description,
            r.IsUntradable,
            r.IsUnique);
    }

    /// <summary>Drops soft hyphens (German item names) so names look and match like the game shows them.</summary>
    private static string Clean(string s) => s.IndexOf('­') >= 0 ? s.Replace("­", "") : s;
}
