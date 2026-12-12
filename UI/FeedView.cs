// Virtualised feed: rows -> visual lines -> ImGuiListClipper; auto-scroll; jump button. See docs/dev/DESIGN.md §7.3.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using PrimeChat.Contracts;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

internal enum LineKind : byte { Message, Fold, Day, Unread }

/// <summary>One visual line of the feed. All lines have the same height, so the clipper can skip what is off screen.</summary>
internal struct VisualLine
{
    public LineKind Kind;
    /// <summary>Message lines: the layout and the line number inside it.</summary>
    public MessageLayout? Layout;
    public int Line;
    /// <summary>Fold / day / unread lines: the text.</summary>
    public string? Label;
    /// <summary>Fold lines: key (Id of the run's first message), first message index, run length, category, expanded state.</summary>
    public long FoldKey;
    public int First;
    public int Count;
    public SpamCategory Category;
    public bool Expanded;
}

/// <summary>
/// Draws a list of visual lines with ImGuiListClipper: text runs through the draw list (no per-frame strings), one
/// invisible button per visible link run (hover tooltip, click, right-click / Select menu) and one per visible line
/// (message menu; only the first line of a message is a gamepad-nav stop). Shared by the feed and the search results.
/// </summary>
internal sealed class LinePainter
{
    private readonly ChatUi ui;
    private readonly LinkInteraction links;
    private readonly List<int> foldScratch = new();
    private readonly TextSelection selection = new();
    private LinkInfo? hoveredLink;
    private LinkInfo? nextHoveredLink;
    private long hoveredKey;
    private long nextHoveredKey;
    private bool dragMoved;
    private float dragStartX, dragStartY;
    private int visibleFirstMsg = int.MaxValue;
    private int visibleLastMsg = -1;
    private int visibleLastLen;
    private float feedTopY, feedBottomY;

    public LinePainter(ChatUi ui, LinkInteraction? links = null)
    {
        this.ui = ui;
        this.links = links ?? ui.Links;
    }

    public bool HasSelection => selection.HasSelection;

    public void ClearSelection()
    {
        selection.Clear();
        dragMoved = false;
    }

    public string SelectedText(List<VisualLine> lines)
    {
        if (!selection.HasSelection || lines.Count == 0) return "";
        selection.Normalized(out var s, out var e);
        var startLine = Math.Clamp(s.Line, 0, lines.Count - 1);
        var endLine = Math.Clamp(e.Line, 0, lines.Count - 1);
        if (endLine < startLine) return "";
        var slice = new List<string>(endLine - startLine + 1);
        for (var i = startLine; i <= endLine; i++) slice.Add(LinePlainText(lines[i]));
        return TextSelection.Extract(slice, new TextPos(s.Line - startLine, s.Char), new TextPos(e.Line - startLine, e.Char));
    }

    /// <summary>Fold key clicked this frame (0 = none).</summary>
    public long ClickedFold { get; private set; }

    /// <summary>Message whose line was left-clicked with the mouse this frame (search results: show it in context).</summary>
    public ChatMessage? ClickedMessage { get; private set; }

    /// <summary>Draw emote lines a little dimmer (set per frame by the owner).</summary>
    public bool DimEmotes { get; set; }

    /// <summary>Message drawn with a highlight behind every line (the hit in a context view); null = none.</summary>
    public ChatMessage? Highlight { get; set; }

    /// <summary>Display options used for resolving fold members in tooltips.</summary>
    public DisplayOptions? Options { get; set; }

    /// <param name="messages">The message list fold lines index into (for fold tooltips); may be null.</param>
    /// <param name="idsByIndex">Use the line index for ImGui ids (search results: messages from history have Id 0).</param>
    public void Paint(List<VisualLine> lines, IReadOnlyList<ChatMessage>? messages, in FontSet fonts, float width, float alpha, bool idsByIndex)
    {
        ClickedFold = 0;
        ClickedMessage = null;
        nextHoveredLink = null;
        nextHoveredKey = 0;
        visibleFirstMsg = int.MaxValue;
        visibleLastMsg = -1;
        visibleLastLen = 0;
        var winPos = ImGui.GetWindowPos();
        feedTopY = winPos.Y;
        feedBottomY = winPos.Y + ImGui.GetWindowSize().Y;
        if (lines.Count == 0)
        {
            if (selection.Dragging && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) selection.End();
            return;
        }

        var dl = ImGui.GetWindowDrawList();
        var lineH = fonts.LineHeight;
        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(lines.Count, lineH);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    if (i < 0 || i >= lines.Count) continue;
                    DrawLine(dl, lines, i, messages, fonts, width, alpha, idsByIndex);
                }
            }
        }
        finally
        {
            clipper.End();
            clipper.Destroy();
        }
        if (selection.Dragging)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                selection.End();
                if (!dragMoved) selection.Clear();
            }
            else if (visibleLastMsg >= visibleFirstMsg)
            {
                var mp = ImGui.GetMousePos();
                if (mp.Y < feedTopY) selection.Update(visibleFirstMsg, 0);
                else if (mp.Y >= feedBottomY) selection.Update(visibleLastMsg, visibleLastLen);
            }
        }
        else if (selection.HasSelection && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            selection.Clear();
        }
        hoveredLink = nextHoveredLink;
        hoveredKey = nextHoveredKey;
    }

    private void DrawLine(ImDrawListPtr dl, List<VisualLine> lines, int i, IReadOnlyList<ChatMessage>? messages,
                          in FontSet fonts, float width, float alpha, bool idsByIndex)
    {
        var line = lines[i];
        var p = ImGui.GetCursorScreenPos();
        var lineH = fonts.LineHeight;
        var w = Math.Max(1f, width);

        switch (line.Kind)
        {
            case LineKind.Message when line.Layout != null:
                DrawMessageLine(dl, lines, line, i, p, fonts, w, alpha, idsByIndex);
                break;

            case LineKind.Fold:
            {
                ImGui.PushID((nint)(line.FoldKey != 0 ? line.FoldKey : -(i + 1)));
                if (ImGui.InvisibleButton("##fold", new Vector2(w, lineH))) ClickedFold = line.FoldKey;
                var hovered = ImGui.IsItemHovered() || ImGui.IsItemFocused();
                ImGui.PopID();
                if (hovered)
                {
                    dl.AddRectFilled(p, p + new Vector2(w, lineH), Theme.MulAlpha(Theme.HoverBg, alpha));
                    if (ImGui.IsItemHovered() && messages != null && !line.Expanded) FoldTooltip(messages, line);
                }
                var col = Theme.MulAlpha(Theme.Pack(hovered ? Theme.Accent : Theme.Muted), alpha);
                var s = fonts.SmallSize;
                var cy = p.Y + lineH * 0.5f;
                var x0 = p.X + s * 0.4f;
                if (line.Expanded)
                    dl.AddTriangleFilled(new Vector2(x0, cy - s * 0.2f), new Vector2(x0 + s * 0.5f, cy - s * 0.2f), new Vector2(x0 + s * 0.25f, cy + s * 0.25f), col);
                else
                    dl.AddTriangleFilled(new Vector2(x0, cy - s * 0.28f), new Vector2(x0, cy + s * 0.28f), new Vector2(x0 + s * 0.42f, cy), col);
                ImGui.AddText(dl, fonts.Small, fonts.SmallSize, new Vector2(p.X + s * 1.2f, p.Y + fonts.YOffset(FontRole.Small)), col, line.Label ?? "");
                break;
            }

            case LineKind.Day:
            {
                // the game's heading look: gold label, rules fading out away from it
                var label = line.Label ?? "";
                var tw = ImGui.CalcTextSizeA(fonts.Small, fonts.SmallSize, float.MaxValue, 0, label, out _).X;
                var col = Theme.MulAlpha(Theme.Pack(Theme.WithAlpha(Theme.Divider, 0.85f)), alpha);
                var cx = p.X + w * 0.5f;
                var cy = p.Y + lineH * 0.5f;
                var pad = fonts.SmallSize * 0.6f;
                Theme.FadeLine(dl, p.X, cx - tw * 0.5f - pad, cy, Theme.Divider, 0f, 0.5f * alpha, Theme.Scale);
                Theme.FadeLine(dl, cx + tw * 0.5f + pad, p.X + w, cy, Theme.Divider, 0.5f * alpha, 0f, Theme.Scale);
                ImGui.AddText(dl, fonts.Small, fonts.SmallSize, new Vector2(cx - tw * 0.5f, p.Y + fonts.YOffset(FontRole.Small)), col, label);
                ImGui.Dummy(new Vector2(w, lineH));
                break;
            }

            case LineKind.Unread:
            {
                // amber rule growing toward a "New" label on the right (the game's active-tab amber)
                var label = line.Label ?? "New";
                var tw = ImGui.CalcTextSizeA(fonts.Small, fonts.SmallSize, float.MaxValue, 0, label, out _).X;
                var col = Theme.MulAlpha(Theme.Pack(Theme.Marker), alpha);
                var cy = p.Y + lineH * 0.5f;
                Theme.FadeLine(dl, p.X, p.X + w - tw - fonts.SmallSize * 0.5f, cy, Theme.Marker, 0.1f * alpha, 0.9f * alpha, Math.Max(1f, Theme.Scale));
                ImGui.AddText(dl, fonts.Small, fonts.SmallSize, new Vector2(p.X + w - tw, p.Y + fonts.YOffset(FontRole.Small)), col, label);
                ImGui.Dummy(new Vector2(w, lineH));
                break;
            }

            default:
                ImGui.Dummy(new Vector2(w, lineH));
                break;
        }
    }

    private void DrawMessageLine(ImDrawListPtr dl, List<VisualLine> allLines, VisualLine line, int index, Vector2 p, in FontSet fonts, float w, float alpha, bool idsByIndex)
    {
        var L = line.Layout!;
        var m = L.Message;
        var lineH = fonts.LineHeight;
        var key = idsByIndex || m.Id == 0 ? -(index - line.Line + 1L) : m.Id;
        var from = L.LineStart[line.Line];
        var to = L.LineStart[line.Line + 1];
        var lineChars = CountLineChars(L, from, to);
        if (index < visibleFirstMsg) visibleFirstMsg = index;
        if (index > visibleLastMsg) { visibleLastMsg = index; visibleLastLen = lineChars; }

        // backgrounds
        if (L.Mention) dl.AddRectFilled(p, p + new Vector2(w, lineH), Theme.MulAlpha(Theme.MentionBg, alpha));
        if (Highlight != null && ReferenceEquals(Highlight, m)) dl.AddRectFilled(p, p + new Vector2(w, lineH), Theme.MulAlpha(Theme.MatchBg, alpha * 0.6f));
        if (hoveredKey != 0 && hoveredKey == key)
            dl.AddRectFilled(p, p + new Vector2(w, lineH), Theme.MulAlpha(Theme.HoverBg, alpha));
        if (selection.LineSpan(index, lineChars, out var selA, out var selB))
        {
            var selCol = Theme.MulAlpha(Theme.Pack(Theme.Accent), alpha * 0.35f);
            var c = 0;
            for (var r = from; r < to; r++)
            {
                ref var run = ref L.Runs[r];
                if (string.IsNullOrEmpty(run.Text)) continue;
                var len = run.Text.Length;
                var ovA = Math.Max(c, selA);
                var ovB = Math.Min(c + len, selB);
                if (ovB > ovA)
                {
                    var x0 = p.X + run.X + SliceWidth(run, ovA - c, fonts);
                    var x1 = p.X + run.X + SliceWidth(run, ovB - c, fonts);
                    dl.AddRectFilled(new Vector2(x0, p.Y), new Vector2(x1, p.Y + lineH), selCol);
                }
                c += len;
            }
        }
        if (DimEmotes && m.Channel is ChatChannel.CustomEmote or ChatChannel.StandardEmote) alpha *= 0.72f;

        // text
        // a colour the player picked for their own say or tell lines, or for this tell partner, replaces the channel colour
        var own = ui.Own.For(m);
        var channelCol = own.HasValue ? Theme.PackRgba(own.Value | 0xFF) : ui.ChannelU32(m.Channel);
        var mutedCol = Theme.Pack(Theme.Muted);
        for (var r = from; r < to; r++)
        {
            ref var run = ref L.Runs[r];
            var col = run.ColourKind switch
            {
                RunColour.Explicit => run.Colour,
                RunColour.Muted => mutedCol,
                RunColour.Role => own.HasValue ? channelCol : run.Colour, // the picked colour wins (Core.PartyTags.NameColour)
                _ => channelCol,
            };
            col = Theme.MulAlpha(col, alpha);
            if (run.Icon != 0)
            {
                // a party member's job icon (Core.PartyTags), the regular text size; nothing while the texture loads
                if (ui.Host.TryGetIcon(run.Icon, false, out var tex, out _))
                {
                    var side = fonts.RegularSize;
                    var at = new Vector2(p.X + run.X, p.Y + fonts.YOffset(FontRole.Regular));
                    dl.AddImage(tex, at, at + new Vector2(side, side), Vector2.Zero, Vector2.One, Theme.MulAlpha(0xFFFFFFFFu, alpha));
                }
                continue;
            }
            if (run.FontIcon != 0)
            {
                if (ui.Host.TryGetFontIcon(run.FontIcon, out var tex, out var uv0, out var uv1, out var asp))
                {
                    var side = fonts.RegularSize;
                    var at = new Vector2(p.X + run.X, p.Y + fonts.YOffset(FontRole.Regular));
                    dl.AddImage(tex, at, at + new Vector2(side * asp, side), uv0, uv1, Theme.MulAlpha(0xFFFFFFFFu, alpha));
                }
                continue;
            }
            var pos = new Vector2(p.X + run.X, p.Y + fonts.YOffset(run.Font));
            if (run.Match) dl.AddRectFilled(new Vector2(p.X + run.X, p.Y), new Vector2(p.X + run.X + run.W, p.Y + lineH), Theme.MatchBg);
            var vtx = run.Style != MarkStyle.None ? MarkDraw.VertexCount(dl) : 0;
            ImGui.AddText(dl, fonts.Font(run.Font), fonts.Size(run.Font), pos, col, run.Text);
            if (run.Style != MarkStyle.None) MarkDraw.After(dl, vtx, run.Style, pos, fonts.Size(run.Font), TrimmedWidth(run, fonts), col);
            if (run.Link != null && ReferenceEquals(run.Link, hoveredLink))
            {
                var uy = p.Y + fonts.YOffset(run.Font) + fonts.Size(run.Font) + 1f;
                var tw = run.W;
                if (r == to - 1 || !ReferenceEquals(L.Runs[r + 1].Link, run.Link)) tw = TrimmedWidth(run, fonts);
                dl.AddLine(new Vector2(pos.X, uy), new Vector2(pos.X + tw, uy), col, Math.Max(1f, Theme.Scale));
            }
        }

        ImGui.PushID((nint)(key * 1024 + Math.Min(line.Line, 1023)));
        try
        {
            // one button per link span on this line (submitted first: the first hovered item wins)
            var linkInteracted = false;
            var r = from;
            while (r < to)
            {
                var link = L.Runs[r].Link;
                if (link == null || link.Kind == LinkKind.None) { r++; continue; }
                var start = r;
                var x0 = L.Runs[r].X;
                var x1 = x0 + L.Runs[r].W;
                while (r + 1 < to && ReferenceEquals(L.Runs[r + 1].Link, link)) { r++; x1 = L.Runs[r].X + L.Runs[r].W; }
                r++;
                ImGui.SetCursorScreenPos(new Vector2(p.X + x0, p.Y));
                ImGui.PushID((nint)start);
                var clicked = ImGui.InvisibleButton("##l", new Vector2(Math.Max(1f, x1 - x0), lineH));
                var hovered = ImGui.IsItemHovered();
                var focused = ImGui.IsItemFocused();
                if (hovered) linkInteracted = true;
                if (hovered || (focused && ui.NavVisible)) nextHoveredLink = link;
                if (hovered || (focused && ui.NavVisible && ui.PadMode)) links.Tooltip(link, m, fromPad: !hovered);
                if (clicked) links.Click(link, m);
                else if (ImGui.IsItemClicked(ImGuiMouseButton.Right) || (focused && ui.ContextPressed)) links.Context(link, m);
                ImGui.PopID();
            }

            // the line itself (message menu); only the first line of a message is a nav stop
            ImGui.SetCursorScreenPos(p);
            var noNav = line.Line != 0;
            if (noNav) ImGuiP.PushItemFlag(ImGuiItemFlags.NoNav, true);
            var lineClicked = ImGui.InvisibleButton("##m", new Vector2(w, lineH));
            if (noNav) ImGuiP.PopItemFlag();
            ImGui.SetItemAllowOverlap();
            var lineHovered = ImGui.IsItemHovered();
            var lineFocused = ImGui.IsItemFocused();
            var mp = ImGui.GetMousePos();
            if (ImGui.IsItemActivated() && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !linkInteracted)
            {
                selection.Begin(index, HitChar(L, from, to, p.X, mp.X, fonts));
                dragMoved = false;
                dragStartX = mp.X;
                dragStartY = mp.Y;
            }
            if (selection.Dragging && ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (!dragMoved && (MathF.Abs(mp.X - dragStartX) > 3f || MathF.Abs(mp.Y - dragStartY) > 3f))
                    dragMoved = true;
                if (mp.Y >= p.Y && mp.Y < p.Y + lineH)
                    selection.Update(index, HitChar(L, from, to, p.X, mp.X, fonts));
            }
            if (lineHovered || (lineFocused && ui.NavVisible)) nextHoveredKey = key;
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right) || (lineFocused && ui.ContextPressed) || (lineClicked && ui.PadMode))
                links.Context(null, m, selection.HasSelection ? SelectedText(allLines) : null);
            else if (lineClicked && !dragMoved) ClickedMessage = m;
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private static string LinePlainText(in VisualLine line)
    {
        if (line.Kind != LineKind.Message || line.Layout == null) return line.Label ?? "";
        var L = line.Layout;
        var from = L.LineStart[line.Line];
        var to = L.LineStart[line.Line + 1];
        var sb = new System.Text.StringBuilder();
        for (var r = from; r < to; r++)
            if (!string.IsNullOrEmpty(L.Runs[r].Text)) sb.Append(L.Runs[r].Text);
        return sb.ToString();
    }

    private static int CountLineChars(MessageLayout L, int from, int to)
    {
        var n = 0;
        for (var r = from; r < to; r++)
            if (!string.IsNullOrEmpty(L.Runs[r].Text)) n += L.Runs[r].Text.Length;
        return n;
    }

    private static float SliceWidth(in Run run, int charCount, in FontSet fonts)
    {
        if (charCount <= 0 || string.IsNullOrEmpty(run.Text)) return 0f;
        if (charCount >= run.Text.Length) return run.W;
        return ImGui.CalcTextSizeA(fonts.Font(run.Font), fonts.Size(run.Font), float.MaxValue, 0, new ImU8String(run.Text.AsSpan(0, charCount)), out _).X;
    }

    private static int HitChar(MessageLayout L, int from, int to, float lineX, float mouseX, in FontSet fonts)
    {
        var total = 0;
        for (var r = from; r < to; r++)
        {
            ref var run = ref L.Runs[r];
            if (string.IsNullOrEmpty(run.Text)) continue;
            var len = run.Text.Length;
            var rx0 = lineX + run.X;
            var rx1 = rx0 + run.W;
            if (mouseX <= rx0) return total;
            if (mouseX >= rx1) { total += len; continue; }
            var target = mouseX - rx0;
            int lo = 0, hi = len;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) >> 1;
                var w = SliceWidth(run, mid, fonts);
                if (w <= target) lo = mid;
                else hi = mid - 1;
            }
            if (lo < len)
            {
                var w0 = SliceWidth(run, lo, fonts);
                var w1 = SliceWidth(run, lo + 1, fonts);
                if (target - w0 > (w1 - w0) * 0.5f) lo++;
            }
            return total + lo;
        }
        return total;
    }

    private static float TrimmedWidth(in Run run, in FontSet fonts)
    {
        var t = run.Text.AsSpan().TrimEnd(' ');
        if (t.Length == run.Text.Length) return run.W;
        return ImGui.CalcTextSizeA(fonts.Font(run.Font), fonts.Size(run.Font), float.MaxValue, 0, new ImU8String(t), out _).X;
    }

    private void FoldTooltip(IReadOnlyList<ChatMessage> messages, in VisualLine line)
    {
        PrimeTheme.BeginTooltip();
        try
        {
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
            var n = Math.Min(3, line.Count);
            RowBuilder.FoldMembers(messages, Options ?? new DisplayOptions(),
                new DisplayRow(RowKind.FoldSummary, line.First, n, false, line.Category, default), foldScratch);
            if (foldScratch.Count > 0)
            {
                foreach (var idx in foldScratch)
                    if ((uint)idx < (uint)messages.Count) ImGui.TextUnformatted(messages[idx].PlainText);
            }
            else
            {
                for (var k = 0; k < n; k++)
                {
                    var idx = line.First + k;
                    if (idx < 0 || idx >= messages.Count) break;
                    ImGui.TextUnformatted(messages[idx].PlainText);
                }
            }
            if (line.Count > n) ImGui.TextColored(Theme.Muted, $"... and {line.Count - n} more. Click to show them.");
            else ImGui.TextColored(Theme.Muted, "Click to show them.");
            ImGui.PopTextWrapPos();
        }
        finally
        {
            PrimeTheme.EndTooltip();
        }
    }
}

/// <summary>The live feed of one tab.</summary>
internal sealed class FeedView
{
    private readonly ChatUi ui;
    private readonly List<ChatMessage> msgs = new();
    private readonly List<DisplayRow> rows = new();
    private readonly List<VisualLine> lines = new();
    /// <summary>Opened folds per tab (kept while switching tabs; the current tab's set is 'expanded').</summary>
    private readonly Dictionary<string, HashSet<long>> expandedByTab = new();
    private HashSet<long> expanded = new();
    private readonly LayoutCache cache = new();
    /// <summary>Quick filter: the lines of the tab that contain this text (sender or message); "" = off.</summary>
    private string filter = "";
    private readonly List<ChatMessage> filtered = new();
    private readonly LinePainter painter;

    private readonly RowStream stream = new();
    /// <summary>Index into 'lines' of the first line of each row (parallel to 'rows').</summary>
    private readonly List<int> rowLine = new();
    private readonly Dictionary<DateOnly, string> dayLabels = new();
    private readonly Dictionary<(SpamCategory, int), string> foldLabels = new();
    private DisplayOptions? options;
    private string? optionsTab;
    private int optionsVersion = -1;
    private bool streamOk;

    private string? tabId;
    private long seenVersion = -1;
    private long seenEpoch = -1;
    private bool rowsDirty = true;
    /// <summary>Time one frame may spend re-measuring old layouts after a width or display change.</summary>
    private const int RefreshBudgetMs = 4;
    private int refreshGen = -1;
    private string? refreshTab;
    private bool linesDirty = true;
    private int rowsSettingsVersion = -1;
    private bool lastTagSetting;
    private long markerId;
    private bool wantMarkerScroll;
    private bool forceMarkerScroll;
    private int stickFrames;
    private bool followTail = true;
    private float pendingScroll;
    private bool pendingTop;
    private bool pendingPage;
    private int pageDir;
    private long tailSeenId;
    private int newCount;
    private float viewHeight;
    private int layoutWidthKey = -1;
    private float layoutWidth;

    public FeedView(ChatUi ui, LinkInteraction? links = null)
    {
        this.ui = ui;
        painter = new LinePainter(ui, links);
    }

    /// <summary>True while the newest line is in view (auto-scroll on).</summary>
    public bool AtBottom => followTail;

    /// <summary>Messages that arrived while scrolled up.</summary>
    public int NewCount => newCount;

    /// <summary>The list rows index into: the tab's messages, or the filtered ones while the quick filter is on.</summary>
    private List<ChatMessage> View => filter.Length > 0 ? filtered : msgs;

    public string Filter => filter;

    public bool ContainsMessage(long id)
    {
        for (var i = msgs.Count - 1; i >= 0; i--)
            if (msgs[i].Id == id) return true;
        return false;
    }

    /// <summary>Quick filter (session only, this feed only). "" turns it off.</summary>
    public void SetFilter(string text)
    {
        var f = (text ?? "").Trim();
        if (f == filter) return;
        filter = f;
        rowsDirty = true;
        stickFrames = 3;
        followTail = true;
    }

    private void RebuildFiltered()
    {
        filtered.Clear();
        foreach (var m in msgs)
            if (m.PlainText.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || m.SenderDisplay.Contains(filter, StringComparison.OrdinalIgnoreCase))
                filtered.Add(m);
    }

    /// <summary>Scrolls to the "New" marker of this visit, if there is one. False when there is none.</summary>
    public bool ScrollToMarker()
    {
        if (markerId == 0 || lines.FindIndex(l => l.Kind == LineKind.Unread) < 0) return false;
        wantMarkerScroll = true;
        forceMarkerScroll = true;
        return true;
    }

    /// <summary>Called when a tab becomes visible: remembers where its unread part starts, scrolls to it or to the bottom.</summary>
    public void BeginVisit(string id, long firstUnreadId)
    {
        if (id != tabId)
        {
            filter = ""; // the quick filter belongs to one tab visit
            painter.ClearSelection();
        }
        tabId = id;
        seenVersion = -1;
        seenEpoch = -1;
        rowsDirty = true;
        if (!expandedByTab.TryGetValue(id, out var set))
        {
            if (expandedByTab.Count > 64) expandedByTab.Clear();
            set = new HashSet<long>();
            expandedByTab[id] = set;
        }
        expanded = set;
        markerId = firstUnreadId;
        wantMarkerScroll = firstUnreadId != 0;
        stickFrames = 3;
        followTail = true;
        newCount = 0;
        // Opened at the "new" marker: only the lines from the marker on are new (the jump button counts those).
        tailSeenId = firstUnreadId != 0 ? firstUnreadId - 1 : 0;
    }

    public void ScrollPage(int dir) { pendingPage = true; pageDir = dir; }
    public void ScrollTop() => pendingTop = true;
    public void ScrollBottom() { stickFrames = 3; followTail = true; }
    public void ScrollBy(float px) => pendingScroll += px;

    /// <summary>Drops cached layouts (settings that change wrapping were edited).</summary>
    public void Invalidate() { rowsDirty = true; linesDirty = true; }

    public void Draw(TabDefinition tab, Vector2 size, in FontSet fonts, float alpha)
    {
        if (tab.Id != tabId) BeginVisit(tab.Id, ui.Host.Store.FirstUnreadId(tab.Id));

        var visible = ImGui.BeginChild("##feed", size, false, ImGuiWindowFlags.AlwaysVerticalScrollbar | ImGuiWindowFlags.NavFlattened);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 0));
        try
        {
            if (!visible) return;
            var effFonts = tab.FontSizePx >= 12f ? fonts.ScaledTo(tab.FontSizePx) : fonts;
            DrawInner(tab, effFonts, alpha);
        }
        finally
        {
            ImGui.PopStyleVar();
            ImGui.EndChild();
        }
    }

    private void DrawInner(TabDefinition tab, in FontSet fonts, float alpha)
    {
        var host = ui.Host;
        var store = host.Store;
        var settings = host.Settings;
        var width = ImGui.GetContentRegionAvail().X;
        viewHeight = ImGui.GetWindowSize().Y;
        var lineH = fonts.LineHeight;

        // ---- data -> rows -> lines (only when something changed)
        // While the window is being resized (mouse held) keep the old wrapping: re-wrapping thousands of messages every
        // frame of a drag would stutter. The new width is applied when the mouse is released.
        var widthKey = (int)(width / 8f);
        if (widthKey != layoutWidthKey && lines.Count > 0 && ImGui.IsMouseDown(ImGuiMouseButton.Left)) width = layoutWidth;
        else { layoutWidthKey = widthKey; layoutWidth = width; }
        // Fonts drop every layout; width, display flags and mentions keep the old ones as stale and re-measure a few per
        // frame (RebuildLines), so a resize or a toggle never re-measures a whole feed in one frame.
        var fontKey = HashCode.Combine(host.FontGeneration, (int)(fonts.RegularSize * 10), (int)(fonts.BoldSize * 10), (int)(fonts.SmallSize * 10));
        var softKey = HashCode.Combine(layoutWidthKey, ui.Style.FlagsKey, ui.Style.MentionKey);
        if (cache.Validate(fontKey, softKey, store.Capacity)) linesDirty = true;
        // Only this tab's feed matters: a line in another channel changes nothing here. New lines at the end are
        // appended (rows and lines for the new messages only); a full rebuild happens on trim, tab/settings changes,
        // fold clicks and tab visits.
        var sync = store.SyncFeed(tab.Id, msgs, ref seenVersion, ref seenEpoch);
        if (sync == FeedSync.Replaced) rowsDirty = true;
        if (rowsSettingsVersion != ui.SettingsVersion) { rowsSettingsVersion = ui.SettingsVersion; rowsDirty = true; }
        if (lastTagSetting != tab.ShowChannelTag) { lastTagSetting = tab.ShowChannelTag; linesDirty = true; }
        if (filter.Length > 0 && (sync != FeedSync.Unchanged || rowsDirty))
        {
            // filtering: a full (small) rebuild instead of incremental appends
            RebuildFiltered();
            rowsDirty = true;
        }

        if (rowsDirty)
        {
            rowsDirty = false;
            BuildAllRows(tab, settings);
            linesDirty = true;
        }
        else if (sync == FeedSync.Appended)
        {
            if (!streamOk || !stream.Append(msgs))
            {
                BuildAllRows(tab, settings);
                linesDirty = true;
            }
            else if (!linesDirty)
            {
                RebuildLines(tab, fonts, width, stream.FirstChangedRow);
            }
        }
        if (linesDirty)
        {
            linesDirty = false;
            RebuildLines(tab, fonts, width, 0);
        }

        // ---- scrolling
        var scrollY = ImGui.GetScrollY();
        var maxY = ImGui.GetScrollMaxY();
        var atBottom = scrollY >= maxY - lineH * 0.5f;
        if (stickFrames > 0) atBottom = true;
        if (pendingTop)
        {
            pendingTop = false;
            ImGui.SetScrollY(0);
            atBottom = false;
            stickFrames = 0;
        }
        if (pendingPage)
        {
            pendingPage = false;
            var page = Math.Max(lineH, viewHeight - lineH * 2);
            var target = Math.Clamp(scrollY + pageDir * page, 0, maxY);
            ImGui.SetScrollY(target);
            atBottom = target >= maxY - lineH * 0.5f;
            stickFrames = 0;
        }
        if (Math.Abs(pendingScroll) > 0.5f)
        {
            var target = Math.Clamp(scrollY + pendingScroll, 0, maxY);
            pendingScroll = 0;
            ImGui.SetScrollY(target);
            atBottom = target >= maxY - lineH * 0.5f;
            stickFrames = 0;
        }
        if (wantMarkerScroll && lines.Count > 0)
        {
            wantMarkerScroll = false;
            var idx = lines.FindIndex(l => l.Kind == LineKind.Unread);
            if (idx >= 0 && (forceMarkerScroll || (lines.Count - idx) * lineH > viewHeight))
            {
                ImGui.SetScrollY(Math.Max(0, idx * lineH - lineH));
                atBottom = false;
                stickFrames = 0;
            }
        }
        forceMarkerScroll = false;
        followTail = atBottom;

        // ---- draw
        if (lines.Count == 0)
            ImGui.TextColored(Theme.Muted, filter.Length > 0 ? "No line in this tab contains \"" + filter + "\"."
                : msgs.Count == 0 ? "Nothing here yet: messages for this tab appear as they arrive." : "Everything here is hidden by the spam settings.");
        painter.DimEmotes = settings.DimEmotes;
        painter.Options = options;
        painter.Paint(lines, View, fonts, width, alpha, false);
        if (painter.HasSelection && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
            && !ui.Input.Active && ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.C, false))
        {
            var sel = painter.SelectedText(lines);
            if (sel.Length > 0)
            {
                ImGui.SetClipboardText(sel);
                ui.SetStatus("Copied selection.", StatusKind.Info);
            }
        }
        if (painter.ClickedFold != 0)
        {
            if (!expanded.Remove(painter.ClickedFold)) expanded.Add(painter.ClickedFold);
            rowsDirty = true;
        }

        if (followTail)
        {
            ImGui.SetScrollHereY(1f);
            if (stickFrames > 0) stickFrames--;
            if (msgs.Count > 0) tailSeenId = msgs[^1].Id;
            newCount = 0;
            if (ui.WindowVisible && store.UnreadCount(tab.Id) > 0) store.MarkRead(tab.Id);
        }
        else
        {
            newCount = 0;
            for (var k = msgs.Count - 1; k >= 0 && msgs[k].Id > tailSeenId && newCount < 999; k--) newCount++;
            DrawJumpButton(fonts);
        }
    }

    private void DrawJumpButton(in FontSet fonts)
    {
        // a game-styled small button floating at the feed's bottom right; the leading spaces leave room for the arrow
        var label = "    " + (newCount > 0 ? ui.JumpLabel(newCount) : "Newest") + "##jump";
        var size = PrimeTheme.ButtonSize(label, ButtonKind.Small);
        var pad = ImGui.GetStyle().FramePadding;
        var winPos = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();
        var scrollbar = ImGui.GetStyle().ScrollbarSize;
        var pos = new Vector2(winPos.X + winSize.X - size.X - scrollbar - pad.X * 2, winPos.Y + winSize.Y - size.Y - pad.Y * 2);
        ImGui.SetCursorScreenPos(pos);
        ImGui.PushStyleColor(ImGuiCol.Text, newCount > 0 ? PrimeColors.TextBright : PrimeColors.Text);
        var clicked = PrimeTheme.SmallButton(label);
        ImGui.PopStyleColor();
        var dl = ImGui.GetWindowDrawList();
        var col = Theme.Pack(newCount > 0 ? Theme.Marker : Theme.Muted);
        var arrow = Math.Min(size.Y * 0.5f, fonts.RegularSize * 0.6f);
        var cx = pos.X + 6f * Theme.Scale + arrow * 0.5f;
        var cy = pos.Y + size.Y * 0.5f;
        dl.AddTriangleFilled(new Vector2(cx - arrow * 0.45f, cy - arrow * 0.25f), new Vector2(cx + arrow * 0.45f, cy - arrow * 0.25f), new Vector2(cx, cy + arrow * 0.35f), col);
        PrimeTheme.Tooltip("Jump to the newest message (Ctrl+End, or R3 in controller mode)");
        if (clicked) ScrollBottom();
    }

    /// <summary>All rows from scratch (the stream is reset so later appends continue from here).</summary>
    private void BuildAllRows(TabDefinition tab, ChatSettings settings)
    {
        if (options == null || optionsTab != tab.Id || optionsVersion != ui.SettingsVersion)
        {
            options = settings.ToDisplayOptions(tab, TimeZoneInfo.Local);
            optionsTab = tab.Id;
            optionsVersion = ui.SettingsVersion;
        }
        var view = View;
        stream.Reset(options, markerId, expanded, rows);
        streamOk = filter.Length == 0 && stream.Append(view);
        if (!streamOk) RowBuilder.Build(view, options, markerId, expanded, rows);
    }

    /// <summary>Re-creates the visual lines of rows[fromRow..] (lines of earlier rows are kept as they are).</summary>
    private void RebuildLines(TabDefinition tab, in FontSet fonts, float width, int fromRow)
    {
        if (fromRow <= 0 || rowLine.Count == 0)
        {
            fromRow = 0;
            lines.Clear();
            rowLine.Clear();
        }
        else
        {
            if (fromRow > rowLine.Count) fromRow = rowLine.Count;
            var cut = fromRow < rowLine.Count ? rowLine[fromRow] : lines.Count;
            if (cut < lines.Count) lines.RemoveRange(cut, lines.Count - cut);
            rowLine.RemoveRange(fromRow, rowLine.Count - fromRow);
        }
        var style = ui.Style;
        var tag = tab.ShowChannelTag;
        var msgs = View;
        // each tab refreshes for itself: the cache is shared, so "this tab has been brought up to the current generation" is tracked here
        var stale = refreshGen != cache.Generation || refreshTab != tab.Id;
        if (stale)
        {
            // newest rows first, within a time budget; the rest is drawn with its old wrapping until a later frame
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            var budget = System.Diagnostics.Stopwatch.Frequency * RefreshBudgetMs / 1000;
            var done = true;
            for (var r = rows.Count - 1; r >= 0; r--)
            {
                var row = rows[r];
                if (row.Kind != RowKind.Message || (uint)row.Index >= (uint)msgs.Count) continue;
                cache.Get(msgs[row.Index], row.ShowHeader, tag, style, fonts, width);
                if (System.Diagnostics.Stopwatch.GetTimestamp() - start > budget) { done = false; break; }
            }
            if (done) { refreshGen = cache.Generation; refreshTab = tab.Id; stale = false; }
            else linesDirty = true;
        }
        for (var r = fromRow; r < rows.Count; r++)
        {
            var row = rows[r];
            rowLine.Add(lines.Count);
            switch (row.Kind)
            {
                case RowKind.Message:
                {
                    if ((uint)row.Index >= (uint)msgs.Count) break;
                    var m = msgs[row.Index];
                    if (expanded.Contains(m.Id) && IsExpandedFoldStart(r))
                        lines.Add(new VisualLine { Kind = LineKind.Fold, FoldKey = m.Id, First = row.Index, Expanded = true, Label = "Fold these lines again" });
                    var L = stale ? cache.GetOrStale(m, row.ShowHeader, tag, style, fonts, width) : cache.Get(m, row.ShowHeader, tag, style, fonts, width);
                    for (var l = 0; l < L.LineCount; l++) lines.Add(new VisualLine { Kind = LineKind.Message, Layout = L, Line = l });
                    break;
                }
                case RowKind.FoldSummary:
                {
                    if ((uint)row.Index >= (uint)msgs.Count) break;
                    var key = msgs[row.Index].Id;
                    lines.Add(new VisualLine
                    {
                        Kind = LineKind.Fold, FoldKey = key, First = row.Index, Count = row.Count, Category = row.Category,
                        Label = CachedFoldLabel(row.Category, row.Count),
                    });
                    break;
                }
                case RowKind.DayDivider:
                    lines.Add(new VisualLine { Kind = LineKind.Day, Label = DayLabel(row.Day) });
                    break;
                case RowKind.UnreadMarker:
                    lines.Add(new VisualLine { Kind = LineKind.Unread, Label = "New" });
                    break;
            }
        }
    }

    private bool IsExpandedFoldStart(int rowIdx)
    {
        if (options is not { ApplySpam: true }) return false;
        var row = rows[rowIdx];
        if (row.Category == SpamCategory.None || !options.Spam.TryGetValue(row.Category, out var mode) || mode != SpamMode.Fold)
            return false;
        var min = Math.Max(2, options.FoldMinRun);
        var count = 0;
        for (var k = rowIdx; k < rows.Count; k++)
        {
            var r = rows[k];
            if (r.Kind != RowKind.Message || r.Category != row.Category) break;
            if (++count >= min) return true;
        }
        return false;
    }

    private string DayLabel(DateOnly day)
    {
        if (!dayLabels.TryGetValue(day, out var s))
        {
            if (dayLabels.Count > 512) dayLabels.Clear();
            s = day.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture); // same culture as the timestamps
            dayLabels[day] = s;
        }
        return s;
    }

    private string CachedFoldLabel(SpamCategory c, int n)
    {
        if (!foldLabels.TryGetValue((c, n), out var s))
        {
            if (foldLabels.Count > 4096) foldLabels.Clear();
            s = FoldLabel(c, n);
            foldLabels[(c, n)] = s;
        }
        return s;
    }

    internal static string FoldLabel(SpamCategory c, int n) => c switch
    {
        SpamCategory.Loot => $"{n} loot messages",
        SpamCategory.LootRolls => $"{n} loot rolls",
        SpamCategory.Combat => $"{n} combat lines",
        SpamCategory.Crafting => $"{n} crafting messages",
        SpamCategory.Gathering => $"{n} gathering messages",
        SpamCategory.Progress => $"{n} progress messages",
        SpamCategory.Emotes => $"{n} emotes",
        SpamCategory.Npc => $"{n} NPC lines",
        SpamCategory.LoginLogout => $"{n} login/logout notices",
        SpamCategory.Recruitment => $"{n} recruitment notices",
        _ => $"{n} folded messages",
    };
}
