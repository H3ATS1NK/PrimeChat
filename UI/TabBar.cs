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
            ImGui.TextColored(Theme.Muted, "No tabs yet. Add one:");
            PresetButtons("##empty", AddPreset, sameLineFirst: true);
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
        Tip("Filter this tab (Alt+F): show only lines that contain some text");
        if (ImGui.TabItemButton("+", flags)) openAdd = true;
        Tip("Add a tab, mark all read, close tell tabs");
    }

    private static bool IconTab(FontAwesomeIcon icon, string id, ImGuiTabItemFlags flags)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        try { return ImGui.TabItemButton(icon.ToIconString() + id, flags); }
        finally { ImGui.PopFont(); }
    }

    private static void Tip(string text) => PrimeTheme.Tooltip(text);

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
        var w = ImGui.CalcTextSize("+").X + pad + gap;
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
