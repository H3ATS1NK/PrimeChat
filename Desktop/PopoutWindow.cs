using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PrimeChat.Core;

namespace PrimeChat.Desktop;

/// <summary>
/// The companion window. Keyboard first: Enter sends (and only Enter), Tab / Shift+Tab change the channel in the input
/// box, Ctrl+F search, Ctrl+R reply to the last tell, Ctrl+Tab next chat tab, Up/Down earlier lines you typed.
/// It mirrors the plugin's tabs in its own ChatStore (its own unread counts) and never writes the plugin's files.
/// </summary>
internal sealed class PopoutWindow : Window
{
    private const int MaxShown = 3000;
    private const long SendAnswerTimeoutMs = 5000;

    private PopoutLink link = null!; // made last in the constructor: a constructor that fails leaves no link running
    private bool linkDisposed;
    private readonly ChatStore store = new(CompanionProtocol.MaxBacklogLines, Array.Empty<TabDefinition>(), autoTellTabs: false);
    private readonly PopoutPlace cfg;
    private readonly Action<PopoutPlace> onClosed;
    private readonly DispatcherTimer pump;
    private readonly DispatcherTimer slow;
    private readonly ObservableCollection<LineVm> lines = new();
    private readonly InputHistory history = new(100);
    private readonly Dictionary<ChatChannel, Brush> colours = new();
    private readonly Brush defaultBrush = LineBlock.FromRgba(0xEEE1C5FF);

    private string historyFolder = ""; // from PrimeChat (state); empty until connected
    private string pendingText = "";    // the line handed to the game, recorded on "sent"
    private int lateSendId;             // the send that timed out; its answer may still come
    private bool loggedIn;
    private string me = "", world = "";
    private List<TabDefinition> tabs = new();
    private Dictionary<SpamCategory, SpamMode> spam = new();
    private List<string> loot = new();
    private string? tabId;
    private readonly List<ChatMessage> feedCopy = new();
    private long seenVersion, seenEpoch;
    private int appendedUpTo;
    private bool rebuildFeed = true;
    private long tabLabelsVersion = -1;

    private SendChannel channel = SendChannel.Say;
    private int nextSendId;
    private int pendingSendId;
    private long pendingAt;
    private string status = "";
    private Brush? statusBrush;
    private long statusAt;

    /// <summary>Stops the timers and the pipe link; safe to call more than once. WPF thread.</summary>
    public void DisposeLink()
    {
        if (linkDisposed) return;
        linkDisposed = true;
        try { pump?.Stop(); slow?.Stop(); } catch { }
        try { historySearch?.Cancel(); } catch { }
        try { link?.Dispose(); } catch { }
    }

    private volatile bool stopRequested;
    /// <summary>The plugin asks the window to close (any thread): it closes itself on its next one-second tick.</summary>
    public void RequestClose() => stopRequested = true;

    private static string? UsableFolder(string folder)
    {
        try { return folder.Length > 0 && System.IO.Path.IsPathFullyQualified(folder) && System.IO.Directory.Exists(folder) ? folder : null; }
        catch { return null; }
    }

    private bool historyMode; // the feed shows "Older history" results
    private CancellationTokenSource? historySearch;

    public PopoutWindow(PopoutPlace place, Action<PopoutPlace> onClosed)
    {
        cfg = place;
        this.onClosed = onClosed;
        BuildUi();
        Feed.ItemsSource = lines;
        if (Enum.IsDefined(typeof(SendChannel), (byte)Math.Clamp(cfg.LastChannel, 0, 255)) && cfg.LastChannel is >= 0 and <= 255)
            channel = (SendChannel)cfg.LastChannel;
        tabId = cfg.LastTabId;
        Topmost = cfg.AlwaysOnTop;
        TopButton.IsChecked = cfg.AlwaysOnTop;
        RestorePlace();
        ShowChannel();
        PreviewKeyDown += Window_PreviewKeyDown;
        Activated += (_, _) => InputBox.Focus();
        Closing += Window_Closing;

        SourceInitialized += (_, _) => { DarkTitleBar(); SoftwareRendering(); };

        link = new PopoutLink();
        pump = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => Pump(), Dispatcher);
        slow = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Slow(), Dispatcher);
        pump.Start();
        slow.Start();
        UpdateStatus();
    }

    // ------------------------------------------------------------------ the UI: framework-only XAML text + code

    private ListBox Feed = null!;
    private StackPanel TabStrip = null!;
    private Button SearchButton = null!, ChannelButton = null!;
    private ToggleButton TopButton = null!;
    private Panel SearchRow = null!;
    private TextBox SearchBox = null!, TellBox = null!, InputBox = null!;
    private TextBlock StatusText = null!, EmptyText = null!;

    private void BuildUi()
    {
        Title = "Prime Chat";
        Width = 560;
        Height = 720;
        MinWidth = 360;
        MinHeight = 240;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        ShowActivated = false; // opens without taking the keyboard from the game
        Resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(PopoutXaml.Theme);
        SetResourceReference(BackgroundProperty, "Panel");
        SetResourceReference(ForegroundProperty, "Text");
        var root = (FrameworkElement)System.Windows.Markup.XamlReader.Parse(PopoutXaml.Layout);
        Content = root;
        T Find<T>(string name) where T : class => (root.FindName(name) as T) ?? throw new InvalidOperationException("layout part missing: " + name);
        Feed = Find<ListBox>("Feed");
        TabStrip = Find<StackPanel>("TabStrip");
        SearchButton = Find<Button>("SearchButton");
        ChannelButton = Find<Button>("ChannelButton");
        TopButton = Find<ToggleButton>("TopButton");
        SearchRow = Find<Panel>("SearchRow");
        SearchBox = Find<TextBox>("SearchBox");
        TellBox = Find<TextBox>("TellBox");
        InputBox = Find<TextBox>("InputBox");
        StatusText = Find<TextBlock>("StatusText");
        EmptyText = Find<TextBlock>("EmptyText");
        // our own type goes in by code: a line is a LineBlock
        var block = new FrameworkElementFactory(typeof(LineBlock));
        block.SetBinding(LineBlock.LineProperty, new System.Windows.Data.Binding());
        block.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        Feed.ItemTemplate = new DataTemplate { VisualTree = block };
        SearchButton.Click += SearchButton_Click;
        TopButton.Click += TopButton_Click;
        ChannelButton.Click += ChannelButton_Click;
        Find<Button>("OlderButton").Click += OlderHistory_Click;
        Find<Button>("CloseSearchButton").Click += CloseSearch_Click;
        SearchBox.TextChanged += SearchBox_TextChanged;
        SearchBox.PreviewKeyDown += SearchBox_PreviewKeyDown;
        InputBox.PreviewKeyDown += InputBox_PreviewKeyDown;
    }

    /// <summary>This window draws in software: WPF then makes no graphics device of its own next to the game's.</summary>
    private void SoftwareRendering()
    {
        try
        {
            var src = (System.Windows.Interop.HwndSource?)PresentationSource.FromVisual(this);
            if (src?.CompositionTarget is { } ct) ct.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }
        catch { /* the default stays */ }
    }

    // ------------------------------------------------------------------ link -> window

    private void Pump()
    {
        for (var n = 0; n < 100 && link.TryRead(out var m); n++) Handle(m!);
        if (pendingSendId != 0 && link.State != LinkState.Connected)
        {
            pendingSendId = 0;
            SetStatus("The connection to the game was lost. Check the game's chat to see whether your last line was sent.", Res("Warn"));
        }
        RefreshFeed();
        RefreshTabLabels();
        UpdateStatus();
    }

    private void Handle(CompanionServerMessage m)
    {
        switch (m.Kind)
        {
            case CompanionServerKind.Welcome:
                // a new connection (the Link puts its welcome in line with the messages): the backlog follows, start from empty
                store.Clear();
                rebuildFeed = true;
                break;
            case CompanionServerKind.State:
                loggedIn = m.LoggedIn;
                me = m.Me;
                world = m.World;
                if (m.HistoryFolder.Length > 0) historyFolder = m.HistoryFolder;
                break;
            case CompanionServerKind.Tabs:
                tabs = m.Tabs;
                spam = m.Spam;
                loot = m.LootKeywords;
                store.SetTabs(tabs);
                BuildTabStrip();
                rebuildFeed = true;
                break;
            case CompanionServerKind.Colours:
                colours.Clear();
                foreach (var (c, rgba) in m.Colours) colours[c] = LineBlock.FromRgba(rgba);
                rebuildFeed = true;
                break;
            case CompanionServerKind.Messages:
                foreach (var msg in m.Messages) store.Add(msg);
                if (m.Backlog) store.MarkAllRead();
                break;
            case CompanionServerKind.Sent:
                // an answer that came after "No answer from the game" still counts: the box is then cleared, so pressing
                // Enter again cannot send the same line twice
                var late = m.SendId == lateSendId && m.SendId != 0;
                if (m.SendId != pendingSendId && !late) break;
                if (late && !m.Ok) { lateSendId = 0; pendingText = ""; break; }
                pendingSendId = 0;
                lateSendId = 0;
                if (m.Ok)
                {
                    // the line that was sent, not whatever is in the box now (the player may have typed since)
                    history.Add(pendingText.Trim());
                    history.ResetCursor();
                    if (InputBox.Text == pendingText) InputBox.Clear();
                    pendingText = "";
                    SetStatus(late ? "Sent (the game answered late)." : "Sent.", Res("Muted"));
                }
                else SetStatus(m.Text.Length > 0 ? m.Text : "Not sent.", Res("Warn"));
                break;
        }
    }

    private void Slow()
    {
        if (pendingSendId != 0 && Environment.TickCount64 - pendingAt > SendAnswerTimeoutMs)
        {
            lateSendId = pendingSendId; // a late answer is still taken (see Handle)
            pendingSendId = 0;
            SetStatus("No answer from the game. Check the game's chat to see whether your line was sent.", Res("Warn"));
        }
        // the plugin asks for the window to close (it is unloading or the player used the command)
        if (stopRequested) { Close(); return; }
        UpdateStatus();
    }

    // ------------------------------------------------------------------ tabs

    private void BuildTabStrip()
    {
        TabStrip.Children.Clear();
        if (tabs.Count == 0) { tabId = null; return; }
        if (tabId == null || !tabs.Exists(t => t.Id == tabId)) tabId = tabs[0].Id;
        for (var i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            var b = new RadioButton
            {
                Style = (Style)FindResource("TabButton"),
                GroupName = "tabs",
                Tag = t.Id,
                IsChecked = t.Id == tabId,
                Content = t.Name,
                ToolTip = i < 9 ? "Alt+" + (i + 1) : null,
            };
            b.Checked += (s, _) => SelectTab((string)((RadioButton)s).Tag);
            TabStrip.Children.Add(b);
        }
        tabLabelsVersion = -1;
    }

    private void SelectTab(string id)
    {
        if (id == tabId) return;
        tabId = id;
        cfg.LastTabId = id;
        CloseSearch();
        rebuildFeed = true;
        foreach (var child in TabStrip.Children)
            if (child is RadioButton rb) rb.IsChecked = (string)rb.Tag == id;
        RefreshFeed();
        ScrollToEnd();
    }

    private void StepTab(int dir)
    {
        if (tabs.Count == 0) return;
        var i = Math.Max(0, tabs.FindIndex(t => t.Id == tabId));
        SelectTab(tabs[(i + dir + tabs.Count) % tabs.Count].Id);
    }

    private void RefreshTabLabels()
    {
        var v = store.Version;
        if (v == tabLabelsVersion) return;
        tabLabelsVersion = v;
        foreach (var child in TabStrip.Children)
        {
            if (child is not RadioButton rb) continue;
            var t = tabs.Find(x => x.Id == (string)rb.Tag);
            if (t == null) continue;
            var unread = t.CountUnread ? store.UnreadCount(t.Id) : 0;
            rb.Content = unread > 0 ? t.Name + " (" + unread + ")" : t.Name;
        }
    }

    // ------------------------------------------------------------------ feed

    private TabDefinition? CurrentTab => tabId == null ? null : tabs.Find(t => t.Id == tabId);

    private Brush BrushFor(ChatChannel c)
    {
        if (colours.TryGetValue(c, out var b)) return b;
        var d = Channels.DefaultColor(c);
        return d != 0 ? colours[c] = LineBlock.FromRgba(d) : defaultBrush;
    }

    private bool Visible(ChatMessage m, TabDefinition tab, string filter)
    {
        if (tab.FoldSpam && spam.Count > 0)
        {
            var cat = SpamClassifier.Classify(m, loot);
            if (cat != SpamCategory.None && spam.TryGetValue(cat, out var mode) && mode == SpamMode.Hide) return false;
        }
        if (filter.Length == 0) return true;
        return m.PlainText.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || m.SenderDisplay.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshFeed()
    {
        if (historyMode) return;
        var tab = CurrentTab;
        if (tab == null)
        {
            if (lines.Count > 0) lines.Clear();
            EmptyText.Text = link.State == LinkState.Connected ? "Waiting for Prime Chat's tabs..." : link.StateText;
            return;
        }
        var force = rebuildFeed;
        rebuildFeed = false;
        if (force) { seenVersion = -1; seenEpoch = -1; }
        var sync = store.SyncFeed(tab.Id, feedCopy, ref seenVersion, ref seenEpoch);
        if (sync == FeedSync.Unchanged && !force) { MarkReadIfSeen(tab); return; }

        var atBottom = IsAtBottom();
        var filter = SearchRow.Visibility == Visibility.Visible ? SearchBox.Text.Trim() : "";
        if (sync == FeedSync.Replaced || force)
        {
            lines.Clear();
            appendedUpTo = 0;
            // only the newest MaxShown visible lines
            var start = Math.Max(0, feedCopy.Count - MaxShown * 2);
            var keep = new List<LineVm>();
            for (var i = start; i < feedCopy.Count; i++)
                if (Visible(feedCopy[i], tab, filter)) keep.Add(new LineVm(feedCopy[i], BrushFor(feedCopy[i].Channel), tab.ShowChannelTag, false));
            foreach (var l in keep.Skip(Math.Max(0, keep.Count - MaxShown))) lines.Add(l);
        }
        else
        {
            for (var i = appendedUpTo; i < feedCopy.Count; i++)
                if (Visible(feedCopy[i], tab, filter)) lines.Add(new LineVm(feedCopy[i], BrushFor(feedCopy[i].Channel), tab.ShowChannelTag, false));
            while (lines.Count > MaxShown) lines.RemoveAt(0);
        }
        appendedUpTo = feedCopy.Count;
        EmptyText.Text = lines.Count > 0 ? "" : filter.Length > 0 ? "No lines in this tab contain that." : "No lines in this tab yet.";
        if (atBottom || force) ScrollToEnd();
        MarkReadIfSeen(tab);
    }

    private void MarkReadIfSeen(TabDefinition tab)
    {
        var seen = IsActive && WindowState != WindowState.Minimized && IsAtBottom();
        store.SetActiveTab(seen ? tab.Id : null);
        if (seen) store.MarkRead(tab.Id);
    }

    private ScrollViewer? feedScroll;

    private ScrollViewer? FeedScroll()
    {
        if (feedScroll != null) return feedScroll;
        if (VisualTreeHelper.GetChildrenCount(Feed) == 0) return null;
        var border = VisualTreeHelper.GetChild(Feed, 0);
        return feedScroll = border != null && VisualTreeHelper.GetChildrenCount(border) > 0
            ? VisualTreeHelper.GetChild(border, 0) as ScrollViewer
            : null;
    }

    private bool IsAtBottom()
    {
        var sv = FeedScroll();
        return sv == null || sv.VerticalOffset >= sv.ScrollableHeight - 4;
    }

    private void ScrollToEnd() => Dispatcher.BeginInvoke(() => FeedScroll()?.ScrollToEnd(), DispatcherPriority.Background);

    // ------------------------------------------------------------------ search

    private void SearchButton_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void OpenSearch()
    {
        SearchRow.Visibility = Visibility.Visible;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void CloseSearch()
    {
        historySearch?.Cancel();
        if (SearchRow.Visibility != Visibility.Visible && !historyMode) return;
        SearchRow.Visibility = Visibility.Collapsed;
        SearchBox.Text = "";
        historyMode = false;
        rebuildFeed = true;
        RefreshFeed();
        InputBox.Focus();
    }

    private void CloseSearch_Click(object sender, RoutedEventArgs e) => CloseSearch();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (historyMode) return;
        rebuildFeed = true;
        RefreshFeed();
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CloseSearch(); e.Handled = true; }
        else if (e.Key == Key.Enter) { OlderHistory_Click(sender, e); e.Handled = true; }
    }

    /// <summary>Searches the plugin's saved history files on this PC (read-only) in the background.</summary>
    private async void OlderHistory_Click(object sender, RoutedEventArgs e)
    {
        var text = SearchBox.Text.Trim();
        if (text.Length == 0) { SetStatus("Type what to look for first.", Res("Muted")); return; }
        var q = new SearchQuery { Text = text, MaxResults = 500 };
        if (!SearchEngine.Validate(q, out var err)) { SetStatus(err ?? "That search does not work.", Res("Warn")); return; }
        historySearch?.Cancel();
        var cts = historySearch = new CancellationTokenSource();
        var folder = UsableFolder(historyFolder);
        if (folder == null) { historyMode = false; EmptyText.Text = ""; SetStatus("The saved history folder is not known yet (connect to the game first).", Res("Warn")); return; }
        historyMode = true;
        lines.Clear();
        EmptyText.Text = "Searching the saved history...";
        try
        {
            var hits = await Task.Run(() =>
            {
                // read-only: this store is never appended to, flushed or disposed here
                var hs = new JsonlHistoryStore(new HistoryOptions { Directory = folder });
                return SearchEngine.Run(hs.Enumerate(null, null, cts.Token), q, cts.Token);
            }, cts.Token);
            if (cts.IsCancellationRequested || !historyMode) return;
            var tagged = CurrentTab?.ShowChannelTag ?? true;
            foreach (var h in hits.OrderBy(h => h.Message.Time))
                lines.Add(new LineVm(h.Message, BrushFor(h.Message.Channel), tagged, true));
            EmptyText.Text = lines.Count > 0 ? "" : "No saved lines contain that.";
            SetStatus(lines.Count + (lines.Count == 1 ? " line" : " lines") + " found in the saved history. Close the search to go back.", Res("Muted"));
            ScrollToEnd();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { EmptyText.Text = "Could not read the saved history."; }
    }

    // ------------------------------------------------------------------ input (Enter only sends)

    private void ShowChannel()
    {
        ChannelButton.Content = SendChannels.Label(channel);
        ChannelButton.Foreground = BrushFor(SendChannels.ToChatChannel(channel));
        TellBox.Visibility = channel == SendChannel.Tell ? Visibility.Visible : Visibility.Collapsed;
        cfg.LastChannel = (int)channel;
    }

    private void SetChannel(SendChannel c)
    {
        channel = c;
        ShowChannel();
    }

    private void StepChannel(int dir)
    {
        var all = SendChannels.All;
        var i = 0;
        for (var k = 0; k < all.Count; k++) if (all[k] == channel) i = k;
        SetChannel(all[(i + dir + all.Count) % all.Count]);
    }

    private void ChannelButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { Background = Res("PanelPopup"), Foreground = Res("Text") };
        foreach (var c in SendChannels.All)
        {
            var item = new MenuItem { Header = SendChannels.Label(c), IsChecked = c == channel, Foreground = BrushFor(SendChannels.ToChatChannel(c)) };
            var picked = c;
            item.Click += (_, _) => { SetChannel(picked); InputBox.Focus(); };
            menu.Items.Add(item);
        }
        menu.PlacementTarget = ChannelButton;
        menu.IsOpen = true;
    }

    private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        switch (e.Key)
        {
            case Key.Enter when !ctrl:
                if (!e.IsRepeat) TrySend(); // one line per press: holding Enter does not resubmit
                e.Handled = true;
                break;
            case Key.Tab when !ctrl:
                StepChannel((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
                e.Handled = true;
                break;
            case Key.Up:
                var older = history.Older(InputBox.Text);
                if (older != null) { InputBox.Text = older; InputBox.CaretIndex = older.Length; }
                e.Handled = true;
                break;
            case Key.Down:
                var newer = history.Newer();
                if (newer != null) { InputBox.Text = newer; InputBox.CaretIndex = newer.Length; }
                e.Handled = true;
                break;
        }
    }

    /// <summary>The only place a line leaves this window: the player pressed Enter in the input box.</summary>
    private void TrySend()
    {
        var text = InputBox.Text;
        if (text.Trim().Length == 0) return;
        if (pendingSendId != 0) { SetStatus("Still waiting for the game to take your last line.", Res("Warn")); return; }
        if (link.State != LinkState.Connected) { SetStatus("Not connected to the game: nothing was sent.", Res("Warn")); return; }
        if (!loggedIn) { SetStatus("Not logged in to the game: nothing was sent.", Res("Warn")); return; }
        var target = channel == SendChannel.Tell ? TellBox.Text.Trim() : null;
        if (text.Length > CompanionProtocol.MaxTextChars) { SetStatus("That line is too long: nothing was sent.", Res("Warn")); return; }
        if (target != null && target.Length > CompanionProtocol.MaxTargetChars) { SetStatus("That name is too long: nothing was sent.", Res("Warn")); TellBox.Focus(); return; }
        // a quick check here (the plugin checks again, with the worlds it knows)
        var preview = OutgoingBuilder.Prepare(text, channel, target, null, null, world);
        if (!preview.Ok)
        {
            SetStatus(OutgoingBuilder.Describe(preview.Reject), Res("Warn"));
            if (preview.Reject == SendRejectReason.NoTellTarget) TellBox.Focus();
            return;
        }
        var id = ++nextSendId;
        if (!link.TrySend(CompanionProtocol.Send(id, channel, target, text)))
        {
            SetStatus("Could not reach the game: nothing was sent.", Res("Warn"));
            return;
        }
        pendingSendId = id;
        lateSendId = 0;
        pendingText = text;
        pendingAt = Environment.TickCount64;
        SetStatus("Sending...", Res("Muted"));
    }

    private void Reply()
    {
        var (from, _) = store.LastIncomingTell;
        if (from.Length == 0) { SetStatus("No tell received since the companion connected.", Res("Muted")); return; }
        SetChannel(SendChannel.Tell);
        TellBox.Text = from;
        InputBox.Focus();
        SetStatus("Tell to " + from + ": type your line and press Enter.", Res("Muted"));
    }

    // ------------------------------------------------------------------ keys

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var ctrl = (mods & ModifierKeys.Control) != 0;
        var alt = (mods & ModifierKeys.Alt) != 0;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (ctrl && key == Key.F) { OpenSearch(); e.Handled = true; }
        else if (ctrl && key == Key.R) { Reply(); e.Handled = true; }
        else if (ctrl && key == Key.Tab) { StepTab((mods & ModifierKeys.Shift) != 0 ? -1 : 1); e.Handled = true; }
        else if (ctrl && key == Key.PageDown) { StepTab(1); e.Handled = true; }
        else if (ctrl && key == Key.PageUp) { StepTab(-1); e.Handled = true; }
        else if (alt && !ctrl && key >= Key.D1 && key <= Key.D9)
        {
            var i = key - Key.D1;
            if (i < tabs.Count) SelectTab(tabs[i].Id);
            e.Handled = true;
        }
        else if (key == Key.Escape && (SearchRow.Visibility == Visibility.Visible || historyMode)) { CloseSearch(); e.Handled = true; }
        else if (ctrl && key == Key.C && Feed.IsKeyboardFocusWithin && Feed.SelectedItems.Count > 0)
        {
            var text = string.Join(Environment.NewLine, Feed.SelectedItems.Cast<LineVm>().OrderBy(l => lines.IndexOf(l)).Select(l => l.ToString()));
            try { Clipboard.SetText(text); } catch { }
            e.Handled = true;
        }
    }

    private void TopButton_Click(object sender, RoutedEventArgs e)
    {
        Topmost = TopButton.IsChecked == true;
        cfg.AlwaysOnTop = Topmost;
    }

    // ------------------------------------------------------------------ status

    private Brush Res(string key) => (Brush)FindResource(key);

    private void SetStatus(string text, Brush brush)
    {
        status = text;
        statusBrush = brush;
        statusAt = Environment.TickCount64;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (status.Length > 0 && (pendingSendId != 0 || Environment.TickCount64 - statusAt < 8000))
        {
            StatusText.Text = status;
            StatusText.Foreground = statusBrush ?? Res("Muted");
        }
        else
        {
            status = "";
            string text;
            Brush brush;
            if (link.State != LinkState.Connected) { text = link.StateText; brush = Res(link.State == LinkState.Refused ? "Bad" : "Muted"); }
            else if (!loggedIn) { text = "Connected. Not logged in to the game: chat shows here, sending waits until you are in."; brush = Res("Warn"); }
            else { text = "Connected: " + me + (world.Length > 0 ? " (" + world + ")" : "") + ". Enter sends; Ctrl+F search; Ctrl+R reply."; brush = Res("Muted"); }
            StatusText.Text = text;
            StatusText.Foreground = brush;
        }
        InputBox.IsEnabled = true; // typing is always fine; TrySend says why it cannot send
        Title = link.State == LinkState.Connected ? "Prime Chat" : "Prime Chat (not connected)";
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>A dark title bar to match the theme (Windows 10 2004+ / 11; ignored elsewhere).</summary>
    private void DarkTitleBar()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var on = 1;
            DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        }
        catch
        {
            // older Windows: the light title bar stays
        }
    }

    // ------------------------------------------------------------------ place and size

    private void RestorePlace()
    {
        Width = Math.Clamp(cfg.Width, MinWidth, 4000);
        Height = Math.Clamp(cfg.Height, MinHeight, 4000);
        var vl = SystemParameters.VirtualScreenLeft;
        var vt = SystemParameters.VirtualScreenTop;
        var vw = SystemParameters.VirtualScreenWidth;
        var vh = SystemParameters.VirtualScreenHeight;
        if (!double.IsNaN(cfg.Left) && !double.IsNaN(cfg.Top)
            && cfg.Left >= vl - 50 && cfg.Top >= vt - 10 && cfg.Left + 100 <= vl + vw && cfg.Top + 60 <= vt + vh)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = cfg.Left;
            Top = cfg.Top;
        }
        else
        {
            // first start: the right edge of the work area (beside a windowed game on the left)
            var wa = SystemParameters.WorkArea;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Height = Math.Min(Height, wa.Height - 40);
            Left = wa.Right - Width - 20;
            Top = wa.Top + 20;
        }
        if (cfg.Maximized) WindowState = WindowState.Maximized;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        cfg.Left = r.Left;
        cfg.Top = r.Top;
        cfg.Width = r.Width;
        cfg.Height = r.Height;
        cfg.Maximized = WindowState == WindowState.Maximized;
        onClosed(cfg);
        pump.Stop();
        slow.Stop();
        historySearch?.Cancel();
        DisposeLink();
    }
}
