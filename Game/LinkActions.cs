// See docs/dev/DESIGN.md §6.4.
using System;
using System.Diagnostics;
using System.IO;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// What a link click does on the game side. Nothing here sends chat: "Link in chat" only builds the token the UI
/// puts in the input box (the player still has to press Enter). The only outbound actions are opening a URL the player
/// clicked AND confirmed in the UI's popup, re-checked here (http/https only), and the game's own Party Finder opening a listing
/// the player clicked (the game asks its server for that listing, as for a click in its own chat).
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

    /// <summary>Moves the player's map flag to the link's place, as a click on the link would, but without opening the map:
    /// "&lt;flag&gt;" in a sent line is the game's own flag, so "Link in chat" must point it here first, or the game says
    /// "(No location set for map link)" (no flag yet) or links wherever the old flag was. RawX/RawY are world X/Z × 1000.</summary>
    public unsafe bool SetMapFlag(LinkInfo? map)
    {
        if (map == null || map.Kind != LinkKind.Map || map.TerritoryId == 0 || map.MapId == 0) return false;
        try
        {
            var agent = AgentMap.Instance();
            if (agent == null) return false;
            agent->SetFlagMapMarker(map.TerritoryId, map.MapId, new System.Numerics.Vector3(map.RawX / 1000f, 0f, map.RawY / 1000f));
            return true;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "set map flag");
            return false;
        }
    }

    /// <summary>The player clicked another plugin's link: the handler that plugin registered with Dalamud for this command gets
    /// it, as a text-only string of the link's words. The game's chat hands over the link itself: a handler that reads the
    /// text sees the same words; one that reads the link payload gets a text payload here (a DalamudLinkPayload cannot be
    /// built outside Dalamud). A handler that throws: logged, and the status line says it took the link and failed.</summary>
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

    /// <summary>
    /// The player clicked a Party Finder link: the game's own AgentLookingForGroup.OpenListing, the call its chat makes for
    /// the same click (ffxiv_dx11.exe 2026.11.25 has exactly one call of it, in the chat link handler, right after it fetches
    /// agent 130 and checks it is not null). Runs on the game thread; not in a duty, PvP, a cutscene or a zone change, where
    /// the game's Party Finder cannot be viewed. "" when the game was asked, else why not.
    /// </summary>
    public string OpenPartyFinderListing(ulong listingId)
    {
        if (listingId == 0) return PartyFinderLinks.NoListing;
        try
        {
            var task = Svc.Framework.RunOnFrameworkThread(() => OpenListingOnGameThread(listingId));
            return task.IsCompleted ? task.Result : ""; // the draw thread is the game thread, so this is the usual case
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "open party finder listing");
            return "The game did not open this listing.";
        }
    }

    private static unsafe string OpenListingOnGameThread(ulong listingId)
    {
        try
        {
            if (!Svc.ClientState.IsLoggedIn) return "Log in to open Party Finder listings.";
            var c = Svc.Condition;
            if (Svc.ClientState.IsPvP
                || c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95]
                || c[ConditionFlag.InDeepDungeon] || c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51]
                || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78] || c[ConditionFlag.OccupiedInCutSceneEvent])
                return "The Party Finder can't be opened here.";
            var agent = AgentLookingForGroup.Instance();
            if (agent == null) return "The game's Party Finder is not ready yet.";
            return agent->OpenListing(listingId) ? "" : "The game did not open this listing.";
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "open party finder listing");
            return "The game did not open this listing.";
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
