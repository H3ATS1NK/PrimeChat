// 2026-12-06: the desktop window. An ordinary Windows window inside the plugin, on its own
// thread, so chat can sit anywhere on the desktop with one monitor (Dalamud's ImGui pop-out needs a second monitor).
// No exe, no pipe: it reads the thread-safe ChatStore directly; sends go through DesktopSendQueue to the framework
// thread (ChatHost.Update -> Tick), with the companion's checks. It sends only what the player typed and confirmed with
// Enter. WinForms built in code (no XAML, no Application object): it starts and stops cleanly with the plugin.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using PrimeChat.Core;

namespace PrimeChat.Game;

internal sealed class DesktopWindowHost : IDisposable
{
    private readonly ChatStore store;
    private Thread? thread;
    private volatile DesktopForm? form;
    private volatile bool closeRequested;
    private volatile bool disposed;

    public DesktopWindowHost(ChatStore store) => this.store = store;

    public DesktopSendQueue Sends { get; } = new();
    /// <summary>Close and pin for tell tabs, asked for in the window, done by ChatUi on the framework thread (Tick).</summary>
    public DesktopTabActions TabActions { get; } = new();
    public bool IsOpen => thread is { IsAlive: true };
    public int Opens { get; private set; }
    public int SendsOk;
    public int SendsRefused;
    public volatile string LastError = "";
    /// <summary>Kept across opens and persisted in ChatSettings.DesktopOnTop.</summary>
    public volatile bool OnTop;
    /// <summary>Your home world, copied on the framework thread for the window's byte counter (a tell gets "@World").</summary>
    public volatile string LocalWorld = "";
    internal long DeliveryRevision;
    public volatile int SavedX;
    public volatile int SavedY;
    public volatile int SavedW;
    public volatile int SavedH;
    internal volatile DesktopSnapshot? Snapshot;
    /// <summary>The chat channel keys for the window's thread: the player's binds as last read from the game, and the two settings.</summary>
    internal volatile IReadOnlyList<GameChatKey> ChatKeys = Array.Empty<GameChatKey>();
    internal volatile bool ChannelHotkeys = true;
    internal volatile bool ChannelKeysOneMessage = true;

    private readonly object geoLock = new();
    private bool settingsInitialized;
    private bool geoDirty;
    private int dirtyX, dirtyY, dirtyW, dirtyH;
    private bool dirtyOnTop;
    private long lastSnapshotAt;
    private int lastSnapshotRevision = -1;
    private int hostRevision = -1;
    private static readonly ChatChannel[] AllChannels = (ChatChannel[])Enum.GetValues(typeof(ChatChannel));
    private readonly Dictionary<ChatChannel, uint> scratchColours = new();

    private readonly object syncLock = new();

    /// <summary>Called on the framework thread each tick, and on the draw thread when the settings button opens the window.</summary>
    internal void SyncFromHost(ChatHost host)
    {
        lock (syncLock) SyncFromHostLocked(host);
    }

    private void SyncFromHostLocked(ChatHost host)
    {
        var s = host.Settings;
        ChatKeys = host.GameChatKeys;
        ChannelHotkeys = s.ChannelHotkeys;
        ChannelKeysOneMessage = s.ChannelKeysOneMessage;
        if (!settingsInitialized)
        {
            settingsInitialized = true;
            OnTop = s.DesktopOnTop;
            SavedX = (int)Math.Round(s.DesktopX);
            SavedY = (int)Math.Round(s.DesktopY);
            SavedW = (int)Math.Round(s.DesktopW);
            SavedH = (int)Math.Round(s.DesktopH);
        }

        var now = Environment.TickCount64;
        var rev = host.SettingsRevision;
        if (Snapshot != null && rev == lastSnapshotRevision && now - lastSnapshotAt < 1000) return;

        scratchColours.Clear();
        var colourChanged = Snapshot == null;
        foreach (var ch in AllChannels)
        {
            var rgba = PackRgba(host.ChannelColour(ch));
            scratchColours[ch] = rgba;
            if (!colourChanged && (!Snapshot!.ChannelColours.TryGetValue(ch, out var prev) || prev != rgba))
                colourChanged = true;
        }
        lastSnapshotAt = now;
        lastSnapshotRevision = rev;
        if (!colourChanged && rev == hostRevision && Snapshot != null && ReferenceEquals(Snapshot.Jobs, host.Jobs)) return; // the job table arrives once, after start

        hostRevision = rev;
        var nextRev = (Snapshot?.Revision ?? 0) + 1;
        var spamCopy = s.Spam != null ? new Dictionary<SpamCategory, SpamMode>(s.Spam) : new Dictionary<SpamCategory, SpamMode>();
        var kwCopy = s.LootKeywords != null ? s.LootKeywords.ToArray() : Array.Empty<string>();
        var colCopy = new Dictionary<ChatChannel, uint>(scratchColours);
        Snapshot = new DesktopSnapshot(
            nextRev,
            s.ShowTimestamps,
            s.Use24HourClock,
            s.ShowSeconds,
            s.GroupConsecutive,
            TimeSpan.FromSeconds(Math.Clamp(s.GroupWindowSeconds, 0, 3600)),
            spamCopy,
            kwCopy,
            Math.Clamp(s.FoldMinRun, 2, 100),
            s.DayDividers,
            colCopy,
            s.TextMarks,
            s.Aesthetic == ChatAesthetic.Storybook,
            s.OwnColoursSnapshot(),
            s.PartyTags,
            host.Jobs,
            s.ChannelCommandSwitches,
            s.AllianceTags);
    }

    internal void ReportGeometry(Rectangle bounds, bool onTopState)
    {
        OnTop = onTopState;
        SavedX = bounds.X;
        SavedY = bounds.Y;
        SavedW = bounds.Width;
        SavedH = bounds.Height;
        lock (geoLock)
        {
            dirtyX = bounds.X;
            dirtyY = bounds.Y;
            dirtyW = bounds.Width;
            dirtyH = bounds.Height;
            dirtyOnTop = onTopState;
            geoDirty = true;
        }
    }

    private static uint PackRgba(System.Numerics.Vector4 c) =>
        ((uint)Math.Clamp((int)MathF.Round(c.X * 255f), 0, 255) << 24)
        | ((uint)Math.Clamp((int)MathF.Round(c.Y * 255f), 0, 255) << 16)
        | ((uint)Math.Clamp((int)MathF.Round(c.Z * 255f), 0, 255) << 8)
        | (uint)Math.Clamp((int)MathF.Round(c.W * 255f), 0, 255);

    /// <summary>Framework thread: open (on <paramref name="tabId"/>) or close.</summary>
    public void Toggle(string? tabId)
    {
        if (IsOpen) Close();
        else Open(tabId);
    }

    public void Open(string? tabId)
    {
        if (disposed || IsOpen) return;
        closeRequested = false;
        Sends.Clear();
        var t = new Thread(() => Run(tabId)) { IsBackground = true, Name = "Prime Chat desktop window" };
        t.SetApartmentState(ApartmentState.STA);
        thread = t;
        Opens++;
        t.Start();
    }

    private void Run(string? tabId)
    {
        Application.ThreadException += OnThreadException; // this thread only: no WinForms error dialog in the game
        try
        {
            if (closeRequested || disposed) return;
            using var f = new DesktopForm(this, store, tabId);
            form = f;
            if (closeRequested || disposed) return;
            Application.Run(f);
        }
        catch (Exception ex)
        {
            LastError = "run: " + ex.GetType().Name;
            BridgeLog.Warn(ex, "desktop window");
        }
        finally
        {
            form = null;
            Sends.Clear(); // a line still waiting is dropped, never sent later
            Application.ThreadException -= OnThreadException;
        }
    }

    private void OnThreadException(object? sender, ThreadExceptionEventArgs e)
    {
        LastError = "event: " + e.Exception.GetType().Name;
        BridgeLog.Warn(e.Exception, "desktop window event");
    }

    /// <summary>Any thread: ask the window to close (it checks the flag on its own timer as well).</summary>
    public void Close()
    {
        closeRequested = true;
        var f = form;
        if (f == null) return;
        try { if (f.IsHandleCreated && !f.IsDisposed) f.BeginInvoke(new Action(f.Close)); }
        catch (Exception) { /* closing or gone: its timer sees closeRequested */ }
    }

    internal bool CloseRequested => closeRequested || disposed;

    /// <summary>Framework thread, every update: send the waiting line, if any.</summary>
    public void Tick(ChatHost host)
    {
        LocalWorld = host.LocalWorldName ?? "";
        Interlocked.Exchange(ref DeliveryRevision, host.DeliveryRevision);
        bool hasGeo;
        int gx = 0, gy = 0, gw = 0, gh = 0;
        bool got = false;
        lock (geoLock)
        {
            hasGeo = geoDirty;
            if (hasGeo)
            {
                gx = dirtyX; gy = dirtyY; gw = dirtyW; gh = dirtyH; got = dirtyOnTop;
                geoDirty = false;
            }
        }
        if (hasGeo)
        {
            var s = host.Settings;
            if (Math.Abs(s.DesktopX - gx) > 0.5f || Math.Abs(s.DesktopY - gy) > 0.5f
                || Math.Abs(s.DesktopW - gw) > 0.5f || Math.Abs(s.DesktopH - gh) > 0.5f
                || s.DesktopOnTop != got)
            {
                s.DesktopX = gx;
                s.DesktopY = gy;
                s.DesktopW = gw;
                s.DesktopH = gh;
                s.DesktopOnTop = got;
                host.SaveDesktopState();
            }
        }
        SyncFromHost(host);
        // the window's close and pin for tell tabs: the chat window's own path, so both windows do the same thing
        if (host.Ui is { } ui)
            TabActions.Drain(a =>
            {
                if (a.Kind == DesktopTabActionKind.Close) ui.CloseTellTab(a.TabId);
                else ui.SetPinned(a.TabId, a.Kind == DesktopTabActionKind.Pin);
            }, (a, ex) => BridgeLog.Warn(ex, "desktop window: tell tab " + a.Kind)); // the first error only
        Sends.Drain(req =>
        {
            if (req.Revision == 0 || req.Revision != host.DeliveryRevision ||
                (req.Reply.HasValue && req.Reply.Value != store.LastIncomingTell.Id))
            {
                SendsRefused++;
                return (false, DeliveryContext.Changed);
            }
            var msg = new CompanionClientMessage(CompanionClientKind.Send, Channel: req.Channel, Target: req.Target, Text: req.Text);
            var v = CompanionInput.Prepare(msg, host.IsLoggedIn, req.QueuedAtMs, Environment.TickCount64, host.KnownWorld, host.LocalWorldName);
            if (!v.Ok || v.Line == null) { SendsRefused++; return (false, v.Message); }
            var id = req.Id;
            // the same call the input bar makes; "Sent." only once the game took the line (a logout drop says so)
            var r = host.Send(v.Line, (sent, why) =>
            {
                if (sent) SendsOk++; else SendsRefused++;
                Sends.Complete(id, sent, sent ? "" : why);
            });
            if (r.Ok) return null; // in flight: Complete follows on a later framework tick
            SendsRefused++;
            return (false, r.Message);
        });
    }

    /// <summary>Plugin unload (also hot reload): close the window and wait for its thread, so nothing is left behind.</summary>
    public void Dispose()
    {
        disposed = true;
        Close();
        var t = thread;
        if (t != null && t != Thread.CurrentThread && t.IsAlive && !t.Join(3000))
            BridgeLog.Info("desktop window: thread still running 3 s after close");
        Sends.Clear();
        TabActions.Clear();
    }
}

internal sealed record DesktopSnapshot(
    int Revision,
    bool ShowTimestamps,
    bool Use24HourClock,
    bool ShowSeconds,
    bool GroupConsecutive,
    TimeSpan GroupWindow,
    IReadOnlyDictionary<SpamCategory, SpamMode> Spam,
    IReadOnlyList<string> LootKeywords,
    int FoldMinRun,
    bool DayDividers,
    IReadOnlyDictionary<ChatChannel, uint> ChannelColours,
    bool TextMarks,
    bool RpMode,
    OwnColours Own,
    PartyTagMode PartyTags,
    JobTable Jobs,
    bool ChannelCommandSwitches = true,
    bool AllianceTags = true)
{
    public DisplayOptions ToDisplayOptions(bool applySpam) => new()
    {
        GroupConsecutive = GroupConsecutive,
        GroupWindow = GroupWindow,
        Spam = Spam,
        ApplySpam = applySpam,
        LootKeywords = LootKeywords,
        FoldMinRun = FoldMinRun,
        DayDividers = DayDividers,
        TimeZone = TimeZoneInfo.Local,
    };

    public DesktopFeedStyle ToFeedStyle(float fontPt, bool showTags, Func<string, int>? measureTwips = null) => new()
    {
        FontPt = fontPt,
        ShowTags = showTags,
        ShowTimestamps = ShowTimestamps,
        Use24HourClock = Use24HourClock,
        ShowSeconds = ShowSeconds,
        ColourOverrides = ChannelColours,
        TextMarks = TextMarks,
        RpMode = RpMode,
        Own = Own,
        PartyTags = PartyTags,
        Jobs = Jobs,
        AllianceTags = AllianceTags,
        MeasureTwips = measureTwips,
    };
}

/// <summary>The window: tab picker (with close and pin for tell tabs), always-on-top, the feed, channel picker (+ tell
/// name), input, status line.</summary>
internal sealed class DesktopForm : Form
{
    private const int MaxLines = 400;
    private const float FontPt = 11f;
    private static readonly Color Bg = Color.FromArgb(28, 25, 21);
    private static readonly Color Panel = Color.FromArgb(40, 36, 30);
    private static readonly Color Ink = Color.FromArgb(236, 232, 224);
    private static readonly Color Muted = Color.FromArgb(170, 160, 140);

    private readonly DesktopWindowHost host;
    private readonly ChatStore store;
    private readonly ComboBox tabBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, FlatStyle = FlatStyle.Flat };
    // a tell tab's close and pin, as in the chat window: the × beside the picker, Ctrl+W, and the right-click menu
    private readonly Button closeTab = new() { Text = "×", Width = 28, Height = 26, FlatStyle = FlatStyle.Flat, Visible = false, Margin = new Padding(4, 3, 0, 0) };
    private readonly ContextMenuStrip tabMenu = new();
    private readonly ToolStripMenuItem pinItem = new(TellTabs.PinItem);
    private readonly ToolStripMenuItem closeItem = new(TellTabs.CloseItem) { ShortcutKeyDisplayString = DesktopTabs.CloseKey };
    private readonly ToolTip tips = new();
    private readonly DesktopTabPicker picker; // the tabs listed, the one on screen, and every close and pin choice (Core)
    private readonly CheckBox onTop = new() { Text = "Always on top", AutoSize = true, Margin = new Padding(12, 6, 0, 0) };
    private readonly RichTextBox feed = new() { ReadOnly = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, DetectUrls = false, HideSelection = false };
    private readonly ComboBox channelBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, FlatStyle = FlatStyle.Flat };
    private readonly TextBox target = new() { Width = 150, MaxLength = CompanionProtocol.MaxTargetChars, PlaceholderText = "Name@World", Visible = false };
    // the game counts bytes, not letters: the box never cuts text (the byte counter warns, Enter gives the verdict)
    private readonly TextBox input = new() { Dock = DockStyle.Fill, MaxLength = 2 * CompanionProtocol.MaxTextChars, PlaceholderText = "Type, then press Enter to send" };
    private readonly Label status = new() { AutoSize = true, ForeColor = Muted, Margin = new Padding(4, 2, 4, 4) };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 150 };
    private readonly Font uiFont = new("Segoe UI", 10f);
    private readonly List<ChatMessage> lines = new();
    private readonly List<DisplayRow> displayRows = new();
    private readonly List<int> feedLineRows = new();     // row of each line end of the feed (DesktopRtf.BuildFeed)
    private int[] feedBreaks = Array.Empty<int>();       // char index of each line end in feed.Text, for the hover
    private bool feedMarks = true;
    private bool feedRpMode;
    private int tipLine = -1;
    // grouped lines start their text under the first line's text (Core.DesktopRtf.GroupIndentTwips): measured in the feed's
    // own font (the RTF's Segoe UI at FontPt), once per string; only when the feed is rebuilt, never per frame
    private readonly Font feedFont = new("Segoe UI", FontPt);
    private readonly Dictionary<string, int> twipsCache = new();
    private Func<string, int>? measureFn;
    private const TextFormatFlags MeasureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    private readonly HashSet<long> noExpandedFolds = new();
    private readonly InputHistory history = new(100);
    private bool recallingHistory;
    private long seenVersion = long.MinValue;
    private int seenSnapshotRev = -1;
    private long feedShownAt; // when the feed was last rebuilt (a rebuild redraws up to 400 lines)
    private const long FeedMinMs = 400; // busy chat: at most ~2.5 rebuilds a second; a quiet feed shows a new line at once
    private bool enterDown;
    private int waitingId;
    private string waitingText = "";
    private string waitingRecall = "";
    private SendChannel? lastFollowedChannel;
    private bool showingCount; // the status line shows the byte counter
    private bool readyForGeo;
    private long geoPendingSaveAt;
    private const string IdleText = "Sends only what you type here and confirm with Enter.";
    private static readonly Color Warn = Color.FromArgb(240, 150, 110);

    public DesktopForm(DesktopWindowHost host, ChatStore store, string? tabId)
    {
        this.host = host;
        this.store = store;
        picker = new DesktopTabPicker(tabId);
        Text = "Prime Chat";
        MinimumSize = new Size(360, 220);
        var placed = false;
        if (host.SavedW >= 200 && host.SavedH >= 150)
        {
            var screens = Screen.AllScreens;
            var mons = new List<MonitorArea>(screens.Length);
            foreach (var sc in screens)
            {
                var b = sc.Bounds;
                var wa = sc.WorkingArea;
                mons.Add(new MonitorArea(
                    new ScreenRect(new System.Numerics.Vector2(b.X, b.Y), new System.Numerics.Vector2(b.Width, b.Height)),
                    new ScreenRect(new System.Numerics.Vector2(wa.X, wa.Y), new System.Numerics.Vector2(wa.Width, wa.Height))));
            }
            var kept = PopOut.KeepOnScreen(
                new System.Numerics.Vector2(host.SavedX, host.SavedY),
                new System.Numerics.Vector2(host.SavedW, host.SavedH),
                new System.Numerics.Vector2(MinimumSize.Width, MinimumSize.Height),
                mons);
            if (kept is { } k)
            {
                StartPosition = FormStartPosition.Manual;
                Location = new Point((int)Math.Round(k.Pos.X), (int)Math.Round(k.Pos.Y));
                Size = new Size((int)Math.Round(k.Size.X), (int)Math.Round(k.Size.Y));
                placed = true;
            }
        }
        if (!placed)
        {
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(760, 480);
        }
        BackColor = Bg;
        ForeColor = Ink;
        Font = uiFont;
        AutoScaleMode = AutoScaleMode.Dpi;
        ShowInTaskbar = true;
        KeyPreview = true;
        TopMost = host.OnTop;
        onTop.Checked = host.OnTop;

        // an action line shows no name (the owner); pointing at it names the player
        feed.MouseMove += (_, e) => Guard(() => FeedHover(e.Location));
        feed.BackColor = Bg;
        feed.ForeColor = Ink;
        foreach (var c in new Control[] { tabBox, closeTab, channelBox, target, input }) { c.BackColor = Panel; c.ForeColor = Ink; }
        closeTab.FlatAppearance.BorderColor = Muted;
        tips.SetToolTip(closeTab, DesktopTabs.CloseButtonTip);
        tabMenu.Items.Add(pinItem);
        tabMenu.Items.Add(closeItem);
        tabBox.ContextMenuStrip = tabMenu;
        closeTab.ContextMenuStrip = tabMenu;
        input.BorderStyle = BorderStyle.FixedSingle;
        target.BorderStyle = BorderStyle.FixedSingle;
        foreach (var c in SendChannels.All) channelBox.Items.Add(SendChannels.Label(c));
        channelBox.SelectedIndex = 0;

        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Padding = new Padding(4) };
        top.Controls.Add(tabBox);
        top.Controls.Add(closeTab);
        top.Controls.Add(onTop);
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Padding = new Padding(4) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.Controls.Add(channelBox, 0, 0);
        bottom.Controls.Add(target, 1, 0);
        bottom.Controls.Add(input, 2, 0);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(top, 0, 0);
        grid.Controls.Add(feed, 0, 1);
        grid.Controls.Add(bottom, 0, 2);
        grid.Controls.Add(status, 0, 3);
        Controls.Add(grid);

        status.Text = IdleText;
        input.TextChanged += (_, _) => Guard(() =>
        {
            if (!recallingHistory) history.ResetCursor();
            if (picker.InputChanged(input.Text)) ApplyTabChannel(); // sent or cleared: a kept box follows the tab again
            UpdateCounter();
        });
        // every change of the channel or the name is the player's (the box, Ctrl+Up/Down, Ctrl+R, typing) or
        // ApplyTabChannel's after an aim at the tab (nothing kept then): either way a kept box is no longer kept
        target.TextChanged += (_, _) => Guard(() => { picker.ChannelPicked(); UpdateCounter(); });
        tabBox.SelectedIndexChanged += (_, _) => Guard(() =>
        {
            if (picker.Select(tabBox.SelectedIndex)) { seenVersion = long.MinValue; feedShownAt = 0; }
            ApplyTabChannel();
            UpdateTabControls();
            UpdateCounter();
        });
        tabMenu.Closed += (_, _) => picker.CloseKeyUp(); // W may come up while the menu has the keys
        tabMenu.Opening += (_, e) => Guard(() =>
        {
            if (!picker.MenuOpens(out var pinned)) { e.Cancel = true; return; } // other tabs: no menu
            pinItem.Checked = pinned;
        });
        pinItem.Click += (_, _) => Guard(() => ShowAsked(picker.TogglePin()));
        closeItem.Click += (_, _) => Guard(CloseByClick);
        closeTab.Click += (_, _) => Guard(CloseByClick);
        onTop.CheckedChanged += (_, _) => Guard(() =>
        {
            TopMost = onTop.Checked;
            var rect = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            host.ReportGeometry(rect, onTop.Checked);
        });
        channelBox.SelectedIndexChanged += (_, _) => Guard(() =>
        {
            lastFollowedChannel = null;
            if (!keyChange) once.Cancel(); // a pick by hand, a tab's channel, a channel command: it stays
            var c = SelectedChannel;
            if (c is >= SendChannel.Ls1 and <= SendChannel.Ls8) lastLs = c;
            else if (c is >= SendChannel.Cwls1 and <= SendChannel.Cwls8) lastCwls = c;
            if (!goingBack) picker.ChannelPicked(); // a key is the player's pick; the way back after the line is not
            target.Visible = c == SendChannel.Tell;
            UpdateCounter();
        });
        KeyDown += OnFormKeyDown;
        KeyUp += (_, e) => { if (e.KeyCode == Keys.W) picker.CloseKeyUp(); };
        Deactivate += (_, _) => picker.CloseKeyUp(); // W released in another window: the next press counts
        input.KeyDown += OnInputNavKeyDown;
        input.KeyDown += OnInputKeyDown;
        input.KeyUp += (_, e) => { if (e.KeyCode == Keys.Enter) enterDown = false; };
        input.LostFocus += (_, _) => enterDown = false; // Enter released elsewhere: the next press still counts
        Deactivate += (_, _) => enterDown = false;
        // enterDown first: this same Enter, still held and repeating, must not send the line once the input has the focus
        target.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; input.Focus(); enterDown = true; } };
        LocationChanged += (_, _) => ScheduleGeoSave();
        ResizeEnd += (_, _) => ScheduleGeoSave();
        FormClosing += (_, _) => Guard(() =>
        {
            geoPendingSaveAt = 0;
            var rect = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (rect.Width >= 200 && rect.Height >= 150) host.ReportGeometry(rect, onTop.Checked);
        });
        timer.Tick += (_, _) => Guard(OnTick);
        Shown += (_, _) => Guard(() => { if (host.CloseRequested) Close(); else { readyForGeo = true; input.Focus(); } });
        FormClosed += (_, _) => timer.Stop();
        timer.Start();
        Guard(OnTick);
    }

    protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Tab))
        {
            StepTab(1);
            return true;
        }
        if (keyData == (Keys.Control | Keys.Shift | Keys.Tab))
        {
            StepTab(-1);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void StepTab(int delta)
    {
        if (tabBox.Items.Count <= 1) return;
        var n = tabBox.Items.Count;
        var cur = tabBox.SelectedIndex < 0 ? 0 : tabBox.SelectedIndex;
        tabBox.SelectedIndex = (cur + delta + n) % n;
    }

    private void ScheduleGeoSave()
    {
        if (readyForGeo && WindowState == FormWindowState.Normal)
            geoPendingSaveAt = Environment.TickCount64 + 400;
    }

    // The game's chat channel keys, as in the chat window (Core/GameChatKeys.cs): the player's binds, then the default
    // letters; for one message, then back.
    private readonly TempChannel once = new();
    private bool keyChange; // the channel box is being set by a channel key or its way back, not by hand
    private bool goingBack; // ... by the way back
    private SendChannel lastLs = SendChannel.Ls1, lastCwls = SendChannel.Cwls1;

    private void SelectChannelQuietly(SendChannel c)
    {
        keyChange = true;
        try
        {
            for (var i = 0; i < SendChannels.All.Count; i++)
                if (SendChannels.All[i] == c) { channelBox.SelectedIndex = i; break; }
        }
        finally { keyChange = false; }
    }

    private bool TakeChatKey(KeyEventArgs e)
    {
        if (!host.ChannelHotkeys) return false;
        var code = (int)e.KeyCode;
        if (GameChatKeys.Match(host.ChatKeys, vk => vk == code, e.Control, e.Shift, e.Alt) is not { } key) return false;
        e.Handled = true;
        e.SuppressKeyPress = true;
        Guard(() =>
        {
            var cmd = key.Command;
            if (cmd.Kind == GameChatKeyKind.Reply) { ReplyToLastTell(); return; }
            var current = SelectedChannel;
            var to = cmd.Kind switch
            {
                GameChatKeyKind.Linkshell => ChannelShortcuts.NextLinkshell(current, lastLs, cmd.Dir, _ => true),
                GameChatKeyKind.CrossLinkshell => ChannelShortcuts.NextCrossLinkshell(current, lastCwls, cmd.Dir, _ => true),
                _ => cmd.Channel,
            };
            if (cmd.Always || !host.ChannelKeysOneMessage)
            {
                for (var i = 0; i < SendChannels.All.Count; i++)
                    if (SendChannels.All[i] == to) { channelBox.SelectedIndex = i; break; }
            }
            else
            {
                if (once.Active || to != current) once.Begin(current, target.Text);
                SelectChannelQuietly(to);
            }
            input.Focus();
        });
        return true;
    }

    /// <summary>The line of a one-message channel key went out: back to the channel (and person) from before.</summary>
    private void GoBackAfterKey()
    {
        if (once.End() is not { } back) return;
        goingBack = true;
        try { SelectChannelQuietly(back.Channel); } // the name box still holds the person of a tell
        finally { goingBack = false; }
    }

    private void OnFormKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Alt && !e.Control && !e.Shift)
        {
            var idx = e.KeyCode is >= Keys.D1 and <= Keys.D9 ? e.KeyCode - Keys.D1
                : e.KeyCode is >= Keys.NumPad1 and <= Keys.NumPad9 ? e.KeyCode - Keys.NumPad1 : -1;
            if (idx >= 0 && idx < tabBox.Items.Count)
            {
                tabBox.SelectedIndex = idx;
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
        }
        if (TakeChatKey(e)) return;
        if (e.Alt && !e.Control && !e.Shift) return;
        if (e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.R)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            Guard(ReplyToLastTell);
        }
        if (e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.W)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            Guard(() => ShowAsked(picker.CloseKeyDown(DesktopTabs.HasDraft(input.Text)))); // first press only, and never over a typed line
        }
    }

    /// <summary>The × and the menu's close item (the second click of a double-click closes nothing).</summary>
    private void CloseByClick()
    {
        ShowAsked(picker.CloseClick(Environment.TickCount64, SystemInformation.DoubleClickTime));
        input.Focus();
    }

    /// <summary>Hands a close or pin to the framework thread (ChatUi does it) and shows the picker's status line.</summary>
    private void ShowAsked(DesktopTabPlan plan)
    {
        var line = picker.Ask(plan, host.TabActions.TryQueue);
        if (line.Length > 0) SetStatus(line);
    }

    /// <summary>The × shows only on a tell tab; the picker's tooltip says what happens to it at logout and where pin and close are.</summary>
    private void UpdateTabControls()
    {
        var t = picker.Shown;
        var tell = t != null && DesktopTabs.HasTellActions(t.TellPartner);
        if (closeTab.Visible != tell) closeTab.Visible = tell;
        tips.SetToolTip(tabBox, t != null ? DesktopTabs.Tooltip(t.TellPartner, t.Pinned) : null);
    }

    private int IndexOfTab(Predicate<TabDefinition> match)
    {
        for (var i = 0; i < picker.Tabs.Count; i++) if (match(picker.Tabs[i])) return i;
        return -1;
    }

    private void ReplyToLastTell()
    {
        var (from, _) = store.LastIncomingTell;
        if (from.Length == 0)
        {
            SetStatus("No tell received yet this session.");
            input.Focus();
            return;
        }
        var cur = picker.Shown;
        if (cur != null && cur.TellPartner != null && !TellTarget.SamePerson(cur.TellPartner, from))
        {
            var destIdx = IndexOfTab(t => t.TellPartner != null && TellTarget.SamePerson(t.TellPartner, from));
            if (destIdx < 0) destIdx = IndexOfTab(t => t.TellPartner == null && (t.Channels.Contains(ChatChannel.TellOutgoing) || t.Channels.Contains(ChatChannel.TellIncoming)));
            if (destIdx < 0) destIdx = IndexOfTab(t => t.TellPartner == null);
            if (destIdx >= 0) tabBox.SelectedIndex = destIdx;
        }
        var tellIdx = -1;
        for (var i = 0; i < SendChannels.All.Count; i++)
            if (SendChannels.All[i] == SendChannel.Tell) { tellIdx = i; break; }
        if (tellIdx >= 0) channelBox.SelectedIndex = tellIdx;
        target.Text = from;
        input.Focus();
        SetStatus("Replying to " + from + ".");
    }

    /// <summary>On a tab switch (and at open): the send channel follows the tab (FC tab -> Free Company, a tell tab -> a tell
    /// to that person), so a line typed while reading a tab goes where that tab talks. A manual pick stays until the next
    /// switch. A switch the player did not pick (a close, a tab gone elsewhere) leaves a typed line's channel and person
    /// as they are (the picker decides).</summary>
    private void ApplyTabChannel()
    {
        var aim = picker.Aim(input.Text);
        if (aim == DesktopAim.Keep) lastFollowedChannel = null;
        if (picker.Shown is not { } t || aim == DesktopAim.Keep) return;
        if (aim == DesktopAim.None && (lastFollowedChannel == null || lastFollowedChannel == t.LastSendChannel ||
            SelectedChannel != lastFollowedChannel || waitingId != 0 || input.TextLength != 0 || target.Focused ||
            input.Focused || channelBox.DroppedDown || t.TellPartner != null)) return;
        var pick = DesktopChannels.ForTab(t.Channels, t.TellPartner, t.LastSendChannel);
        if (pick == null) return;
        var idx = -1;
        for (var i = 0; i < SendChannels.All.Count; i++) if (SendChannels.All[i] == pick.Value.Channel) { idx = i; break; }
        if (idx >= 0) channelBox.SelectedIndex = idx;
        if (pick.Value.Target != null) target.Text = pick.Value.Target;
        lastFollowedChannel = pick.Value.Channel == t.LastSendChannel ? pick.Value.Channel : null;
    }

    /// <summary>The length counter on the status line once a line gets long, counted the way the game counts (bytes of the
    /// whole line: accents and Japanese count more than one). The friends-list world of a tell is not known here; Enter
    /// gives the exact verdict either way.</summary>
    private FocusedCommand Route(string text) =>
        FocusedCommand.Resolve(text, SelectedChannel, target.Text, picker.CommandTab, lastLs, lastCwls);

    private void UpdateCounter()
    {
        var text = input.Text;
        var route = Route(text);
        var bytes = Encoding.UTF8.GetByteCount(text) > 300
            ? OutgoingBuilder.PreparedBytes(route.Text, route.Channel, route.Target, null, null, host.LocalWorld)
            : 0;
        if (bytes > 380)
        {
            var over = bytes > OutgoingBuilder.MaxBytes;
            status.Text = over
                ? $"Too long: {bytes} of {OutgoingBuilder.MaxBytes} allowed. Shorten it to send."
                : $"Long line: {bytes} of {OutgoingBuilder.MaxBytes} allowed.";
            status.ForeColor = over ? Warn : Muted;
            showingCount = true;
        }
        else if (route.Error != null || route.Hint != null)
        {
            status.Text = route.Error ?? "Send to " + route.Hint;
            status.ForeColor = route.Error != null ? Warn : Muted;
            showingCount = true;
        }
        else if (showingCount) SetStatus(IdleText);
    }

    private void SetStatus(string text)
    {
        showingCount = false;
        status.ForeColor = Muted;
        status.Text = text;
    }

    private SendChannel SelectedChannel =>
        channelBox.SelectedIndex >= 0 && channelBox.SelectedIndex < SendChannels.All.Count ? SendChannels.All[channelBox.SelectedIndex] : SendChannel.Say;

    private void Guard(Action a)
    {
        try { a(); }
        catch (Exception ex)
        {
            host.LastError = "ui: " + ex.GetType().Name;
            BridgeLog.Warn(ex, "desktop window");
        }
    }

    private void OnInputNavKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode is not (Keys.Up or Keys.Down)) return;
        if (e.Control && !e.Alt && !e.Shift && channelBox.Items.Count > 0)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            var dir = e.KeyCode == Keys.Up ? -1 : 1;
            var n = channelBox.Items.Count;
            channelBox.SelectedIndex = ((channelBox.SelectedIndex < 0 ? 0 : channelBox.SelectedIndex) + dir + n) % n;
            return;
        }
        if (e.Modifiers == Keys.None)
        {
            var next = e.KeyCode == Keys.Up ? history.Older(input.Text) : history.Newer();
            if (next == null) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            recallingHistory = true;
            try { input.Text = next; input.SelectionStart = input.Text.Length; }
            finally { recallingHistory = false; }
        }
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter) return;
        e.SuppressKeyPress = true; // no beep, no new line
        if (enterDown) return;     // held Enter repeats: one press, one send
        enterDown = true;
        Guard(() =>
        {
            var text = input.Text;
            if (text.Trim().Length == 0) return;
            var route = Route(text);
            if (route.Error != null) { SetStatus(route.Error); return; }
            if (TakeChannelCommand(route.Text)) return; // "/p" alone switches the channel, sends nothing
            var who = route.Channel == SendChannel.Tell ? route.Target?.Trim() : null;
            if (route.Channel == SendChannel.Tell && string.IsNullOrEmpty(who) && !text.StartsWith('/'))
            { SetStatus("Type the name to send a tell to (Name@World)."); return; }
            if (!host.Sends.TryQueue(route.Channel, who, route.Text, Environment.TickCount64, out var id, Interlocked.Read(ref host.DeliveryRevision),
                DeliveryContext.IsReply(route.Text) ? store.LastIncomingTell.Id : null))
            {
                SetStatus("Still sending the last line. Press Enter again in a moment.");
                return;
            }
            waitingId = id;
            waitingText = text;
            waitingRecall = route.Channel == SendChannel.Tell && (!text.StartsWith('/') || OutgoingBuilder.IsMeAction(text))
                ? OutgoingBuilder.Prepare(route.Text, route.Channel, who, null, null, null).PreviewText : text.TrimEnd();
            SetStatus("Sending...");
        });
    }

    /// <summary>A channel command alone ("/p", "/t First Last@World") switches this window's channel and sends nothing, as
    /// in the chat window and the game (Core/ChannelCommand.cs). False: the line goes out as typed.</summary>
    private bool TakeChannelCommand(string text)
    {
        if (!(host.Snapshot?.ChannelCommandSwitches ?? true) || !ChannelCommand.TryAlone(text, out var switchTo, out var switchTarget)) return false;
        for (var i = 0; i < SendChannels.All.Count; i++)
            if (SendChannels.All[i] == switchTo) { channelBox.SelectedIndex = i; break; }
        if (switchTarget != null) target.Text = switchTarget;
        picker.ChannelPicked(); // the player's own pick, also when the channel was already this one
        history.Add(text.Trim());
        input.Clear();
        SetStatus(IdleText);
        return true;
    }

    private void OnTick()
    {
        if (host.CloseRequested) { if (IsHandleCreated) Close(); return; } // before the handle: Shown closes it

        while (host.Sends.TryTakeResult(out var id, out var ok, out var message))
        {
            if (id != waitingId) continue;
            waitingId = 0;
            if (ok)
            {
                history.Add(waitingRecall);
                if (input.Text == waitingText) input.Clear(); // the line went out: clear it (unless you typed on)
                GoBackAfterKey();
                SetStatus("Sent.");
            }
            else SetStatus(message.Length > 0 ? message : "Not sent.");
        }

        var now = Environment.TickCount64;
        if (geoPendingSaveAt != 0 && now >= geoPendingSaveAt)
        {
            geoPendingSaveAt = 0;
            if (WindowState == FormWindowState.Normal && Bounds.Width >= 200 && Bounds.Height >= 150)
                host.ReportGeometry(Bounds, onTop.Checked);
        }
        var actionsBusy = host.TabActions.Busy; // one read for both calls
        if (picker.ShouldRead(now, actionsBusy)) RefreshTabs(now, actionsBusy);
        var snap = host.Snapshot;
        var snapChanged = snap != null && snap.Revision != seenSnapshotRev;
        var shownId = picker.ShownId;
        // only when the feed changed (or settings changed), at most every FeedMinMs, and not while minimised (it catches up on restore)
        if (shownId != null && now - feedShownAt >= FeedMinMs && WindowState != FormWindowState.Minimized
            && (store.CopyFeed(shownId, lines, ref seenVersion) || snapChanged))
        {
            seenSnapshotRev = snap?.Revision ?? -1;
            ShowFeed(snap);
            feedShownAt = Environment.TickCount64;
        }
    }

    /// <summary>The store's tabs into the picker; after a close the picker shows the left neighbour, as the chat window does.</summary>
    private void RefreshTabs(long now, bool actionsBusy)
    {
        var before = picker.ShownId;
        if (picker.Read(store.TabsSnapshot(), now, actionsBusy))
        {
            tabBox.BeginUpdate();
            try
            {
                tabBox.Items.Clear();
                foreach (var label in picker.Labels) tabBox.Items.Add(label);
            }
            finally { tabBox.EndUpdate(); }
            seenSnapshotRev = -1;
        }
        if (picker.ShownId != before) { seenVersion = long.MinValue; feedShownAt = 0; }
        var idx = picker.ShownIndex;
        if (idx >= 0 && tabBox.SelectedIndex != idx) tabBox.SelectedIndex = idx;
        ApplyTabChannel();
        UpdateTabControls();
    }

    private void ShowFeed(DesktopSnapshot? snap)
    {
        var atBottom = AtBottom();
        var keepPos = Point.Empty;
        if (!atBottom) SendMessage(feed.Handle, EmGetScrollPos, IntPtr.Zero, ref keepPos);
        SendMessage(feed.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
        try
        {
            var shown = picker.Shown;
            var applySpam = shown == null || shown.FoldSpam;
            var dispOpts = snap != null ? snap.ToDisplayOptions(applySpam) : new DisplayOptions { ApplySpam = applySpam, TimeZone = TimeZoneInfo.Local };
            RowBuilder.Build(lines, dispOpts, 0, noExpandedFolds, displayRows);

            var firstRow = Math.Max(0, displayRows.Count - MaxLines);
            var showTags = shown?.ShowChannelTag ?? true;
            var measure = measureFn ??= MeasureTwips;
            var style = snap != null ? snap.ToFeedStyle(FontPt, showTags, measure) : new DesktopFeedStyle { FontPt = FontPt, ShowTags = showTags, MeasureTwips = measure };
            feed.Rtf = DesktopRtf.BuildFeed(lines, displayRows, firstRow, style, feedLineRows);
            feedMarks = style.TextMarks;
            feedRpMode = style.RpMode;
            feedBreaks = DesktopRtf.LineBreaks(feed.Text);
            tipLine = -1;
            if (atBottom)
            {
                feed.SelectionStart = feed.TextLength;
                feed.ScrollToCaret();
            }
            else SendMessage(feed.Handle, EmSetScrollPos, IntPtr.Zero, ref keepPos);
        }
        finally
        {
            SendMessage(feed.Handle, WmSetRedraw, (IntPtr)1, IntPtr.Zero);
            feed.Invalidate();
        }
    }

    /// <summary>Width of <paramref name="s"/> in the feed's font, in twips. GDI drops trailing spaces from a measure, so they
    /// are added one space width each.</summary>
    private int MeasureTwips(string s)
    {
        if (twipsCache.TryGetValue(s, out var w)) return w;
        using var g = feed.CreateGraphics();
        var big = new Size(int.MaxValue, int.MaxValue);
        var trimmed = s.TrimEnd(' ');
        var px = trimmed.Length > 0 ? TextRenderer.MeasureText(g, trimmed, feedFont, big, MeasureFlags).Width : 0;
        var spaces = s.Length - trimmed.Length;
        if (spaces > 0)
        {
            var space = TextRenderer.MeasureText(g, "x x", feedFont, big, MeasureFlags).Width
                        - TextRenderer.MeasureText(g, "xx", feedFont, big, MeasureFlags).Width;
            px += spaces * Math.Max(0, space);
        }
        w = (int)Math.Round(px * 1440.0 / Math.Max(1f, g.DpiX));
        if (twipsCache.Count > 512) twipsCache.Clear();
        twipsCache[s] = w;
        return w;
    }

    private void FeedHover(Point at)
    {
        var line = DesktopRtf.LineAt(feedBreaks, feed.GetCharIndexFromPosition(at));
        if (line == tipLine) return;
        tipLine = line;
        tips.SetToolTip(feed, DesktopRtf.SenderTip(lines, displayRows, feedLineRows, line, feedMarks, feedRpMode));
    }

    private bool AtBottom()
    {
        var si = new ScrollInfo { Size = (uint)Marshal.SizeOf<ScrollInfo>(), Mask = SifAll };
        if (!GetScrollInfo(feed.Handle, SbVert, ref si)) return true;
        return si.Max <= 0 || si.Pos + (int)si.Page >= si.Max - 4;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); uiFont.Dispose(); feedFont.Dispose(); tips.Dispose(); tabMenu.Dispose(); }
        base.Dispose(disposing);
    }

    private const int WmSetRedraw = 0x000B, EmGetScrollPos = 0x04DD, EmSetScrollPos = 0x04DE, SbVert = 1;
    private const uint SifAll = 0x17;

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollInfo { public uint Size, Mask; public int Min, Max; public uint Page; public int Pos, TrackPos; }

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Point lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetScrollInfo(IntPtr hWnd, int bar, ref ScrollInfo info);
}
