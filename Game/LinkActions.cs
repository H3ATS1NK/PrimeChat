// See docs/dev/DESIGN.md §6.4.
using System;
using System.Diagnostics;
using System.IO;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Utility;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// What a link click does on the game side. Nothing here sends chat: "Link in chat" only builds the token the UI
/// puts in the input box (the player still has to press Enter). The only outbound action is opening a URL the player
/// clicked AND confirmed in the UI's popup, re-checked here (http/https only).
/// </summary>
internal sealed class LinkActions
{
    /// <summary>The game's HQ glyph (SeIconChar.HighQuality), as the game shows it after an HQ item name.</summary>
    internal const char HqGlyph = '';

    private readonly ItemInfoService items;

    public LinkActions(ItemInfoService items) => this.items = items;

    public bool OpenMap(LinkInfo? map)
    {
        if (map == null || map.Kind != LinkKind.Map || map.TerritoryId == 0 || map.MapId == 0) return false;
        try
        {
            return Svc.GameGui.OpenMapWithMapLink(new MapLinkPayload(map.TerritoryId, map.MapId, map.RawX, map.RawY));
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "open map");
            return false;
        }
    }

    /// <summary>The player clicked another plugin's link: the handler that plugin registered with Dalamud for this command gets
    /// it, with the link's text (the game's chat hands over the link itself; a handler that reads its text sees the same
    /// words). A handler that throws: logged, and the status line says it took the link and failed.</summary>
    public PluginLinkResult RunPluginLink(LinkInfo? link, string text)
    {
        if (link == null || link.Kind != LinkKind.Plugin || link.PluginName.Length == 0) return PluginLinkResult.NotTaken;
        Action<uint, SeString>? handler;
        try
        {
            if (!Svc.Chat.RegisteredLinkHandlers.TryGetValue((link.PluginName, link.RowId), out handler) || handler == null)
                return PluginLinkResult.NotTaken;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "plugin link");
            return PluginLinkResult.NotTaken;
        }
        try
        {
            handler(link.RowId, new SeStringBuilder().AddText(text ?? "").Build());
            return PluginLinkResult.Ran;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "plugin link handler of " + link.PluginName);
            return PluginLinkResult.Failed;
        }
    }

    /// <summary>Only after the UI's confirm popup. Re-checks: absolute http/https with a host, nothing else.</summary>
    public void OpenUrl(string? url)
    {
        try
        {
            if (!UrlDetector.IsSafeToOpen(url)) { BridgeLog.Info("refused to open a link that is not http/https"); return; }
            var safe = url!; // ShellExecute can take 100 ms or more: off the game thread
            System.Threading.Tasks.Task.Run(() => { try { Util.OpenLink(safe); } catch (Exception ex) { BridgeLog.Warn(ex, "open url"); } });
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "open url"); }
    }

    public PendingItemLink MakeItemLink(uint itemId, bool hq)
    {
        string name;
        bool realHq = hq;
        try
        {
            var tip = items.GetItemTooltip(itemId, hq);
            name = tip?.Name ?? "";
            if (tip != null) realHq = tip.Hq;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "make item link");
            name = "";
        }
        if (string.IsNullOrWhiteSpace(name)) name = "Item #" + itemId;
        var token = "[" + name + (realHq ? " " + HqGlyph : "") + "]";
        return new PendingItemLink(token, itemId, realHq, name);
    }

    public void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            System.Threading.Tasks.Task.Run(() => { try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true }); } catch (Exception ex) { BridgeLog.Warn(ex, "open history folder"); } });
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "open history folder"); }
    }
}
