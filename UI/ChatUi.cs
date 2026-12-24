// IChatUi implementation; creates and owns the windows. See docs/dev/DESIGN.md §7.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PrimeChat.Contracts;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

/// <summary>
/// The UI as seen by the bridge, and the shared per-frame state of the UI parts (fonts, colours, input state).
/// The UI reaches the game only through <see cref="IChatHost"/>. Every draw entry point is wrapped in try/catch.
/// </summary>
public sealed class ChatUi : IChatUi
{
    /// <summary>
    /// Optional error sink set by the bridge (e.g. to Svc.Log.Warning). Receives only the place, the exception type and
    /// its stack trace: never chat text, names or exception messages (they could contain chat text).
    /// </summary>
    public static Action<string>? ErrorLog { get; set; }

    private readonly WindowSystem windows;
    private readonly Dictionary<string, long> errorTimes = new();
    private readonly uint[] colourCache = new uint[256];
    private readonly int[] colourStamp = new int[256];
    private readonly Dictionary<int, string> jumpLabels = new();
    private readonly List<ExtraChatWindow> extraWindows = new();
    private readonly List<string> storePartners = new();
    private List<string> recentPartners = new();
    private long recentPartnersVersion = -1;
    private int recentPartnersTabs = -1;
    private int frame;
    // what the mention matcher was last built from (compared part by part: no string is built per frame)
    private string? mentionName;
    private bool mentionFirst;
    private bool mentionLast;
    private int mentionVersion = -1;
    private bool setupPrompted;

    /// <summary>Requests from other threads (focus / item link), drained at the start of the main window's Draw.</summary>
    internal readonly ConcurrentQueue<Action> Pending = new();

    public ChatUi(IChatHost host, WindowSystem windows)
    {
        Host = host;
        this.windows = windows;
        Theme = new ThemeEngine();
        Theme.Sync(host.Settings);
        Links = new LinkInteraction(this);
        Url = new UrlConfirm(this);
        Search = new SearchPanel(this);
        Pad = new PadNav(this);
        PadKeys = new PadKeyboardView(this);
        Input = new InputBar(this);
        Main = new ChatWindow(this);
        SettingsWin = new SettingsWindow(this);
        SetupWin = new SetupWizardWindow(this);
        windows.AddWindow(Main);
        windows.AddWindow(SettingsWin);
        windows.AddWindow(SetupWin);
        RestoreExtraWindows();
    }

    internal IChatHost Host { get; }
    internal ThemeEngine Theme { get; }
    internal ChatWindow Main { get; }
    internal SettingsWindow SettingsWin { get; }
    internal SetupWizardWindow SetupWin { get; }
    internal LinkInteraction Links { get; }
    internal UrlConfirm Url { get; }
    internal SearchPanel Search { get; }
    internal PadNav Pad { get; }
    /// <summary>The on-screen keyboard of controller mode (Core.PadKeyboard; drawn by PadKeys).</summary>
    internal PadKeyboard PadKeyboard { get; } = new();
    internal PadKeyboardView PadKeys { get; }
    internal InputBar Input { get; }
    internal RpSceneTracker RpScene { get; } = new();
    internal bool RpVeiled { get; set; }

    /// <summary>Bumped by every UI edit of the settings: feeds re-run RowBuilder and drop cached layouts.</summary>
    internal int SettingsVersion { get; private set; }

    // ---- per-frame state (set by ChatWindow.BeginFrame)
    internal FontSet Fonts;
    internal LayoutStyle Style;
    /// <summary>The colours the player picked for their own lines and tell partners (Core.OwnColours).</summary>
    internal OwnColours Own = OwnColours.None;
    private uint? ownMine;
    private int ownVersion = -1;
    internal bool NavVisible { get; private set; }
    internal bool PadMode => Pad.Active;
    internal bool PadBackPressed => Pad.BackPressed;
    /// <summary>Select on the pad, the Menu key or Shift+F10 this frame: opens the focused item's menu.</summary>
    internal bool ContextPressed { get; private set; }
    /// <summary>The main window is drawn and not idle-hidden (used to mark tabs read).</summary>
    internal bool WindowVisible => Main.DrawnRecently;
    internal TabDefinition? CurrentTab => Main.CurrentTab;

    // ------------------------------------------------------------------ IChatUi

    public bool IsOpen => Main.IsOpen && Main.DrawnRecently;
    public bool PadKeyboardOpen => PadKeyboard.IsOpen && IsOpen;
    public HudRect? InGameHudRect => Main.InGameHudRect;

    public void CollectExtraHudRects(List<HudRect> into)
    {
        into.Clear();
        for (var i = 0; i < extraWindows.Count; i++)
        {
            if (extraWindows[i].InGameHudRect is { IsValid: true } r) into.Add(r);
        }
    }

    // ---- diag.txt only (states and counts)
    internal bool DiagMainOpen => Main.IsOpen;
    internal bool DiagDrawnRecently => Main.DrawnRecently;
    /// <summary>How often the input got a '/' because the redirected game key was '/'.</summary>
    internal static int DiagSlashPrefills;
    /// <summary>How often Enter held a line that began with the '/' key but had lost its '/' (kept, not sent).</summary>
    internal static int DiagSlashHeld;
    /// <summary>When PrimeChat's input last took a '/' key (Environment.TickCount64): the bridge empties a '/' the game put
    /// in its own chat box in the same moment.</summary>
    internal static long SlashTakenAt = long.MinValue / 2;

    /// <summary>/pchat popout and the settings button: the desktop window, on the tab shown here.</summary>
    public void ToggleDesktopWindow()
    {
        var wasOpen = Host.DesktopWindowOpen;
        Host.ToggleDesktopWindow(Main.Tabs.Current?.Id);
        SetStatus(wasOpen ? "Desktop window closed." : "Desktop window opened: it sits on your desktop, outside the game.", StatusKind.Info);
    }

    public void Toggle()
    {
        // Open but collapsed (not drawn) counts as closed: bring it back instead of closing it.
        if (IsOpen) Main.RequestClose();
        else Open();
    }

    /// <summary>/pchat pad: open the window and toggle controller mode through PadNav, so the "turn on plugin gamepad input" hint shows.</summary>
    internal void TogglePadMode()
    {
        Open();
        Pad.Toggle();
    }

    public void Open()
    {
        Main.IsOpen = true;
        Main.Uncollapse();
    }

    /// <summary>
    /// Neither PrimeChat nor the game's chat log has been on screen for a few seconds (NoChatGuard): a small box in the
    /// bottom-left corner with a way back. Opening PrimeChat is the only thing it does.
    /// </summary>
    internal void DrawNoChatRescue(NoChatGuard guard)
    {
        if (!guard.Showing) return;
        var vp = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(new System.Numerics.Vector2(vp.WorkPos.X + 16, vp.WorkPos.Y + vp.WorkSize.Y - 16), ImGuiCond.Always,
            new System.Numerics.Vector2(0, 1));
        ImGui.SetNextWindowBgAlpha(0.9f);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings
                                       | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoMove; // no NoNav: a controller can reach "Open chat"
        using var window = new OverlayWindow("##PrimeChatNoChat", flags);
        if (window.Visible)
        {
            ImGui.TextUnformatted("No chat on screen.");
            if (PrimeTheme.PrimaryButton("Open chat")) Open();
            if (ImGui.IsItemHovered())
            {
                using var tooltip = ImRaii.Tooltip();
                ImGui.TextUnformatted("Opens Prime Chat. You can also type /pchat.");
                ImGui.TextUnformatted("The game's own chat may be hidden by your HUD layout.");
            }
            ImGui.SameLine();
            if (PrimeTheme.SecondaryButton("Not now")) guard.Dismiss();
        }
    }

    public void UseDalamudSettings()
    {
        Host.Settings.StyleSettingsLikeChat = false;
        Changed(false, layout: false);
        OpenSettings();
    }

    public void OpenSettings()
    {
        SettingsWin.IsOpen = true;
        SettingsWin.BringToFront();
    }

    /// <summary>/pchat setup: style & icon onboarding wizard.</summary>
    public void OpenSetupWizard()
    {
        SetupWin.IsOpen = true;
        SetupWin.BringToFront();
    }

    /// <summary>1-click toggle between Storybook (RP) mode and the player's previous style.</summary>
    public bool ToggleRpMode()
    {
        var on = ChatThemes.ToggleRpMode(Host.Settings);
        Changed(false, layout: true);
        SetStatus(on
            ? "RP mode ON (Storybook). Click RP again to return to " + ChatThemes.DisplayName(Host.Settings.LastNonRpAesthetic) + "."
            : "RP mode OFF — back to " + ChatThemes.DisplayName(Host.Settings.Aesthetic) + ".", StatusKind.Info);
        return on;
    }

    public void FocusInput(string? prefill = null)
    {
        Open();
        Main.RequestFocus = true;
        Pending.Enqueue(() => Input.RequestFocus(prefill));
    }

    public void FocusInputFromGameKey()
    {
        Open();
        Main.RequestFocus = true;
        Pending.Enqueue(() => Input.RequestFocusFromGame());
    }

    public void SwitchChannelFromGame(SendChannel channel, bool always)
    {
        Open();
        Main.RequestFocus = true;
        Pending.Enqueue(() =>
        {
            Input.SetChannelFromKey(channel, always);
            Input.RequestFocusFromGame();
        });
    }

    public void FocusInputForCommand()
    {
        Open();
        Main.RequestFocus = true;
        Pending.Enqueue(() => Input.RequestSlashFromGame());
    }

    public void ClearInputSession()
    {
        Pending.Clear();
        Input.ClearSession();
    }

    public void StartTellFromGame(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) { FocusInputFromGameKey(); return; }
        Open();
        Main.RequestFocus = true;
        Pending.Enqueue(() =>
        {
            var trimmed = target.Trim();
            SwitchTellTabIfOnOtherPartner(trimmed);
            Input.StartTell(trimmed);
            SetStatus("Tell to " + trimmed + ": type your line and press Enter.", StatusKind.Info);
        });
    }

    private readonly ReplyCycle replyCycle = new();

    /// <summary>/pchat reply, Ctrl+R, the "Reply" button: cycles through recent tell partners. Nothing is sent.</summary>
    internal void ReplyToLastTell()
    {
        Open();
        Main.RequestFocus = true;
        Pending.Enqueue(() =>
        {
            var partners = RecentTellPartners();
            var from = replyCycle.Next(partners, Environment.TickCount64);
            var (lastFrom, lastId) = Host.Store.LastIncomingTell;
            if (string.IsNullOrEmpty(from)) from = lastFrom;
            if (string.IsNullOrEmpty(from))
            {
                SetStatus("No tell received yet this session.", StatusKind.Info);
                Input.RequestFocus();
                return;
            }
            if (TellTarget.SamePerson(from, lastFrom)) TellSeenId = Math.Max(TellSeenId, lastId);
            SwitchTellTabIfOnOtherPartner(from);
            Input.StartTell(from);
        });
    }

    /// <summary>When replying/starting a tell to someone else while viewing another person's tell tab, switch tabs instead of sending on their tab.</summary>
    internal void SwitchTellTabIfOnOtherPartner(string target)
    {
        var cur = CurrentTab;
        if (cur?.TellPartner == null || TellTarget.SamePerson(cur.TellPartner, target)) return;
        TabDefinition? dest = null;
        TabDefinition? tellCapable = null;
        TabDefinition? nonTell = null;
        foreach (var t in Host.Settings.Tabs)
        {
            if (t.TellPartner != null && TellTarget.SamePerson(t.TellPartner, target)) { dest = t; break; }
            if (t.TellPartner == null)
            {
                nonTell ??= t;
                if (tellCapable == null && (t.Channels.Contains(ChatChannel.TellOutgoing) || t.Channels.Contains(ChatChannel.TellIncoming)))
                    tellCapable = t;
            }
        }
        dest ??= tellCapable ?? nonTell;
        if (dest == null && Host.Settings.Tabs.Count > 0) dest = Host.Settings.Tabs[0];
        if (dest == null || dest.Id == cur.Id) return;
        Main.Tabs.Select(dest.Id);
        Input.LoadTab(dest);
    }

    /// <summary>Id of the newest incoming tell the player has seen (the status-line notice shows newer ones).</summary>
    internal long TellSeenId { get; set; }

    public void OfferItemLink(PendingItemLink link, ItemLinkSource source)
    {
        if (link == null || !ItemLinkPolicy.Allowed(source)) return; // only an explicit "Link in chat" (DESIGN §6.4)
        Open();
        Main.RequestFocus = true;
        Pending.Enqueue(() => Input.InsertItemLink(link, source));
    }

    public bool RoomForItem => Input.RoomForItem;

    public void TakeFromGameBox(string text, PendingItemLink? item, IReadOnlyList<string> itemPlaceholders, bool focus, bool isLink = true)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (focus) { Open(); Main.RequestFocus = true; }
        var pin = Host.HasFlag(text) ? Host.CurrentPin : null;
        Pending.Enqueue(() => Input.TakeFromGameBox(text, item, itemPlaceholders, focus, isLink, pin));
    }

    public void Dispose()
    {
        foreach (var w in extraWindows)
        {
            try { windows.RemoveWindow(w); } catch (Exception) { /* nothing to recover */ }
        }
        extraWindows.Clear();
        try { Search.Dispose(); } catch (Exception) { /* nothing to recover */ }
    }

    internal void OpenExtraWindow(string tabId)
    {
        if (string.IsNullOrWhiteSpace(tabId)) return;
        foreach (var w in extraWindows)
        {
            if (w.Config.TabId == tabId) { w.IsOpen = true; return; }
        }
        if (extraWindows.Count >= 4)
        {
            SetStatus("Up to 4 extra chat windows can be open at once.", StatusKind.Warning);
            return;
        }
        var cfg = new ExtraWindowConfig
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 8),
            TabId = tabId,
        };
        Host.Settings.ExtraWindows.Add(cfg);
        var win = new ExtraChatWindow(this, cfg);
        extraWindows.Add(win);
        windows.AddWindow(win);
        Changed(false, layout: false);
    }

    internal void CloseExtraWindow(string id)
    {
        var idx = extraWindows.FindIndex(w => w.Config.Id == id);
        if (idx < 0) return;
        var win = extraWindows[idx];
        extraWindows.RemoveAt(idx);
        try { windows.RemoveWindow(win); } catch (Exception) { /* nothing to recover */ }
        if (Host.Settings.ExtraWindows.RemoveAll(w => w.Id == id) > 0)
            Changed(false, layout: false);
    }

    private void RestoreExtraWindows()
    {
        var list = Host.Settings.ExtraWindows;
        if (list == null || list.Count == 0) return;
        var seenTabs = new HashSet<string>(StringComparer.Ordinal);
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var cfg = list[i];
            if (cfg == null || string.IsNullOrWhiteSpace(cfg.TabId) || IndexOfTab(Host.Settings.Tabs, cfg.TabId) < 0 || !seenTabs.Add(cfg.TabId))
            {
                list.RemoveAt(i);
                continue;
            }
            if (string.IsNullOrWhiteSpace(cfg.Id)) cfg.Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        }
        var count = 0;
        foreach (var cfg in list)
        {
            if (count++ >= 4) break;
            var win = new ExtraChatWindow(this, cfg);
            extraWindows.Add(win);
            windows.AddWindow(win);
        }
    }

    // ------------------------------------------------------------------ shared helpers for the UI parts

    /// <summary>The per-frame setup every chat window draws with (theme, icon textures, line style). Runs once per ImGui
    /// frame, from whichever window draws first: the main window, or a detached tab window while the main one is closed
    /// or collapsed.</summary>
    internal void BeginFrame()
    {
        var imFrame = ImGui.GetFrameCount();
        if (imFrame == begunFrame) return;
        begunFrame = imFrame;
        frame++;
        var io = ImGui.GetIO();
        NavVisible = io.NavVisible;
        // Typed characters reach ImGui's queue even when the game has the keyboard; remember when a '/' was typed so a
        // redirected "open chat" keypress can tell '/' (start a command) from Enter.
        foreach (var ch in io.InputQueueCharacters.AsSpan())
            if (ch == '/') { slashTypedAt = Environment.TickCount64; break; }
        ContextPressed = ImGui.IsKeyPressed(ImGuiKey.Menu, false) || (io.KeyShift && ImGui.IsKeyPressed(ImGuiKey.F10, false));

        var s = Host.Settings;
        Theme.Sync(s);
        ChatIcons.SyncAtlases(Host);
        if (!setupPrompted && !s.SetupCompleted && Host.IsLoggedIn)
        {
            setupPrompted = true;
            SetupWin.IsOpen = true;
            SetupWin.BringToFront();
        }
        var name = Host.LocalPlayerName ?? "";
        // Rebuilt only when the name or the mention settings change (SettingsVersion covers keyword edits).
        if (!string.Equals(name, mentionName, StringComparison.Ordinal) || s.HighlightMyName != mentionFirst
            || s.HighlightLastName != mentionLast || SettingsVersion != mentionVersion)
        {
            mentionName = name;
            mentionFirst = s.HighlightMyName;
            mentionLast = s.HighlightLastName;
            mentionVersion = SettingsVersion;
            var mm = MentionMatcher.For(name, s.HighlightMyName, s.HighlightLastName, s.HighlightKeywords);
            Style.Mentions = mm.IsEmpty ? null : mm;
            Style.MentionKey = mm.Key;
        }
        Style.Timestamps = s.ShowTimestamps;
        Style.Clock = s.TimestampClock;
        Style.H24 = s.Use24HourClock;
        Style.Seconds = s.ShowSeconds;
        Style.NameMode = s.NameDisplay;
        Style.GameLogNameType = Host.GameLogNameType;
        Style.BoldSenders = s.BoldSenders;
        Style.TextMarks = s.TextMarks;
        Style.PartyTags = s.PartyTags;
        Style.Jobs = Host.Jobs;
        Style.AllianceTags = s.AllianceTags;
        Style.InlineGameIcons = s.InlineGameIcons;
        Style.FontIconsReady = Host.FontIconsReady;
        Style.FontIconAspect = fontIconAspectFn ??= Host.FontIconAspect;
        Style.Aesthetic = s.Aesthetic;
        Style.IconPack = Theme.ResolvedIcons;
        Style.ShowInlineIcons = s.ShowInlineIcons;
        Style.ShowPlayerBadges = s.ShowPlayerBadges;
        Style.IsLightSurface = Theme.Palette.IsLight;
        Style.RpHighlightQuotes = s.RpHighlightQuotes;
        Style.RpDimOoc = s.RpDimOoc;
        Style.RpHideTimestamps = s.RpHideTimestamps;
        Style.RpHideNonRpIcons = s.RpHideNonRpIcons;
        Style.RpColorSpeakerNames = s.RpColorSpeakerNames;
        Style.RpStyle = s.RpStyle;
        if (s.MyColour != ownMine || SettingsVersion != ownVersion)
        {
            // your own colours (this PC only): rebuilt when one changes, live while a picker is dragged
            ownMine = s.MyColour;
            ownVersion = SettingsVersion;
            Own = s.OwnColoursSnapshot();
        }
        if (PrimeTheme.Fonts != null && PrimeTheme.Fonts.Enabled != s.GameFontForUi) PrimeTheme.Fonts.Enabled = s.GameFontForUi;
    }

    private int begunFrame = -1;
    /// <summary>The ImGui frame the fonts in <see cref="Fonts"/> were read in (font pointers are not kept across frames).</summary>
    internal int FontsFrame = -1;
    private long slashTypedAt = long.MinValue / 2;
    private Func<uint, float>? fontIconAspectFn;

    /// <summary>A '/' character was typed within the last 400 ms (seen in ImGui's input queue).</summary>
    internal bool SlashTypedRecently() => Environment.TickCount64 - slashTypedAt < 400;

    /// <summary>Called after Pad.Update so Select counts for this frame.</summary>
    internal void RefreshContextKey()
    {
        ContextPressed |= Pad.ContextPressed;
    }

    /// <summary>Channel colour as ImGui ABGR, cached per frame and adapted for light surfaces.</summary>
    internal uint ChannelU32(ChatChannel c)
    {
        var i = (ushort)c;
        var light = Theme.Palette.IsLight;
        if (i >= colourCache.Length) return UI.Theme.Pack(ChatThemes.AdaptChannelColor(Host.ChannelColour(c), light));
        var stampKey = frame * 2 + (light ? 1 : 0);
        if (colourStamp[i] != stampKey)
        {
            colourStamp[i] = stampKey;
            colourCache[i] = UI.Theme.Pack(ChatThemes.AdaptChannelColor(Host.ChannelColour(c), light));
        }
        return colourCache[i];
    }

    /// <summary>Settings were edited by the UI. layout=false for changes that do not affect the feed (e.g. last channel).</summary>
    internal void Changed(bool tabsChanged, bool layout = true)
    {
        if (layout || tabsChanged) SettingsVersion++;
        try { Host.SettingsChanged(tabsChanged); }
        catch (Exception ex) { ReportError(ex, "settings changed"); }
    }

    private readonly StatusLine status = new();

    public void ReportNotSent(string message) => SetStatus(message, StatusKind.Warning);
    public void ReportInfo(string message) => SetStatus(message, StatusKind.Info);

    internal void SetStatus(string text, StatusKind kind) => status.Set(text, kind);

    /// <summary>The current status line text (empty when expired). A note's time starts at its first draw (StatusLine),
    /// so one set while the window was hidden (the put-away note at the title screen or at logout) is still seen.</summary>
    internal (string Text, StatusKind Kind) CurrentStatus() => status.Current(Environment.TickCount64);

    internal void ReportError(Exception ex, string where)
    {
        var now = Environment.TickCount64;
        if (errorTimes.TryGetValue(where, out var last) && now - last < 10_000) return;
        if (errorTimes.Count > 64) errorTimes.Clear();
        errorTimes[where] = now;
        SetStatus("Something went wrong (" + where + "). Prime Chat keeps running.", StatusKind.Error);
        try { ErrorLog?.Invoke("PrimeChat UI: " + where + ": " + ex.GetType().FullName + Environment.NewLine + ex.StackTrace); }
        catch (Exception) { /* never throw from error reporting */ }
    }

    internal string JumpLabel(int n)
    {
        if (!jumpLabels.TryGetValue(n, out var s))
        {
            if (jumpLabels.Count > 100) jumpLabels.Clear();
            s = "Newest (" + (n >= 999 ? "999+" : n.ToString(CultureInfo.InvariantCulture)) + ")";
            jumpLabels[n] = s;
        }
        return s;
    }

    internal static int IndexOfTab(List<TabDefinition> tabs, string? id)
    {
        if (id == null) return -1;
        for (var i = 0; i < tabs.Count; i++) if (tabs[i].Id == id) return i;
        return -1;
    }

    internal void OpenSettingsAtTab(string tabId) => SettingsWin.OpenAtTab(tabId);

    internal void RemoveTab(string tabId) => Main.Tabs.RemoveTab(tabId);

    /// <summary>Closes (hides) a per-person tell tab: the tab's ×, its menu, the settings, Ctrl+W, R2 on the pad. The tab
    /// is kept whole (TellTabs.Hide) and comes back as it was at the next tell with that person; its lines stay in the
    /// store and the history. The row never ends up empty. A line typed in the input box keeps its channel and person
    /// (ChatWindow, InputAim). The desktop window's ×, menu and Ctrl+W come here through ChatHost (IChatUi).</summary>
    public void CloseTellTab(string tabId)
    {
        var s = Host.Settings;
        var idx = IndexOfTab(s.Tabs, tabId);
        var tab = TellTabs.Hide(s.Tabs, s.HiddenTellTabs, tabId);
        if (tab == null) return;
        Main.Tabs.Removed(tabId, idx);
        Changed(true);
        SetStatus(TellTabs.ClosedNote(tab.TellPartner!), StatusKind.Info);
    }

    /// <summary>Ctrl+W / R2: closes the tab on screen when it is a tell tab and the input box is empty (a typed line
    /// never moves to another person or channel).</summary>
    internal void CloseCurrentTellTab(bool pad = false)
    {
        if (!TellTabs.KeyMayClose(Input.Draft)) { SetStatus(TellTabs.KeyNeedsEmptyInputNote(pad), StatusKind.Info); return; }
        var tab = CurrentTab;
        if (TellTabs.IsPerPerson(tab)) CloseTellTab(tab!.Id);
        else SetStatus(TellTabs.NotATellTabNote(pad), StatusKind.Info);
    }

    /// <summary>Pin or unpin a tell tab: a pinned one stays open after you log out (the tab menu here, and the desktop
    /// window's menu through ChatHost).</summary>
    public void SetPinned(string tabId, bool pinned)
    {
        var tab = Host.Settings.Tabs.Find(t => t.Id == tabId);
        if (!TellTabs.IsPerPerson(tab) || tab!.Pinned == pinned) return;
        tab.Pinned = pinned;
        Changed(true);
        SetStatus(TellTabs.PinnedNote(pinned), StatusKind.Info);
    }

    /// <summary>Select the tell tab for partner ("Name" or "Name@World"): a shown one, else a hidden one shown again as it
    /// was, else a new one. A tab opened by hand follows the same rules as any tell tab.</summary>
    internal void OpenTellTab(string partner)
    {
        if (string.IsNullOrWhiteSpace(partner)) return;
        var s = Host.Settings;
        var tabs = s.Tabs;
        foreach (var t in tabs)
        {
            if (t.TellPartner == null) continue;
            if (TellTarget.SamePerson(t.TellPartner, partner))
            {
                Main.Tabs.Select(t.Id);
                return;
            }
        }
        var tab = TellTabs.Show(tabs, s.HiddenTellTabs, null, partner);
        if (tab == null)
        {
            tab = TabPresets.TellTab(partner);
            tabs.Add(tab);
        }
        Changed(true);
        Main.Tabs.Select(tab.Id);
    }

    /// <summary>Adds a Sender include/exclude rule to the current tab (from a player's menu).</summary>
    internal void AddQuickFilter(string playerName, RuleMode mode)
    {
        var tab = CurrentTab;
        if (tab == null || string.IsNullOrWhiteSpace(playerName)) return;
        // Whole-name match ("Ann Lee" or "Ann Lee@World"), never a substring: hiding "Ann Lee" must not hide "Joann Leeroy".
        var nameOnly = NameOnly(playerName.Trim());
        tab.Rules.Add(new FilterRule
        {
            Enabled = true, Field = RuleField.Sender, Mode = mode, IsRegex = true,
            Pattern = QuickFilterPattern(nameOnly),
        });
        Changed(true);
        SetStatus((mode == RuleMode.Include ? "Showing only that player" : "Hiding that player") + " in \"" + tab.Name
                  + "\". Undo: right-click the tab > Clear filter rules.", StatusKind.Info);
    }

    /// <summary>
    /// Tell partners for the target picker: tell tabs first, then the store's recent partners (tracked as tells arrive,
    /// so nothing is copied while the popup is open). Rebuilt only when either changes.
    /// </summary>
    internal List<string> RecentTellPartners()
    {
        var tabs = Host.Settings.Tabs;
        var v = Host.Store.TellPartnersVersion;
        var tabKey = tabs.Count * 31 + SettingsVersion;
        if (v == recentPartnersVersion && tabKey == recentPartnersTabs) return recentPartners;
        recentPartnersVersion = v;
        recentPartnersTabs = tabKey;
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tabs)
            if (t.TellPartner != null && seen.Add(t.TellPartner)) list.Add(t.TellPartner);
        Host.Store.CopyRecentTellPartners(storePartners);
        foreach (var p in storePartners)
        {
            if (list.Count >= 20) break;
            if (seen.Add(p)) list.Add(p);
        }
        recentPartners = list;
        return list;
    }

    /// <summary>"Close all tell tabs": hides every unpinned tell tab through the same rule as the end of a session
    /// (TellTabs.EndSession); pinned tabs stay; each hidden one comes back as it was at the next tell with that person.</summary>
    internal void CloseAllTellTabs()
    {
        var s = Host.Settings;
        var n = TellTabs.EndSession(s.Tabs, s.HiddenTellTabs);
        var pinned = TellTabs.CountShown(s.Tabs);
        if (n > 0) Changed(true);
        SetStatus(TellTabs.ClosedAllNote(n, pinned), StatusKind.Info);
    }

    internal void ClearTab(string? tabId)
    {
        if (Host.Store.ClearTab(tabId))
            SetStatus("Cleared this tab (saved history is kept).", StatusKind.Info);
    }

    internal void MarkAllRead()
    {
        Host.Store.MarkAllRead();
        TellSeenId = Math.Max(TellSeenId, Host.Store.LastIncomingTell.Id);
    }

    /// <summary>Selects the Roleplay tab if one exists, or creates and selects a fresh TabPresets.Roleplay tab.</summary>
    internal void AddRoleplayTab()
    {
        var tabs = Host.Settings.Tabs;
        foreach (var t in tabs)
        {
            if (t.PresetKey == TabPresets.Roleplay)
            {
                Main.Tabs.Select(t.Id);
                Open();
                SetStatus("Switched to \"" + t.Name + "\".", StatusKind.Info);
                return;
            }
        }
        var rp = TabPresets.Create(TabPresets.Roleplay);
        tabs.Add(rp);
        Changed(true);
        Main.Tabs.Select(rp.Id);
        Open();
        SetStatus("Added \"Roleplay\" tab (defaults to /em prose, clean tags hidden).", StatusKind.Info);
    }

    /// <summary>Anchored, escaped regex for a quick player filter (matches the name with or without "@World").</summary>
    internal static string QuickFilterPattern(string name) => SenderRules.ExactNamePattern(name);

    private static string NameOnly(string partner)
    {
        var at = partner.IndexOf('@');
        return at >= 0 ? partner.Substring(0, at) : partner;
    }
}
