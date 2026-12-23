// Hover tooltips and click/right-click menus for links and messages. See docs/dev/DESIGN.md §7.4.
using System;
using System.Globalization;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using PrimeChat.Contracts;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

/// <summary>
/// Link and message interaction. The painter reports hover/click/context; menus are opened here at the main
/// window's root (OpenPopup and BeginPopup must share one ID stack). Nothing here sends chat: "Send a tell" and
/// "Reply" only prepare the input box; the player still types and presses Enter.
/// </summary>
internal sealed class LinkInteraction
{
    private const string PopupId = "##pc_linkmenu";

    private readonly ChatUi ui;
    private LinkInfo? menuLink;
    private ChatMessage? menuMessage;
    private string? selectedText;
    private bool openRequested;

    public LinkInteraction(ChatUi ui) => this.ui = ui;

    // ------------------------------------------------------------------ events from the painter

    /// <summary>The link just submitted (the last ImGui item) is hovered, or controller-focused when fromPad.</summary>
    public void Tooltip(LinkInfo link, ChatMessage m, bool fromPad = false)
    {
        var host = ui.Host;
        if (link.Kind == LinkKind.Item && GameShowsItem(link, fromPad)) return;
        ui.Theme.BeginTooltip();
        try
        {
            switch (link.Kind)
            {
                case LinkKind.Item:
                    ItemTooltip(link, m);
                    break;
                case LinkKind.Map:
                    ImGui.TextUnformatted(MapText(link));
                    ImGui.TextColored(ui.Theme.TextMuted, "Click: open the map at this flag. Right-click: more.");
                    break;
                case LinkKind.Player:
                    ImGui.TextUnformatted(PlayerText(link));
                    ImGui.TextColored(ui.Theme.TextMuted, "Click or right-click: tell, tell tab, filter, copy.");
                    break;
                case LinkKind.Url:
                    ImGui.PushTextWrapPos(ImGui.GetFontSize() * 30f);
                    ImGui.TextUnformatted(link.Url);
                    ImGui.PopTextWrapPos();
                    ImGui.TextColored(ui.Theme.TextMuted, "Click: open in your browser (asks first). Right-click: copy.");
                    break;
                case LinkKind.Quest:
                    ImGui.TextUnformatted(host.GetRowName(link.Kind, link.RowId) ?? LinkText(link, m));
                    ImGui.TextColored(ui.Theme.TextMuted, "Quest — click: open in Journal. Right-click: more.");
                    break;
                case LinkKind.Emote:
                    ImGui.TextUnformatted(host.GetRowName(link.Kind, link.RowId) ?? LinkText(link, m));
                    ImGui.TextColored(ui.Theme.TextMuted, "Emote — click: show in Emotes. Right-click: more.");
                    break;
                case LinkKind.Status:
                {
                    var st = host.GetStatusTooltip(link.RowId);
                    if (st != null)
                    {
                        if (st.IconId != 0 && host.TryGetIcon(st.IconId, false, out var tex, out _))
                        {
                            ImGui.Image(tex, new Vector2(28f * Theme.Scale, 36f * Theme.Scale));
                            ImGui.SameLine();
                        }
                        ImGui.BeginGroup();
                        ImGui.TextUnformatted(st.Name.Length > 0 ? st.Name : LinkText(link, m));
                        ImGui.TextColored(ui.Theme.TextMuted, "Status effect");
                        ImGui.EndGroup();
                        if (st.Description.Length > 0)
                        {
                            ImGui.Separator();
                            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24f);
                            ImGui.TextUnformatted(st.Description);
                            ImGui.PopTextWrapPos();
                        }
                    }
                    else
                    {
                        ImGui.TextUnformatted(host.GetRowName(link.Kind, link.RowId) ?? LinkText(link, m));
                        ImGui.TextColored(ui.Theme.TextMuted, "Status effect");
                    }
                    break;
                }
                case LinkKind.Plugin:
                    ImGui.TextUnformatted(LinkText(link, m));
                    ImGui.TextColored(ui.Theme.TextMuted, PluginLinks.Tip(link.PluginName));
                    break;
                case LinkKind.PartyFinder:
                    ImGui.TextUnformatted(PartyFinderLinks.Title(link));
                    ImGui.TextColored(ui.Theme.TextMuted, PartyFinderLinks.Tip(link) + " Right-click: more.");
                    break;
                case LinkKind.Achievement:
                {
                    var ach = host.GetAchievementTooltip(link.RowId);
                    if (ach != null)
                    {
                        if (ach.IconId != 0 && host.TryGetIcon(ach.IconId, false, out var tex, out _))
                        {
                            ImGui.Image(tex, new Vector2(36f * Theme.Scale, 36f * Theme.Scale));
                            ImGui.SameLine();
                        }
                        ImGui.BeginGroup();
                        ImGui.TextColored(PrimeColors.Gold, ach.Name.Length > 0 ? ach.Name : LinkText(link, m));
                        if (ach.Points > 0) ImGui.TextColored(ui.Theme.TextMuted, ach.Points.ToString(CultureInfo.InvariantCulture) + " pts");
                        ImGui.EndGroup();
                        if (ach.Description.Length > 0)
                        {
                            ImGui.Separator();
                            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24f);
                            ImGui.TextUnformatted(ach.Description);
                            ImGui.PopTextWrapPos();
                        }
                        ImGui.TextColored(ui.Theme.TextMuted, "Click to open in Achievements");
                    }
                    else
                    {
                        ImGui.TextUnformatted(LinkText(link, m));
                        ImGui.TextColored(ui.Theme.TextMuted, "Achievement — click to open in Achievements");
                    }
                    break;
                }
                default:
                    ImGui.TextUnformatted(LinkText(link, m));
                    break;
            }
        }
        finally
        {
            ui.Theme.EndTooltip();
        }
    }

    /// <summary>Hands another plugin's link to its handler. Only on the player's click or menu pick, never on hover or draw.</summary>
    private void UsePluginLink(LinkInfo link, string text)
    {
        var result = ui.Host.RunPluginLink(link, text);
        if (result == PluginLinkResult.NotTaken) ui.SetStatus(PluginLinks.NoAnswer(link.PluginName), StatusKind.Warning);
        else if (result == PluginLinkResult.Failed) ui.SetStatus(PluginLinks.Failed(link.PluginName), StatusKind.Warning);
    }

    public void Click(LinkInfo link, ChatMessage m)
    {
        switch (link.Kind)
        {
            case LinkKind.Map:
                if (!ui.Host.OpenMap(link)) ui.SetStatus("The game did not open the map for this flag.", StatusKind.Warning);
                break;
            case LinkKind.Quest:
                if (!ui.Host.OpenQuestJournal(link.RowId)) ui.SetStatus("Could not open this quest in the Journal.", StatusKind.Warning);
                break;
            case LinkKind.Achievement:
                if (!ui.Host.OpenAchievement(link.RowId)) ui.SetStatus("Could not open Achievements for this link.", StatusKind.Warning);
                break;
            case LinkKind.Emote:
                if (!ui.Host.OpenEmote(link.RowId)) ui.SetStatus("Could not open Emotes for this link.", StatusKind.Warning);
                break;
            case LinkKind.Url:
                ui.Url.Ask(link.Url);
                break;
            case LinkKind.Plugin:
                UsePluginLink(link, LinkText(link, m));
                break;
            case LinkKind.PartyFinder:
                if (PartyFinderLinks.IsOldLine(link)) break; // a line saved before the whole id was kept: text only
                var (said, kind) = PartyFinderLinks.Click(link, ui.Host.OpenPartyFinderListing);
                ui.SetStatus(said, kind);
                break;
            case LinkKind.None:
                break;
            default:
                Context(link, m);
                break;
        }
    }

    /// <summary>Right-click / Select / Menu key: link menu, or the message menu when link is null.</summary>
    public void Context(LinkInfo? link, ChatMessage m, string? selectedText = null)
    {
        menuLink = link is { Kind: LinkKind.None } ? null : link;
        menuMessage = m;
        this.selectedText = selectedText;
        openRequested = true;
    }

    // ------------------------------------------------------------------ menus (called at the window root)

    public void DrawPopups()
    {
        if (openRequested)
        {
            openRequested = false;
            ImGui.OpenPopup(PopupId);
        }
        if (!ImGui.BeginPopup(PopupId)) return;
        try
        {
            var m = menuMessage;
            if (m == null) { ImGui.CloseCurrentPopup(); return; }
            if (ImGui.IsKeyPressed(ImGuiKey.Escape) || ui.PadBackPressed) { ImGui.CloseCurrentPopup(); return; }
            if (menuLink != null) LinkMenu(menuLink, m);
            else MessageMenu(m);
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private void LinkMenu(LinkInfo link, ChatMessage m)
    {
        var host = ui.Host;
        switch (link.Kind)
        {
            case LinkKind.Item:
            {
                var name = ItemName(link, m);
                var tip = host.GetItemTooltip(link.ItemId, link.Hq);
                ImGui.TextColored(Theme.Muted, name);
                ImGui.Separator();
                if (ImGui.MenuItem("Link in chat"))
                {
                    ui.Input.InsertItemLink(host.MakeItemLink(link.ItemId, link.Hq), ItemLinkSource.LinkInChatMenu);
                    ImGui.CloseCurrentPopup();
                }
                PrimeTheme.Tooltip("Puts the item link in the input box. You still press Enter to send.");
                if (tip?.CanEquip == true)
                {
                    if (ImGui.MenuItem("Try on") && !host.TryOnItem(link.ItemId))
                        ui.SetStatus("Could not open Fitting Room for this item.", StatusKind.Warning);
                    if (ImGui.MenuItem("Compare") && !host.CompareItem(link.ItemId))
                        ui.SetStatus("Could not compare this item.", StatusKind.Warning);
                }
                if (ImGui.MenuItem("Search for item") && !host.SearchForItem(link.ItemId))
                    ui.SetStatus("Could not search inventories for this item.", StatusKind.Warning);
                if (tip?.UsedInRecipe == true && ImGui.MenuItem("Search recipes using this") && !host.SearchRecipesUsing(link.ItemId))
                    ui.SetStatus("Could not search recipes for this item.", StatusKind.Warning);
                ImGui.Separator();
                if (ImGui.MenuItem("Copy name")) { ImGui.SetClipboardText(name); ui.SetStatus("Copied.", StatusKind.Info); }
                if (ImGui.MenuItem("Search history for it")) ui.Search.OpenWith(text: name, sender: null);
                break;
            }
            case LinkKind.Map:
            {
                var text = MapText(link);
                ImGui.TextColored(Theme.Muted, text);
                ImGui.Separator();
                if (ImGui.MenuItem("Open map") && !host.OpenMap(link)) ui.SetStatus("The game did not open the map for this flag.", StatusKind.Warning);
                if (ImGui.MenuItem("Link in chat"))
                {
                    // <flag> is the game's current flag, so point it at this link first (a received link does not move it).
                    if (host.SetMapFlag(link)) ui.Input.InsertPlainText("<flag>");
                    else ui.SetStatus("The game did not set your map flag here, so <flag> was not added.", StatusKind.Warning);
                    ImGui.CloseCurrentPopup();
                }
                PrimeTheme.Tooltip("Sets your map flag to this place and adds <flag> to your input line. You still press Enter to send.");
                if (ImGui.MenuItem("Copy place and coordinates")) { ImGui.SetClipboardText(text); ui.SetStatus("Copied.", StatusKind.Info); }
                break;
            }
            case LinkKind.Player:
                PlayerItems(link, m);
                break;
            case LinkKind.Url:
            {
                ImGui.TextColored(Theme.Muted, Shorten(link.Url, 60));
                ImGui.Separator();
                if (ImGui.MenuItem("Open in browser...")) ui.Url.Ask(link.Url);
                if (ImGui.MenuItem("Copy link")) { ImGui.SetClipboardText(link.Url); ui.SetStatus("Copied.", StatusKind.Info); }
                break;
            }
            case LinkKind.Plugin:
            {
                var text = LinkText(link, m);
                ImGui.TextColored(Theme.Muted, Shorten(text, 60));
                ImGui.Separator();
                if (ImGui.MenuItem("Use the link (" + link.PluginName + ")"))
                {
                    UsePluginLink(link, text);
                    ImGui.CloseCurrentPopup();
                }
                if (ImGui.MenuItem("Copy text")) { ImGui.SetClipboardText(text); ui.SetStatus("Copied.", StatusKind.Info); }
                break;
            }
            case LinkKind.PartyFinder:
            {
                var text = LinkText(link, m);
                ImGui.TextColored(Theme.Muted, Shorten(text.Length > 0 ? text : PartyFinderLinks.Title(link), 60));
                ImGui.Separator();
                if (!PartyFinderLinks.IsOldLine(link) && ImGui.MenuItem("Open in Party Finder", "", false, PartyFinderLinks.CanOpen(link)))
                {
                    var (said, kind) = PartyFinderLinks.Click(link, ui.Host.OpenPartyFinderListing);
                    ui.SetStatus(said, kind);
                    ImGui.CloseCurrentPopup();
                }
                if (ImGui.MenuItem("Copy text")) { ImGui.SetClipboardText(text); ui.SetStatus("Copied.", StatusKind.Info); }
                break;
            }
            case LinkKind.Achievement:
            {
                var name = host.GetRowName(LinkKind.Achievement, link.RowId) ?? LinkText(link, m);
                ImGui.TextColored(PrimeColors.Gold, Shorten(name, 60));
                ImGui.Separator();
                if (ImGui.MenuItem("Open in Achievements"))
                {
                    if (!host.OpenAchievement(link.RowId)) ui.SetStatus("Could not open Achievements for this link.", StatusKind.Warning);
                    ImGui.CloseCurrentPopup();
                }
                if (ImGui.MenuItem("Copy achievement name")) { ImGui.SetClipboardText(name); ui.SetStatus("Copied.", StatusKind.Info); }
                break;
            }
            default:
            {
                var text = link.Kind is LinkKind.Quest or LinkKind.Status or LinkKind.Emote
                    ? host.GetRowName(link.Kind, link.RowId) ?? LinkText(link, m)
                    : LinkText(link, m);
                ImGui.TextColored(Theme.Muted, Shorten(text, 60));
                ImGui.Separator();
                if (link.Kind == LinkKind.Quest && ImGui.MenuItem("Open in Journal"))
                {
                    if (!host.OpenQuestJournal(link.RowId)) ui.SetStatus("Could not open this quest in the Journal.", StatusKind.Warning);
                    ImGui.CloseCurrentPopup();
                }
                if (link.Kind == LinkKind.Emote && ImGui.MenuItem("Show in Emotes"))
                {
                    if (!ui.Host.OpenEmote(link.RowId)) ui.SetStatus("Could not open Emotes for this link.", StatusKind.Warning);
                    ImGui.CloseCurrentPopup();
                }
                if (ImGui.MenuItem("Copy text")) { ImGui.SetClipboardText(text); ui.SetStatus("Copied.", StatusKind.Info); }
                break;
            }
        }
        ImGui.Separator();
        if (ImGui.BeginMenu("Message"))
        {
            MessageMenu(m);
            ImGui.EndMenu();
        }
    }

    /// <summary>The player's menu: on a name, and on an action line, which shows no name (the owner, 2026-12-11).</summary>
    private void PlayerItems(LinkInfo link, ChatMessage m)
    {
        var target = TellTarget.Format(link.PlayerName, link.WorldName);
        ImGui.TextColored(Theme.Muted, PlayerText(link));
        ImGui.Separator();
        if (ImGui.MenuItem("Send a tell")) { ui.Input.StartTell(target); ImGui.CloseCurrentPopup(); }
        PrimeTheme.Tooltip("Switches the input to a tell to this player.");
        if (ImGui.MenuItem("Open tell tab")) ui.OpenTellTab(target);
        if (ImGui.MenuItem("Invite to party"))
        {
            var invited = ui.Host.InviteToParty(link.PlayerName, link.WorldId, m.Time);
            ui.SetStatus(invited
                ? "Party invite asked for " + link.PlayerName + " (the game shows the result)."
                : "Could not invite this player.", invited ? StatusKind.Info : StatusKind.Warning);
        }
        PrimeTheme.Tooltip("The game's own party invite, the same as in its player menu.");
        var nearby = ui.Host.PlayerNearby(link.PlayerName, link.WorldId, m.Time);
        var nearbyBlacklist = ui.Host.PlayerNearby(link.PlayerName, link.WorldId, m.Time, blacklist: true);
        const string notNearby = "They must be nearby or in your party (or use Player Search on their world).";
        const string noWorldBlacklist = "This line has no world, so Prime Chat can't be sure who it is: use the game's own menu on them to blacklist.";
        if (ImGui.MenuItem("Examine", "", false, nearby))
        {
            if (!ui.Host.ExaminePlayer(link.PlayerName, link.WorldId, m.Time))
                ui.SetStatus("Player is not nearby to examine.", StatusKind.Warning);
        }
        PrimeTheme.Tooltip(nearby ? "Inspect this player's gear." : notNearby);
        if (ImGui.MenuItem("View Adventurer Plate", "", false, nearby))
        {
            if (!ui.Host.OpenAdventurerPlate(link.PlayerName, link.WorldId, m.Time))
                ui.SetStatus("Player is not nearby.", StatusKind.Warning);
        }
        PrimeTheme.Tooltip(nearby ? "Open this player's Adventurer Plate." : notNearby);
        if (ImGui.MenuItem("View search info", "", false, nearby))
        {
            if (!ui.Host.ViewSearchInfo(link.PlayerName, link.WorldId, m.Time))
                ui.SetStatus("Player is not nearby.", StatusKind.Warning);
        }
        PrimeTheme.Tooltip(nearby ? "View this player's Search Info." : notNearby);
        if (ImGui.MenuItem("Target", "", false, nearby))
        {
            if (!ui.Host.TargetPlayer(link.PlayerName, link.WorldId, m.Time))
                ui.SetStatus("Player is not nearby.", StatusKind.Warning);
        }
        PrimeTheme.Tooltip(nearby ? "Target this player." : notNearby);
        if (ImGui.MenuItem("Add to Friend List", "", false, nearby))
        {
            var why = ui.Host.AddPlayerToList(link.PlayerName, link.WorldId, m.Time, blacklist: false);
            ui.SetStatus(why.Length == 0 ? "Asking the game to add " + link.PlayerName + " to your Friend List..." : why, why.Length == 0 ? StatusKind.Info : StatusKind.Warning);
        }
        PrimeTheme.Tooltip(nearby ? "Sends the game's friend request (/friendlist add) to this player." : notNearby);
        if (ImGui.MenuItem("Add to Blacklist", "", false, nearbyBlacklist))
        {
            var why = ui.Host.AddPlayerToList(link.PlayerName, link.WorldId, m.Time, blacklist: true);
            ui.SetStatus(why.Length == 0 ? "Asking the game to blacklist " + link.PlayerName + "..." : why, why.Length == 0 ? StatusKind.Info : StatusKind.Warning);
        }
        PrimeTheme.Tooltip(nearbyBlacklist ? "Adds this player to the game's blacklist (/blacklist add)." : nearby ? noWorldBlacklist : notNearby);
        if (ImGui.MenuItem("Mute player", "", false, nearby))
        {
            var muted = ui.Host.MutePlayer(link.PlayerName, link.WorldId, m.Time);
            ui.SetStatus(muted ? "Muted " + link.PlayerName + "." : "Player is not nearby or account id unavailable.", muted ? StatusKind.Info : StatusKind.Warning);
        }
        PrimeTheme.Tooltip(nearby ? "Adds this player to the game's Mute List." : notNearby);
        if (ui.Host.CanKickFromParty(link.PlayerName, link.WorldId, m.Time) && ImGui.MenuItem("Kick from party"))
        {
            ui.Host.KickFromParty(link.PlayerName, link.WorldId, m.Time);
            ImGui.CloseCurrentPopup();
        }
        if (ImGui.MenuItem("Copy name")) { ImGui.SetClipboardText(link.PlayerName); ui.SetStatus("Copied.", StatusKind.Info); }
        if (link.WorldName.Length > 0 && ImGui.MenuItem("Copy name@world")) { ImGui.SetClipboardText(target); ui.SetStatus("Copied.", StatusKind.Info); }
        ImGui.Separator();
        var isPinned = ui.RpScene.IsPinned(link.PlayerName);
        if (ImGui.MenuItem(isPinned ? "Remove from RP scene" : "Pin to RP scene"))
        {
            var nowPinned = ui.RpScene.TogglePin(link.PlayerName);
            ui.SetStatus(nowPinned ? "Pinned " + link.PlayerName + " to RP scene." : "Removed " + link.PlayerName + " from RP scene.", StatusKind.Info);
        }
        ui.Theme.Tooltip("Highlights this character's posts and lets you focus on your RP partners in crowded venues.");
        if (ImGui.MenuItem("Show only this player in this tab")) ui.AddQuickFilter(link.PlayerName, RuleMode.Include);
        if (ImGui.MenuItem("Hide this player in this tab")) ui.AddQuickFilter(link.PlayerName, RuleMode.Exclude);
        if (ImGui.MenuItem("Search their messages")) ui.Search.OpenWith(text: null, sender: link.PlayerName);
    }

    private void MessageMenu(ChatMessage m)
    {
        // an action line has no name to right-click: its menu carries the player's menu first
        var nameless = m.SenderName.Length > 0 && ActionLines.HidesName(m, ui.Style.TextMarks);
        if (nameless)
        {
            PlayerItems(LinkInfo.ForPlayer(m.SenderName, m.SenderWorldId, m.SenderTellWorld), m);
            ImGui.Separator();
        }
        if (!string.IsNullOrEmpty(selectedText) && ImGui.MenuItem("Copy selection"))
        {
            ImGui.SetClipboardText(selectedText);
            ui.SetStatus("Copied selection.", StatusKind.Info);
        }
        if (ImGui.MenuItem("Copy text")) { ImGui.SetClipboardText(m.PlainText); ui.SetStatus("Copied.", StatusKind.Info); }
        if (ImGui.MenuItem("Copy with time and sender")) { ImGui.SetClipboardText(FullLine(m)); ui.SetStatus("Copied.", StatusKind.Info); }
        if (ui.Search.IsOpen && !ui.Search.InContext && ImGui.MenuItem("Show in context")) ui.Search.ShowContext(m);
        var reply = SendChannels.FromIncoming(m.Channel);
        if (reply.HasValue)
        {
            var target = Channels.IsTell(m.Channel) && m.SenderName.Length > 0 ? m.SenderTellTarget : null;
            if (ImGui.MenuItem("Reply in " + SendChannels.Label(reply.Value)))
            {
                ui.Input.SetChannel(reply.Value, target, focus: true);
                ImGui.CloseCurrentPopup();
            }
        }
        if (m.SenderName.Length > 0 && !nameless)
        {
            var isPinned = ui.RpScene.IsPinned(m.SenderName);
            if (ImGui.MenuItem(isPinned ? "Unpin " + m.SenderName + " from RP scene" : "Pin " + m.SenderName + " to RP scene"))
            {
                var nowPinned = ui.RpScene.TogglePin(m.SenderName);
                ui.SetStatus(nowPinned ? "Pinned " + m.SenderName + " to RP scene." : "Unpinned " + m.SenderName + " from RP scene.", StatusKind.Info);
            }
            if (ImGui.MenuItem("Search this sender")) ui.Search.OpenWith(text: null, sender: m.SenderName);
            if (ImGui.MenuItem("Send " + m.SenderName + " a tell"))
            {
                ui.Input.StartTell(m.SenderTellTarget);
                ImGui.CloseCurrentPopup();
            }
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Settings > "Item link hover": the game's own item tooltip shows this item (true), or Prime Chat's card is
    /// drawn (false). The link's place is given in game-window coordinates; a window outside the game gives none.</summary>
    private bool GameShowsItem(LinkInfo link, bool fromPad)
    {
        var rect = default(HudRect);
        var main = ImGui.GetMainViewport();
        if (ImGui.GetWindowViewport().ID == main.ID)
        {
            var min = ImGui.GetItemRectMin() - main.Pos;
            var max = ImGui.GetItemRectMax() - main.Pos;
            rect = new HudRect((int)MathF.Round(min.X), (int)MathF.Round(min.Y), (int)MathF.Round(max.X - min.X), (int)MathF.Round(max.Y - min.Y));
        }
        return ui.Host.HoverItemInGame(link, rect, fromPad);
    }

    private void ItemTooltip(LinkInfo link, ChatMessage m)
    {
        var host = ui.Host;
        var tt = host.GetItemTooltip(link.ItemId, link.Hq);
        if (tt == null)
        {
            ImGui.TextUnformatted(LinkText(link, m));
            ImGui.TextColored(ui.Theme.TextMuted, "Item #" + link.ItemId.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            var iconSize = new Vector2(40f * Theme.Scale);
            if (tt.IconId != 0 && host.TryGetIcon(tt.IconId, link.Hq, out var tex, out _))
            {
                ImGui.Image(tex, iconSize);
                ImGui.SameLine();
            }
            ImGui.BeginGroup();
            ImGui.TextColored(Theme.Rarity(tt.Rarity, ui.Theme.Palette.IsLight), tt.Name + (link.Hq ? " (HQ)" : "") + (link.Collectible ? " (collectable)" : ""));
            if (tt.ItemLevel > 0 || tt.EquipLevel > 0)
            {
                var parts = tt.ItemLevel > 0 ? "Item level " + tt.ItemLevel.ToString(CultureInfo.InvariantCulture) : "";
                if (tt.EquipLevel > 0) parts += (parts.Length > 0 ? "   " : "") + "Equip level " + tt.EquipLevel.ToString(CultureInfo.InvariantCulture);
                ImGui.TextUnformatted(parts);
            }
            if (tt.Category.Length > 0) ImGui.TextColored(ui.Theme.TextMuted, tt.Category);
            if (tt.Untradable || tt.Unique)
                ImGui.TextColored(ui.Theme.WarnCol, tt.Untradable && tt.Unique ? "Unique, untradable" : tt.Unique ? "Unique" : "Untradable");
            ImGui.EndGroup();
            if (tt.Description.Length > 0)
            {
                ImGui.Separator();
                ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24f);
                ImGui.TextUnformatted(FirstLines(tt.Description, 3));
                ImGui.PopTextWrapPos();
            }
        }
        ImGui.TextColored(ui.Theme.TextMuted, "Click or right-click: link in chat, copy, search.");
    }

    internal static string MapText(LinkInfo l)
    {
        var place = l.PlaceName.Length > 0 ? l.PlaceName : "Map";
        return string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.0}, {2:0.0})", place, l.X, l.Y);
    }

    private static string PlayerText(LinkInfo l) => l.WorldName.Length > 0 ? l.PlayerName + "@" + l.WorldName : l.PlayerName;

    /// <summary>The visible text of a link (all segments sharing the instance), without the game's private-use glyphs.</summary>
    internal static string LinkText(LinkInfo link, ChatMessage m)
    {
        if (link.Kind == LinkKind.Player && link.PlayerName.Length > 0) return link.PlayerName;
        var sb = new StringBuilder();
        foreach (var s in m.Segments)
            if (ReferenceEquals(s.Link, link)) sb.Append(s.Text);
        return StripGlyphs(sb.ToString()).Trim();
    }

    private string ItemName(LinkInfo link, ChatMessage m)
    {
        var tt = ui.Host.GetItemTooltip(link.ItemId, link.Hq);
        if (tt != null && tt.Name.Length > 0) return tt.Name;
        return LinkText(link, m).Trim('[', ']', ' ');
    }

    internal static string StripGlyphs(string s)
    {
        var any = false;
        foreach (var c in s) if (c is >= '' and <= '') { any = true; break; }
        if (!any) return s;
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) if (c is not (>= '' and <= '')) sb.Append(c);
        return sb.ToString();
    }

    internal string FullLine(ChatMessage m)
    {
        var style = ui.Style;
        var time = LineLayout.FormatTime(m.Time, style, true);
        var text = StripGlyphs(m.PlainText);
        return m.SenderName.Length > 0 ? $"[{time}] {m.SenderDisplay}: {text}" : $"[{time}] {text}";
    }

    private static string FirstLines(string s, int n)
    {
        var idx = 0;
        for (var k = 0; k < n; k++)
        {
            var nl = s.IndexOf('\n', idx);
            if (nl < 0) return s;
            idx = nl + 1;
        }
        return s.Substring(0, Math.Max(0, idx - 1)) + " ...";
    }

    internal static string Shorten(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 3) + "...";
}
