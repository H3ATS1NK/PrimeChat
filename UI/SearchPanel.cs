// Search across the session and the saved history (background task). See docs/dev/DESIGN.md §7.6.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using PrimeChat.Contracts;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

/// <summary>
/// Search panel: one row (query, Search, Filters, Close) and an optional filter row (sender, Match case, Regex,
/// channels, date range). Runs SearchEngine on a background task over the in-memory session (newest first) followed by
/// the local history files; results replace the feed. Clicking a result shows it in context (the lines around it).
/// Purely local: nothing here touches the network.
/// </summary>
internal sealed class SearchPanel : IDisposable
{
    private enum Range { Today, Days7, Days30, All, Custom }

    private const int SessionContext = 10;
    private static readonly TimeSpan HistoryContext = TimeSpan.FromMinutes(30);

    private readonly ChatUi ui;
    private readonly HashSet<ChatChannel> channels = new();
    private readonly List<VisualLine> lines = new();
    private readonly List<ChatMessage> resultMessages = new();
    private readonly LinePainter painter;
    private readonly LayoutCache layouts = new();

    private string text = "";
    private string sender = "";
    private bool matchCase;
    private bool regex;
    private bool filtersOpen;
    private Range range = Range.All;
    private string customFrom = "";
    private string customTo = "";
    private bool focusQuery;

    private CancellationTokenSource? cts;
    private Task<List<SearchHit>>? task;
    private List<SearchHit>? results;
    private string? error;
    private bool linesDirty;
    private int layoutKey;
    private int maxResults = 500;

    // "in context" view
    private CancellationTokenSource? contextCts;
    private Task<List<ChatMessage>>? contextTask;
    private List<ChatMessage>? context;
    private ChatMessage? contextTarget;
    private bool contextScroll;

    public SearchPanel(ChatUi ui)
    {
        this.ui = ui;
        painter = new LinePainter(ui);
    }

    public bool IsOpen { get; private set; }

    /// <summary>True while the query or sender box has keyboard focus.</summary>
    public bool Typing { get; private set; }

    /// <summary>A result is shown in context (the lines around it).</summary>
    public bool InContext => contextTarget != null;

    /// <summary>Ctrl+F / the search button: opens, or puts the cursor back in the query; closes only while typing there.</summary>
    public void Toggle()
    {
        if (IsOpen && Typing) { Close(); return; }
        IsOpen = true;
        focusQuery = true;
    }

    /// <summary>
    /// The search buttons (title bar, tab row): open, or close when open. Clicking a button takes the keyboard from the
    /// search box, so "close only while typing" (Ctrl+F) cannot work there.
    /// </summary>
    public void ToggleFromButton()
    {
        if (IsOpen) { Close(); return; }
        IsOpen = true;
        focusQuery = true;
    }

    public void Close()
    {
        IsOpen = false;
        Cancel();
        LeaveContext();
    }

    /// <summary>Open with a prefilled query (from a link or message menu) and run it at once.</summary>
    public void OpenWith(string? text, string? sender)
    {
        IsOpen = true;
        LeaveContext();
        this.text = text ?? "";
        this.sender = sender ?? "";
        if (this.sender.Length > 0) filtersOpen = true;
        regex = false;
        Run();
    }

    // ------------------------------------------------------------------ controls

    public void DrawControls(TabDefinition? tab)
    {
        if (InContext)
        {
            DrawContextControls();
            return;
        }

        var run = false;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var searchW = PrimeTheme.ButtonSize("Search", ButtonKind.Small).X;
        var filtersLabel = filtersOpen ? "Filters ^" : "Filters v";
        var filtersW = PrimeTheme.ButtonSize(filtersLabel, ButtonKind.Small).X;
        var closeW = PrimeTheme.ButtonSize("Close", ButtonKind.Small).X;

        if (focusQuery) { ImGui.SetKeyboardFocusHere(); focusQuery = false; }
        ImGui.SetNextItemWidth(Math.Max(100f, ImGui.GetContentRegionAvail().X - searchW - filtersW - closeW - spacing * 3));
        run |= ImGui.InputTextWithHint("##pc_q", "Search this session and the saved history (Enter)", ref text, 200, ImGuiInputTextFlags.EnterReturnsTrue);
        var typing = ImGui.IsItemActive();
        ImGui.SameLine();
        if (ui.Theme.Button("Search##pc_qgo", ButtonKind.Small)) run = true;
        ImGui.SameLine();
        if (ui.Theme.SmallButton(filtersLabel + "##pc_qfilters")) filtersOpen = !filtersOpen;
        ui.Theme.Tooltip(FilterSummary());
        ImGui.SameLine();
        if (ui.Theme.SmallButton("Close##pc_qclose")) { Close(); return; }
        ui.Theme.Tooltip("Back to the chat (Esc)");

        if (filtersOpen) typing |= DrawFilters(tab, ref run);
        Typing = typing;

        if (run) Run();
        PollTask();
        DrawStatusLine();
    }

    /// <returns>True while the sender box is being typed in.</returns>
    private bool DrawFilters(TabDefinition? tab, ref bool run)
    {
        var frame = ImGui.GetFrameHeight();
        var changed = false;

        ImGui.SetNextItemWidth(frame * 6f);
        run |= ImGui.InputTextWithHint("##pc_qs", "Sender", ref sender, 64, ImGuiInputTextFlags.EnterReturnsTrue);
        var typing = ImGui.IsItemActive();
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Match case", ref matchCase);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Regex", ref regex);
        PrimeTheme.Tooltip("The search text is a .NET regular expression (stops after 100 ms per line)");
        ImGui.SameLine();
        var chanLabel = channels.Count == 0 ? "All channels" : channels.Count.ToString(CultureInfo.InvariantCulture) + " channels";
        if (PrimeTheme.SmallButton(chanLabel + "##pc_qch")) ImGui.OpenPopup("##pc_qchpop");
        ChannelPopup(tab, ref changed);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(frame * 4.5f);
        if (ImGui.BeginCombo("##pc_qrange", RangeLabel(range)))
        {
            foreach (Range r in Enum.GetValues(typeof(Range)))
                if (ImGui.Selectable(RangeLabel(r), r == range)) { range = r; changed = true; }
            ImGui.EndCombo();
        }
        if (range == Range.Custom)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(frame * 4f);
            run |= ImGui.InputTextWithHint("##pc_qfrom", "from yyyy-MM-dd", ref customFrom, 10, ImGuiInputTextFlags.EnterReturnsTrue);
            typing |= ImGui.IsItemActive();
            ImGui.SameLine();
            ImGui.SetNextItemWidth(frame * 4f);
            run |= ImGui.InputTextWithHint("##pc_qto", "to yyyy-MM-dd", ref customTo, 10, ImGuiInputTextFlags.EnterReturnsTrue);
            typing |= ImGui.IsItemActive();
        }
        // a filter change re-runs a search that has something to look for (not an empty "everything" search)
        if (changed && HasCriteria()) run = true;
        return typing;
    }

    private bool HasCriteria() =>
        text.Trim().Length > 0 || sender.Trim().Length > 0 || channels.Count > 0 || range != Range.All;

    private string FilterSummary()
    {
        var parts = new List<string>();
        if (sender.Trim().Length > 0) parts.Add("sender");
        if (matchCase) parts.Add("match case");
        if (regex) parts.Add("regex");
        if (channels.Count > 0) parts.Add(channels.Count.ToString(CultureInfo.InvariantCulture) + " channels");
        if (range != Range.All) parts.Add(RangeLabel(range).ToLowerInvariant());
        return parts.Count == 0 ? "Sender, match case, regex, channels, dates" : "Filters on: " + string.Join(", ", parts);
    }

    private void DrawStatusLine()
    {
        using (ui.Host.PushFont(FontRole.Small))
        {
            if (error != null) ImGui.TextColored(ui.Theme.ErrorCol, error);
            else if (task != null) ImGui.TextColored(ui.Theme.TextMuted, "Searching...");
            else if (results != null)
            {
                var n = results.Count;
                var s = n == 0 ? "No results." : n.ToString(CultureInfo.InvariantCulture) + (n == 1 ? " result" : " results") + ", newest first. Click one to see it in context.";
                if (n >= maxResults) s += " (Stopped at " + maxResults.ToString(CultureInfo.InvariantCulture) + "; narrow the search.)";
                ImGui.TextColored(ui.Theme.TextMuted, s);
            }
            else ImGui.TextColored(ui.Theme.TextMuted, "Searches this session and the history saved on this PC.");
        }
    }

    private void ChannelPopup(TabDefinition? tab, ref bool changed)
    {
        if (!ImGui.BeginPopup("##pc_qchpop")) return;
        try
        {
            if (PrimeTheme.SmallButton("All channels")) { channels.Clear(); changed = true; }
            ImGui.SameLine();
            if (PrimeTheme.SmallButton("Player chat only"))
            {
                channels.Clear();
                foreach (var c in Channels.All) if (Channels.IsPlayerChat(c)) channels.Add(c);
                changed = true;
            }
            if (tab != null && tab.Channels.Count > 0)
            {
                ImGui.SameLine();
                if (PrimeTheme.SmallButton("This tab's channels"))
                {
                    channels.Clear();
                    foreach (var c in tab.Channels) channels.Add(c);
                    changed = true;
                }
                PrimeTheme.Tooltip("The channels the \"" + tab.Name + "\" tab shows");
            }
            PrimeTheme.Divider(2f);
            if (ImGui.BeginChild("##pc_qchlist", new Vector2(ImGui.GetFontSize() * 18f, ImGui.GetFontSize() * 20f)))
            {
                ChannelGroup? last = null;
                foreach (var c in Channels.All)
                {
                    if (c == ChatChannel.None) continue;
                    var g = Channels.GroupOf(c);
                    if (g != last)
                    {
                        last = g;
                        ImGui.TextColored(PrimeColors.Gold, Channels.GroupName(g));
                    }
                    var on = channels.Contains(c);
                    ImGui.PushID((nint)(ushort)c);
                    if (ImGui.Checkbox(Channels.DisplayName(c), ref on))
                    {
                        if (on) channels.Add(c); else channels.Remove(c);
                        changed = true;
                    }
                    ImGui.PopID();
                }
            }
            ImGui.EndChild();
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private static string RangeLabel(Range r) => r switch
    {
        Range.Today => "Today",
        Range.Days7 => "Last 7 days",
        Range.Days30 => "Last 30 days",
        Range.Custom => "Dates...",
        _ => "All time",
    };

    // ------------------------------------------------------------------ running

    private void Run()
    {
        error = null;
        LeaveContext();
        if (!TryRange(out var from, out var to, out var rangeError))
        {
            error = rangeError;
            return;
        }
        var q = new SearchQuery
        {
            Text = text.Trim(),
            MatchCase = matchCase,
            UseRegex = regex,
            Channels = channels.Count == 0 ? null : new HashSet<ChatChannel>(channels),
            Sender = sender.Trim().Length == 0 ? null : sender.Trim(),
            From = from,
            To = to,
            MaxResults = maxResults,
        };
        if (!SearchEngine.Validate(q, out var verr))
        {
            error = verr ?? "That search can't be run.";
            return;
        }

        Cancel();
        var source = new CancellationTokenSource();
        cts = source;
        var ct = source.Token;
        var session = new List<ChatMessage>();
        ui.Host.Store.CopyAll(session);
        var history = ui.Host.History;
        task = Task.Run(() =>
        {
            IEnumerable<ChatMessage> Source()
            {
                for (var i = session.Count - 1; i >= 0; i--) yield return session[i];
                foreach (var m in history.Enumerate(from, to, ct)) yield return m;
            }
            return SearchEngine.Run(Source(), q, ct);
        }, ct);
    }

    private void PollTask()
    {
        var t = task;
        if (t == null || !t.IsCompleted) return;
        task = null;
        if (t.IsCanceled) return;
        if (t.IsFaulted)
        {
            var ex = t.Exception?.GetBaseException();
            if (ex is OperationCanceledException) return;
            error = "Search failed (" + (ex?.GetType().Name ?? "error") + ").";
            if (ex != null) ui.ReportError(ex, "search");
            return;
        }
        results = t.Result;
        linesDirty = true;
    }

    private void Cancel()
    {
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        cts?.Dispose();
        cts = null;
        task = null;
    }

    private bool TryRange(out DateTimeOffset? from, out DateTimeOffset? to, out string? err)
    {
        from = null; to = null; err = null;
        var now = DateTimeOffset.Now;
        var todayStart = new DateTimeOffset(now.Date, now.Offset);
        switch (range)
        {
            case Range.Today: from = todayStart.ToUniversalTime(); break;
            case Range.Days7: from = now.AddDays(-7).ToUniversalTime(); break;
            case Range.Days30: from = now.AddDays(-30).ToUniversalTime(); break;
            case Range.Custom:
                if (customFrom.Trim().Length > 0)
                {
                    if (!DateTime.TryParseExact(customFrom.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var f))
                    { err = "From date: use yyyy-MM-dd, e.g. 2026-12-01."; return false; }
                    try { from = new DateTimeOffset(f.Date).ToUniversalTime(); }
                    catch (ArgumentOutOfRangeException) { from = DateTimeOffset.MinValue; }
                }
                if (customTo.Trim().Length > 0)
                {
                    if (!DateTime.TryParseExact(customTo.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t))
                    { err = "To date: use yyyy-MM-dd, e.g. 2026-12-06."; return false; }
                    try { to = t.Date == DateTime.MaxValue.Date ? DateTimeOffset.MaxValue : new DateTimeOffset(t.Date.AddDays(1).AddTicks(-1)).ToUniversalTime(); }
                    catch (ArgumentOutOfRangeException) { to = DateTimeOffset.MaxValue; }
                }
                if (from.HasValue && to.HasValue && from.Value > to.Value)
                {
                    err = "From date is after the to date.";
                    return false;
                }
                break;
        }
        return true;
    }

    // ------------------------------------------------------------------ in context

    /// <summary>
    /// Shows a message with the lines around it: from this session when it is still in memory (10 lines either side),
    /// otherwise from the saved history (30 minutes either side, read on a background task).
    /// </summary>
    public void ShowContext(ChatMessage m)
    {
        IsOpen = true;
        LeaveContext();
        contextTarget = m;
        contextScroll = true;
        linesDirty = true;

        var session = new List<ChatMessage>();
        ui.Host.Store.CopyAll(session);
        if (m.Id != 0)
        {
            var idx = session.FindIndex(x => x.Id == m.Id);
            if (idx >= 0)
            {
                var from = Math.Max(0, idx - SessionContext);
                var to = Math.Min(session.Count, idx + SessionContext + 1);
                context = session.GetRange(from, to - from);
                painter.Highlight = session[idx];
                return;
            }
        }

        var source = new CancellationTokenSource();
        contextCts = source;
        var ct = source.Token;
        var history = ui.Host.History;
        var at = m.Time;
        contextTask = Task.Run(() =>
        {
            var list = new List<ChatMessage>();
            foreach (var x in history.Enumerate(at - HistoryContext, at + HistoryContext, ct))
            {
                list.Add(x);
                if (list.Count >= 2000) break;
            }
            list.Sort((a, b) => a.Time.CompareTo(b.Time));
            return list;
        }, ct);
    }

    private void LeaveContext()
    {
        try { contextCts?.Cancel(); } catch (ObjectDisposedException) { }
        contextCts?.Dispose();
        contextCts = null;
        contextTask = null;
        context = null;
        contextTarget = null;
        painter.Highlight = null;
        linesDirty = true;
    }

    private void PollContext()
    {
        var t = contextTask;
        if (t == null || !t.IsCompleted) return;
        contextTask = null;
        if (t.IsCanceled) return;
        if (t.IsFaulted)
        {
            var ex = t.Exception?.GetBaseException();
            if (ex is OperationCanceledException) return;
            error = "Could not read the history around that line (" + (ex?.GetType().Name ?? "error") + ").";
            if (ex != null) ui.ReportError(ex, "search context");
            LeaveContext();
            return;
        }
        var list = t.Result;
        var target = contextTarget;
        ChatMessage? hit = null;
        if (target != null)
            foreach (var x in list)
                if (x.Time == target.Time && x.Channel == target.Channel && x.SenderName == target.SenderName && x.PlainText == target.PlainText)
                { hit = x; break; }
        if (hit == null && target != null)
        {
            // not in the files (e.g. excluded from history): show it on its own place in time
            var i = list.FindIndex(x => x.Time > target.Time);
            if (i < 0) list.Add(target); else list.Insert(i, target);
            hit = target;
        }
        context = list;
        painter.Highlight = hit;
        linesDirty = true;
    }

    private void DrawContextControls()
    {
        if (ui.Theme.SmallButton("Back to results##pc_qback") || (ImGui.IsKeyPressed(ImGuiKey.Backspace, false) && !ImGui.GetIO().WantTextInput && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)))
        {
            LeaveContext();
            return;
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        var target = contextTarget;
        var when = target != null ? target.Time.ToLocalTime().ToString("ddd d MMM yyyy, HH:mm", CultureInfo.InvariantCulture) : "";
        ImGui.TextColored(ui.Theme.TextMuted, contextTask != null ? "Reading the history around " + when + "..."
                                                           : "In context: " + when + " (the line found is marked)");
        ImGui.SameLine();
        PrimeTheme.AlignRight(PrimeTheme.ButtonSize("Close", ButtonKind.Small).X);
        if (ui.Theme.SmallButton("Close##pc_qclose2")) Close();
        Typing = false;
        PollContext();
    }

    // ------------------------------------------------------------------ results

    public void DrawResults(Vector2 size, in FontSet fonts, float alpha)
    {
        var visible = ImGui.BeginChild("##pc_results", size, false, ImGuiWindowFlags.AlwaysVerticalScrollbar | ImGuiWindowFlags.NavFlattened);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 0));
        try
        {
            if (!visible) return;
            var width = ImGui.GetContentRegionAvail().X;
            var key = HashCode.Combine((int)(width / 8f), ui.Host.FontGeneration, ui.Style.FlagsKey, ui.Style.MentionKey,
                                       (int)(fonts.RegularSize * 10), (int)(fonts.BoldSize * 10), (int)(fonts.SmallSize * 10));
            if (key != layoutKey) { layoutKey = key; linesDirty = true; }
            painter.DimEmotes = ui.Host.Settings.DimEmotes;
            if (InContext)
            {
                if (linesDirty) RebuildContextLines(fonts, width);
                if (context == null)
                {
                    ImGui.TextDisabled("Reading...");
                    return;
                }
                painter.Paint(lines, resultMessages, fonts, width, alpha, true);
                if (contextScroll && lines.Count > 0)
                {
                    contextScroll = false;
                    var at = lines.FindIndex(l => l.Kind == LineKind.Message && l.Layout != null && ReferenceEquals(l.Layout.Message, painter.Highlight));
                    if (at >= 0) ImGui.SetScrollY(Math.Max(0, at * fonts.LineHeight - ImGui.GetWindowHeight() * 0.4f));
                }
                return;
            }
            if (linesDirty) RebuildLines(fonts, width);
            if (results == null || results.Count == 0)
            {
                ImGui.TextDisabled(results == null ? "Type something and press Enter." : "Nothing found.");
                return;
            }
            painter.Paint(lines, resultMessages, fonts, width, alpha, true);
            if (painter.ClickedMessage is { } clicked) ShowContext(clicked);
        }
        finally
        {
            ImGui.PopStyleVar();
            ImGui.EndChild();
        }
    }

    private void RebuildLines(in FontSet fonts, float width)
    {
        linesDirty = false;
        lines.Clear();
        resultMessages.Clear();
        layouts.Clear();
        if (results == null) return;
        var style = ui.Style;
        string? lastDay = null;
        foreach (var hit in results)
        {
            var m = hit.Message;
            resultMessages.Add(m);
            AddDay(m, ref lastDay);
            var L = layouts.BuildUncached(m, false, style, fonts, width, hit.MatchStart, hit.MatchLength);
            for (var l = 0; l < L.LineCount; l++) lines.Add(new VisualLine { Kind = LineKind.Message, Layout = L, Line = l });
        }
    }

    private void RebuildContextLines(in FontSet fonts, float width)
    {
        if (context == null) return; // still reading: rebuild when it arrives
        linesDirty = false;
        lines.Clear();
        resultMessages.Clear();
        layouts.Clear();
        var style = ui.Style;
        string? lastDay = null;
        foreach (var m in context)
        {
            resultMessages.Add(m);
            AddDay(m, ref lastDay);
            var L = layouts.BuildUncached(m, false, style, fonts, width, -1, 0);
            for (var l = 0; l < L.LineCount; l++) lines.Add(new VisualLine { Kind = LineKind.Message, Layout = L, Line = l });
        }
    }

    private void AddDay(ChatMessage m, ref string? lastDay)
    {
        var day = m.Time.ToLocalTime().ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture);
        if (day == lastDay) return;
        lastDay = day;
        lines.Add(new VisualLine { Kind = LineKind.Day, Label = day });
    }

    public void Dispose()
    {
        Cancel();
        LeaveContext();
    }
}
