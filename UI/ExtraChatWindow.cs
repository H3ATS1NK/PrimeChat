// Secondary floating chat windows bound to a single tab (like FFXIV's detached log windows 2-4).
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using PrimeChat.Contracts;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

internal sealed class ExtraChatWindow : Window
{
    private const ImGuiWindowFlags BaseFlags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

    private readonly ChatUi ui;
    private readonly ExtraWindowConfig cfg;
    private readonly LinkInteraction links;
    private readonly FeedView feed;
    private IDisposable? windowStyle;
    private string lastTabName = "";
    private volatile object? inGameHudRect;

    public ExtraChatWindow(ChatUi ui, ExtraWindowConfig cfg)
        : base("Chat###PrimeChatExtra_" + cfg.Id, BaseFlags)
    {
        this.ui = ui;
        this.cfg = cfg;
        links = new LinkInteraction(ui);
        feed = new FeedView(ui, links);
        Size = new Vector2(460, 260);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(260, 120), MaximumSize = new Vector2(8000, 8000) };
        RespectCloseHotkey = false;
        AllowPinning = true;
        AllowClickthrough = true;
        IsOpen = true;
    }

    public ExtraWindowConfig Config => cfg;

    internal HudRect? InGameHudRect => IsOpen && ui.Main.IsOpen && inGameHudRect is HudRect { IsValid: true } r ? r : null;

    // 2026-12-17 (Paige): /pchat and the main window's X close all of Prime Chat. A detached tab window stays open in the
    // settings and comes back with the main window; it is only not drawn while the main window is closed (the game's own
    // chat is on screen then). A collapsed main window does not hide it.
    public override bool DrawConditions() => ui.Host.IsLoggedIn && ui.Main.IsOpen;

    public override void PreDraw()
    {
        try
        {
            var s = ui.Host.Settings;
            var tab = FindTab();
            if (tab != null && tab.Name != lastTabName)
            {
                lastTabName = tab.Name;
                WindowName = tab.Name + "###PrimeChatExtra_" + cfg.Id;
            }
            var hoverDim = s.DimWhenNotHovered && !IsHovered && !IsFocused;
            BgAlpha = Math.Clamp(s.WindowOpacity, 0.2f, 1f) * (hoverDim ? Math.Clamp(s.IdleOpacity, 0.05f, 1f) : 1f);
            Flags = BaseFlags
                    | (s.HideTitleBar ? ImGuiWindowFlags.NoTitleBar : ImGuiWindowFlags.None)
                    | (cfg.LockWindow || s.LockWindow ? (ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize) : ImGuiWindowFlags.None)
                    | (cfg.ClickThrough || s.ClickThrough ? ImGuiWindowFlags.NoMouseInputs : ImGuiWindowFlags.None);
            windowStyle = ui.Theme.Window(s, BgAlpha ?? Math.Clamp(s.WindowOpacity, 0.2f, 1f), isChatWindow: true, noBorder: s.NoBorder);
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "extra window pre-draw");
        }
    }

    public override void PostDraw()
    {
        var release = windowStyle;
        windowStyle = null;
        try { release?.Dispose(); }
        catch (Exception ex) { ui.ReportError(ex, "extra window post-draw"); }
    }

    public override void Draw()
    {
        try
        {
            var tab = FindTab();
            if (tab == null)
            {
                ui.CloseExtraWindow(cfg.Id);
                return;
            }
            // The main window may be closed or collapsed: this window then does the per-frame setup itself, so it never
            // draws with last frame's texture handles, fonts or style (see ChatIcons).
            ui.BeginFrame();
            if (ui.FontsFrame != ImGui.GetFrameCount())
                using (ui.Host.PushFont(FontRole.Regular))
                    ui.Main.GatherFonts();

            var s = ui.Host.Settings;
            var alpha = (s.DimWhenNotHovered && !IsHovered && !IsFocused) ? Math.Clamp(s.IdleOpacity, 0.05f, 1f) : 1f;
            ui.Theme.DrawWindowBackdrop(BgAlpha ?? Math.Clamp(s.WindowOpacity, 0.2f, 1f));
            try
            {
                var mainVp = ImGui.GetMainViewport();
                if (ImGui.GetWindowViewport().ID == mainVp.ID)
                {
                    var rel = ImGui.GetWindowPos() - mainVp.Pos;
                    var sz = ImGui.GetWindowSize();
                    var hr = new HudRect((int)MathF.Round(rel.X), (int)MathF.Round(rel.Y), (int)MathF.Round(sz.X), (int)MathF.Round(sz.Y));
                    if (inGameHudRect is not HudRect cur || cur != hr) inGameHudRect = hr;
                }
                else
                {
                    inGameHudRect = null;
                }
            }
            catch
            {
                inGameHudRect = null;
            }

            if (s.HideTitleBar)
            {
                DrawSlimHeader(tab);
                PrimeTheme.Divider(2f);
            }
            else using (var titleMenu = ImRaii.ContextPopupItem("##pc_extratitle"))
            {
            if (titleMenu.Success)
                {
                    DrawWindowMenu();
                }
            }

            var avail = new Vector2(0, Math.Max(ui.Fonts.LineHeight * 2, ImGui.GetContentRegionAvail().Y));
            feed.Draw(tab, avail, ui.Fonts, alpha);
            links.DrawPopups();
            ui.Theme.DrawWindowFrame(alpha);
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "extra window draw");
        }
    }

    public override void OnClose()
    {
        ui.CloseExtraWindow(cfg.Id);
    }

    private TabDefinition? FindTab()
    {
        var tabs = ui.Host.Settings.Tabs;
        for (var i = 0; i < tabs.Count; i++)
            if (tabs[i].Id == cfg.TabId) return tabs[i];
        return null;
    }

    private void DrawSlimHeader(TabDefinition tab)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PrimeColors.Gold, tab.Name);
        using (var contextMenu = ImRaii.ContextPopupItem("##pc_extraheader"))
        {
            if (contextMenu.Success)
            {
                DrawWindowMenu();
            }
        }
        var btnW = ImGui.GetFrameHeight();
        var right = ImGui.GetWindowContentRegionMax().X;
        ImGui.SameLine(Math.Max(0f, right - btnW * 2f - ImGui.GetStyle().ItemSpacing.X));
        bool lockClicked;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            lockClicked = ImGui.Button((cfg.LockWindow ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen).ToIconString() + "##extralock", new Vector2(btnW, btnW));
        PrimeTheme.Tooltip(cfg.LockWindow ? "Unlock window" : "Lock window");
        if (lockClicked) { cfg.LockWindow = !cfg.LockWindow; ui.Changed(false, layout: false); }

        ImGui.SameLine();
        bool closeClicked;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            closeClicked = ImGui.Button(FontAwesomeIcon.Times.ToIconString() + "##extraclose", new Vector2(btnW, btnW));
        PrimeTheme.Tooltip("Close extra window");
        if (closeClicked) ui.CloseExtraWindow(cfg.Id);
    }

    private void DrawWindowMenu()
    {
        var locked = cfg.LockWindow;
        if (ImGui.MenuItem("Lock window", "", ref locked)) { cfg.LockWindow = locked; ui.Changed(false, layout: false); }
        var ct = cfg.ClickThrough;
        if (ImGui.MenuItem("Click-through", "", ref ct)) { cfg.ClickThrough = ct; ui.Changed(false, layout: false); }
        ImGui.Separator();
        if (ImGui.MenuItem("Close extra window")) ui.CloseExtraWindow(cfg.Id);
    }
}
