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
    public bool IsOpen => thread is { IsAlive: true };
    public int Opens { get; private set; }
    public int SendsOk;
    public int SendsRefused;
    public volatile string LastError = "";
    /// <summary>Kept across opens (this load only).</summary>
    public volatile bool OnTop;
    /// <summary>Your home world, copied on the framework thread for the window's byte counter (a tell gets "@World").</summary>
    public volatile string LocalWorld = "";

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
            LastError = ex.GetType().Name + ": " + ex.Message;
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
        LastError = e.Exception.GetType().Name + ": " + e.Exception.Message;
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
        Sends.Drain(req =>
        {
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
    }
}

/// <summary>The window: tab picker, always-on-top, the feed, channel picker (+ tell name), input, status line.</summary>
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
    private readonly List<(string Id, string Name, HashSet<ChatChannel> Channels, string? Partner)> tabs = new();
    private string? channelSetFor; // the tab the send channel was last set from (a manual pick stays until the next tab switch)
    private string? tabId;
    private long seenVersion = long.MinValue;
    private long tabsCheckedAt;
    private long feedShownAt; // when the feed was last rebuilt (a rebuild redraws up to 400 lines)
    private const long FeedMinMs = 400; // busy chat: at most ~2.5 rebuilds a second; a quiet feed shows a new line at once
    private bool enterDown;
    private int waitingId;
    private string waitingText = "";
    private bool showingCount; // the status line shows the byte counter
    private const string IdleText = "Sends only what you type here and confirm with Enter.";
    private static readonly Color Warn = Color.FromArgb(240, 150, 110);

    public DesktopForm(DesktopWindowHost host, ChatStore store, string? tabId)
    {
        this.host = host;
        this.store = store;
        this.tabId = tabId;
        Text = "Prime Chat";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(760, 480);
        MinimumSize = new Size(360, 220);
        BackColor = Bg;
        ForeColor = Ink;
        Font = uiFont;
        AutoScaleMode = AutoScaleMode.Dpi;
        ShowInTaskbar = true;
        TopMost = host.OnTop;
        onTop.Checked = host.OnTop;

        feed.BackColor = Bg;
        feed.ForeColor = Ink;
        foreach (var c in new Control[] { tabBox, channelBox, target, input }) { c.BackColor = Panel; c.ForeColor = Ink; }
        input.BorderStyle = BorderStyle.FixedSingle;
        target.BorderStyle = BorderStyle.FixedSingle;
        foreach (var c in SendChannels.All) channelBox.Items.Add(SendChannels.Label(c));
        channelBox.SelectedIndex = 0;

        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Padding = new Padding(4) };
        top.Controls.Add(tabBox);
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
        input.TextChanged += (_, _) => Guard(UpdateCounter);
        target.TextChanged += (_, _) => Guard(UpdateCounter);
        tabBox.SelectedIndexChanged += (_, _) => Guard(() =>
        {
            var i = tabBox.SelectedIndex;
            if (i >= 0 && i < tabs.Count && tabs[i].Id != this.tabId) { this.tabId = tabs[i].Id; seenVersion = long.MinValue; feedShownAt = 0; }
            ApplyTabChannel();
        });
        onTop.CheckedChanged += (_, _) => Guard(() => { TopMost = onTop.Checked; host.OnTop = onTop.Checked; });
        channelBox.SelectedIndexChanged += (_, _) => Guard(() => { target.Visible = SelectedChannel == SendChannel.Tell; UpdateCounter(); });
        input.KeyDown += OnInputKeyDown;
        input.KeyUp += (_, e) => { if (e.KeyCode == Keys.Enter) enterDown = false; };
        input.LostFocus += (_, _) => enterDown = false; // Enter released elsewhere: the next press still counts
        Deactivate += (_, _) => enterDown = false;
        target.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; input.Focus(); } };
        timer.Tick += (_, _) => Guard(OnTick);
        Shown += (_, _) => Guard(() => { if (host.CloseRequested) Close(); else input.Focus(); });
        FormClosed += (_, _) => timer.Stop();
        timer.Start();
        Guard(OnTick);
    }

    /// <summary>On a tab switch (and at open): the send channel follows the tab (FC tab -> Free Company, a tell tab -> a tell
    /// to that person), so a line typed while reading a tab goes where that tab talks. A manual pick stays until the next switch.</summary>
    private void ApplyTabChannel()
    {
        if (tabId == null || tabId == channelSetFor) return;
        var t = tabs.Find(x => x.Id == tabId);
        if (t.Id == null) return;
        channelSetFor = tabId;
        var pick = DesktopChannels.ForTab(t.Channels, t.Partner);
        if (pick == null) return;
        var idx = -1;
        for (var i = 0; i < SendChannels.All.Count; i++) if (SendChannels.All[i] == pick.Value.Channel) { idx = i; break; }
        if (idx >= 0) channelBox.SelectedIndex = idx;
        if (pick.Value.Target != null) target.Text = pick.Value.Target;
    }

    /// <summary>The length counter on the status line once a line gets long, counted the way the game counts (bytes of the
    /// whole line: accents and Japanese count more than one). The friends-list world of a tell is not known here; Enter
    /// gives the exact verdict either way.</summary>
    private void UpdateCounter()
    {
        var text = input.Text;
        var ch = SelectedChannel;
        var bytes = Encoding.UTF8.GetByteCount(text) > 300
            ? OutgoingBuilder.PreparedBytes(text, ch, ch == SendChannel.Tell ? target.Text : null, null, null, host.LocalWorld)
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
            host.LastError = ex.GetType().Name + ": " + ex.Message;
            BridgeLog.Warn(ex, "desktop window");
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
            var ch = SelectedChannel;
            var who = ch == SendChannel.Tell ? target.Text.Trim() : null;
            if (ch == SendChannel.Tell && string.IsNullOrEmpty(who)) { SetStatus("Type the name to send a tell to (Name@World)."); return; }
            if (!host.Sends.TryQueue(ch, who, text, Environment.TickCount64, out var id))
            {
                SetStatus("Still sending the last line. Press Enter again in a moment.");
                return;
            }
            waitingId = id;
            waitingText = text;
            SetStatus("Sending...");
        });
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
                if (input.Text == waitingText) input.Clear(); // the line went out: clear it (unless you typed on)
                SetStatus("Sent.");
            }
            else SetStatus(message.Length > 0 ? message : "Not sent.");
        }

        var now = Environment.TickCount64;
        if (now - tabsCheckedAt > 2000 || tabs.Count == 0)
        {
            tabsCheckedAt = now;
            RefreshTabs();
        }
        // only when the feed changed, at most every FeedMinMs, and not while minimised (it catches up on restore)
        if (tabId != null && now - feedShownAt >= FeedMinMs && WindowState != FormWindowState.Minimized
            && store.CopyFeed(tabId, lines, ref seenVersion))
        {
            ShowFeed();
            feedShownAt = Environment.TickCount64;
        }
    }

    private void RefreshTabs()
    {
        var snap = store.TabsSnapshot();
        var same = snap.Count == tabs.Count;
        for (var i = 0; same && i < snap.Count; i++) same = snap[i].Id == tabs[i].Id && snap[i].Name == tabs[i].Name;
        if (same) return;
        tabs.Clear();
        foreach (var t in snap) tabs.Add((t.Id, t.TellPartner != null ? "Tells: " + t.TellPartner : t.Name, t.Channels, t.TellPartner));
        tabBox.BeginUpdate();
        try
        {
            tabBox.Items.Clear();
            foreach (var t in tabs) tabBox.Items.Add(t.Name);
        }
        finally { tabBox.EndUpdate(); }
        var idx = tabs.FindIndex(t => t.Id == tabId);
        if (idx < 0 && tabs.Count > 0) { idx = 0; tabId = tabs[0].Id; seenVersion = long.MinValue; feedShownAt = 0; }
        if (idx >= 0) tabBox.SelectedIndex = idx;
        ApplyTabChannel();
    }

    private void ShowFeed()
    {
        var atBottom = AtBottom();
        var keepPos = Point.Empty;
        if (!atBottom) SendMessage(feed.Handle, EmGetScrollPos, IntPtr.Zero, ref keepPos);
        SendMessage(feed.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
        try
        {
            var first = Math.Max(0, lines.Count - MaxLines); // tags only when the lines shown mix channels
            var mixed = false;
            for (var i = first + 1; i < lines.Count && !mixed; i++) mixed = lines[i].Channel != lines[first].Channel;
            feed.Rtf = DesktopRtf.Build(lines, lines.Count - MaxLines, FontPt, mixed);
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

    private bool AtBottom()
    {
        var si = new ScrollInfo { Size = (uint)Marshal.SizeOf<ScrollInfo>(), Mask = SifAll };
        if (!GetScrollInfo(feed.Handle, SbVert, ref si)) return true;
        return si.Max <= 0 || si.Pos + (int)si.Page >= si.Max - 4;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); uiFont.Dispose(); }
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
