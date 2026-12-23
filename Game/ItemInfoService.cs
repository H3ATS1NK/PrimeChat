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
    private readonly Dictionary<uint, StatusTooltip?> statuses = new();
    private readonly Dictionary<uint, AchievementTooltip?> achievements = new();
    private readonly Dictionary<(LinkKind Kind, uint Id), string?> names = new();
    private readonly Dictionary<(uint Id, bool Hq), Dalamud.Interface.Textures.ISharedImmediateTexture> icons = new(); // draw thread only
    private volatile HashSet<uint>? recipeIngredients;
    private bool recipesRequested;

    public void WarmRecipes()
    {
        if (recipesRequested) return;
        recipesRequested = true;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var sheet = Svc.Data.GetExcelSheet<Recipe>();
                if (sheet == null) return;
                var set = new HashSet<uint>();
                foreach (var row in sheet)
                {
                    foreach (var ing in row.Ingredient)
                    {
                        if (ing.RowId != 0) set.Add(ing.RowId);
                    }
                }
                recipeIngredients = set;
            }
            catch (Exception ex) { BridgeLog.Warn(ex, "recipe ingredient index"); }
        });
    }

    public StatusTooltip? GetStatusTooltip(uint statusId)
    {
        if (statusId == 0) return null;
        if (statuses.TryGetValue(statusId, out var cached)) return cached;
        StatusTooltip? tip = null;
        try
        {
            if (Svc.Data.GetExcelSheet<Status>().TryGetRow(statusId, out var st))
                tip = new StatusTooltip(statusId, Clean(st.Name.ExtractText()), st.Icon, Clean(st.Description.ExtractText()));
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "status tooltip lookup"); }
        if (statuses.Count >= MaxCache) statuses.Clear();
        statuses[statusId] = tip;
        return tip;
    }

    public AchievementTooltip? GetAchievementTooltip(uint achievementId)
    {
        if (achievementId == 0) return null;
        if (achievements.TryGetValue(achievementId, out var cached)) return cached;
        AchievementTooltip? tip = null;
        try
        {
            if (Svc.Data.GetExcelSheet<Achievement>().TryGetRow(achievementId, out var ach))
                tip = new AchievementTooltip(achievementId, Clean(ach.Name.ExtractText()), ach.Icon, Clean(ach.Description.ExtractText()), ach.Points);
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "achievement tooltip lookup"); }
        if (achievements.Count >= MaxCache) achievements.Clear();
        achievements[achievementId] = tip;
        return tip;
    }

    public ItemTooltip? GetItemTooltip(uint itemId, bool hq)
    {
        var key = (itemId, hq);
        if (tips.TryGetValue(key, out var cached))
            return cached == null || cached.UsedInRecipe || recipeIngredients == null ? cached : cached with { UsedInRecipe = recipeIngredients.Contains(itemId) };
        ItemTooltip? tip = null;
        try { tip = Build(itemId, hq, recipeIngredients?.Contains(itemId) ?? false); }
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
                case LinkKind.Achievement:
                    name = GetAchievementTooltip(rowId)?.Name;
                    break;
                case LinkKind.Emote:
                    if (Svc.Data.GetExcelSheet<Emote>().TryGetRow(rowId, out var em)) name = Clean(em.Name.ExtractText());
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
            // the shared texture handle is kept per icon (Dalamud's handles may be stored): job icons are asked for on every
            // frame a party member's line is on screen, and this way that is one dictionary lookup
            if (!icons.TryGetValue((iconId, hq), out var shared))
            {
                if (icons.Count > 256) icons.Clear();
                icons[(iconId, hq)] = shared = Svc.Textures.GetFromGameIcon(new GameIconLookup(iconId, hq));
            }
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

    private static ItemTooltip? Build(uint itemId, bool hq, bool usedInRecipe)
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
        var canEquip = r.EquipSlotCategory.RowId != 0;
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
            r.IsUnique,
            canEquip,
            usedInRecipe);
    }

    /// <summary>Drops soft hyphens (German item names) so names look and match like the game shows them.</summary>
    private static string Clean(string s) => s.IndexOf('­') >= 0 ? s.Replace("­", "") : s;
}
