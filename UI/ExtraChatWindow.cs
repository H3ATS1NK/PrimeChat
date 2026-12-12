// Secondary floating chat windows bound to a single tab (like FFXIV's detached log windows 2-4).
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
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
    private bool pushed;
    private bool borderPushed;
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

    internal HudRect? InGameHudRect => IsOpen && inGameHudRect is HudRect { IsValid: true } r ? r : null;

    public override bool DrawConditions() => ui.Host.IsLoggedIn;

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
            PrimeTheme.PushWindow(compact: s.CompactMode, bgAlpha: BgAlpha);
            pushed = true;
            if (s.NoBorder)
            {
                ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
                borderPushed = true;
            }
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "extra window pre-draw");
        }
    }

    public override void PostDraw()
    {
        if (borderPushed)
        {
            borderPushed = false;
            try { ImGui.PopStyleVar(); }
            catch (Exception ex) { ui.ReportError(ex, "extra window border pop"); }
        }
        if (!pushed) return;
        pushed = false;
        try { PrimeTheme.PopWindow(); }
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
            if (ui.Fonts.RegularSize <= 0f) ui.Main.GatherFonts();

            var s = ui.Host.Settings;
            var alpha = (s.DimWhenNotHovered && !IsHovered && !IsFocused) ? Math.Clamp(s.IdleOpacity, 0.05f, 1f) : 1f;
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
            else if (ImGui.BeginPopupContextItem("##pc_extratitle"))
            {
                DrawWindowMenu();
                ImGui.EndPopup();
            }

            var avail = new Vector2(0, Math.Max(ui.Fonts.LineHeight * 2, ImGui.GetContentRegionAvail().Y));
            feed.Draw(tab, avail, ui.Fonts, alpha);
            links.DrawPopups();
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
        if (ImGui.BeginPopupContextItem("##pc_extraheader"))
        {
            DrawWindowMenu();
            ImGui.EndPopup();
        }
        var btnW = ImGui.GetFrameHeight();
        var right = ImGui.GetWindowContentRegionMax().X;
        ImGui.SameLine(Math.Max(0f, right - btnW * 2f - ImGui.GetStyle().ItemSpacing.X));
        ImGui.PushFont(UiBuilder.IconFont);
        var lockClicked = ImGui.Button((cfg.LockWindow ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen).ToIconString() + "##extralock", new Vector2(btnW, btnW));
        ImGui.PopFont();
        PrimeTheme.Tooltip(cfg.LockWindow ? "Unlock window" : "Lock window");
        if (lockClicked) { cfg.LockWindow = !cfg.LockWindow; ui.Changed(false, layout: false); }

        ImGui.SameLine();
        ImGui.PushFont(UiBuilder.IconFont);
        var closeClicked = ImGui.Button(FontAwesomeIcon.Times.ToIconString() + "##extraclose", new Vector2(btnW, btnW));
        ImGui.PopFont();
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
