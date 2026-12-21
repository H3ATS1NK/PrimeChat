// Tabs with unread badges, "»" menu for tabs that don't fit, tab context menu, "+" presets. See docs/dev/DESIGN.md §7.2.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

/// <summary>
/// The tab strip, styled like the game's tabs (amber underline under the selected one). Order = ChatSettings.Tabs
/// (reordered with Move left/right, not ImGui drag). A tab is its name plus equal padding, always; the unread count is a
/// small badge drawn on its corner, so the strip never moves while counts change. The label is
/// cached per tab ("Name   ###id": the ### part keeps the ImGui id stable). Tell tabs with unread lines are drawn in the
/// accent colour (steady, no blinking).
/// </summary>
internal sealed class TabBar
{
    private const string CtxPopup = "##pc_tabctx";
    private const string AddPopup = "##pc_addtab";

    private readonly ChatUi ui;
    private readonly Dictionary<string, TabLabels> labels = new();
    private readonly List<float> fullW = new();
    private readonly List<float> shortW = new();
    private readonly List<TabDefinition> hiddenTabs = new();
    private const string MorePopup = "##pc_moretabs";
    private bool openMore;

    /// <summary>A tab's two labels ("Name   ###id" / "Nm   ###id") and their widths on the strip, at one font size.</summary>
    private sealed record TabLabels(string Name, bool Tell, bool Pin, string Short, string FullText, string ShortText, string FullLabel, string ShortLabel, float FullW, float ShortW);
    private string pinPad = "";
    private float pinIconW;
    private readonly Dictionary<int, string> badgeText = new();
    private readonly TabLanding landing = new(); // the tab on screen and the player's picks (Core)
    private string? ctxTabId;
    private bool openCtx;
    private bool openAdd;
    private string renameBuf = "";
    private bool renameFocus;
    private bool confirmRemove;
    private float padFontSize = -1;
    private float padFrameX = -1;

    public TabBar(ChatUi ui) => this.ui = ui;

    /// <summary>The tab shown last frame (may be null when there are no tabs).</summary>
    public TabDefinition? Current { get; private set; }

    /// <summary>The tab on screen and the player's recorded picks: only a pick re-aims a kept input line.</summary>
    internal TabLanding Landing => landing;

    /// <summary>The player asked for this tab (a menu, Open tell tab, a tell started from a menu).</summary>
    public void Select(string tabId) => landing.Pick(tabId);

    public void Step(int dir)
    {
        var tabs = ui.Host.Settings.Tabs;
        if (tabs.Count == 0) return;
        var idx = ChatUi.IndexOfTab(tabs, Current?.Id);
        idx = ((idx < 0 ? 0 : idx) + dir + tabs.Count) % tabs.Count;
        landing.Pick(tabs[idx].Id);
    }

    public void SelectIndex(int index)
    {
        var tabs = ui.Host.Settings.Tabs;
        if (index >= 0 && index < tabs.Count) landing.Pick(tabs[index].Id);
    }

    /// <summary>Selects the next tab (after the current one) with unread lines. False when there is none.</summary>
    public bool NextUnread()
    {
        var id = ui.Host.Store.NextUnreadTab(Current?.Id);
        if (id == null || id == Current?.Id)
        {
            ui.SetStatus("No other tab has unread lines.", StatusKind.Info);
            return false;
        }
        landing.Pick(id);
        return true;
    }

    public void Draw()
    {
        var settings = ui.Host.Settings;
        var tabs = settings.Tabs;
        var store = ui.Host.Store;

        if (tabs.Count == 0)
        {
            Current = null;
            landing.Frame(null, tabs);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ui.Theme.TextMuted, "No tabs yet. Add one:");
            PresetButtons("##empty", AddPreset, sameLineFirst: true);
            return;
        }

        if (settings.Aesthetic != ChatAesthetic.Legacy)
        {
            DrawStyledHorizontal(settings, tabs, store);
            return;
        }

        UpdateBadgePad();
        var layout = LayoutTabs(settings, tabs);
        TabDefinition? shown = null;
        string? closeId = null;
        hiddenTabs.Clear();
        var hiddenUnread = 0;
        var hiddenTell = false;
        // never scrolls or wraps: what doesn't fit is in the "»" menu; ResizeDown only if the measuring is a pixel off
        if (ImGui.BeginTabBar("##pc_tabs", ImGuiTabBarFlags.FittingPolicyResizeDown | ImGuiTabBarFlags.NoCloseWithMiddleMouseButton))
        {
            try
            {
                for (var i = 0; i < tabs.Count; i++)
                {
                    var tab = tabs[i];
                    var unread = tab.CountUnread ? store.UnreadCount(tab.Id) : 0;
                    if (!layout.Visible[i])
                    {
                        hiddenTabs.Add(tab);
                        hiddenUnread += unread;
                        if (tab.TellPartner != null && unread > 0) hiddenTell = true;
                        continue;
                    }
                    var l = Labels(tab, unread);
                    var label = layout.Short ? l.ShortLabel : l.FullLabel;
                    var flags = landing.Pending == tab.Id ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                    var tellUnread = tab.TellPartner != null && unread > 0;
                    if (tellUnread) ImGui.PushStyleColor(ImGuiCol.Text, PrimeColors.Accent);
                    bool selected;
                    if (tab.TellPartner != null)
                    {
                        var open = true;
                        selected = PrimeTheme.TabItem(label, ref open, flags);
                        if (!open) closeId = tab.Id;
                    }
                    else
                    {
                        selected = PrimeTheme.TabItem(label, flags);
                    }
                    if (tellUnread) ImGui.PopStyleColor();
                    var min = ImGui.GetItemRectMin();
                    var max = ImGui.GetItemRectMax();
                    var hovered = ImGui.IsItemHovered();
                    var focused = ImGui.IsItemFocused();
                    var rightClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
                    // a click (or a controller press) on a tab is the player's pick; ImGui selects it by itself
                    if (closeId != tab.Id && ImGui.IsItemActivated()) landing.Clicked(tab.Id); // only a press ImGui acted on
                    if (selected)
                    {
                        shown = tab;
                        ImGui.EndTabItem();
                    }
                    if (l.Pin) DrawPin(min, max, tellUnread);
                    if (unread > 0 && tab.CountUnread) DrawBadge(tab, layout.Short ? l.ShortText : l.FullText, unread, min, max);
                    if (rightClicked || (focused && ui.ContextPressed))
                    {
                        ctxTabId = tab.Id;
                        openCtx = true;
                    }
                    if (hovered && !ImGui.IsPopupOpen(CtxPopup))
                        Tip(TabTooltip(tab, unread));
                }
                if (hiddenTabs.Count > 0) MoreButton(hiddenUnread, hiddenTell);
                TrailingButtons(settings);
            }
            finally
            {
                ImGui.EndTabBar();
            }
        }
        // the tab bar, not ImGui, chooses where to land when the tab on screen leaves the row (Core.TabLanding)
        var current = landing.Frame(shown?.Id, tabs);
        var at = ChatUi.IndexOfTab(tabs, current); // no closure: this runs every frame
        Current = at < 0 ? null : tabs[at];

        if (closeId != null) ui.CloseTellTab(closeId);
        DrawContextMenu();
        DrawAddMenu();
        DrawMoreMenu();
    }

    private void DrawStyledHorizontal(ChatSettings settings, List<TabDefinition> tabs, ChatStore store)
    {
        var pal = ui.Theme.Palette;
        var pack = ui.Theme.ResolvedIcons;
        var sc = Theme.Scale;
        var isGlass = settings.Aesthetic == ChatAesthetic.AetherGlass;
        var isStory = settings.Aesthetic == ChatAesthetic.Storybook;
        var hideNonRp = isStory && settings.RpHideNonRpIcons;
        var showIcons = settings.ShowTabIcons && pack != ChatIconPack.TextTagsOnly && !hideNonRp;

        var activeIdx = ChatUi.IndexOfTab(tabs, landing.Pending ?? Current?.Id);
        if (activeIdx < 0) activeIdx = ChatUi.IndexOfTab(tabs, Current?.Id);
        if (activeIdx < 0) activeIdx = 0;

        var rowH = Math.Max(26f * sc, ImGui.GetFrameHeight());
        var btnSz = Math.Max(22f * sc, rowH - 2f * sc);
        var showPadBtn = ui.Main.PadButtonShown && !hideNonRp;
        // Storybook with hideNonRp shows 7 serene icons (Veil, Scene, Export, Search, Add, Settings, Close) + Mood pill + RP pill
        var chromeCount = isStory ? (hideNonRp ? 7 : (showPadBtn ? 11 : 10)) : (showPadBtn ? 8 : 7);
        var rpBtnW = ImGui.CalcTextSize("RP").X + 14f * sc;
        var moodLabel = ChatThemes.ShortName(settings.RpStyle);
        var moodBtnW = isStory ? ImGui.CalcTextSize(moodLabel).X + 22f * sc : 0f;
        var rightW = (btnSz + 3f * sc) * chromeCount + rpBtnW + (isStory ? moodBtnW + 4f * sc : 0f) + 8f * sc;

        fullW.Clear();
        shortW.Clear();
        var iconExtra = showIcons ? (16f * sc) : 0f;
        foreach (var t in tabs)
        {
            var unread = t.CountUnread ? store.UnreadCount(t.Id) : 0;
            var tell = t.TellPartner != null;
            var pinW = tell && t.Pinned ? (11f * sc) : 0f;
            var shortName = TabStrip.ShortName(t.Name, tell);
            var bTxt = BadgeText(unread);
            var badgeW = unread > 0 ? (ImGui.CalcTextSize(bTxt).X * BadgeScale + 13f * sc) : 0f;
            var closeW = tell ? 16f * sc : 0f;
            var padW = 18f * sc;
            fullW.Add(ImGui.CalcTextSize(t.Name).X + pinW + iconExtra + badgeW + closeW + padW);
            shortW.Add(ImGui.CalcTextSize(shortName).X + pinW + iconExtra + badgeW + closeW + padW);
        }
        var availTabs = Math.Max(60f, ImGui.GetContentRegionAvail().X - rightW);
        var menuW = ImGui.CalcTextSize(MoreLabelWidest).X + 18f * sc;
        var layout = TabStrip.Layout(fullW, shortW, 4f * sc, availTabs, menuW, activeIdx);

        hiddenTabs.Clear();
        var hiddenUnread = 0;
        var hiddenTell = false;
        string? closeId = null;
        TabDefinition? shown = null;
        TabDefinition? clickedTab = null;
        var dl = ImGui.GetWindowDrawList();
        var startPos = ImGui.GetCursorScreenPos();
        var totalW = ImGui.GetContentRegionAvail().X;
        var cx = startPos.X;

        for (var i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            var unread = tab.CountUnread ? store.UnreadCount(tab.Id) : 0;
            if (!layout.Visible[i])
            {
                hiddenTabs.Add(tab);
                hiddenUnread += unread;
                if (tab.TellPartner != null && unread > 0) hiddenTell = true;
                continue;
            }
            var active = i == activeIdx;
            if (active) shown = tab;
            var tell = tab.TellPartner != null;
            var pin = tell && tab.Pinned;
            var name = layout.Short ? TabStrip.ShortName(tab.Name, tell) : tab.Name;
            var w = layout.Short ? shortW[i] : fullW[i];
            var p0 = new Vector2(cx, startPos.Y);
            var p1 = new Vector2(cx + w, startPos.Y + rowH);
            cx += w + 4f * sc;

            ImGui.SetCursorScreenPos(p0);
            ImGui.PushID(tab.Id);
            var clicked = ImGui.InvisibleButton("##tab", p1 - p0);
            var activated = ImGui.IsItemActivated();
            var hovered = ImGui.IsItemHovered();
            var focused = ImGui.IsItemFocused();
            var rightClick = ImGui.IsItemClicked(ImGuiMouseButton.Right) || (focused && ui.ContextPressed);

            var closeHovered = false;
            var closeClicked = false;
            if (tell)
            {
                var c0 = new Vector2(p1.X - 16f * sc, p0.Y + (rowH - 14f * sc) * 0.5f);
                var c1 = c0 + new Vector2(12f * sc, 14f * sc);
                closeHovered = hovered && ImGui.IsMouseHoveringRect(c0, c1);
                if (clicked && closeHovered) { closeClicked = true; activated = false; }
            }
            ImGui.PopID();

            if (closeClicked) closeId = tab.Id;
            else if ((activated || clicked) && !closeHovered) { landing.Clicked(tab.Id); clickedTab = tab; }
            if (rightClick) { ctxTabId = tab.Id; openCtx = true; }
            if (hovered && !ImGui.IsPopupOpen(CtxPopup)) Tip(TabTooltip(tab, unread));

            if (isGlass)
            {
                var pillCol = active ? Theme.Pack(pal.AccentMed) : hovered ? Theme.Pack(pal.BgHover) : 0u;
                if (pillCol != 0u) dl.AddRectFilled(p0, p1, pillCol, rowH * 0.5f);
                if (active)
                {
                    dl.AddRect(p0, p1, Theme.Pack(pal.AccentBorder), rowH * 0.5f);
                    dl.AddRectFilled(new Vector2(p0.X + 8f * sc, p1.Y - 2.5f * sc), new Vector2(p1.X - 8f * sc, p1.Y), Theme.Pack(pal.Accent), 1.2f * sc);
                }
            }
            else if (isStory)
            {
                var rp = settings.RpStyle;
                if (rp == RpStyle.Formal)
                {
                    if (active)
                    {
                        var topCol = Theme.Pack(pal.AccentSoft);
                        var botCol = topCol & 0x00FFFFFFu;
                        dl.AddRectFilledMultiColor(p0, p1, topCol, topCol, botCol, botCol);
                        dl.AddRectFilled(new Vector2(p0.X + 4f * sc, p1.Y - 1.8f * sc), new Vector2(p1.X - 4f * sc, p1.Y), Theme.Pack(pal.Accent));
                        var tabCx = (p0.X + p1.X) * 0.5f;
                        var d = 2.2f * sc;
                        dl.AddQuadFilled(new Vector2(tabCx, p1.Y - d * 2f), new Vector2(tabCx + d, p1.Y - d), new Vector2(tabCx, p1.Y), new Vector2(tabCx - d, p1.Y - d), Theme.Pack(pal.Accent));
                    }
                    else if (hovered)
                    {
                        dl.AddRectFilled(p0, p1, Theme.Pack(pal.BgHover), 2f * sc);
                        dl.AddLine(new Vector2(p0.X + 4f * sc, p1.Y - 1f), new Vector2(p1.X - 4f * sc, p1.Y - 1f), Theme.Pack(pal.Border), 1f);
                    }
                }
                else if (rp == RpStyle.Romantic)
                {
                    if (active)
                    {
                        var botCol = Theme.Pack(pal.AccentSoft);
                        var topCol = botCol & 0x00FFFFFFu;
                        dl.AddRectFilledMultiColor(p0, p1, topCol, topCol, botCol, botCol);
                        dl.AddRect(p0, p1, Theme.Pack(pal.AccentBorder), 7f * sc);
                        dl.AddRectFilled(new Vector2(p0.X + 8f * sc, p1.Y - 2.2f * sc), new Vector2(p1.X - 8f * sc, p1.Y), Theme.Pack(pal.Accent), 1.1f * sc);
                    }
                    else if (hovered)
                    {
                        dl.AddRectFilled(p0, p1, Theme.Pack(pal.BgHover), 7f * sc);
                    }
                }
                else
                {
                    if (active)
                    {
                        dl.AddRectFilled(p0, p1, Theme.Pack(pal.AccentSoft), 6f * sc);
                        dl.AddRectFilled(new Vector2(p0.X + 6f * sc, p1.Y - 2f * sc), new Vector2(p1.X - 6f * sc, p1.Y), Theme.Pack(pal.Accent), 1f * sc);
                    }
                    else if (hovered)
                    {
                        dl.AddRectFilled(p0, p1, Theme.Pack(pal.BgHover), 6f * sc);
                    }
                }
            }
            else
            {
                if (active)
                {
                    dl.AddRectFilledMultiColor(p0, p1, Theme.Pack(ChatThemes.WithAlpha(pal.Accent, 0f)), Theme.Pack(ChatThemes.WithAlpha(pal.Accent, 0f)),
                        Theme.Pack(pal.AccentSoft), Theme.Pack(pal.AccentSoft));
                    dl.AddLine(new Vector2(p0.X + 2f * sc, p1.Y - 1f), new Vector2(p1.X - 2f * sc, p1.Y - 1f), Theme.Pack(pal.Accent), 2f * sc);
                    var mid = (p0.X + p1.X) * 0.5f;
                    var d = 3.2f * sc;
                    dl.AddQuadFilled(new Vector2(mid, p1.Y - d), new Vector2(mid + d, p1.Y), new Vector2(mid, p1.Y + d), new Vector2(mid - d, p1.Y), Theme.Pack(pal.Accent));
                }
                else if (hovered)
                {
                    dl.AddRectFilled(p0, p1, Theme.Pack(pal.BgHover), 3f * sc);
                }
            }

            var tx = p0.X + 8f * sc;
            var txtCol = Theme.Pack(active ? (isGlass ? pal.TextPrimary : pal.Accent) : hovered ? pal.TextPrimary : tell && unread > 0 ? pal.Accent : pal.TextMuted);
            if (pin)
            {
                var pSz = ImGui.GetFontSize() * BadgeScale;
                dl.AddText(UiBuilder.IconFont, pSz, new Vector2(tx, p0.Y + (rowH - pSz) * 0.5f), Theme.Pack(pal.Accent), FontAwesomeIcon.Thumbtack.ToIconString());
                tx += 11f * sc;
            }
            if (showIcons)
            {
                var ic = ChatThemes.TabIcon(tab);
                var icCol = active ? Theme.Pack(pal.Accent) : txtCol;
                ChatIcons.Draw(dl, ic, pack, new Vector2(tx, p0.Y + (rowH - 13f * sc) * 0.5f), 13f * sc, icCol);
                tx += 16f * sc;
            }
            var ty = p0.Y + (rowH - ImGui.GetTextLineHeight()) * 0.5f;
            dl.AddText(new Vector2(tx, ty), txtCol, name);
            tx += ImGui.CalcTextSize(name).X + 4f * sc;

            if (unread > 0)
            {
                var bTxt = BadgeText(unread);
                var bSz = ImGui.CalcTextSize(bTxt) * BadgeScale;
                var bp = new Vector2(4.5f, 1f) * sc;
                var b0 = new Vector2(tx, p0.Y + (rowH - bSz.Y - bp.Y * 2) * 0.5f);
                var b1 = b0 + new Vector2(bSz.X + bp.X * 2, bSz.Y + bp.Y * 2);
                var bCol = Theme.Pack(tell ? pal.Accent : pal.Unread);
                dl.AddRectFilled(b0, b1, bCol, isGlass ? (b1.Y - b0.Y) * 0.5f : 2f * sc);
                dl.AddText(ImGui.GetFont(), ImGui.GetFontSize() * BadgeScale, b0 + bp, Theme.Pack(pal.BadgeInk), bTxt);
            }
            if (tell)
            {
                var cPos = new Vector2(p1.X - 14f * sc, p0.Y + (rowH - 10f * sc) * 0.5f);
                ChatIcons.Draw(dl, ChatIconId.UiClose, pack, cPos, 10f * sc, Theme.Pack(closeHovered ? pal.Bad : pal.TextMuted));
            }
        }

        if (hiddenTabs.Count > 0)
        {
            var mTxt = hiddenUnread > 0 ? "» " + BadgeText(hiddenUnread) : "»";
            var mw = ImGui.CalcTextSize(mTxt).X + 12f * sc;
            ImGui.SetCursorScreenPos(new Vector2(cx, startPos.Y));
            if (ImGui.InvisibleButton("##pc_more_custom", new Vector2(mw, rowH))) openMore = true;
            var hov = ImGui.IsItemHovered();
            dl.AddRectFilled(new Vector2(cx, startPos.Y), new Vector2(cx + mw, startPos.Y + rowH),
                Theme.Pack(hov ? pal.BgHover : pal.BgInset), isGlass ? rowH * 0.5f : 3f * sc);
            dl.AddText(new Vector2(cx + 6f * sc, startPos.Y + (rowH - ImGui.GetTextLineHeight()) * 0.5f),
                Theme.Pack(hiddenUnread > 0 ? (hiddenTell ? pal.Accent : pal.Unread) : pal.TextSecondary), mTxt);
            if (hov) Tip(hiddenTabs.Count + " more tabs");
        }

        // Right-aligned chrome icon cluster + 1-click "RP" mode toggle pill
        var rx = startPos.X + totalW;
        void ChromeBtn(string id, ChatIconId ic, string tip, Action onClick, bool activeFlag = false)
        {
            rx -= btnSz;
            ImGui.SetCursorScreenPos(new Vector2(rx, startPos.Y + (rowH - btnSz) * 0.5f));
            var bg = isStory ? (activeFlag ? Theme.Pack(pal.AccentMed) : 0u) : Theme.Pack(activeFlag ? pal.AccentMed : pal.BgInset);
            var hbg = Theme.Pack(pal.BgHover);
            var icCol = Theme.Pack(activeFlag ? pal.Accent : pal.TextSecondary);
            if (ChatIcons.IconButton(id, ic, pack, btnSz, 14f * sc, icCol, bg, hbg, isGlass ? 7f * sc : isStory ? 6f * sc : 3f * sc))
                onClick();
            Tip(tip);
            rx -= 3f * sc;
        }

        ChromeBtn("##ch_close", ChatIconId.UiClose, "Close Prime Chat (/pchat reopens)", () => ui.Main.RequestClose());
        ChromeBtn("##ch_add", ChatIconId.UiAdd, "Add a tab, mark all read, close tell tabs", () => openAdd = true);
        ChromeBtn("##ch_cog", ChatIconId.UiSettings, "Settings", () => ui.OpenSettings());
        if (!hideNonRp)
        {
            ChromeBtn("##ch_lock", ChatIconId.UiLock, settings.LockWindow ? "Unlock window position & size" : "Lock window position & size",
                () => { settings.LockWindow = !settings.LockWindow; ui.Changed(false, layout: false); }, settings.LockWindow);
            ChromeBtn("##ch_pop", settings.PoppedOut ? ChatIconId.UiPopIn : ChatIconId.UiPopOut,
                settings.PoppedOut ? "Pop in: back into the game window" : "Pop out to own window", () => ui.Main.TogglePopOut(), settings.PoppedOut);
            if (showPadBtn)
                ChromeBtn("##ch_pad", ChatIconId.UiGamepad, ui.Host.Pad.PadMode ? "Leave controller mode" : "Controller mode (/pchat pad)", () => ui.Pad.Toggle(), ui.Host.Pad.PadMode);
            ChromeBtn("##ch_flt", ChatIconId.UiFilter, "Quick filter this tab (Ctrl+Shift+F)", () => ui.Main.ToggleFilter(fromButton: true));
        }
        ChromeBtn("##ch_srch", ChatIconId.UiSearch, ui.Search.IsOpen ? "Close search" : "Search (Ctrl+F)", () => ui.Search.ToggleFromButton(), ui.Search.IsOpen);
        if (isStory)
        {
            ChromeBtn("##ch_exp", ChatIconId.UiExport, "Export RP scene transcript (Copy clean story / Markdown / Save .md)", () => ui.Main.OpenSceneExport());
            ChromeBtn("##ch_scene", ChatIconId.UiScene,
                ui.RpScene.Count == 0
                    ? "Scene Focus: pin RP partners first (right-click a player or hover a line -> Pin)"
                    : ui.RpScene.FocusOnly ? "Scene Only ON: showing pinned partners + tells (click to show all)" : "Scene Only OFF: click to focus pinned RP partners",
                () =>
                {
                    if (ui.RpScene.Count == 0)
                        ui.SetStatus("Pin a player first (right-click their name or hover a line -> Pin) to focus your RP scene.", StatusKind.Info);
                    else
                        ui.RpScene.SetFocusOnly(!ui.RpScene.FocusOnly);
                }, ui.RpScene.FocusOnly);
            ChromeBtn("##ch_veil", ChatIconId.UiVeil,
                ui.RpVeiled ? "Reveal scene (Privacy Veil ON)" : "Privacy Veil: cover the chat feed behind a calm veil",
                () => ui.RpVeiled = !ui.RpVeiled, ui.RpVeiled);
        }

        if (isStory)
        {
            rx -= moodBtnW + 2f * sc;
            var moodPos = new Vector2(rx, startPos.Y + (rowH - btnSz) * 0.5f);
            ImGui.SetCursorScreenPos(moodPos);
            if (ImGui.InvisibleButton("##ch_rpmood", new Vector2(moodBtnW, btnSz)))
                ImGui.OpenPopup("##pc_rpmood");
            var moodHov = ImGui.IsItemHovered();
            var mRound = settings.RpStyle == RpStyle.Formal ? 3f * sc : btnSz * 0.5f;
            dl.AddRectFilled(moodPos, moodPos + new Vector2(moodBtnW, btnSz), Theme.Pack(moodHov ? pal.BgHover : pal.AccentSoft), mRound);
            dl.AddRect(moodPos, moodPos + new Vector2(moodBtnW, btnSz), Theme.Pack(moodHov ? pal.Accent : pal.AccentBorder), mRound);
            var mTs = ImGui.CalcTextSize(moodLabel);
            dl.AddText(new Vector2(moodPos.X + 7f * sc, moodPos.Y + (btnSz - mTs.Y) * 0.5f), Theme.Pack(pal.TextPrimary), moodLabel);
            var chevCx = moodPos.X + moodBtnW - 9f * sc;
            var chevCy = moodPos.Y + btnSz * 0.5f + 0.5f * sc;
            var chevCol = Theme.Pack(pal.Accent);
            dl.AddLine(new Vector2(chevCx - 3f * sc, chevCy - 1.5f * sc), new Vector2(chevCx, chevCy + 1.5f * sc), chevCol, Math.Max(1.2f, 1.3f * sc));
            dl.AddLine(new Vector2(chevCx, chevCy + 1.5f * sc), new Vector2(chevCx + 3f * sc, chevCy - 1.5f * sc), chevCol, Math.Max(1.2f, 1.3f * sc));
            Tip("RP style: " + ChatThemes.DisplayName(settings.RpStyle) + " — click to switch mood (Casual / Formal / Romantic)");
            rx -= 2f * sc;
        }

        rx -= rpBtnW + 2f * sc;
        var rpPos = new Vector2(rx, startPos.Y + (rowH - btnSz) * 0.5f);
        ImGui.SetCursorScreenPos(rpPos);
        if (ImGui.InvisibleButton("##ch_rp", new Vector2(rpBtnW, btnSz)))
            ui.ToggleRpMode();
        var rpHov = ImGui.IsItemHovered();
        var rpRound = isGlass ? btnSz * 0.5f : isStory ? (settings.RpStyle == RpStyle.Formal ? 3f * sc : btnSz * 0.5f) : 4f * sc;
        var rpBg = isStory
            ? (rpHov ? ChatThemes.Mix(pal.Accent, new Vector4(1, 1, 1, 1), 0.14f) : pal.Accent)
            : (rpHov ? pal.BgHover : pal.BgInset);
        var rpBord = isStory ? pal.AccentBorder : (rpHov ? pal.AccentBorder : pal.Border);
        var rpTxtCol = isStory ? pal.BadgeInk : (rpHov ? pal.Accent : pal.TextSecondary);
        dl.AddRectFilled(rpPos, rpPos + new Vector2(rpBtnW, btnSz), Theme.Pack(rpBg), rpRound);
        dl.AddRect(rpPos, rpPos + new Vector2(rpBtnW, btnSz), Theme.Pack(rpBord), rpRound);
        var rpTs = ImGui.CalcTextSize("RP");
        dl.AddText(rpPos + new Vector2((rpBtnW - rpTs.X) * 0.5f, (btnSz - rpTs.Y) * 0.5f), Theme.Pack(rpTxtCol), "RP");
        Tip(isStory
            ? "RP mode is ON (Storybook) — click to switch back to " + ChatThemes.DisplayName(settings.LastNonRpAesthetic) + " (/pchat rp)"
            : "Switch to RP mode (Storybook layout, dialogue highlights, OOC muting, Scene Focus) (/pchat rp)");

        ImGui.SetCursorScreenPos(new Vector2(startPos.X, startPos.Y + rowH + 3f * sc));
        if (isStory)
        {
            var divY = startPos.Y + rowH + 1f;
            var midX = startPos.X + totalW * 0.5f;
            var divCol = settings.RpStyle == RpStyle.Formal || settings.RpStyle == RpStyle.Romantic ? pal.AccentBorder : pal.Border;
            Theme.FadeLine(dl, startPos.X, midX, divY, divCol, 0.10f, 0.72f, 1f);
            Theme.FadeLine(dl, midX, startPos.X + totalW, divY, divCol, 0.72f, 0.10f, 1f);
        }
        else
        {
            dl.AddLine(new Vector2(startPos.X, startPos.Y + rowH + 1f), new Vector2(startPos.X + totalW, startPos.Y + rowH + 1f), Theme.Pack(pal.Border));
        }
        ImGui.Dummy(new Vector2(totalW, 2f * sc));
        if (isStory) DrawRpMoodPopup(settings);

        if (clickedTab != null) shown = clickedTab;
        var current = landing.Frame(shown?.Id, tabs);
        var at = ChatUi.IndexOfTab(tabs, current);
        Current = at < 0 ? null : tabs[at];
        if (closeId != null) ui.CloseTellTab(closeId);
        DrawContextMenu();
        DrawAddMenu();
        DrawMoreMenu();
    }

    private static readonly RpStyle[] RpMoods = { RpStyle.Casual, RpStyle.Formal, RpStyle.Romantic };

    private void DrawRpMoodPopup(ChatSettings settings)
    {
        if (!ImGui.BeginPopup("##pc_rpmood")) return;
        try
        {
            var sc = Theme.Scale;
            var dl = ImGui.GetWindowDrawList();
            ui.Theme.Muted("Roleplay aesthetic mood:");
            ImGui.Spacing();
            for (var i = 0; i < RpMoods.Length; i++)
            {
                var m = RpMoods[i];
                var active = settings.RpStyle == m;
                var def = ChatThemes.DefaultPreset(ChatAesthetic.Storybook, m);
                var rowP = ImGui.GetCursorScreenPos();
                dl.AddCircleFilled(rowP + new Vector2(8f * sc, ImGui.GetTextLineHeight() * 0.5f), 4.5f * sc, Theme.PackRgba(def.AccentRgba));
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 18f * sc);
                if (ImGui.Selectable(ChatThemes.DisplayName(m) + "##rpm_" + (int)m, active))
                {
                    ChatThemes.ApplyRpStyle(settings, m);
                    ui.Changed(false, layout: true);
                }
                if (ImGui.IsItemHovered())
                    ui.Theme.Tooltip(ChatThemes.Tagline(m));
            }
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    /// <summary>Left vertical navigation rail for Tomestone HUD.</summary>
    public void DrawVerticalRail(float width)
    {
        var settings = ui.Host.Settings;
        var tabs = settings.Tabs;
        var store = ui.Host.Store;
        var pal = ui.Theme.Palette;
        var pack = ui.Theme.ResolvedIcons;
        var sc = Theme.Scale;

        var activeIdx = ChatUi.IndexOfTab(tabs, landing.Pending ?? Current?.Id);
        if (activeIdx < 0) activeIdx = ChatUi.IndexOfTab(tabs, Current?.Id);
        if (activeIdx < 0) activeIdx = 0;

        var dl = ImGui.GetWindowDrawList();
        var rPos = ImGui.GetCursorScreenPos();
        var rH = Math.Max(60f, ImGui.GetContentRegionAvail().Y);
        dl.AddRectFilled(rPos, rPos + new Vector2(width, rH), Theme.Pack(pal.BgRail));
        dl.AddLine(new Vector2(rPos.X + width, rPos.Y), new Vector2(rPos.X + width, rPos.Y + rH), Theme.Pack(pal.Border));

        string? closeId = null;
        TabDefinition? shown = null;
        TabDefinition? clickedTab = null;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6f, 6f) * sc);
        if (ImGui.BeginChild("##pc_vrail", new Vector2(width, rH), false))
        {
            var hp = ImGui.GetCursorScreenPos();
            using (PrimeTheme.Font(PrimeFont.Small))
                ImGui.TextColored(pal.Accent, "TOMESTONE");
            dl.AddCircleFilled(new Vector2(hp.X + width - 16f * sc, hp.Y + ImGui.GetTextLineHeight() * 0.5f), 3f * sc, Theme.Pack(pal.Accent));
            ui.Theme.Divider(2f);

            var rowH = Math.Max(24f * sc, ImGui.GetFrameHeight());
            var showIcons = settings.ShowTabIcons && pack != ChatIconPack.TextTagsOnly;

            for (var i = 0; i < tabs.Count; i++)
            {
                var tab = tabs[i];
                var active = i == activeIdx;
                if (active) shown = tab;
                var unread = tab.CountUnread ? store.UnreadCount(tab.Id) : 0;
                var tell = tab.TellPartner != null;
                var p0 = ImGui.GetCursorScreenPos();
                var availW = ImGui.GetContentRegionAvail().X;
                var p1 = p0 + new Vector2(availW, rowH);

                ImGui.PushID(tab.Id);
                var clicked = ImGui.InvisibleButton("##vtab", p1 - p0);
                var activated = ImGui.IsItemActivated();
                var hovered = ImGui.IsItemHovered();
                var rightClick = ImGui.IsItemClicked(ImGuiMouseButton.Right) || (ImGui.IsItemFocused() && ui.ContextPressed);
                var closeClicked = false;
                var closeHov = false;
                if (tell)
                {
                    var c0 = new Vector2(p1.X - 15f * sc, p0.Y + (rowH - 12f * sc) * 0.5f);
                    var c1 = c0 + new Vector2(12f * sc, 12f * sc);
                    closeHov = hovered && ImGui.IsMouseHoveringRect(c0, c1);
                    if (clicked && closeHov) { closeClicked = true; activated = false; }
                }
                ImGui.PopID();

                if (closeClicked) closeId = tab.Id;
                else if ((activated || clicked) && !closeHov) { landing.Clicked(tab.Id); clickedTab = tab; }
                if (rightClick) { ctxTabId = tab.Id; openCtx = true; }
                if (hovered && !ImGui.IsPopupOpen(CtxPopup)) Tip(TabTooltip(tab, unread));

                if (active)
                {
                    dl.AddRectFilled(p0, p1, Theme.Pack(pal.AccentSoft));
                    dl.AddRectFilled(p0, new Vector2(p0.X + 3f * sc, p1.Y), Theme.Pack(pal.Accent));
                }
                else if (hovered)
                {
                    dl.AddRectFilled(p0, p1, Theme.Pack(pal.BgHover));
                }

                var tx = p0.X + 7f * sc;
                var col = Theme.Pack(active ? pal.TextPrimary : hovered ? pal.TextPrimary : tell && unread > 0 ? pal.Accent : pal.TextMuted);
                if (showIcons)
                {
                    ChatIcons.Draw(dl, ChatThemes.TabIcon(tab), pack, new Vector2(tx, p0.Y + (rowH - 12f * sc) * 0.5f), 12f * sc,
                        active ? Theme.Pack(pal.Accent) : col);
                    tx += 15f * sc;
                }
                var badgeReserve = (unread > 0 ? 26f * sc : 6f * sc) + (tell ? 14f * sc : 0f);
                var name = PrimeTheme.Fit(tab.Name, Math.Max(20f, p1.X - tx - badgeReserve));
                dl.AddText(new Vector2(tx, p0.Y + (rowH - ImGui.GetTextLineHeight()) * 0.5f), col, name);

                if (unread > 0)
                {
                    var bTxt = unread > 99 ? "99" : unread.ToString("D2", CultureInfo.InvariantCulture);
                    var bSz = ImGui.CalcTextSize(bTxt) * BadgeScale;
                    var bp = new Vector2(4f, 1f) * sc;
                    var rxOff = tell ? 18f * sc : 4f * sc;
                    var b0 = new Vector2(p1.X - bSz.X - bp.X * 2 - rxOff, p0.Y + (rowH - bSz.Y - bp.Y * 2) * 0.5f);
                    var b1 = b0 + new Vector2(bSz.X + bp.X * 2, bSz.Y + bp.Y * 2);
                    dl.AddRectFilled(b0, b1, Theme.Pack(tell ? pal.Accent : pal.Unread));
                    dl.AddText(ImGui.GetFont(), ImGui.GetFontSize() * BadgeScale, b0 + bp, Theme.Pack(pal.BadgeInk), bTxt);
                }
                if (tell)
                    ChatIcons.Draw(dl, ChatIconId.UiClose, pack, new Vector2(p1.X - 13f * sc, p0.Y + (rowH - 10f * sc) * 0.5f), 10f * sc,
                        Theme.Pack(closeHov ? pal.Bad : pal.TextMuted));
            }

            ImGui.Spacing();
            var halfW = Math.Max(28f, (ImGui.GetContentRegionAvail().X - 4f * sc) * 0.5f);
            if (ui.Theme.SmallButton("+ Add##vadd", halfW)) openAdd = true;
            ImGui.SameLine(0, 4f * sc);
            if (ui.Theme.SmallButton("RP##vrp", halfW)) ui.ToggleRpMode();
            Tip("Switch to RP mode (Storybook) (/pchat rp)");
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        if (clickedTab != null) shown = clickedTab;
        var current = landing.Frame(shown?.Id, tabs);
        var at = ChatUi.IndexOfTab(tabs, current);
        Current = at < 0 ? null : tabs[at];
        if (closeId != null) ui.CloseTellTab(closeId);
        DrawContextMenu();
        DrawAddMenu();
    }

    // ------------------------------------------------------------------ trailing buttons

    private void TrailingButtons(ChatSettings settings)
    {
        var flags = ImGuiTabItemFlags.Trailing | ImGuiTabItemFlags.NoTooltip;
        if (settings.HideTitleBar)
        {
            // no title bar: its buttons live here (same order as the title bar: search, controller, pop out, settings)
            if (IconTab(FontAwesomeIcon.Search, "##pc_tsearch", flags)) ui.Search.ToggleFromButton();
            Tip(ui.Search.IsOpen ? "Close search" : "Search (Ctrl+F)");
            if (ui.Main.PadButtonShown)
            {
                if (IconTab(FontAwesomeIcon.Gamepad, "##pc_tpad", flags)) ui.Pad.Toggle();
                Tip(ui.Host.Pad.PadMode ? "Leave controller mode" : "Controller mode (optional; /pchat pad)");
            }
            if (IconTab(settings.PoppedOut ? FontAwesomeIcon.CompressAlt : FontAwesomeIcon.ExternalLinkAlt, "##pc_tpop", flags)) ui.Main.TogglePopOut();
            var blocked = ui.Main.Blocked;
            Tip(settings.PoppedOut
                ? "Pop in: back into the game window"
                : blocked != PopOutBlock.None
                    ? "Pop out: " + ChatWindow.BlockedHint(blocked) + " Click for details."
                    : "Pop out: own window, can go to another monitor");
            if (IconTab(FontAwesomeIcon.Cog, "##pc_tcog", flags)) ui.OpenSettings();
            Tip("Settings");
        }
        if (IconTab(FontAwesomeIcon.Filter, "##pc_tfilter", flags)) ui.Main.ToggleFilter(fromButton: true);
        Tip("Filter this tab (Ctrl+Shift+F): show only lines that contain some text");
        if (ImGui.TabItemButton("RP##pc_trp", flags)) ui.ToggleRpMode();
        Tip("Switch to RP mode (Storybook layout, dialogue highlights, OOC muting, Scene Focus) (/pchat rp)");
        if (ImGui.TabItemButton("+", flags)) openAdd = true;
        Tip("Add a tab, mark all read, close tell tabs");
    }

    private static bool IconTab(FontAwesomeIcon icon, string id, ImGuiTabItemFlags flags)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        try { return ImGui.TabItemButton(icon.ToIconString() + id, flags); }
        finally { ImGui.PopFont(); }
    }

    private void Tip(string text) => ui.Theme.Tooltip(text);

    // ------------------------------------------------------------------ labels and badges

    /// <summary>Font-size dependent room for the pin of a pinned tell tab; clears the label cache.</summary>
    private void UpdateBadgePad()
    {
        var fs = ImGui.GetFontSize();
        var fx = ImGui.GetStyle().FramePadding.X;
        if (Math.Abs(fs - padFontSize) < 0.01f && Math.Abs(fx - padFrameX) < 0.01f) return;
        padFontSize = fs;
        padFrameX = fx;
        var space = Math.Max(1f, ImGui.CalcTextSize(" ").X);
        ImGui.PushFont(UiBuilder.IconFont);
        try { pinIconW = ImGui.CalcTextSize(FontAwesomeIcon.Thumbtack.ToIconString()).X * BadgeScale; }
        finally { ImGui.PopFont(); }
        pinPad = new string(' ', Math.Clamp((int)MathF.Ceiling((pinIconW + 3f * Theme.Scale) / space), 1, 12));
        labels.Clear();
    }

    private static float BadgeScale => 0.78f;

    /// <summary>A tab's labels and widths. The width comes from the name alone (Core.TabStrip.TabWidth): the unread count
    /// is drawn on the tab's corner (DrawBadge), so a tab never moves when lines arrive or are read.</summary>
    private TabLabels Labels(TabDefinition tab, int unread)
    {
        var tell = tab.TellPartner != null;
        var pin = tell && tab.Pinned;
        if (labels.TryGetValue(tab.Id, out var c) && c.Tell == tell && c.Pin == pin && ReferenceEquals(c.Name, tab.Name)) return c;
        var lead = pin ? pinPad : ""; // room for the pin drawn before the name
        var shortName = TabStrip.ShortName(tab.Name, tell);
        var style = ImGui.GetStyle();
        var closeW = style.ItemInnerSpacing.X + ImGui.GetFontSize(); // ImGui's close button on a tell tab
        var full = TabStrip.LabelText(tab.Name, lead);
        var shortText = TabStrip.LabelText(shortName, lead);
        c = new TabLabels(tab.Name, tell, pin, shortName, full, shortText,
            TabStrip.LabelId(full, tab.Id), TabStrip.LabelId(shortText, tab.Id),
            TabStrip.TabWidth(ImGui.CalcTextSize(full).X, style.FramePadding.X, tell, closeW, tab.CountUnread, unread),
            TabStrip.TabWidth(ImGui.CalcTextSize(shortText).X, style.FramePadding.X, tell, closeW, tab.CountUnread, unread));
        if (labels.Count > 200) labels.Clear();
        labels[tab.Id] = c;
        return c;
    }

    /// <summary>Which tabs are on the strip this frame, with full or short names (Core.TabStrip). The tab about to be
    /// selected (L1/R1, Ctrl+Tab, the "»" menu, Alt+U) counts as the active one, so it is always on the strip.</summary>
    private TabStrip.Result LayoutTabs(ChatSettings settings, List<TabDefinition> tabs)
    {
        fullW.Clear();
        shortW.Clear();
        foreach (var t in tabs)
        {
            var l = Labels(t, t.CountUnread ? ui.Host.Store.UnreadCount(t.Id) : 0);
            fullW.Add(l.FullW);
            shortW.Add(l.ShortW);
        }
        var style = ImGui.GetStyle();
        var gap = style.ItemInnerSpacing.X;
        var avail = ImGui.GetContentRegionAvail().X - TrailingWidth(settings, gap, ui.Main.PadButtonShown) - style.FramePadding.X;
        var menuW = ImGui.CalcTextSize(MoreLabelWidest).X + style.FramePadding.X * 2 + 1f;
        var active = ChatUi.IndexOfTab(tabs, landing.Pending ?? Current?.Id);
        if (active < 0) active = ChatUi.IndexOfTab(tabs, Current?.Id); // a pending tab removed this frame
        if (active < 0) active = 0;
        return TabStrip.Layout(fullW, shortW, gap, avail, menuW, active);
    }

    private const string MoreLabelWidest = "» 99+";
    private static readonly FontAwesomeIcon[] TitleIcons = { FontAwesomeIcon.Search, FontAwesomeIcon.Gamepad, FontAwesomeIcon.ExternalLinkAlt, FontAwesomeIcon.Cog };

    /// <summary>The width the fixed buttons at the end of the strip take (search, pad when shown, pop out, settings, filter, +).</summary>
    private static float TrailingWidth(ChatSettings settings, float gap, bool padButton)
    {
        var pad = ImGui.GetStyle().FramePadding.X * 2 + 1f;
        var w = ImGui.CalcTextSize("+").X + pad + gap + ImGui.CalcTextSize("RP").X + pad + gap;
        ImGui.PushFont(UiBuilder.IconFont);
        try
        {
            w += ImGui.CalcTextSize(FontAwesomeIcon.Filter.ToIconString()).X + pad + gap;
            if (settings.HideTitleBar)
                foreach (var icon in TitleIcons)
                {
                    if (icon == FontAwesomeIcon.Gamepad && !padButton) continue;
                    var actual = icon == FontAwesomeIcon.ExternalLinkAlt && settings.PoppedOut ? FontAwesomeIcon.CompressAlt : icon;
                    w += ImGui.CalcTextSize(actual.ToIconString()).X + pad + gap;
                }
        }
        finally { ImGui.PopFont(); }
        return w;
    }

    /// <summary>"»" at the end of the strip: the tabs that don't fit, with their unread lines counted on it.</summary>
    private void MoreButton(int hiddenUnread, bool hiddenTell)
    {
        var text = hiddenUnread > 0 ? "» " + BadgeText(hiddenUnread) + "###pc_more" : "»###pc_more";
        if (hiddenUnread > 0) ImGui.PushStyleColor(ImGuiCol.Text, hiddenTell ? PrimeColors.Accent : PrimeColors.Orange);
        bool clicked;
        try { clicked = ImGui.TabItemButton(text, ImGuiTabItemFlags.Trailing | ImGuiTabItemFlags.NoTooltip); }
        finally { if (hiddenUnread > 0) ImGui.PopStyleColor(); }
        if (clicked) openMore = true;
        if (!ImGui.IsItemHovered()) return;
        var tip = hiddenTabs.Count == 1 ? "1 more tab" : hiddenTabs.Count.ToString(CultureInfo.InvariantCulture) + " more tabs";
        if (hiddenUnread > 0) tip += ", " + hiddenUnread.ToString(CultureInfo.InvariantCulture) + " unread";
        Tip(tip + "\nL1/R1 (Ctrl+Tab) also reach them");
    }

    private void DrawMoreMenu()
    {
        if (openMore)
        {
            openMore = false;
            ImGui.OpenPopup(MorePopup);
        }
        if (!ImGui.BeginPopup(MorePopup)) return;
        try
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Escape) || ui.PadBackPressed || hiddenTabs.Count == 0) { ImGui.CloseCurrentPopup(); return; }
            ImGui.TextColored(PrimeColors.Gold, "More tabs");
            ImGui.Separator();
            var store = ui.Host.Store;
            foreach (var t in hiddenTabs)
            {
                var unread = t.CountUnread ? store.UnreadCount(t.Id) : 0;
                var name = t.TellPartner != null ? "Tells with " + t.TellPartner : t.Name;
                var text = (unread > 0 ? name + "  (" + BadgeText(unread) + " new)" : name) + "##more" + t.Id;
                if (unread > 0) ImGui.PushStyleColor(ImGuiCol.Text, t.TellPartner != null ? PrimeColors.Accent : PrimeColors.Orange);
                bool picked;
                try { picked = ImGui.Selectable(text); }
                finally { if (unread > 0) ImGui.PopStyleColor(); }
                if (picked) { landing.Pick(t.Id); ImGui.CloseCurrentPopup(); }
            }
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private string BadgeText(int n)
    {
        if (n > 99) n = 100;
        if (!badgeText.TryGetValue(n, out var s))
        {
            s = TabStrip.BadgeText(n);
            badgeText[n] = s;
        }
        return s;
    }

    /// <summary>
    /// The unread count as a small pill at the tab's top-right corner. It takes no width, so the strip never moves when the
    /// count changes, and it sits above the name: its lower edge stays above the tops of the letters (TabStrip.BadgeBottom),
    /// so even a two-letter name such as FC or LS stays readable under a "99+". On a tell tab it sits left of the close
    /// button.
    /// </summary>
    private void DrawBadge(TabDefinition tab, string shownName, int unread, Vector2 min, Vector2 max)
    {
        _ = shownName;
        var text = BadgeText(unread);
        var font = ImGui.GetFont();
        var fs = ImGui.GetFontSize();
        var size = fs * 0.55f;
        var ts = ImGui.CalcTextSizeA(font, size, float.MaxValue, 0, text, out _);
        var pad = new Vector2(3f, 0f) * Theme.Scale;
        var right = max.X - 1f;
        if (tab.TellPartner != null) right -= ImGui.GetStyle().ItemInnerSpacing.X + fs;
        var w = ts.X + pad.X * 2;
        var h = ts.Y + pad.Y * 2;
        var bottom = TabStrip.BadgeBottom(min.Y, ImGui.GetStyle().FramePadding.Y, fs) - 1f; // the rim included
        var p0 = new Vector2(Math.Clamp(right - w, min.X + 1f, Math.Max(min.X + 1f, max.X - 1f - w)), bottom - h);
        var p1 = new Vector2(p0.X + w, p0.Y + h);
        var bg = tab.TellPartner != null ? PrimeColors.Accent : PrimeColors.Orange;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(p0 - Vector2.One, p1 + Vector2.One, Theme.Pack(PrimeColors.Ink), h * 0.5f + 1f); // a dark rim keeps it readable over the name
        dl.AddRectFilled(p0, p1, Theme.Pack(PrimeColors.WithAlpha(bg, 0.95f)), h * 0.5f);
        dl.AddText(font, size, p0 + pad, Theme.Pack(PrimeColors.Ink), text);
    }

    /// <summary>The tell partner's colour (their tells in it, this PC only): a checkbox, then a colour picker.</summary>
    private void PartnerColour(string partner)
    {
        var s = ui.Host.Settings;
        var key = OwnColours.PartnerKey(partner);
        if (key.Length == 0) return;
        var has = s.TellPartnerColours.TryGetValue(key, out var rgba);
        var on = has;
        if (ImGui.Checkbox("Colour for their tells", ref on))
        {
            if (on) s.TellPartnerColours[key] = Theme.ToRgba(ui.Host.ChannelColour(ChatChannel.TellIncoming)) | 0xFF;
            else s.TellPartnerColours.Remove(key);
            ui.Changed(false);
        }
        if (!has) return;
        ImGui.SameLine();
        var col = Theme.FromRgba(rgba);
        if (ImGui.ColorEdit4("##partnercol", ref col, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha | ImGuiColorEditFlags.NoLabel))
        {
            col.W = 1f;
            s.TellPartnerColours[key] = Theme.ToRgba(col);
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) ui.Changed(false);
    }

    /// <summary>The pin of a pinned tell tab, before its name (in the room Labels left for it).</summary>
    private void DrawPin(Vector2 min, Vector2 max, bool accent)
    {
        var font = UiBuilder.IconFont;
        var size = ImGui.GetFontSize() * BadgeScale;
        var x = min.X + ImGui.GetStyle().FramePadding.X;
        var y = (min.Y + max.Y) * 0.5f - size * 0.5f;
        var col = accent ? PrimeColors.Accent : PrimeColors.WithAlpha(PrimeColors.Accent, 0.85f);
        ImGui.GetWindowDrawList().AddText(font, size, new Vector2(x, y), Theme.Pack(col), FontAwesomeIcon.Thumbtack.ToIconString());
    }

    private static string TabTooltip(TabDefinition tab, int unread)
    {
        var s = tab.TellPartner != null ? "Tells with " + tab.TellPartner : tab.Name;
        if (unread > 0) s += "\n" + unread.ToString(CultureInfo.InvariantCulture) + " unread";
        if (tab.TellPartner != null)
            s += "\n" + TellTabs.TabTip(tab.Pinned);
        s += "\nRight-click (or Select on the pad): move, rename, options";
        if (tab.TellPartner != null) s += "\nClose: ×, Ctrl+W, or R2 in controller mode";
        return s;
    }

    // ------------------------------------------------------------------ presets

    /// <summary>One small button per preset (plus Custom), wrapping to the next line when the next one would not fit.</summary>
    internal static void PresetButtons(string idSuffix, Action<string> add, bool sameLineFirst, Action? custom = null)
    {
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var first = true;
        void Place(string label)
        {
            var w = PrimeTheme.ButtonSize(label, ButtonKind.Small).X;
            if (!first || sameLineFirst)
            {
                ImGui.SameLine();
                if (ImGui.GetCursorScreenPos().X + w > right) ImGui.NewLine();
            }
            first = false;
        }
        foreach (var (key, name) in TabPresets.All)
        {
            var label = name + idSuffix;
            Place(label);
            if (PrimeTheme.SmallButton(label)) add(key);
        }
        if (custom != null)
        {
            var label = "Custom" + idSuffix;
            Place(label);
            if (PrimeTheme.SmallButton(label)) custom();
        }
    }

    // ------------------------------------------------------------------ menus

    private void DrawContextMenu()
    {
        if (openCtx)
        {
            openCtx = false;
            confirmRemove = false;
            renameBuf = ui.Host.Settings.Tabs.Find(t => t.Id == ctxTabId)?.Name ?? "";
            renameFocus = false;
            ImGui.OpenPopup(CtxPopup);
        }
        if (!ImGui.BeginPopup(CtxPopup)) return;
        try
        {
            var tabs = ui.Host.Settings.Tabs;
            var idx = ChatUi.IndexOfTab(tabs, ctxTabId);
            if (idx < 0 || ImGui.IsKeyPressed(ImGuiKey.Escape) || ui.PadBackPressed) { ImGui.CloseCurrentPopup(); return; }
            var tab = tabs[idx];

            ImGui.TextColored(PrimeColors.Gold, tab.Name);
            ImGui.Separator();
            if (ImGui.MenuItem("Move left", "", false, idx > 0)) { Move(idx, -1); }
            if (ImGui.MenuItem("Move right", "", false, idx < tabs.Count - 1)) { Move(idx, +1); }
            if (ImGui.MenuItem("Mark read")) ui.Host.Store.MarkRead(tab.Id);
            if (ImGui.MenuItem("Mark all tabs read")) ui.MarkAllRead();
            if (ImGui.MenuItem("Clear tab")) { ui.ClearTab(tab.Id); ImGui.CloseCurrentPopup(); }
            if (ImGui.MenuItem("Next tab with unread lines", "Alt+U")) { NextUnread(); ImGui.CloseCurrentPopup(); }
            if (ImGui.MenuItem("Open in extra chat window")) { ui.OpenExtraWindow(tab.Id); ImGui.CloseCurrentPopup(); }

            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 10f);
            if (renameFocus) { ImGui.SetKeyboardFocusHere(); renameFocus = false; }
            var renameEnter = ImGui.InputTextWithHint("##rename", "Tab name", ref renameBuf, 40, ImGuiInputTextFlags.EnterReturnsTrue);
            if (renameEnter || ImGui.IsItemDeactivatedAfterEdit())
            {
                var n = renameBuf.Trim();
                if (n.Length > 0 && n != tab.Name) { tab.Name = n; ui.Changed(true); }
            }
            if (renameEnter) ImGui.CloseCurrentPopup();
            ImGui.SameLine();
            ImGui.TextColored(Theme.Muted, "rename");

            ImGui.Separator();
            var fold = tab.FoldSpam;
            if (ImGui.MenuItem("Fold / hide spam here", "", ref fold)) { tab.FoldSpam = fold; ui.Changed(true); }
            var unread = tab.CountUnread;
            if (ImGui.MenuItem("Count unread", "", ref unread)) { tab.CountUnread = unread; ui.Changed(true); }
            var tag = tab.ShowChannelTag;
            if (ImGui.MenuItem("Show channel tags", "", ref tag)) { tab.ShowChannelTag = tag; ui.Changed(true); }
            var settings = ui.Host.Settings;
            var lockWin = settings.LockWindow;
            if (ImGui.MenuItem("Lock window", "", ref lockWin)) { settings.LockWindow = lockWin; ui.Changed(false); }
            var clickThrough = settings.ClickThrough;
            if (ImGui.MenuItem("Click-through", "", ref clickThrough)) { settings.ClickThrough = clickThrough; ui.Changed(false); }
            if (tab.Rules.Count > 0 && ImGui.MenuItem("Clear filter rules (" + tab.Rules.Count.ToString(CultureInfo.InvariantCulture) + ")"))
            {
                tab.Rules.Clear();
                ui.Changed(true);
            }
            if (ImGui.MenuItem("Edit in settings...")) ui.OpenSettingsAtTab(tab.Id);

            ImGui.Separator();
            if (tab.TellPartner != null)
            {
                var pinned = tab.Pinned;
                if (ImGui.MenuItem(TellTabs.PinItem, "", ref pinned)) ui.SetPinned(tab.Id, pinned);
                PartnerColour(tab.TellPartner);
                if (ImGui.MenuItem(TellTabs.CloseItem, "Ctrl+W")) { ui.CloseTellTab(tab.Id); ImGui.CloseCurrentPopup(); }
            }
            else if (!confirmRemove)
            {
                if (ImGui.Selectable("Remove tab...", false, ImGuiSelectableFlags.DontClosePopups)) confirmRemove = true;
            }
            else
            {
                ImGui.TextColored(Theme.Warning, "Remove \"" + tab.Name + "\"?");
                if (PrimeTheme.SmallButton("Remove")) { RemoveTab(tab.Id); ImGui.CloseCurrentPopup(); }
                ImGui.SameLine();
                if (PrimeTheme.SmallButton("Keep")) confirmRemove = false;
            }
            if (ImGui.MenuItem("Close all tell tabs")) { ui.CloseAllTellTabs(); ImGui.CloseCurrentPopup(); }
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private void DrawAddMenu()
    {
        if (openAdd)
        {
            openAdd = false;
            ImGui.OpenPopup(AddPopup);
        }
        if (!ImGui.BeginPopup(AddPopup)) return;
        try
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Escape) || ui.PadBackPressed) { ImGui.CloseCurrentPopup(); return; }
            ImGui.TextColored(PrimeColors.Gold, "Add a tab (one click)");
            ImGui.Separator();
            foreach (var (key, name) in TabPresets.All)
                if (ImGui.Selectable(name)) AddPreset(key);
            ImGui.Separator();
            if (ImGui.Selectable("Custom tab..."))
            {
                var t = new TabDefinition { Name = "New tab" };
                ui.Host.Settings.Tabs.Add(t);
                ui.Changed(true);
                landing.Pick(t.Id);
                ui.OpenSettingsAtTab(t.Id);
            }
            ImGui.Separator();
            if (ImGui.Selectable("Mark all tabs read")) ui.MarkAllRead();
            if (ImGui.Selectable("Next tab with unread lines (Alt+U)")) NextUnread();
            if (ImGui.Selectable("Close all tell tabs")) ui.CloseAllTellTabs();
            var paused = ui.Host.HistoryPaused;
            if (ImGui.MenuItem("Pause history (until restart)", "", ref paused))
            {
                ui.Host.HistoryPaused = paused;
                ui.SetStatus(paused ? "History paused: new lines are not saved until you resume it or restart the game."
                                    : "History resumed.", StatusKind.Info);
            }
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private void AddPreset(string key)
    {
        var t = TabPresets.Create(key);
        ui.Host.Settings.Tabs.Add(t);
        ui.Changed(true);
        landing.Pick(t.Id);
    }

    private void Move(int idx, int dir)
    {
        var tabs = ui.Host.Settings.Tabs;
        var j = idx + dir;
        if (j < 0 || j >= tabs.Count) return;
        (tabs[idx], tabs[j]) = (tabs[j], tabs[idx]);
        ui.Changed(true);
    }

    public void RemoveTab(string id)
    {
        var tabs = ui.Host.Settings.Tabs;
        var idx = ChatUi.IndexOfTab(tabs, id);
        if (idx < 0) return;
        tabs.RemoveAt(idx);
        Removed(id, idx);
        ui.Changed(true);
    }

    /// <summary>A tab left the row (removed, or a tell tab hidden): forget its label. If it was on screen, the next frame
    /// lands on its nearest neighbour to the left (Core.TabLanding, from the row as it was drawn; idx is not needed).</summary>
    public void Removed(string id, int idx)
    {
        _ = idx;
        labels.Remove(id);
        if (Current?.Id == id) Current = null;
    }
}
