// Main window: tab bar, search panel, feed, input bar, status line. See docs/dev/DESIGN.md §7.1 and §7.7.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using PrimeChat.Contracts;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

/// <summary>
/// The chat window, in the game's dark theme (PrimeTheme). Keyboard and mouse are first-class; controller mode is an
/// optional extra (PadNav). Esc never closes it (RespectCloseHotkey = false). When it is closed or collapsed the
/// store's active tab is cleared so everything counts as unread, and the bridge sees IsOpen = false (the native chat
/// comes back).
/// Pop out: with Dalamud's multi-monitor windows on, the window can get its own OS window (it never merges back into
/// the game while popped out) and remembers where it was, monitor included, for both places.
/// </summary>
internal sealed class ChatWindow : Window
{
    private const string PopOutHelpPopup = "Pop out##pc_popouthelp";
    private const ImGuiWindowFlags BaseFlags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

    private readonly ChatUi ui;
    private readonly FeedView feed;
    private long drawnAt;
    private long lastActivity;
    private long lastVersion = -1;
    private bool idle;
    private int uncollapseFrames;
    private bool storeActiveSet;
    private bool needVisit = true;
    private string? shownTabId;
    private bool pushed;
    private bool filterOpen;
    private bool filterFocus;
    private bool filterActive; // the filter box had the keyboard last frame
    private string filterBuf = "";
    private int seenTellRefusals = -1;

    // pop out
    private int placeFrames;
    private bool placedAtLoad;
    private Vector2 placePos;
    private Vector2 placeSize;
    private bool openPopOutHelp;
    private int popCheckFrames;
    private PopOutSpot lastSpot;
    private Vector2 lastPos;
    private Vector2 lastSize;
    private long geometryDirtyAt;
    // written on the draw thread, read by the framework thread (HUD scoot): a boxed value swapped in one step, never half-written
    private volatile object? settledHudRect;
    private volatile bool settledInGame;

    public ChatWindow(ChatUi ui) : base("Prime Chat###PrimeChatMain", BaseFlags)
    {
        this.ui = ui;
        Tabs = new TabBar(ui);
        feed = new FeedView(ui);
        Size = new Vector2(640, 380);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(360, 160), MaximumSize = new Vector2(8000, 8000) };
        RespectCloseHotkey = false;
        AllowPinning = true;       // Dalamud's title-bar menu: pin (no move / resize)
        AllowClickthrough = true;  // ... and click-through
        var initSettings = ui.Host.Settings;
        IsOpen = initSettings.WindowOpen; // open again if it was open last time
        settledInGame = !initSettings.PoppedOut;
        if (!initSettings.PoppedOut && initSettings.InGameW > 0 && initSettings.InGameH > 0)
            settledHudRect = new HudRect((int)MathF.Round(initSettings.InGameX), (int)MathF.Round(initSettings.InGameY), (int)MathF.Round(initSettings.InGameW), (int)MathF.Round(initSettings.InGameH));
        closeGate = new CloseGate(IsOpen);
        // our own X (see RequestClose): Dalamud's X cannot be told apart from its controller-B close
        ShowCloseButton = false;
        DisableFadeInFadeOut = true; // an undone close must not leave Dalamud's fade-out snapshot behind
        var padButton = new TitleBarButton
        {
            Icon = FontAwesomeIcon.Gamepad, Priority = 2,
            Click = _ => ui.Pad.Toggle(),
            ShowTooltip = () => TitleTip(ui.Host.Pad.PadMode ? "Leave controller mode" : "Controller mode (optional; /pchat pad)"),
        };
        TitleBarButtons = new List<TitleBarButton>
        {
            new()
            {
                Icon = FontAwesomeIcon.Times, Priority = 100, // rightmost of ours (Dalamud's own menu button may sit to its right)
                Click = _ => RequestClose(),
                ShowTooltip = () => TitleTip("Close Prime Chat (the game's own chat comes back; /pchat opens it again)"),
            },
            new()
            {
                Icon = FontAwesomeIcon.Search, Priority = 1,
                Click = _ => ui.Search.ToggleFromButton(),
                ShowTooltip = () => TitleTip(ui.Search.IsOpen ? "Close search" : "Search (Ctrl+F)"),
            },
            padButton,
            new()
            {
                Icon = FontAwesomeIcon.ExternalLinkAlt, Priority = 3,
                Click = _ => TogglePopOut(),
                ShowTooltip = () => TitleTip(ui.Host.Settings.PoppedOut
                    ? "Pop in: back into the game window"
                    : Blocked != PopOutBlock.None
                        ? "Pop out: " + BlockedHint(Blocked) + " Click for details."
                        : "Pop out: its own window, which can go anywhere on this or another monitor"),
            },
            new()
            {
                Icon = FontAwesomeIcon.Cog, Priority = 4,
                Click = _ => ui.OpenSettings(),
                ShowTooltip = () => TitleTip("Settings"),
            },
        };
        // the same buttons without the controller one: swapped in PreDraw only when the choice changes (no list per frame)
        withPadButton = TitleBarButtons;
        withoutPadButton = new List<TitleBarButton>(withPadButton);
        withoutPadButton.Remove(padButton);
        PadButtonShown = true;
        ShowPadButton(PadPresence.ShowButton(initSettings.PadButton, false, false));
    }

    private readonly List<TitleBarButton> withPadButton;
    private readonly List<TitleBarButton> withoutPadButton;
    private readonly PadPresence padPresence = new();

    /// <summary>The controller-mode button is shown this frame (title bar, or the tab row without one). Settings > Input &amp;
    /// controller > Controller button (Core.PadPresence).</summary>
    internal bool PadButtonShown { get; private set; }

    private void ShowPadButton(bool show)
    {
        if (show == PadButtonShown) return;
        PadButtonShown = show;
        TitleBarButtons = show ? withPadButton : withoutPadButton;
    }

    /// <summary>Once per frame, before the title bar is drawn: a controller in use shows the button (Auto).</summary>
    private void UpdatePadButton(ChatSettings s)
    {
        var pad = ui.Host.Pad;
        padPresence.Note(pad.Held != 0, pad.LeftStick, pad.RightStick);
        ShowPadButton(PadPresence.ShowButton(s.PadButton, padPresence.Seen, pad.PadMode));
    }

    /// <summary>Title-bar button tooltips (Dalamud calls these while the button is hovered).</summary>
    private static void TitleTip(string text)
    {
        PrimeTheme.BeginTooltip();
        ImGui.TextUnformatted(text);
        PrimeTheme.EndTooltip();
    }

    internal TabBar Tabs { get; }

    public TabDefinition? CurrentTab => Tabs.Current;

    /// <summary>Drawn within the last 250 ms (not collapsed, not hidden by the game UI being hidden).</summary>
    public bool DrawnRecently => Environment.TickCount64 - drawnAt < 250;

    internal HudRect? InGameHudRect =>
        IsOpen && DrawnRecently && settledInGame && settledHudRect is HudRect { IsValid: true } r ? r : null;

    public void Uncollapse() => uncollapseFrames = 2;

    /// <summary>Dalamud's multi-monitor windows (ImGui viewports) are on.</summary>
    internal static bool ViewportsEnabled
    {
        get
        {
            try { return (ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.ViewportsEnable) != 0; }
            catch { return false; }
        }
    }

    /// <summary>The monitors ImGui knows (Dalamud fills the list at start and when the display set-up changes).</summary>
    internal static List<MonitorArea> Monitors()
    {
        var list = new List<MonitorArea>();
        try
        {
            ref var mons = ref ImGui.GetPlatformIO().Monitors;
            for (var i = 0; i < mons.Size; i++)
            {
                var m = mons[i];
                list.Add(new MonitorArea(new ScreenRect(m.MainPos, m.MainSize), new ScreenRect(m.WorkPos, m.WorkSize)));
            }
        }
        catch
        {
            // no platform IO: placement falls back to the game window
        }
        return list;
    }

    internal static int MonitorCount
    {
        get
        {
            try { return ImGui.GetPlatformIO().Monitors.Size; }
            catch { return 0; }
        }
    }

    /// <summary>Why the pop-out cannot work now (None when Dalamud's multi-monitor windows are on).</summary>
    internal PopOutBlock Blocked => PopOut.Why(ViewportsEnabled, MonitorCount, ui.Host.GameScreenMode == 1);

    /// <summary>One line for the settings and tooltips: what the pop-out needs right now.</summary>
    internal static string BlockedHint(PopOutBlock b) => b switch
    {
        PopOutBlock.OneMonitor => "Needs a second monitor: with one monitor, Dalamud keeps every plugin window inside the game.",
        PopOutBlock.FullScreen => "Needs the game in windowed or borderless windowed mode (it is in full screen now).",
        PopOutBlock.SettingOff => "Needs Dalamud's multi-monitor windows (/xlsettings > Look & Feel).",
        _ => "",
    };

    // ---- diag.txt (read by Game/HideDiag on the framework thread; plain fields, no chat content)
    internal long DiagPopOutAt { get; private set; }
    internal string DiagPopOut { get; private set; } = "";
    /// <summary>Null until checked; then whether the popped-out window had its own OS window.</summary>
    internal bool? DiagOwnWindow { get; private set; }

    private void NotePopOut(string text)
    {
        DiagPopOutAt = Environment.TickCount64;
        DiagPopOut = text;
    }

    public override void Update()
    {
        try
        {
            if (storeActiveSet && !DrawnRecently)
            {
                // collapsed or not drawn: nothing is being read
                ui.Host.Store.SetActiveTab(null);
                storeActiveSet = false;
                needVisit = true;
            }
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "window update");
        }
    }

    /// <summary>Nothing of ours is drawn on the title screen, character select or while loading in (not logged in).</summary>
    public override bool DrawConditions() => ui.Host.IsLoggedIn;

    public override void PreDraw()
    {
        try
        {
            var s = ui.Host.Settings;
            var hoverDim = s.DimWhenNotHovered && !IsHovered && !IsFocused && !ui.Input.Active && !ui.PadKeyboard.IsOpen;
            BgAlpha = Math.Clamp(s.WindowOpacity, 0.2f, 1f) * (idle || hoverDim ? Math.Clamp(s.IdleOpacity, 0.05f, 1f) : 1f);
            Flags = BaseFlags
                    | (s.HideTitleBar ? ImGuiWindowFlags.NoTitleBar : ImGuiWindowFlags.None)
                    | (s.LockWindow ? (ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize) : ImGuiWindowFlags.None)
                    | (s.ClickThrough ? ImGuiWindowFlags.NoMouseInputs : ImGuiWindowFlags.None);
            if (uncollapseFrames > 0)
            {
                uncollapseFrames--;
                Collapsed = false;
                CollapsedCondition = ImGuiCond.Always;
            }
            else
            {
                Collapsed = null;
            }
            PreparePopOut(s);
            UpdatePadButton(s);
            PrimeTheme.PushWindow(compact: s.CompactMode, bgAlpha: BgAlpha);
            pushed = true;
            if (s.NoBorder)
            {
                // popped in PostDraw before the theme, like the theme itself (Dalamud keeps PreDraw..PostDraw balanced);
                // the on-screen keyboard, a window begun inside this one, is borderless with it
                ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
                borderPushed = true;
            }
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "window pre-draw");
        }
    }

    public override void PostDraw()
    {
        RunCloseGate();
        // Dalamud calls PostDraw even when the window is collapsed, so the pushes stay balanced.
        PopBorder();
        if (!pushed) return;
        pushed = false;
        try { PrimeTheme.PopWindow(); }
        catch (Exception ex) { ui.ReportError(ex, "window post-draw"); }
    }

    // ---- only the player closes the window (2026-12-06 "Where did my chat go?")
    // Dalamud closes any focused plugin window when the controller's B / Circle is pressed (WindowHost:
    // GamepadFaceRight, which ignores RespectCloseHotkey). With a controller that is the game's everyday "cancel", so
    // PrimeChat vanished and WindowOpen=false was saved, surviving every reload. Now the window closes only through
    // RequestClose (its own title-bar X, /pchat); any other close is undone before OnClose runs, so nothing is saved.
    private readonly CloseGate closeGate;
    internal static int DiagClosesRefused;
    internal static long DiagCloseRefusedAt;

    /// <summary>The player's own close: the title-bar X or /pchat.</summary>
    public void RequestClose()
    {
        closeGate.Asked();
        IsOpen = false;
    }

    // Before Dalamud handles open/close (PreOpenCheck), and again right after its controller-B check (PostDraw), so the
    // game update in between never sees the window closed (no native-chat flash, controller mode stays on).
    public override void PreOpenCheck() => RunCloseGate();

    private void RunCloseGate()
    {
        try
        {
            var open = IsOpen;
            if (closeGate.Check(ref open))
            {
                IsOpen = true; // closed by something the player did not choose as "close Prime Chat"
                DiagClosesRefused++;
                DiagCloseRefusedAt = Environment.TickCount64;
            }
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "window close check");
        }
    }

    public override void OnOpen()
    {
        lastActivity = Environment.TickCount64;
        needVisit = true;
        RememberOpen(true);
    }

    private void RememberOpen(bool open)
    {
        try
        {
            var s = ui.Host.Settings;
            if (s.WindowOpen == open) return;
            s.WindowOpen = open;
            ui.Changed(false, layout: false);
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "remember window state");
        }
    }

    public override void OnClose()
    {
        try
        {
            ui.Host.Store.SetActiveTab(null);
            storeActiveSet = false;
            needVisit = true;
            ui.Pad.Off();
            RememberOpen(false);
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "window close");
        }
    }

    private bool borderPushed;

    /// <summary>Takes back the "No border" style (Settings > Appearance > No border), before the theme is popped.</summary>
    private void PopBorder()
    {
        if (!borderPushed) return;
        borderPushed = false;
        try { ImGui.PopStyleVar(); }
        catch (Exception ex) { ui.ReportError(ex, "window border"); }
    }

    public override void Draw()
    {
        try
        {
            using (ui.Host.PushFont(FontRole.Regular))
                DrawInner();
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "chat window draw");
        }
    }

    private void DrawInner()
    {
        var now = Environment.TickCount64;
        drawnAt = now;
        var host = ui.Host;
        var store = host.Store;
        var settings = host.Settings;

        ui.BeginFrame();
        GatherFonts();
        ui.Pad.Update(feed, Tabs, ImGui.GetIO().DeltaTime);
        ui.RefreshContextKey();
        TrackGeometry(settings, now);
        if (popCheckFrames > 0 && placeFrames == 0 && --popCheckFrames == 0 && settings.PoppedOut) CheckPopOut();

        while (ui.Pending.TryDequeue(out var action))
        {
            try { action(); }
            catch (Exception ex) { ui.ReportError(ex, "queued request"); }
        }

        // idle dim
        // Activity = a new line in the tab on screen (hidden spam in other channels does not keep the window awake).
        var shown = Tabs.Current;
        var version = shown != null ? store.FeedVersion(shown.Id) : 0;
        if (version != lastVersion) { lastVersion = version; lastActivity = now; }
        if (IsHovered || IsFocused || ui.Input.Active || ui.PadKeyboard.IsOpen) lastActivity = now;
        idle = settings.DimWhenIdle && now - lastActivity > Math.Max(1, settings.IdleSeconds) * 1000L;
        var hoverDim = settings.DimWhenNotHovered && !IsHovered && !IsFocused && !ui.Input.Active && !ui.PadKeyboard.IsOpen;
        var alpha = idle || hoverDim ? Math.Clamp(0.5f * (1f + settings.IdleOpacity), 0.3f, 1f) : 1f;

        HandleKeys();
        NoticeTellTabCap(store, settings);

        // ---- tabs (and their menus) in the game font when "Game font for the tab row, menus and buttons" is on.
        // At the bottom (setting): drawn first all the same, at its place above the input bar, so the tab on screen is
        // settled before the lines and the input are drawn (Core.WindowLayout); the cursor then goes back to the top.
        var tabsBelow = settings.TabRow == TabRowPosition.Bottom;
        var contentTop = ImGui.GetCursorPosY();
        var tabRowY = contentTop;
        if (tabsBelow)
        {
            var below = ui.Input.Height + StatusHeight();
            tabRowY = WindowLayout.BottomTabRowY(contentTop, ImGui.GetContentRegionAvail().Y, TabRowHeight(), below, ui.Fonts.LineHeight * 2);
            ImGui.SetCursorPosY(tabRowY);
        }
        DrawTabRow();
        if (tabsBelow) ImGui.SetCursorPosY(contentTop);
        var tab = Tabs.Current;
        if (tab != null)
        {
            if (tab.Id != shownTabId || needVisit)
            {
                if (tab.Id != shownTabId) { filterOpen = false; filterBuf = ""; }
                // a typed line follows the tab only when the player picked it (recorded by the tab bar, Core.TabLanding);
                // a tab that left the row, and every step of the landing after it, keep the line's channel and person
                var picked = shownTabId == null || (tab.Id != shownTabId && Tabs.Landing.TakePick(tab.Id));
                var follow = InputAim.FollowsTab(picked, ui.Input.Draft);
                shownTabId = tab.Id;
                needVisit = false;
                feed.BeginVisit(tab.Id, store.FirstUnreadId(tab.Id));
                ui.Input.LoadTab(tab, follow);
            }
            else ui.Input.RefreshPartner(tab);
            if (!storeActiveSet || store.ActiveTabId != tab.Id)
            {
                store.SetActiveTab(tab.Id);
                storeActiveSet = true;
            }
        }

        // ---- search controls / quick filter
        if (ui.Search.IsOpen)
        {
            ui.Search.DrawControls(tab);
            PrimeTheme.Divider(2f);
        }
        else if (filterOpen && tab != null)
        {
            DrawFilterRow();
        }
        else
        {
            filterActive = false;
        }

        // ---- feed / results
        Vector2 feedSize;
        if (tabsBelow)
        {
            feedSize = new Vector2(0, WindowLayout.FeedHeightAbove(tabRowY, ImGui.GetCursorPosY(), ImGui.GetStyle().ItemSpacing.Y, ui.Fonts.LineHeight));
        }
        else
        {
            var statusH = StatusHeight();
            var bottom = ui.Input.Height + statusH;
            feedSize = new Vector2(0, Math.Max(ui.Fonts.LineHeight * 2, ImGui.GetContentRegionAvail().Y - bottom));
        }
        if (ui.Search.IsOpen) ui.Search.DrawResults(feedSize, ui.Fonts, alpha);
        else if (tab != null) feed.Draw(tab, feedSize, ui.Fonts, alpha);
        else ImGui.Dummy(feedSize);

        UpdateTellSeen(tab);

        // the tab row at the bottom was drawn already: the input goes under it
        if (tabsBelow) ImGui.SetCursorPosY(tabRowY + TabRowHeight());

        // ---- input + status
        ui.Input.Draw();
        DrawStatus();

        // ---- popups (window root: same ID stack for OpenPopup and BeginPopup)
        ui.Links.DrawPopups();
        ui.Url.Draw();
        DrawPopOutHelp();

        // ---- the on-screen keyboard of controller mode (its own window beside this one; nothing when closed)
        ui.PadKeys.Draw();
    }

    private float tabRowH; // the tab row's height as last drawn (its gap below included)

    /// <summary>Draws the tab row where the cursor is and measures it (the row at the bottom is placed by this height).</summary>
    private void DrawTabRow()
    {
        var y = ImGui.GetCursorPosY();
        using (PrimeTheme.Font(PrimeFont.Body))
            Tabs.Draw();
        tabRowH = ImGui.GetCursorPosY() - y;
    }

    /// <summary>The tab row's height: as measured last frame (it changes only with the font or a wrapped empty row).</summary>
    private float TabRowHeight() => tabRowH > 0 ? tabRowH : ImGui.GetFrameHeightWithSpacing();

    internal void GatherFonts()
    {
        var host = ui.Host;
        FontSet f = default;
        f.Regular = ImGui.GetFont();
        f.RegularSize = ImGui.GetFontSize();
        if (host.FontsReady)
        {
            using (host.PushFont(FontRole.Bold)) { f.Bold = ImGui.GetFont(); f.BoldSize = ImGui.GetFontSize(); }
            using (host.PushFont(FontRole.Small)) { f.Small = ImGui.GetFont(); f.SmallSize = ImGui.GetFontSize(); }
        }
        else
        {
            f.Bold = f.Regular;
            f.BoldSize = f.RegularSize;
            f.Small = f.Regular;
            f.SmallSize = f.RegularSize * 0.85f;
        }
        if (f.SmallSize <= 0) f.SmallSize = f.RegularSize * 0.85f;
        if (f.BoldSize <= 0) f.BoldSize = f.RegularSize;
        f.TextHeight = Math.Max(f.RegularSize, Math.Max(f.BoldSize, f.SmallSize));
        // compact mode: the game's dense line gap
        var gap = host.Settings.CompactMode ? Math.Max(1f, f.RegularSize * 0.06f) : Math.Max(2f, f.RegularSize * 0.18f);
        f.LineHeight = MathF.Ceiling(f.TextHeight + gap);
        ui.Fonts = f;
    }

    // ------------------------------------------------------------------ quick filter

    /// <summary>
    /// Alt+F (keyboard) or the filter button. Alt+F with a filter in place while the cursor is elsewhere puts the cursor
    /// back in the box; pressed in the box, it closes. The button always opens / closes (clicking it takes the keyboard
    /// from the box, so "in the box" cannot be told there).
    /// </summary>
    internal void ToggleFilter(bool fromButton = false)
    {
        if (ui.Search.IsOpen) ui.Search.Close();
        if (!fromButton && filterOpen && !filterActive && filterBuf.Length > 0) { filterFocus = true; return; }
        if (filterOpen) CloseFilter();
        else { filterOpen = true; filterFocus = true; }
    }

    private void CloseFilter()
    {
        filterOpen = false;
        filterActive = false;
        filterBuf = "";
        feed.SetFilter("");
    }

    private void DrawFilterRow()
    {
        var clear = PrimeTheme.ButtonSize("Clear", ButtonKind.Small).X;
        ImGui.SetNextItemWidth(Math.Max(80f, ImGui.GetContentRegionAvail().X - clear - ImGui.GetStyle().ItemSpacing.X));
        if (filterFocus) { ImGui.SetKeyboardFocusHere(); filterFocus = false; }
        // Read Esc / B before the box: ImGui handles Esc inside InputText (reverts the edit and lets go of the box), so
        // after the call the box is no longer active. Same as the input bar: use last frame's active state.
        var close = filterActive && (ImGui.IsKeyPressed(ImGuiKey.Escape, false) || ui.PadBackPressed);
        if (ImGui.InputTextWithHint("##pc_filter", "Show only lines in this tab that contain... (Esc closes)", ref filterBuf, 100))
            feed.SetFilter(filterBuf);
        filterActive = ImGui.IsItemActive();
        if (close) { CloseFilter(); return; }
        ImGui.SameLine();
        if (PrimeTheme.SmallButton("Clear##pc_filterclear")) CloseFilter();
        PrimeTheme.Tooltip("Close the filter: show every line again");
    }

    // ------------------------------------------------------------------ pop out

    /// <summary>Pop out / pop in (title bar, tab row, settings). Explains how to turn viewports on when they are off.</summary>
    internal void TogglePopOut()
    {
        var s = ui.Host.Settings;
        if (!s.PoppedOut)
        {
            var why = Blocked;
            if (why != PopOutBlock.None)
            {
                NotePopOut("pop out refused: " + PopOut.Describe(why) + " (viewports " + ViewportsEnabled + ", monitors "
                           + MonitorCount.ToString(CultureInfo.InvariantCulture) + ", screen mode "
                           + ui.Host.GameScreenMode.ToString(CultureInfo.InvariantCulture) + ")");
                openPopOutHelp = true;
                ui.Open();
                return;
            }
        }
        // a move or resize that has not been saved yet (under 500 ms old) belongs to the place being left
        if (geometryDirtyAt != 0 && placeFrames == 0 && lastSize.X > 0)
        {
            geometryDirtyAt = 0;
            SaveGeometry(s, lastPos, lastSize);
        }
        s.PoppedOut = !s.PoppedOut;
        PlaceFor(s);
        ui.Changed(false, layout: false);
        if (s.PoppedOut)
        {
            // CheckPopOut tells the player (and diag.txt) whether it really got its own window, once it has been placed
            popCheckFrames = 4;
            DiagOwnWindow = null;
            NotePopOut("pop out: placed " + PopOut.Describe(lastSpot) + " at " + Fmt(placePos) + ", size " + Fmt(placeSize) + "; checking");
            ui.SetStatus("Popping out " + PopOut.Describe(lastSpot) + "...", StatusKind.Info);
        }
        else
        {
            popCheckFrames = 0;
            NotePopOut("pop in: back into the game window at " + Fmt(placePos));
            ui.SetStatus("Back in the game window.", StatusKind.Info);
        }
    }

    private static string Fmt(Vector2 v) =>
        "(" + v.X.ToString("0", CultureInfo.InvariantCulture) + ", " + v.Y.ToString("0", CultureInfo.InvariantCulture) + ")";

    /// <summary>A few frames after a pop out: did the window get its own OS window? Says so on the status line.</summary>
    private void CheckPopOut()
    {
        bool own;
        try { own = ImGui.GetWindowViewport().ID != ImGui.GetMainViewport().ID; }
        catch { own = false; }
        DiagOwnWindow = own;
        var pos = ImGui.GetWindowPos();
        if (own)
        {
            NotePopOut("pop out: own window " + PopOut.Describe(lastSpot) + " at " + Fmt(pos));
            ui.SetStatus("Popped out " + PopOut.Describe(lastSpot) + ": Prime Chat is its own window now. Drag it anywhere; "
                         + "the pop-in button brings it back.", StatusKind.Info);
        }
        else
        {
            NotePopOut("pop out FAILED: still inside the game window at " + Fmt(pos) + " (viewports " + ViewportsEnabled + ")");
            ui.SetStatus("Pop out did not work: Dalamud kept Prime Chat inside the game window. Press Pop in, then try again.",
                         StatusKind.Warning);
        }
    }

    /// <summary>
    /// Where the window goes for the place in s.PoppedOut: the remembered spot, else a default. placePos is in desktop
    /// coordinates and placeSize in pixels, like TrackGeometry saves them; PreparePopOut converts them for Dalamud.
    /// A first pop out goes plainly outside the game window (another monitor, else beside the game), and a remembered
    /// pop-out spot is kept on a monitor that is still there.
    /// </summary>
    private void PlaceFor(ChatSettings s)
    {
        var main = ImGui.GetMainViewport();
        var (x, y, w, h) = s.PoppedOut ? (s.PopOutX, s.PopOutY, s.PopOutW, s.PopOutH) : (s.InGameX, s.InGameY, s.InGameW, s.InGameH);
        if (s.PoppedOut)
        {
            var mons = Monitors();
            var min = new Vector2(360, 160) * Theme.Scale;
            var kept = w > 0 && h > 0 ? PopOut.KeepOnScreen(new Vector2(x, y), new Vector2(w, h), min, mons) : null;
            if (kept is { } k)
            {
                placePos = k.Pos;
                placeSize = k.Size;
                lastSpot = PopOutSpot.Remembered;
            }
            else
            {
                var want = lastSize.X > 0 ? lastSize : new Vector2(640, 380) * Theme.Scale;
                (placePos, placeSize, lastSpot) = PopOut.FirstSpot(new ScreenRect(main.Pos, main.Size), want, min, mons, 24f * Theme.Scale);
            }
        }
        else if (w > 0 && h > 0)
        {
            // saved relative to the game window (TrackGeometry), kept inside it: the game may have moved, changed size or
            // gone full screen since
            var game = new ScreenRect(main.Pos, main.Size);
            placeSize = PopOut.Fit(new Vector2(w, h), new Vector2(360, 160) * Theme.Scale, main.Size);
            placePos = PopOut.Clamp(main.Pos + new Vector2(x, y), placeSize, game);
        }
        else
        {
            // never placed in the game yet: just inside the game window's top left
            placePos = main.Pos + new Vector2(40, 80) * Theme.Scale;
            placeSize = lastSize.X > 0 ? lastSize : new Vector2(640, 380) * Theme.Scale;
        }
        placeFrames = placeSize.X > 0 ? 2 : 0;
    }

    private void PreparePopOut(ChatSettings s)
    {
        if (!placedAtLoad)
        {
            // 2026-12-06: the remembered spot is applied once at load, not left to ImGui's saved window settings (they are
            // keyed by the window title, which changed to "Prime Chat"). Only when a spot was saved for this place.
            placedAtLoad = true;
            if (s.PoppedOut && ViewportsEnabled && s.PopOutW > 0 && s.PopOutH > 0) PlaceFor(s);
            else if (!s.PoppedOut && s.InGameW > 0 && s.InGameH > 0) PlaceFor(s);
        }
        if (s.PoppedOut && !ViewportsEnabled)
        {
            // Multi-monitor windows were turned off while popped out (or a config says popped out): back into the game
            // window at its in-game spot, so the window is never stuck at the game's edge and all pop-out controls agree.
            var why = Blocked;
            s.PoppedOut = false;
            popCheckFrames = 0;
            PlaceFor(s);
            ui.Changed(false, layout: false);
            NotePopOut("popped back in by itself: " + PopOut.Describe(why));
            ui.SetStatus("Prime Chat is back in the game window. " + BlockedHint(why), StatusKind.Info);
        }
        var popped = s.PoppedOut && ViewportsEnabled;
        // In the game: stay merged into the game's viewport (never dragged out by accident).
        ForceMainWindow = !popped;
        if (popped)
        {
            unsafe
            {
                // Its own OS window that never merges back into the game window while popped out.
                ImGuiWindowClass wc = default;
                wc.ParentViewportId = uint.MaxValue; // ImGui's "not set": the default parent (keeps it above the game)
                wc.DockingAllowUnclassed = 1;
                wc.ViewportFlagsOverrideSet = ImGuiViewportFlags.NoAutoMerge;
                ImGui.SetNextWindowClass(&wc);
            }
        }
        if (placeFrames > 0)
        {
            placeFrames--;
            // Dalamud adds the game window's position to Position while ForceMainWindow is on, and multiplies Size by
            // its UI scale: undo both, since placePos is a desktop position and placeSize is already in pixels.
            Position = popped ? placePos : placePos - ImGui.GetMainViewport().Pos;
            PositionCondition = ImGuiCond.Always;
            Size = placeSize / Math.Max(0.01f, Theme.Scale);
            SizeCondition = ImGuiCond.Always;
        }
        else
        {
            Position = null;
            SizeCondition = ImGuiCond.FirstUseEver;
        }
    }

    /// <summary>Remembers where the window is, per place (see SaveGeometry for the coordinates); saved after a move ends.</summary>
    private void TrackGeometry(ChatSettings s, long now)
    {
        settledInGame = !(s.PoppedOut && ViewportsEnabled);
        if (placeFrames > 0) return;
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var moved = pos != lastPos || size != lastSize;
        if (moved)
        {
            lastPos = pos;
            lastSize = size;
            geometryDirtyAt = now;
        }
        if (settledInGame && !(ImGui.IsMouseDown(ImGuiMouseButton.Left) && (moved || geometryDirtyAt != 0)))
        {
            var rel = pos - ImGui.GetMainViewport().Pos;
            var hr = new HudRect((int)MathF.Round(rel.X), (int)MathF.Round(rel.Y), (int)MathF.Round(size.X), (int)MathF.Round(size.Y));
            if (settledHudRect is not HudRect cur || cur != hr) settledHudRect = hr; // boxed only when it changed
        }
        if (geometryDirtyAt == 0 || ImGui.IsMouseDown(ImGuiMouseButton.Left) || now - geometryDirtyAt < 500) return;
        geometryDirtyAt = 0;
        SaveGeometry(s, pos, size);
    }

    /// <summary>
    /// Saves a spot for the current place: the pop-out one in desktop coordinates (the monitor too), the in-game one
    /// relative to the game window (desktop coordinates while multi-monitor windows are on, game coordinates while they
    /// are off: relative is the same in both).
    /// </summary>
    private void SaveGeometry(ChatSettings s, Vector2 pos, Vector2 size)
    {
        var popped = s.PoppedOut && ViewportsEnabled;
        if (popped) { s.PopOutX = pos.X; s.PopOutY = pos.Y; s.PopOutW = size.X; s.PopOutH = size.Y; }
        else
        {
            var rel = pos - ImGui.GetMainViewport().Pos;
            s.InGameX = rel.X; s.InGameY = rel.Y; s.InGameW = size.X; s.InGameH = size.Y;
        }
        ui.Changed(false, layout: false);
    }

    private void DrawPopOutHelp()
    {
        if (openPopOutHelp)
        {
            openPopOutHelp = false;
            ImGui.OpenPopup(PopOutHelpPopup);
        }
        if (!ImGui.BeginPopupModal(PopOutHelpPopup, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings)) return;
        try
        {
            // Read live: the reason can change while the popup is open (setting turned on, monitor plugged in).
            var why = Blocked;
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
            switch (why)
            {
                case PopOutBlock.OneMonitor:
                    PrimeTheme.Section("Pop out needs a second monitor");
                    ImGui.TextUnformatted("Dalamud only lets plugin windows leave the game window when your PC has two or more "
                                          + "monitors. It finds one monitor on this PC, so Prime Chat has to stay inside the "
                                          + "game window.");
                    ImGui.Spacing();
                    ImGui.BulletText("Turning on \"Enable multi-monitor windows\" in /xlsettings does not change this.");
                    ImGui.BulletText("Restarting the game does not change it either.");
                    ImGui.BulletText("Inside the game window you can still move Prime Chat anywhere and drag its edges to resize it.");
                    ImGui.Spacing();
                    if (ui.Host.GameScreenMode == 1)
                        PrimeTheme.Muted("Your game is also in full screen. Pop out needs a second monitor and the game in "
                                         + "windowed or borderless windowed mode (System Configuration > Display Settings).");
                    else
                        PrimeTheme.Muted("If you connect a second monitor, Pop out works straight away (with that Dalamud option on).");
                    break;
                case PopOutBlock.FullScreen:
                    PrimeTheme.Section("Pop out needs a windowed game");
                    ImGui.TextUnformatted("The game runs in full screen. Dalamud only lets plugin windows leave the game in "
                                          + "windowed or borderless windowed mode.");
                    ImGui.Spacing();
                    ImGui.BulletText("Open the game's System Configuration > Display Settings.");
                    ImGui.BulletText("Set Screen Mode to Borderless Windowed (or Windowed).");
                    ImGui.BulletText("Then press Pop out again. No restart needed.");
                    break;
                case PopOutBlock.SettingOff:
                    PrimeTheme.Section("Pop Prime Chat out of the game");
                    ImGui.TextUnformatted("Prime Chat can get its own window that you can drag anywhere, also to another monitor. "
                                          + "Dalamud's multi-monitor windows must be on for that:");
                    ImGui.Spacing();
                    ImGui.BulletText("Type /xlsettings, open Look & Feel.");
                    ImGui.BulletText("Turn on \"Enable multi-monitor windows\" and save.");
                    ImGui.BulletText("Then press Pop out again. No restart needed.");
                    ImGui.Spacing();
                    PrimeTheme.Muted("Tip: play in borderless windowed mode (game settings > Display). In full screen the game can "
                                     + "minimise when you click a window outside it.");
                    break;
                default:
                    PrimeTheme.Section("Pop out is ready");
                    ImGui.TextUnformatted("Dalamud's multi-monitor windows are on now. Press Pop out to give Prime Chat its own window.");
                    break;
            }
            ImGui.PopTextWrapPos();
            ImGui.Spacing();
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            if (PrimeTheme.SecondaryButton("OK") || ImGui.IsKeyPressed(ImGuiKey.Escape) || ui.PadBackPressed) ImGui.CloseCurrentPopup();
            ImGui.SetItemDefaultFocus();
            if (why == PopOutBlock.None && !ui.Host.Settings.PoppedOut)
            {
                ImGui.SameLine();
                if (PrimeTheme.SecondaryButton("Pop out now"))
                {
                    ImGui.CloseCurrentPopup();
                    TogglePopOut();
                }
            }
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    // ------------------------------------------------------------------ tells

    /// <summary>The newest incoming tell counts as seen once the tab on screen shows tells and its newest line is in view.</summary>
    private void UpdateTellSeen(TabDefinition? tab)
    {
        var (_, id) = ui.Host.Store.LastIncomingTell;
        if (id <= ui.TellSeenId || tab == null || ui.Search.IsOpen || feed.Filter.Length > 0) return;
        if (tab.Channels.Contains(ChatChannel.TellIncoming) && feed.ContainsMessage(id) && feed.AtBottom && DrawnRecently)
            ui.TellSeenId = id;
    }

    private bool TellNoticeActive(out string from)
    {
        var (f, id) = ui.Host.Store.LastIncomingTell;
        from = f;
        return ui.Host.Settings.TellNotice && id > ui.TellSeenId && f.Length > 0;
    }

    private void NoticeTellTabCap(ChatStore store, ChatSettings s)
    {
        var n = store.TellTabsRefused;
        if (seenTellRefusals < 0) { seenTellRefusals = n; return; }
        if (n == seenTellRefusals) return;
        seenTellRefusals = n;
        ui.SetStatus("Tell tab limit reached (" + s.MaxTellTabs.ToString(CultureInfo.InvariantCulture)
                     + "): new tells show in the Tell tab. Close tell tabs (+ menu) or raise the limit in the settings.", StatusKind.Info);
    }

    // ------------------------------------------------------------------ keyboard (first-class)

    private void HandleKeys()
    {
        if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)) return;
        if (ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel)) return;

        var io = ImGui.GetIO();
        var ctrl = io.KeyCtrl;
        var shift = io.KeyShift;
        var alt = io.KeyAlt;

        if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Tab, false)) Tabs.Step(shift ? -1 : 1);
        if (ctrl && ImGui.IsKeyPressed(ImGuiKey.PageDown, false)) Tabs.Step(1);
        if (ctrl && ImGui.IsKeyPressed(ImGuiKey.PageUp, false)) Tabs.Step(-1);
        if (!ctrl && !alt && ImGui.IsKeyPressed(ImGuiKey.PageUp)) feed.ScrollPage(-1);
        if (!ctrl && !alt && ImGui.IsKeyPressed(ImGuiKey.PageDown)) feed.ScrollPage(1);
        if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Home, false)) feed.ScrollTop();
        if (ctrl && ImGui.IsKeyPressed(ImGuiKey.End, false)) feed.ScrollBottom();
        if (ctrl && ImGui.IsKeyPressed(ImGuiKey.F, false)) ui.Search.Toggle();
        if (ctrl && !alt && ImGui.IsKeyPressed(ImGuiKey.R, false)) ui.ReplyToLastTell();
        if (ctrl && !alt && ImGui.IsKeyPressed(ImGuiKey.U, false)) JumpToNew();
        if (ctrl && !alt && !shift && ImGui.IsKeyPressed(ImGuiKey.W, false)) ui.CloseCurrentTellTab();
        if (alt && !ctrl && !shift)
        {
            for (var k = 0; k < 9; k++)
                if (ImGui.IsKeyPressed(ImGuiKey.Key1 + k, false)) Tabs.SelectIndex(k);
            if (ImGui.IsKeyPressed(ImGuiKey.U, false)) Tabs.NextUnread();
            if (ImGui.IsKeyPressed(ImGuiKey.F, false)) ToggleFilter();
            if (ui.Host.Settings.ChannelHotkeys && !filterActive && !ui.Search.Typing)
            {
                if (ImGui.IsKeyPressed(ImGuiKey.S, false)) ui.Input.SetChannel(SendChannel.Say, null, true);
                else if (ImGui.IsKeyPressed(ImGuiKey.P, false)) ui.Input.SetChannel(SendChannel.Party, null, true);
                else if (ImGui.IsKeyPressed(ImGuiKey.A, false)) ui.Input.SetChannel(SendChannel.Alliance, null, true);
                else if (ImGui.IsKeyPressed(ImGuiKey.Y, false)) ui.Input.SetChannel(SendChannel.Yell, null, true);
                else if (ImGui.IsKeyPressed(ImGuiKey.H, false)) ui.Input.SetChannel(SendChannel.Shout, null, true);
                else if (ImGui.IsKeyPressed(ImGuiKey.G, false)) ui.Input.SetChannel(SendChannel.FreeCompany, null, true);
                else if (ImGui.IsKeyPressed(ImGuiKey.L, false)) ui.Input.SetChannel(ui.Input.ActiveLinkshell, null, true);
                else if (ImGui.IsKeyPressed(ImGuiKey.R, false)) ui.ReplyToLastTell();
            }
        }

        // not while another text field has the keyboard (the tell-name box): Esc there only leaves that field
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) && ui.Search.IsOpen && !ui.Input.Active && (!ImGui.GetIO().WantTextInput || ui.Search.Typing))
            ui.Search.Close();

        // Enter and '/' only when ImGui holds the keyboard; otherwise the game gets them too (its own chat opens, or the
        // bridge's redirect sends them here when the native chat is hidden), and we must not react twice.
        if (io.WantCaptureKeyboard && !io.WantTextInput && !ctrl && !alt)
        {
            // '/' typed while no text field is active: start a command (layout-independent: read the typed character)
            var slash = false;
            foreach (var c in io.InputQueueCharacters.AsSpan())
                if (c == '/') { slash = true; break; }
            if (slash) ui.Input.RequestSlash();
            else if ((ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)) && !io.NavVisible)
                ui.Input.RequestFocus();
        }
    }

    /// <summary>Ctrl+U: back to where the unread lines of this visit started.</summary>
    internal void JumpToNew()
    {
        if (ui.Search.IsOpen) ui.Search.Close();
        if (!feed.ScrollToMarker()) ui.SetStatus("No \"New\" marker in this tab.", StatusKind.Info);
    }

    internal FeedView Feed => feed;

    // ------------------------------------------------------------------ status line

    private string StatusText(out Vector4 colour)
    {
        var (text, kind) = ui.CurrentStatus();
        if (text.Length > 0)
        {
            colour = kind switch { StatusKind.Error => Theme.Error, StatusKind.Warning => Theme.Warning, _ => Theme.Muted };
            return text;
        }
        if (ui.Pad.Active && !ui.PadKeyboard.IsOpen) { colour = Theme.Accent; return PadNav.Hints; }
        if (ui.Pad.NotAvailable) { colour = Theme.Warning; return PadNav.Unavailable; }
        // No key-hint line while typing: it made the feed jump each time the input was entered or left (the input's
        // placeholder already says "Enter to send, Esc to leave"; the channel and tell boxes' tooltips name the rest).
        colour = default;
        return "";
    }

    /// <summary>Height of a row of small buttons (PrimeTheme's small buttons have a minimum height).</summary>
    internal static float SmallRowHeight() => Math.Max(ImGui.GetFrameHeight(), PrimeTheme.MinSmallHeight * Theme.Scale);

    /// <summary>
    /// The status line takes room only when it has something to say (no permanent hint line). The tell notice gets its
    /// own row, so it never hides a send error, a warning or the controller hints.
    /// </summary>
    private float StatusHeight()
    {
        var spacing = ImGui.GetStyle().ItemSpacing.Y;
        var h = TellNoticeActive(out _) ? SmallRowHeight() + spacing : 0f;
        if (StatusText(out _).Length > 0) h += ui.Fonts.SmallSize + spacing * 2;
        return h;
    }

    private void DrawStatus()
    {
        if (TellNoticeActive(out var from))
        {
            // steady notice (no blinking): who sent the last tell, one press to answer
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.Accent, "Tell from " + from);
            ImGui.SameLine();
            if (PrimeTheme.SmallButton("Reply##pc_tellreply")) ui.ReplyToLastTell();
            PrimeTheme.Tooltip("A tell to " + from + " in the input box (Ctrl+R, or /pchat reply).");
            ImGui.SameLine();
            if (PrimeTheme.SmallButton("Seen##pc_tellseen")) ui.TellSeenId = ui.Host.Store.LastIncomingTell.Id;
            PrimeTheme.Tooltip("Hide this notice");
        }
        var text = StatusText(out var colour);
        if (text.Length == 0) return;
        using (ui.Host.PushFont(FontRole.Small))
            ImGui.TextColored(colour, text);
    }
}
