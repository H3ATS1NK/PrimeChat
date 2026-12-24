// Channel picker, tell target, input text, input history, item-link chips. See docs/dev/DESIGN.md §7.5.
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

/// <summary>
/// The input box calls <see cref="TrySend"/> on Enter or controller confirmation.
/// The desktop window also requires an explicit send. Player menu actions do not use the chat sender.
/// </summary>
internal sealed class InputBar
{
    private const int MaxInputBytes = 2000; // the builder refuses > 500 bytes; the box allows more so nothing is silently cut

    private static readonly SendChannel[] AllChannels = (SendChannel[])Enum.GetValues(typeof(SendChannel));

    private readonly ChatUi ui;
    private readonly List<PendingItemLink> pending = new();
    private readonly List<PendingAutoTranslate> pendingAt = new();
    private readonly List<CompletionEntry> compResults = new();
    private readonly List<CommandEntry> cmdResults = new();
    private bool compOpen;
    private bool compIsCommand;
    private bool compFocusSearch;
    private int compStart;
    private int compLength;
    private string compQuery = "";
    private string compLastQuery = "";
    private uint? compGroup;
    private int compSelected;
    private bool compScrollToSelected; // the arrow keys moved the selection: bring it into view once
    private Vector2 compAnchorMin;
    private Vector2 compAnchorMax;
    private readonly ImGui.ImGuiInputTextCallbackPtrDelegate callback;
    private InputHistory history;

    private string text = "";
    private string tellTarget = "";
    private SendChannel channel = SendChannel.Say;
    private SendChannel lastLs = SendChannel.Ls1;
    private SendChannel lastCwls = SendChannel.Cwls1;
    private string? tabId;
    private string? tabPartner; // the shown tell tab's partner as last loaded

    internal SendChannel ActiveLinkshell => lastLs;
    internal SendChannel ActiveCrossLinkshell => lastCwls;

    // A channel key switches for one message, as the game's "Temporarily Switch Chat Mode" keys do (Core/GameChatKeys.cs):
    // where to go back to once the line is sent, or the box is left empty.
    private readonly TempChannel once = new();
    private long onceAt = long.MinValue / 2;
    private const long OnceSettleMs = 400; // the box may lose and regain the keyboard in the frames around the key

    /// <summary>
    /// A chat channel key (Prime Chat's window or the game's own key): switch to the channel and focus the box. For one
    /// message, then back to the channel from before; always (the game's "Switch Chat Mode" binds), or with the
    /// one-message setting off, the switch stays like a pick by hand. Nothing is sent.
    /// </summary>
    public void SetChannelFromKey(SendChannel c, bool always)
    {
        if (always || !ui.Host.Settings.ChannelKeysOneMessage || c == SendChannel.Tell)
        {
            SetChannel(c, null, true);
            return;
        }
        if (once.Active || c != channel)
        {
            once.Begin(channel, tellTarget);
            onceAt = Environment.TickCount64;
        }
        channel = c;
        NoteShellChannel(c);
        focusRequested = true;
        moveCursorToEnd = true;
    }

    private void GoBackAfterKey((SendChannel Channel, string TellTarget) back)
    {
        channel = back.Channel;
        tellTarget = back.TellTarget;
    }

    private void NoteShellChannel(SendChannel c)
    {
        if (c is >= SendChannel.Ls1 and <= SendChannel.Ls8) lastLs = c;
        else if (c is >= SendChannel.Cwls1 and <= SendChannel.Cwls8) lastCwls = c;
    }

    private bool focusRequested;
    private bool moveCursorToEnd;
    private bool active;
    private string? pendingAppend;
    private string? pendingReplace;
    private string? stagedRemainder;
    private long stagedRevision;
    private long? splitRevision;
    private MapPin? draftPin;
    private int channelStep;
    private readonly SlashIntent slash = new(); // the '/' key started a command (Core/SlashIntent.cs)
    private int gameKeyFrames;
    private bool gameKeyEmpty; // the box was empty when the game's chat key focused it
    private long gameKeyAt = long.MinValue / 2;
    private int activatedFrames;
    private string hint = "";
    private SendChannel hintChannel = (SendChannel)255;
    private string hintTarget = "";
    private bool hintPad;
    // 2026-12-10 auto channel (Core/AutoChannel.cs): follows where the player is; each tab's channel from before a duty
    private AutoChannelDriver auto => ui.Host.AutoChannel; // followed in ChatHost's framework tick

    public InputBar(ChatUi ui)
    {
        this.ui = ui;
        callback = OnCallback;
        history = new InputHistory(ui.Host.Settings.InputHistorySize);
    }

    /// <summary>True while the text field has keyboard focus.</summary>
    public bool Active => active;

    public SendChannel Channel => channel;

    // ------------------------------------------------------------------ requests (draw thread)

    public void RequestFocus(string? prefill = null)
    {
        focusRequested = true;
        moveCursorToEnd = true;
        if (!string.IsNullOrEmpty(prefill)) SetTextIfEmpty(prefill);
    }

    /// <summary>
    /// '/' was typed while no text field was active: focus the input and make sure it starts with '/'. The box gets the
    /// keyboard a frame or more later, so the '/' is put in front of whatever was typed since (never doubled), and Enter
    /// holds a line that began with the '/' key but lost its '/' (Core/SlashIntent.cs).
    /// </summary>
    public void RequestSlash() => RequestSlash(text.Length == 0);

    /// <summary>
    /// The game's own chat key that was redirected here turned out to be '/' (the game put a '/' in its hidden box, or
    /// ImGui saw the '/' typed). What was typed since the redirect belongs after the '/'.
    /// </summary>
    public void RequestSlashFromGame()
    {
        var recentKey = Environment.TickCount64 - gameKeyAt <= SlashIntent.WaitMs;
        RequestSlash(recentKey ? gameKeyEmpty : text.Length == 0);
    }

    private void RequestSlash(bool boxEmptyAtKey)
    {
        focusRequested = true;
        moveCursorToEnd = true;
        var now = Environment.TickCount64;
        slash.Request(now, boxEmptyAtKey);
        ChatUi.SlashTakenAt = now; // the bridge empties a '/' the game put in its own box in the same moment
    }

    /// <summary>
    /// The game's own "open chat" key (Enter, '/', the pad's chat button) was redirected here while the native chat is
    /// hidden. Focus the input; if the key was '/', behave like <see cref="RequestSlash"/> (checked for a few frames).
    /// </summary>
    public void RequestFocusFromGame()
    {
        focusRequested = true;
        moveCursorToEnd = true;
        gameKeyFrames = 4;
        gameKeyEmpty = text.Length == 0;
        gameKeyAt = Environment.TickCount64;
    }

    /// <summary>Switch to a tell to target and focus the input. Nothing is sent.</summary>
    public void StartTell(string target) => SetChannel(SendChannel.Tell, target, true);

    internal void ClearSession()
    {
        stagedRemainder = null;
        splitRevision = null;
        draftPin = null;
        tellTarget = "";
        tabId = null;
        tabPartner = null;
        text = "";
        pendingAppend = pendingReplace = null;
        pending.Clear();
        pendingAt.Clear();
        history = new InputHistory(history.Capacity);
        once.Cancel();
        keep.HandPick();
        slash.Reset();
    }

    public void SetChannel(SendChannel c, string? target, bool focus)
    {
        keep.HandPick(); // the player's pick: a kept line's keep ends, nothing re-aims
        auto.HandChoice(ui.CurrentTab?.Id);
        once.Cancel(); // and it stays
        channel = c;
        NoteShellChannel(c);
        if (target != null) tellTarget = target;
        RememberChannel();
        if (focus) { focusRequested = true; moveCursorToEnd = true; }
    }

    /// <summary>Puts an item token at the end of the text (with spaces around it) and remembers the link for Enter.</summary>
    public void InsertItemLink(PendingItemLink link, ItemLinkSource source)
    {
        if (link == null || !ItemLinkPolicy.Allowed(source)) return; // only an explicit "Link in chat" (DESIGN §6.4)
        if (pending.Count >= MaxLinks)
        {
            ui.SetStatus("Too many item links in one line.", StatusKind.Warning);
            return;
        }
        pending.Add(link);
        var current = text;
        var sep = current.Length == 0 || current.EndsWith(' ') ? "" : " ";
        Append(sep + link.Token + " ");
        focusRequested = true;
        moveCursorToEnd = true;
        if (current.Trim().Length > 0) ui.SetStatus("Item link added to the end of your line.", StatusKind.Info);
    }

    /// <summary>
    /// What the game wrote into its own chat box (the game's Link, or text left there), put at the end of the line. Each
    /// item placeholder becomes the linked item as one of this box's item links (Core/GameBox.cs; ItemLinkSource.GameChatLink),
    /// up to the usual ten; other placeholders ("&lt;flag&gt;" ...) stay as text and the game fills them in on send.
    /// </summary>
    public void TakeFromGameBox(string boxText, PendingItemLink? item, IReadOnlyList<string> itemPlaceholders, bool focus, bool isLink = true, MapPin? selectedPin = null)
    {
        var t = isLink ? (boxText ?? "").Trim() : (boxText ?? "").TrimStart('\r', '\n');
        if (t.Length == 0) return;
        var added = new List<PendingItemLink>(1);
        var link = item != null && ItemLinkPolicy.Allowed(ItemLinkSource.GameChatLink) ? item : null;
        t = GameBox.WithItemLinks(t, itemPlaceholders, link, MaxLinks - pending.Count, added);
        pending.AddRange(added);
        var current = text;
        // The same link again (each Ctrl+right-click on the map writes "<flag>"): the line already has it.
        if (ui.Host.HasFlag(t)) draftPin = selectedPin;
        if (isLink && added.Count == 0 && GameBox.EndsWithSame(current, t)) return;
        var sep = current.Length == 0 || char.IsWhiteSpace(current[^1]) ? "" : " ";
        var trail = isLink || added.Count > 0 ? " " : "";
        Append(sep + t + trail);
        if (focus) { focusRequested = true; moveCursorToEnd = true; }
        if (current.Trim().Length > 0 && (isLink || added.Count > 0)) ui.SetStatus("Added to the end of your line.", StatusKind.Info);
    }

    internal bool RoomForItem => pending.Count < MaxLinks;
    private const int MaxLinks = 10;

    /// <summary>Appends plain text (such as "&lt;flag&gt;") at the end of the input and focuses it.</summary>
    public void InsertPlainText(string s)
    {
        if (string.IsNullOrEmpty(s)) return;
        if (ui.Host.HasFlag(s)) draftPin = ui.Host.CurrentPin;
        var sep = text.Length == 0 || text.EndsWith(' ') ? "" : " ";
        Append(sep + s + " ");
        focusRequested = true;
        moveCursorToEnd = true;
    }
    /// <summary>The line typed so far ("" when the box is empty).</summary>
    internal string Draft => text;

    /// <summary>The one aim rule (Core.AimKeep): on while a typed line keeps the channel and person of a tab that left the row.</summary>
    private readonly AimKeep keep = new();

    /// <summary>Tab switched: load that tab's last channel and tell target. follow=false (InputAim: the tab on screen left
    /// the row while a line was typed): the line keeps its channel and person; once it is sent the box follows the tab
    /// on screen again.</summary>
    public void LoadTab(TabDefinition tab, bool follow = true)
    {
        if (tab.Id == tabId) return;
        tabId = tab.Id;
        tabPartner = tab.TellPartner;
        if (!keep.TabChanged(follow, tab)) return;
        once.Cancel(); // another tab: its own channel
        if (tab.TellPartner != null)
        {
            channel = SendChannel.Tell;
            tellTarget = tab.TellPartner.Trim();
            return;
        }
        channel = tab.LastSendChannel;
        NoteShellChannel(channel);
        tellTarget = tab.LastTellTarget ?? "";
    }

    /// <summary>Every frame for the tab on screen. The shown tell tab learned its partner's world (a saved "First Last" became
    /// "First Last@World"): follow it, so the box shows and sends that person and never a guess. Through the one aim rule
    /// (Core.AimKeep): a kept line keeps its channel and person; once the box is empty again it follows the tab on
    /// screen.</summary>
    public void RefreshPartner(TabDefinition tab)
    {
        if (tab.Id != tabId) return;
        if (keep.Kept)
        {
            tabPartner = tab.TellPartner;
            if (!keep.ReleaseIfEmpty(text)) return; // a kept line keeps its aim; cleared by hand, the box follows the tab
            tabId = null;
            LoadTab(tab);
            return;
        }
        if (tab.TellPartner == null || tab.TellPartner == tabPartner) return;
        tabPartner = tab.TellPartner;
        if (channel == SendChannel.Tell && text.Length == 0 && pendingAppend == null && pendingReplace == null) tellTarget = tab.TellPartner.Trim();
    }

    public void CycleChannel(int dir)
    {
        var idx = Array.IndexOf(AllChannels, channel);
        idx = (idx + dir + AllChannels.Length) % AllChannels.Length;
        once.Cancel();
        channel = AllChannels[idx];
        NoteShellChannel(channel);
        keep.HandPick(); // the player's pick: a kept line's keep ends, nothing re-aims
        auto.HandChoice(ui.CurrentTab?.Id);
        RememberChannel();
    }

    // ------------------------------------------------------------------ drawing

    private bool ShowRpBar => ui.Host.Settings.Aesthetic == ChatAesthetic.Storybook && ui.Host.Settings.RpQuickChannelBar;
    private bool ShowRpGauge => ui.Host.Settings.Aesthetic == ChatAesthetic.Storybook && ui.Host.Settings.RpAlwaysShowByteMeter && text.Length > 0;

    /// <summary>Height the bar needs (chips row + staged split row + RP channel ribbon + input row + byte gauge).</summary>
    public float Height =>
        (pending.Count > 0 ? ChatWindow.SmallRowHeight() + ImGui.GetStyle().ItemSpacing.Y : 0)
        + (stagedRemainder != null ? ChatWindow.SmallRowHeight() + ImGui.GetStyle().ItemSpacing.Y : 0)
        + (ShowRpBar ? ChatWindow.SmallRowHeight() + ImGui.GetStyle().ItemSpacing.Y : 0)
        + ImGui.GetFrameHeightWithSpacing()
        + (ui.Host.Settings.Aesthetic == ChatAesthetic.TomestoneHud || ShowRpGauge ? 4f * Theme.Scale : 0f);

    private FocusedCommand Route(string typed) =>
        FocusedCommand.Resolve(typed, channel, tellTarget, keep.CommandTab(ui.CurrentTab), lastLs, lastCwls);

    public void Draw()
    {
        if (history.Capacity != Math.Max(1, ui.Host.Settings.InputHistorySize))
        {
            history.Resize(ui.Host.Settings.InputHistorySize);
        }

        try { StepAutoChannel(); } catch (Exception ex) { ui.ReportError(ex, "auto channel"); }

        if (pending.Count > 0) DrawChips();
        if (draftPin != null && pendingAppend == null && pendingReplace == null && !ui.Host.HasFlag(text)) draftPin = null;
        if (stagedRemainder != null) DrawStagedRemainderChip();

        var pal = ui.Theme.Palette;
        var sc = Theme.Scale;
        var aes = pal.Aesthetic;
        var showRpGauge = ShowRpGauge;
        var route = Route(text);
        var liveBytes = Encoding.UTF8.GetByteCount(text) + pending.Count * OutgoingBuilder.ItemLinkByteCost + pendingAt.Count * OutgoingBuilder.AutoTranslateByteCost > 300
            || (aes == ChatAesthetic.TomestoneHud || showRpGauge) && text.Length > 0
            ? OutgoingBuilder.PreparedBytes(route.Text, route.Channel, route.Target, pending, ui.Host.KnownWorld, ui.Host.LocalWorldName, pendingAt)
            : 0;

        if (ShowRpBar) DrawRpQuickBar(liveBytes);

        var rowStart = ImGui.GetCursorScreenPos();
        var rowW = ImGui.GetContentRegionAvail().X;
        var rowH = ImGui.GetFrameHeight();
        if (aes != ChatAesthetic.Legacy)
        {
            var dl = ImGui.GetWindowDrawList();
            var rp = ui.Theme.ActiveRpStyle;
            var r = aes == ChatAesthetic.AetherGlass ? rowH * 0.5f
                : aes == ChatAesthetic.TomestoneHud ? 0f
                : aes == ChatAesthetic.Storybook ? (rp == RpStyle.Formal ? 3f * sc : rp == RpStyle.Romantic ? rowH * 0.5f : 7f * sc)
                : 3f * sc;
            if (aes == ChatAesthetic.Storybook && active && rp == RpStyle.Romantic)
                dl.AddRect(rowStart - new Vector2(1.5f, 1.5f) * sc, rowStart + new Vector2(rowW, rowH) + new Vector2(1.5f, 1.5f) * sc,
                    Theme.Pack(pal.AccentSoft), r + 1.5f * sc, ImDrawFlags.None, Math.Max(1.5f, 2f * sc));
            dl.AddRectFilled(rowStart, rowStart + new Vector2(rowW, rowH), Theme.Pack(pal.BgInset), r);
            var borderCol = aes == ChatAesthetic.Chronicle ? pal.AccentBorder
                : aes == ChatAesthetic.Storybook ? (active ? pal.Accent : rp == RpStyle.Casual ? pal.Border : pal.AccentBorder)
                : pal.Border;
            dl.AddRect(rowStart, rowStart + new Vector2(rowW, rowH), Theme.Pack(borderCol), r);
        }

        DrawChannelPicker();
        ImGui.SameLine();
        if (channel == SendChannel.Tell)
        {
            DrawTellTarget();
            ImGui.SameLine();
        }

        // byte counter on the right when getting close to the limit (or always while composing in Storybook RP mode):
        // the game counts UTF-8 bytes of the whole line (channel prefix included).
        var bytes = liveBytes;
        string? counter = route.Error != null ? "Choose chat" : route.Hint;
        if (bytes > 380 || showRpGauge) counter = bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + OutgoingBuilder.MaxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var counterW = counter != null ? ImGui.CalcTextSize(counter).X + ImGui.GetStyle().ItemSpacing.X : 0;
        // controller mode: a Keyboard button after the box opens the on-screen keyboard (so does A / Y on the box)
        var padKb = ui.Pad.Active;
        var padKbW = padKb ? ImGui.CalcTextSize(PadKeyboardView.ButtonLabel).X + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X : 0;
        ImGui.SetNextItemWidth(Math.Max(60f, ImGui.GetContentRegionAvail().X - counterW - padKbW));

        UpdateHint(padKb);
        if (focusRequested)
        {
            focusRequested = false;
            ImGui.SetKeyboardFocusHere();
        }

        var before = text;
        var escPressed = active && (ImGui.IsKeyPressed(ImGuiKey.Escape, false) || ui.PadBackPressed); // Esc, or B on the pad
        var flags = ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.CallbackHistory | ImGuiInputTextFlags.CallbackEdit | ImGuiInputTextFlags.CallbackCompletion;
        if (pendingAppend != null || pendingReplace != null || moveCursorToEnd || slash.PendingInsert) flags |= ImGuiInputTextFlags.CallbackAlways;

        // the typed text in the channel's colour, like the game's input line ('/' commands stay plain)
        var tint = !text.StartsWith('/') && text.Length > 0;
        bool enter;
        using (ImRaii.PushColor(ImGuiCol.Text, tint ? ChatThemes.AdaptChannelColor(
            ui.Host.ChannelColour(SendChannels.ToChatChannel(channel)), pal.IsLight) : default, tint))
        using (ImRaii.PushColor(ImGuiCol.FrameBg, Vector4.Zero, aes != ChatAesthetic.Legacy))
            enter = ImGui.InputTextWithHint("##pc_input", hint, ref text, MaxInputBytes, flags, callback);
        compAnchorMin = ImGui.GetItemRectMin();
        compAnchorMax = ImGui.GetItemRectMax();
        PruneMissingAutoTranslates();
        var nowActive = ImGui.IsItemActive();
        if (!nowActive)
        {
            moveCursorToEnd = false;
            // not active: apply queued edits directly to our string (ImGui reads it on next activation)
            if (pendingReplace != null) { text = pendingReplace; pendingReplace = null; }
            if (pendingAppend != null) { text += pendingAppend; pendingAppend = null; }
        }
        if (escPressed && !nowActive)
        {
            // Esc leaves the input; ImGui would revert the text to what it was on activation: keep what was typed.
            text = before;
        }
        // controller mode: A / Y on the box opens the on-screen keyboard (the box itself waits for a keyboard). The press and
        // the box's activation may be a frame apart in either order, so each counts for a few frames.
        if (nowActive && !active) activatedFrames = 3;
        else if (activatedFrames > 0) activatedFrames--;
        if (nowActive && activatedFrames > 0 && padKb && ui.Pad.EditPressedRecently && !ui.PadKeyboard.IsOpen) { activatedFrames = 0; ui.PadKeyboard.Open(); }
        var left = active && !nowActive;
        active = nowActive;
        // a one-message key, then the box was left with nothing typed: back to the channel from before, as in the game
        if (left && once.Active && !focusRequested && text.Trim().Length == 0 && pending.Count == 0
            && Environment.TickCount64 - onceAt > OnceSettleMs && once.End() is { } unused)
            GoBackAfterKey(unused);
        if (gameKeyFrames > 0)
        {
            // The game's own chat key was redirected here: if that key was '/', start a command (same path as typing '/'
            // while PrimeChat has the keyboard), so "/p omw" never goes out as plain text on the tab's channel.
            if (ui.SlashTypedRecently())
            {
                gameKeyFrames = 0;
                RequestSlashFromGame();
            }
            else
            {
                gameKeyFrames--;
            }
        }
        if (slash.Step(Environment.TickCount64, nowActive, text)) ChatUi.DiagSlashPrefills++;

        if (padKb)
        {
            ImGui.SameLine();
            if (ImGui.Button(PadKeyboardView.ButtonLabel + "##pc_padkb_open")) ui.PadKeyboard.Open();
        }

        if (counter != null)
        {
            ImGui.SameLine();
            ImGui.TextColored(bytes > OutgoingBuilder.MaxBytes ? ui.Theme.ErrorCol : ui.Theme.TextMuted, counter);
        }

        if (aes == ChatAesthetic.TomestoneHud || showRpGauge)
        {
            var gPos = new Vector2(rowStart.X, rowStart.Y + rowH + 1f * sc);
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(gPos, gPos + new Vector2(rowW, 2f * sc), Theme.Pack(pal.Border));
            var frac = Math.Clamp(bytes / (float)OutgoingBuilder.MaxBytes, 0f, 1f);
            if (frac > 0.01f)
                dl.AddRectFilled(gPos, gPos + new Vector2(Math.Max(4f * sc, rowW * frac), 2f * sc),
                    Theme.Pack(bytes > OutgoingBuilder.MaxBytes ? pal.Bad : bytes > 400 ? pal.Warn : pal.Accent));
            ImGui.Dummy(new Vector2(0, 3f * sc));
        }

        if (channelStep != 0)
        {
            CycleChannel(channelStep);
            channelStep = 0;
        }

        if (enter)
        {
            // HARD RULE: in this box only the Enter key sends (the on-screen keyboard has its own Send). With gamepad navigation on, ImGui also "confirms" a text field on the
            // pad's A / Y press; that must never send. The text stays in the box as typed.
            // A fresh press only (repeat: false): Enter held to open the chat or to leave the tell-name box must not send the draft.
            if (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)) TrySend();
            else if (ImGui.IsKeyDown(ImGuiKey.Enter) || ImGui.IsKeyDown(ImGuiKey.KeypadEnter)) { /* a held Enter repeating: nothing */ }
            else if (padKb) ui.PadKeyboard.Open(); // the pad confirmed the box: type on the on-screen keyboard
            else if (text.Trim().Length > 0) ui.SetStatus("Not sent: press Enter on the keyboard to send. Your text is still in the box.", StatusKind.Info);
        }
        else if (left)
        {
            slash.Reset(); // Esc or a click elsewhere: the '/' key is over (Enter's own checks ran in TrySend)
        }
        DrawCompletionPopup();
    }

    // ------------------------------------------------------------------ on-screen keyboard (controller mode)

    /// <summary>One frame of the on-screen keyboard: delete, then type, at the end of the line (Core.PadKeyboard.ApplyEdit).</summary>
    internal void PadEdit(int backspaces, string? type)
    {
        if (backspaces <= 0 && string.IsNullOrEmpty(type)) return;
        if (active)
        {
            // the box still has ImGui's keyboard focus this frame: hand the new text over through the callback
            pendingReplace = PadKeyboard.ApplyEdit(pendingReplace ?? text + (pendingAppend ?? ""), backspaces, type, MaxInputBytes);
            pendingAppend = null;
            return;
        }
        text = PadKeyboard.ApplyEdit(text, backspaces, type, MaxInputBytes);
    }

    /// <summary>The keyboard's Send key or Start: the same send as Enter in the box (TrySend), one press, one line. The
    /// keyboard keeps the controller, so the cursor does not go back to the box.</summary>
    internal const string EmptyPadSendNote = "Nothing to send. The Close key gives the pad back to the chat; then Start leaves controller mode.";

    internal void SendFromPadKeyboard()
    {
        if (active) return; // the box has the keyboard this frame: its own Enter sends
        if (text.Trim().Length == 0)
        {
            ui.SetStatus(EmptyPadSendNote, StatusKind.Info);
            return;
        }
        TrySend();
        focusRequested = false;
    }

    /// <summary>The keyboard's preview line names where the line goes: the channel, and the person for a tell.</summary>
    internal string PadTarget => channel == SendChannel.Tell && tellTarget.Length > 0 ? SendChannels.Label(channel) + " " + tellTarget : SendChannels.Label(channel);

    private void DrawRpQuickBar(int liveBytes)
    {
        var pal = ui.Theme.Palette;
        var rp = ui.Theme.ActiveRpStyle;
        var sc = Theme.Scale;
        var dl = ImGui.GetWindowDrawList();
        var rowStart = ImGui.GetCursorScreenPos();
        var rowY = rowStart.Y;
        var rowH = ChatWindow.SmallRowHeight();
        var availW = ImGui.GetContentRegionAvail().X;
        var round = rp == RpStyle.Formal ? 3f * sc : rowH * 0.5f;

        void Pill(string lbl, string id, SendChannel target, bool sepBefore)
        {
            if (sepBefore)
            {
                ImGui.SameLine(0, 4f * sc);
                var dp = ImGui.GetCursorScreenPos();
                dl.AddCircleFilled(new Vector2(dp.X + 1.5f * sc, rowY + rowH * 0.5f), 1.3f * sc, Theme.Pack(pal.Border));
                ImGui.Dummy(new Vector2(3f * sc, rowH));
                ImGui.SameLine(0, 4f * sc);
            }
            var act = channel == target;
            var ts = ImGui.CalcTextSize(lbl);
            var w = ts.X + 12f * sc;
            var p0 = ImGui.GetCursorScreenPos();
            var p1 = p0 + new Vector2(w, rowH);
            if (ImGui.InvisibleButton(id, new Vector2(w, rowH)))
                SetChannel(target, null, focus: true);
            var hov = ImGui.IsItemHovered();
            if (act)
            {
                dl.AddRectFilled(p0, p1, Theme.Pack(pal.AccentSoft), round);
                if (rp == RpStyle.Formal)
                    dl.AddRectFilled(new Vector2(p0.X + 4f * sc, p1.Y - 1.8f * sc), new Vector2(p1.X - 4f * sc, p1.Y), Theme.Pack(pal.Accent));
                else
                    dl.AddRect(p0, p1, Theme.Pack(pal.AccentBorder), round);
            }
            else if (hov)
            {
                dl.AddRectFilled(p0, p1, Theme.Pack(pal.BgHover), round);
            }
            var txtCol = act ? pal.Accent : hov ? pal.TextPrimary : pal.TextMuted;
            dl.AddText(new Vector2(p0.X + 6f * sc, rowY + (rowH - ts.Y) * 0.5f), Theme.Pack(txtCol), lbl);
        }

        Pill("Emote", "##rp_em", SendChannel.Emote, false);
        Pill("Say", "##rp_say", SendChannel.Say, true);
        Pill("Party", "##rp_pty", SendChannel.Party, true);
        Pill("Tell", "##rp_tel", SendChannel.Tell, true);

        const string oocLbl = "(( OOC ))";
        var oocTs = ImGui.CalcTextSize(oocLbl);
        var oocW = oocTs.X + 12f * sc;
        var hasSplit = liveBytes > OutgoingBuilder.MaxBytes && stagedRemainder == null &&
            !text.TrimStart().StartsWith('/') && draftPin == null && pendingReplace == null && pendingAppend == null;
        const string splitLbl = "Split post";
        var splitTs = hasSplit ? ImGui.CalcTextSize(splitLbl) : Vector2.Zero;
        var splitW = hasSplit ? splitTs.X + 14f * sc : 0f;
        var rightNeed = oocW + (hasSplit ? splitW + 6f * sc : 0f);
        var rightX = Math.Max(ImGui.GetItemRectMax().X + 8f * sc, rowStart.X + availW - rightNeed);

        if (hasSplit)
        {
            ImGui.SameLine();
            ImGui.SetCursorScreenPos(new Vector2(rightX, rowY));
            var sp0 = ImGui.GetCursorScreenPos();
            var sp1 = sp0 + new Vector2(splitW, rowH);
            if (ImGui.InvisibleButton("##rp_split", new Vector2(splitW, rowH)))
            {
                if (AddressedPost.Split(text, channel, tellTarget, pending, pendingAt) is { } parts)
                {
                    text = parts.First;
                    stagedRemainder = parts.Next;
                    stagedRevision = ui.Host.DeliveryRevision;
                    splitRevision = stagedRevision;
                    focusRequested = true;
                    moveCursorToEnd = true;
                    ui.SetStatus("Both parts keep the original destination. Review each part and press Enter separately.", StatusKind.Info);
                }
                else
                {
                    ui.SetStatus("Keep links in the first part, include a tell world and fit the post into two messages.", StatusKind.Warning);
                }
            }
            var spHov = ImGui.IsItemHovered();
            dl.AddRectFilled(sp0, sp1, Theme.Pack(spHov ? pal.AccentMed : pal.AccentSoft), round);
            dl.AddRect(sp0, sp1, Theme.Pack(pal.AccentBorder), round);
            dl.AddText(new Vector2(sp0.X + 7f * sc, rowY + (rowH - splitTs.Y) * 0.5f), Theme.Pack(pal.Accent), splitLbl);
            ui.Theme.Tooltip("Split into two addressed messages. Review and confirm each one.");
            rightX += splitW + 6f * sc;
        }

        ImGui.SameLine();
        ImGui.SetCursorScreenPos(new Vector2(rightX, rowY));
        var op0 = ImGui.GetCursorScreenPos();
        var op1 = op0 + new Vector2(oocW, rowH);
        var oocOn = text.TrimStart().StartsWith("((");
        if (ImGui.InvisibleButton("##rp_ooc", new Vector2(oocW, rowH)))
        {
            text = RpTextParser.ToggleOocWrap(text);
            focusRequested = true;
            moveCursorToEnd = true;
        }
        var oHov = ImGui.IsItemHovered();
        if (oocOn || oHov)
            dl.AddRectFilled(op0, op1, Theme.Pack(oocOn ? pal.AccentSoft : pal.BgHover), round);
        dl.AddText(new Vector2(op0.X + 6f * sc, rowY + (rowH - oocTs.Y) * 0.5f), Theme.Pack(oocOn ? pal.Accent : oHov ? pal.TextPrimary : pal.TextMuted), oocLbl);
        ui.Theme.Tooltip("Wrap or unwrap your current text in (( OOC )) brackets (never sends).");
    }

    private void DrawStagedRemainderChip()
    {
        if (stagedRemainder == null) return;
        var pal = ui.Theme.Palette;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(pal.Accent, "Next part ready (" + stagedRemainder.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " chars):");
        ImGui.SameLine();
        if (ui.Theme.SmallButton("Load into box##rp_loadnext",
            disabled: text.Length != 0 || pendingReplace != null || pendingAppend != null ||
                pending.Count > 0 || pendingAt.Count > 0))
        {
            text = stagedRemainder;
            splitRevision = stagedRevision;
            stagedRemainder = null;
            focusRequested = true;
            moveCursorToEnd = true;
            ui.SetStatus("Part 2 loaded. Press Enter when ready to send.", StatusKind.Info);
        }
        ImGui.SameLine();
        if (ui.Theme.SmallButton("Copy##rp_copynext"))
        {
            ImGui.SetClipboardText(stagedRemainder);
            ui.SetStatus("Part 2 copied to clipboard.", StatusKind.Info);
        }
        ImGui.SameLine();
        if (ui.Theme.SmallButton("x##rp_dropnext"))
            stagedRemainder = null;
    }

    private void DrawChips()
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.Muted, "Links:");
        for (var i = 0; i < pending.Count; i++)
        {
            ImGui.SameLine();
            using var idScope = ImRaii.PushId((nint)i);
            var label = pending[i].Token + "  x";
            if (PrimeTheme.SmallButton(label))
            {
                pending.RemoveAt(i);
                ui.SetStatus("Link removed; the text stays as typed.", StatusKind.Info);
                break;
            }
            PrimeTheme.Tooltip("Sent as a real item link when this exact text is in the line. Click to drop the link.");
        }
    }

    private float widestLabel;
    private float widestLabelFontSize = -1;

    /// <summary>Width of the longest channel name at the current font size ("Novice Network", "Free Company"), cached.</summary>
    private float WidestChannelLabel()
    {
        var fs = ImGui.GetFontSize();
        if (fs != widestLabelFontSize)
        {
            widestLabelFontSize = fs;
            widestLabel = 0;
            foreach (var c in AllChannels) widestLabel = Math.Max(widestLabel, ImGui.CalcTextSize(SendChannels.Label(c)).X);
        }
        return widestLabel;
    }

    private void DrawChannelPicker()
    {
        if (ui.Host.Settings.ChannelPicker == ChannelPickerStyle.Compact) DrawChannelTag();
        else DrawChannelList();
    }

    /// <summary>The player picked a channel in the picker (list or tray).</summary>
    private void PickFromPicker(SendChannel c)
    {
        once.Cancel();
        channel = c;
        NoteShellChannel(c);
        keep.HandPick(); // the player's pick: a kept line's keep ends, nothing re-aims
        auto.HandChoice(ui.CurrentTab?.Id);
        RememberChannel();
        if (c != SendChannel.Tell || tellTarget.Length > 0) { focusRequested = true; moveCursorToEnd = true; }
    }

    // ---- compact picker: the short tag, and a tray of every channel (Core.ChannelTray)
    private const string TrayPopup = "##pc_chantray";
    private bool trayUp = true;
    private float widestTag;
    private float widestTagFontSize = -1;

    /// <summary>Width of the widest short tag at the current font size ("PvP", "LS1", "CW1"), cached: the button never
    /// changes width with the channel, so the input box beside it never moves.</summary>
    private float WidestTag()
    {
        var fs = ImGui.GetFontSize();
        if (fs != widestTagFontSize)
        {
            widestTagFontSize = fs;
            widestTag = 0;
            foreach (var c in AllChannels) widestTag = Math.Max(widestTag, ImGui.CalcTextSize(ChannelTray.Tag(c)).X);
        }
        return widestTag;
    }

    /// <summary>The channel as its short tag in the channel's colour. A click, Enter on it or the pad's A opens the tray.</summary>
    private void DrawChannelTag()
    {
        var pal = ui.Theme.Palette;
        var col = ChatThemes.AdaptChannelColor(ui.Host.ChannelColour(SendChannels.ToChatChannel(channel)), pal.IsLight);
        var w = WidestTag() + ImGui.GetStyle().FramePadding.X * 2;
        bool clicked;
        using (ImRaii.PushColor(ImGuiCol.Text, col))
            clicked = ImGui.Button(ChannelTray.CompactLabel(channel), new Vector2(w, 0));
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        if (clicked)
        {
            var style = ImGui.GetStyle();
            var trayH = (ChannelTray.Rows + 1) * ImGui.GetFrameHeightWithSpacing() + style.WindowPadding.Y * 2 + style.ItemSpacing.Y;
            trayUp = ChannelTray.OpensUpward(min.Y, ImGui.GetWindowViewport().Pos.Y, trayH);
            ImGui.OpenPopup(TrayPopup);
        }
        else if (!ImGui.IsPopupOpen(TrayPopup))
        {
            PrimeTheme.Tooltip(ChannelTray.Tip(channel));
        }
        DrawTray(min, max);
    }

    /// <summary>Every channel in four short columns, each in its colour, the current one marked and focused for the pad.
    /// Esc, the pad's B or a click elsewhere closes it.</summary>
    private void DrawTray(Vector2 min, Vector2 max)
    {
        var gap = ImGui.GetStyle().ItemSpacing.Y * 0.5f;
        // ImGui drops this when the tray is not open, so nothing carries over to the next window
        if (trayUp) ImGui.SetNextWindowPos(new Vector2(min.X, min.Y - gap), ImGuiCond.Always, new Vector2(0f, 1f));
        else ImGui.SetNextWindowPos(new Vector2(min.X, max.Y + gap), ImGuiCond.Always, Vector2.Zero);
        using var popupScope = ImRaii.Popup(TrayPopup);
        if (!popupScope.Success) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape) || ui.PadBackPressed) { ImGui.CloseCurrentPopup(); return; }
        var columns = ChannelTray.Columns;
        using var tableScope = ImRaii.Table("##pc_traytable", columns.Count, ImGuiTableFlags.SizingFixedFit);
        if (!tableScope.Success) return;
        ImGui.TableNextRow();
        for (var i = 0; i < columns.Count; i++)
        {
            ImGui.TableNextColumn();
            ImGui.TextColored(Theme.Muted, ChannelTray.Headings[i]);
        }
        for (var r = 0; r < ChannelTray.Rows; r++)
        {
            ImGui.TableNextRow();
            for (var i = 0; i < columns.Count; i++)
            {
                ImGui.TableNextColumn();
                var column = columns[i];
                if (r < column.Length) TrayEntry(column[r]);
            }
        }
    }

    private void TrayEntry(SendChannel c)
    {
        var selected = c == channel;
        var custom = ui.Host.SendChannelName(c);
        var label = string.IsNullOrEmpty(custom)
            ? ChannelTray.TrayLabel(c)
            : ChannelTray.Tag(c) + ": " + custom + "###tray_" + (int)c;
        bool picked;
        using (ImRaii.PushColor(ImGuiCol.Text, ui.Host.ChannelColour(SendChannels.ToChatChannel(c))))
            picked = ImGui.Selectable(label, selected);
        if (selected) ImGui.SetItemDefaultFocus();
        if (!picked) return;
        PickFromPicker(c);
        ImGui.CloseCurrentPopup();
    }

    // ---- full picker: the channel's name in a drop-down list
    private void DrawChannelList()
    {
        var pal = ui.Theme.Palette;
        var custom = ui.Host.SendChannelName(channel);
        var label = string.IsNullOrEmpty(custom) ? SendChannels.Label(channel) : custom;
        var col = ChatThemes.AdaptChannelColor(ui.Host.ChannelColour(SendChannels.ToChatChannel(channel)), pal.IsLight);
        var compactRp = ShowRpBar && channel is SendChannel.Emote or SendChannel.Say or SendChannel.Party or SendChannel.Tell;
        ImGui.SetNextItemWidth(compactRp ? ImGui.GetFrameHeight() : WidestChannelLabel() + ImGui.GetFrameHeight() + ImGui.GetStyle().FramePadding.X * 2);
        using var previewColour = ImRaii.PushColor(ImGuiCol.Text, col);
        using var open = ImRaii.Combo("##pc_chan", label, compactRp ? ImGuiComboFlags.NoPreview | ImGuiComboFlags.HeightLarge : ImGuiComboFlags.HeightLarge);
        if (!open.Success) PrimeTheme.Tooltip("Channel for lines that don't start with /\nCtrl+Up / Ctrl+Down in the input box switches it.");
        if (!open.Success) return;
        foreach (var c in AllChannels)
        {
            var cn = ui.Host.SendChannelName(c);
            using var channelColour = ImRaii.PushColor(ImGuiCol.Text, ChatThemes.AdaptChannelColor(ui.Host.ChannelColour(SendChannels.ToChatChannel(c)), pal.IsLight));
            var selected = c == channel;
            if (ImGui.Selectable(SendChannels.Label(c), selected)) PickFromPicker(c);
            if (!string.IsNullOrEmpty(cn)) PrimeTheme.Tooltip(cn);
            if (selected) ImGui.SetItemDefaultFocus();
        }
    }

    private void DrawTellTarget()
    {
        ImGui.SetNextItemWidth(ImGui.CalcTextSize("Firstname Lastname@World").X * 0.9f);
        if (ImGui.InputTextWithHint("##pc_tell", "First Last@World", ref tellTarget, 64, ImGuiInputTextFlags.EnterReturnsTrue))
        { focusRequested = true; moveCursorToEnd = true; }
        if (ImGui.IsItemEdited()) keep.HandPick(); // the player's own person: the keep ends, nothing re-aims
        if (ImGui.IsItemDeactivatedAfterEdit()) RememberChannel();
        PrimeTheme.Tooltip("Who the tell goes to: First Last@World, including your own world. Ctrl+R: reply to the last tell.");
        ImGui.SameLine(0, 2f * Theme.Scale);
        if (ImGui.ArrowButton("##pc_tellpick", ImGuiDir.Down)) ImGui.OpenPopup("##pc_tellpop");
        PrimeTheme.Tooltip("Recent tell partners (newest first)");
        using (var popupScope2 = ImRaii.Popup("##pc_tellpop"))
        {
            if (popupScope2.Success)
            {
                var any = false;
                if (TellTarget.TryParse(tellTarget, out var name, out var world) && world.Length == 0)
                {
                    var known = ui.Host.KnownWorld(name);
                    if (!string.IsNullOrEmpty(known))
                    {
                        var suggestion = TellTarget.Format(name, known);
                        any = true;
                        if (ImGui.Selectable("Use " + suggestion)) StartTell(suggestion);
                    }
                }
                foreach (var partner in ui.RecentTellPartners())
                {
                    any = true;
                    if (ImGui.Selectable(partner))
                    {
                        tellTarget = partner;
                        once.Cancel();
                        keep.HandPick(); // the player's pick: the keep ends, nothing re-aims
                        RememberChannel();
                        focusRequested = true;
                        moveCursorToEnd = true;
                    }
                }
                if (!any) ImGui.TextColored(Theme.Muted, "No tells yet.");
            }
        }
    }

    private SendChannel? warnedChannel;

    /// <summary>
    /// Auto channel, once per draw (the game thread; the facts were read in the framework update). A change waits while
    /// the box holds anything or has the keyboard (AutoChannelDriver.BoxBusy); it is applied to every tab that shows the
    /// channel, and the tab on screen gets one quiet line saying why. Nothing is sent. The logic is AutoChannelDriver
    /// (Core, tested); this only passes the box's state in and copies the result out.
    /// </summary>
    private void StepAutoChannel()
    {
        var host = ui.Host;
        var boxBusy = AutoChannelDriver.BoxBusy(text.Length, pending.Count + pendingAt.Count, pendingAppend != null || pendingReplace != null || stagedRemainder != null,
            active, focusRequested || slash.Waiting || slash.PendingInsert || gameKeyFrames > 0);
        var step = auto.Deliver(boxBusy, host.Settings, host.Settings.Tabs, ui.CurrentTab);
        if (step.TabsChanged) ui.Changed(false, layout: false);
        var facts = host.GroupFacts;
        var effective = step.CurrentChannel ?? channel;
        if (!facts.Ready || facts.CanUse(effective)) warnedChannel = null;
        else if (warnedChannel != effective)
        {
            warnedChannel = effective;
            ui.SetStatus(SendChannels.Label(effective) + " is unavailable. Check your channel before sending.", StatusKind.Warning);
        }
        if (step.CurrentChannel is not { } c) return;
        once.Cancel();
        channel = c;
        if (warnedChannel == null) ui.SetStatus(step.Line ?? "", StatusKind.Info);
    }

    private string? hintCustomName;

    private void UpdateHint(bool pad)
    {
        var customName = ui.Host.SendChannelName(channel);
        if (hintChannel == channel && hintPad == pad && (channel != SendChannel.Tell || hintTarget == tellTarget)
            && string.Equals(hintCustomName, customName, StringComparison.Ordinal)) return;
        hintPad = pad;
        hintChannel = channel;
        hintTarget = tellTarget;
        hintCustomName = customName;
        var name = channel == SendChannel.Tell
            ? (tellTarget.Length > 0 ? "Tell " + tellTarget : "Tell (enter a name first)")
            : (!string.IsNullOrEmpty(customName) ? customName : SendChannels.Label(channel));
        hint = name + (pad ? " - A: on-screen keyboard" : " - Enter to send, Esc to leave");
    }

    // ------------------------------------------------------------------ sending (Enter only)

    private void TrySend()
    {
        var typed = text;
        if (typed.Trim().Length == 0) return; // Enter on an empty box just leaves it (like the game's chat)
        // Like the game's chat, a successful send leaves the box (so WASD moves the character again); staying in the box
        // is an opt-in setting. A refused line keeps the cursor in the box so it can be fixed.
        focusRequested = true;

        // The line began with the '/' key but has no '/' now: it was meant as a command. Never send it as chat; put the
        // '/' back and keep it in the box (Core/SlashIntent.cs).
        var held = slash.Guard(typed);
        if (held != null)
        {
            text = held;
            moveCursorToEnd = true;
            ChatUi.DiagSlashHeld++;
            ui.SetStatus("Not sent: this line began with the / key, so it stays a command. Press Enter to run it.", StatusKind.Warning);
            return;
        }

        // A channel command alone ("/p", "/sh", "/l1", "/l", "/cwl", "/t First Last@World") switches the channel and
        // sends nothing, as in the game (Core/ChannelCommand.cs). With a message it goes out below, once, as typed.
        var route = Route(typed);
        if (route.Error != null)
        {
            ui.SetStatus(route.Error, StatusKind.Warning);
            return;
        }
        if (ui.Host.Settings.ChannelCommandSwitches && ChannelCommand.TryAlone(route.Text, out var switchTo, out var switchTarget, lastLs, lastCwls))
        {
            if (switchTarget is { } person)
            {
                // a tell: on another person's tell tab, that person's tab (or a tab for tells) first, as for Reply; next frame
                ui.Pending.Enqueue(() =>
                {
                    ui.SwitchTellTabIfOnOtherPartner(person);
                    SetChannel(SendChannel.Tell, person, false);
                });
            }
            else SetChannel(switchTo, null, false);
            history.Add(typed.Trim());
            history.ResetCursor();
            text = "";
            pendingAppend = null;
            pendingReplace = null;
            pending.Clear();
            pendingAt.Clear();
            ui.SetStatus("", StatusKind.Info);
            focusRequested = ui.Host.Settings.StayInInputAfterSend;
            return;
        }

        if (typed.StartsWith('/') && string.Equals(typed.TrimEnd(), "/clearlog", StringComparison.OrdinalIgnoreCase))
        {
            history.Add("/clearlog");
            history.ResetCursor();
            text = "";
            pendingAppend = null;
            pendingReplace = null;
            pending.Clear();
            pendingAt.Clear();
            if (ui.CurrentTab != null) ui.ClearTab(ui.CurrentTab.Id);
            focusRequested = ui.Host.Settings.StayInInputAfterSend;
            return;
        }

        if (splitRevision.HasValue && splitRevision != ui.Host.DeliveryRevision)
        {
            splitRevision = ui.Host.DeliveryRevision;
            ui.SetStatus(DeliveryContext.Changed, StatusKind.Warning);
            return;
        }

        var isCommand = typed.StartsWith('/');
        // 2026-12-06 tell world: the game wants "First Last@World" on every typed tell, own world included. Prepare is
        // shared with the companion window, so both inputs turn a typed line into the same OutgoingLine.
        var host = ui.Host;
        // a line from history or a paste: its bracketed phrases go out as real auto-translate phrases again
        pendingAt.AddRange(CompletionIndex.Reclaim(typed, pendingAt, host.FindCompletion));
        var line = OutgoingBuilder.Prepare(route.Text, route.Channel, route.Target, pending, host.KnownWorld, host.LocalWorldName, pendingAt);
        if (!line.Ok)
        {
            ui.SetStatus(RejectText(line.Reject), StatusKind.Warning);
            return;
        }

        if (draftPin != null) line = line with { Pin = draftPin };
        var result = ui.Host.Send(line); // the input box's only call of IChatHost.Send
        if (result.Ok)
        {
            draftPin = null;
            splitRevision = null;
            history.Add((!isCommand || OutgoingBuilder.IsMeAction(typed)) && route.Channel == SendChannel.Tell ? line.PreviewText : typed.TrimEnd(), pending, pendingAt);
            text = "";
            pendingAppend = null;
            pendingReplace = null;
            pending.Clear();
            pendingAt.Clear();
            var back = once.End(); // a one-message channel key: this was the message
            if (keep.Sent())
            {
                // the line went where it was aimed; the box follows the tab on screen again (nothing remembered on it)
                var shown = ui.CurrentTab;
                tabId = null;
                if (shown != null) LoadTab(shown);
            }
            else if (back is { } before) GoBackAfterKey(before);
            else if (!isCommand) RememberChannel();
            ui.SetStatus("", StatusKind.Info);
            focusRequested = ui.Host.Settings.StayInInputAfterSend;
            return;
        }
        ui.SetStatus(StatusText(result), result.Status == Contracts.SendStatus.Refused ? StatusKind.Error : StatusKind.Warning);
    }

    private static string RejectText(SendRejectReason r) => r switch
    {
        SendRejectReason.Empty => "Nothing to send.",
        SendRejectReason.AmbiguousLink or SendRejectReason.InvalidChannel => OutgoingBuilder.Describe(r),
        SendRejectReason.UnsupportedDiceChannel => OutgoingBuilder.Describe(r),
        SendRejectReason.TooLong => "Too long: the game allows 500 bytes per line (an item link counts about 80). Nothing was cut or sent.",
        SendRejectReason.InvalidCharacters => "Line breaks and control characters can't be sent. Nothing was sent.",
        SendRejectReason.NoTellTarget => "Enter First Last@World or choose a recent partner. The draft is still here.",
        _ => "Not sent.",
    };

    private static string StatusText(Contracts.SendResult r)
    {
        if (!string.IsNullOrEmpty(r.Message)) return r.Message;
        return r.Status switch
        {
            Contracts.SendStatus.RateLimited => "Slow down: at most 5 lines in 3 seconds. Your text is still in the box.",
            Contracts.SendStatus.NotLoggedIn => "Not logged in. Your text is still in the box.",
            Contracts.SendStatus.Rejected => RejectText(r.Reason),
            _ => "The game refused this line. Nothing was sent.",
        };
    }

    private void RememberChannel()
    {
        var tab = ui.CurrentTab;
        if (tab == null) return;
        // Dedicated per-person tell tabs keep Tell + their fixed TellPartner rather than being overwritten.
        if (tab.TellPartner != null) return;
        var target = tellTarget.Trim();
        var newTarget = target.Length > 0 ? target : tab.LastTellTarget;
        if (tab.LastSendChannel == channel && tab.LastTellTarget == newTarget) return;
        tab.LastSendChannel = channel;
        tab.LastTellTarget = newTarget;
        ui.Changed(false, layout: false);
    }

    // ------------------------------------------------------------------ text edits

    private void SetTextIfEmpty(string s)
    {
        if (active) { if (text.Length == 0) pendingReplace = s; }
        else if (text.Length == 0) text = s;
    }

    private void Append(string s)
    {
        if (active) pendingAppend = (pendingAppend ?? "") + s;
        else text += s;
    }

    private int OnCallback(ImGuiInputTextCallbackDataPtr data)
    {
        try
        {
            switch (data.EventFlag)
            {
                case ImGuiInputTextFlags.CallbackHistory:
                {
                    if (ImGui.GetIO().KeyCtrl)
                    {
                        channelStep = data.EventKey == ImGuiKey.UpArrow ? -1 : 1;
                        break;
                    }
                    var next = data.EventKey == ImGuiKey.UpArrow
                        ? history.Older(Encoding.UTF8.GetString(data.BufTextSpan), pending, pendingAt)
                        : history.Newer();
                    if (next != null)
                    {
                        Replace(data, next);
                        draftPin = null;
                        history.RestoreLinks(pending, pendingAt);
                    }
                    break;
                }
                case ImGuiInputTextFlags.CallbackEdit:
                {
                    history.ResetCursor();
                    if (pendingAt.Count == 0) break;
                    // a phrase is one unit: an edit that broke one takes the rest of it out too ('text' is still the
                    // box as it was before this edit; ImGui hands the new buffer over after the callback)
                    var cur = Encoding.UTF8.GetString(data.BufTextSpan);
                    var cursorBytes = Math.Clamp(data.CursorPos, 0, data.BufTextLen);
                    var cursorChars = Encoding.UTF8.GetCharCount(data.BufTextSpan.Slice(0, cursorBytes));
                    var repaired = CompletionIndex.RepairEdit(text, cur, pendingAt, ref cursorChars);
                pendingAt.RemoveAll(p => !repaired.Contains(p.Token, StringComparison.Ordinal));
                    if (!string.Equals(repaired, cur, StringComparison.Ordinal))
                    {
                        data.DeleteChars(0, data.BufTextLen);
                        data.InsertChars(0, repaired);
                        var at = Encoding.UTF8.GetByteCount(repaired.AsSpan(0, Math.Clamp(cursorChars, 0, repaired.Length)));
                        data.CursorPos = at;
                        data.SelectionStart = at;
                        data.SelectionEnd = at;
                    }
                    break;
                }
                case ImGuiInputTextFlags.CallbackCompletion:
                {
                    var cur = Encoding.UTF8.GetString(data.BufTextSpan);
                    var cursorBytes = Math.Clamp(data.CursorPos, 0, data.BufTextLen);
                    var cursorChars = Encoding.UTF8.GetCharCount(data.BufTextSpan.Slice(0, cursorBytes));
                    var (isCmd, cStart, cLen, cQuery) = CommandCompleter.ExtractLeadingCommand(cur, cursorChars);
                    if (isCmd)
                    {
                        compIsCommand = true;
                        compStart = cStart;
                        compLength = cLen;
                        compQuery = cQuery;
                    }
                    else
                    {
                        compIsCommand = false;
                        var (start, len, word) = CompletionIndex.ExtractWord(cur, cursorChars);
                        compStart = start;
                        compLength = len;
                        compQuery = word;
                    }
                    compOpen = true;
                    compFocusSearch = true;
                    compLastQuery = "";
                    compGroup = null;
                    compSelected = 0;
                    compScrollToSelected = true;
                    break;
                }
                case ImGuiInputTextFlags.CallbackAlways:
                    if (pendingReplace != null)
                    {
                        if (data.BufTextLen == 0) Replace(data, pendingReplace);
                        pendingReplace = null;
                    }
                    if (slash.PendingInsert)
                    {
                        // the '/' key's '/': in front of what was typed since the key (a letter may have landed first)
                        var cur = Encoding.UTF8.GetString(data.BufTextSpan);
                        var next = slash.Apply(cur);
                        if (!string.Equals(next, cur, StringComparison.Ordinal) && Encoding.UTF8.GetByteCount(next) < data.BufSize - 1)
                            Replace(data, next);
                    }
                    if (pendingAppend != null)
                    {
                        var add = pendingAppend;
                        pendingAppend = null;
                        if (Encoding.UTF8.GetByteCount(add) + data.BufTextLen < data.BufSize - 1)
                        {
                            data.InsertChars(data.BufTextLen, add);
                            MoveCursorToEnd(data);
                        }
                    }
                    if (moveCursorToEnd)
                    {
                        moveCursorToEnd = false;
                        MoveCursorToEnd(data);
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "input callback");
        }
        return 0;
    }

    private static void Replace(ImGuiInputTextCallbackDataPtr data, string s)
    {
        data.DeleteChars(0, data.BufTextLen);
        data.InsertChars(0, s);
        MoveCursorToEnd(data);
    }

    private static void MoveCursorToEnd(ImGuiInputTextCallbackDataPtr data)
    {
        data.CursorPos = data.BufTextLen;
        data.SelectionStart = data.BufTextLen;
        data.SelectionEnd = data.BufTextLen;
    }

    private void PruneMissingAutoTranslates()
    {
        CompletionIndex.Prune(text, pendingAt);
    }

    private void SearchPopupEntries()
    {
        if (compIsCommand) ui.Host.SearchCommands(compQuery, cmdResults, 20);
        else if (compGroup is { } grp)
        {
            // inside a category: all of it, or what the search matches in it
            if (string.IsNullOrWhiteSpace(compQuery)) ui.Host.CompletionsInGroup(grp, compResults, 6000);
            else ui.Host.SearchCompletions(compQuery, compResults, 200, grp);
        }
        else ui.Host.SearchCompletions(compQuery, compResults, 50);
    }

    private void DrawCompletionPopup()
    {
        const string popupId = "##pc_atcomp";
        if (compOpen)
        {
            compOpen = false;
            SearchPopupEntries();
            compLastQuery = compQuery;
            ImGui.OpenPopup(popupId);
        }
        var gap = ImGui.GetStyle().ItemSpacing.Y * 0.5f;
        var up = ChannelTray.OpensUpward(compAnchorMin.Y, ImGui.GetWindowViewport().Pos.Y, ImGui.GetFrameHeightWithSpacing() * 8f);
        if (up) ImGui.SetNextWindowPos(new Vector2(compAnchorMin.X, compAnchorMin.Y - gap), ImGuiCond.Always, new Vector2(0f, 1f));
        else ImGui.SetNextWindowPos(new Vector2(compAnchorMin.X, compAnchorMax.Y + gap), ImGuiCond.Always, Vector2.Zero);
        ImGui.SetNextWindowSizeConstraints(new Vector2(300f * Theme.Scale, 0f), new Vector2(520f * Theme.Scale, 280f * Theme.Scale));
        using var popupScope3 = ImRaii.Popup(popupId);
        if (!popupScope3.Success) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) || ui.PadBackPressed)
        {
            ImGui.CloseCurrentPopup();
            focusRequested = true;
            return;
        }
        if (compFocusSearch) { ImGui.SetKeyboardFocusHere(); compFocusSearch = false; }
        var groups = ui.Host.CompletionGroups;
        var queryWasEmpty = compQuery.Length == 0; // before this frame's typing: Backspace that empties the search is not "back"
        ImGui.SetNextItemWidth(-1f);
        var searchHint = compIsCommand ? "Filter /commands..." : compGroup != null ? "Search this category..." : "Search phrases or pick a category...";
        ImGui.InputTextWithHint("##pc_atcomp_q", searchHint, ref compQuery, 100);
        if (!string.Equals(compQuery, compLastQuery, StringComparison.Ordinal))
        {
            compLastQuery = compQuery;
            compSelected = 0;
            compScrollToSelected = true;
            SearchPopupEntries();
        }

        var browsingCategories = !compIsCommand && string.IsNullOrWhiteSpace(compQuery) && compGroup == null && groups.Count > 0;
        if (!compIsCommand && compGroup != null)
        {
            if (PrimeTheme.SmallButton("< All categories") || (queryWasEmpty && compQuery.Length == 0 && ImGui.IsKeyPressed(ImGuiKey.Backspace, false)))
            {
                // back to the categories, on the one that was open
                var was = compGroup;
                compGroup = null;
                compQuery = "";
                compLastQuery = "";
                compSelected = 0;
                for (var i = 0; i < groups.Count; i++)
                    if (groups[i].Group == was) { compSelected = i; break; }
                compScrollToSelected = true;
                return;
            }
            ImGui.SameLine();
            foreach (var g in groups)
            {
                if (g.Group == compGroup)
                {
                    ImGui.TextColored(Theme.Muted, g.Title);
                    break;
                }
            }
        }

        if (browsingCategories)
        {
            var gCount = groups.Count;
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow, true)) { compSelected = Math.Min(gCount - 1, compSelected + 1); compScrollToSelected = true; }
            if (ImGui.IsKeyPressed(ImGuiKey.UpArrow, true)) { compSelected = Math.Max(0, compSelected - 1); compScrollToSelected = true; }
            var acceptCat = ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false);
            if (acceptCat && compSelected >= 0 && compSelected < gCount)
            {
                compGroup = groups[compSelected].Group;
                compSelected = 0;
                compScrollToSelected = true;
                SearchPopupEntries();
                return;
            }
            using (var childScope = ImRaii.Child("##pc_atcomp_cats", new Vector2(0f, Math.Min(gCount, 9) * ImGui.GetTextLineHeightWithSpacing() + 6f), false))
            {
                if (childScope.Success)
                {
                    for (var i = 0; i < gCount; i++)
                    {
                        var g = groups[i];
                        if (ImGui.Selectable($"{g.Title}  ({g.Count})##cat{g.Group}", i == compSelected))
                        {
                            compGroup = g.Group;
                            compSelected = 0;
                            compScrollToSelected = true;
                            SearchPopupEntries();
                            break;
                        }
                        if (i == compSelected && compScrollToSelected) { ImGui.SetScrollHereY(0.5f); compScrollToSelected = false; }
                    }
                }
            }
            return;
        }

        var count = compIsCommand ? cmdResults.Count : compResults.Count;
        if (count == 0)
        {
            ImGui.TextColored(Theme.Muted, compIsCommand ? "No matching commands."
                : groups.Count == 0 ? "Auto-translate phrases are still loading. Try again in a moment."
                : compGroup != null ? "No matching phrases in this category."
                : "No matching phrases.");
            return;
        }
        if (compSelected >= count) compSelected = count - 1;
        if (ImGui.IsKeyPressed(ImGuiKey.DownArrow, true)) { compSelected = Math.Min(count - 1, compSelected + 1); compScrollToSelected = true; }
        if (ImGui.IsKeyPressed(ImGuiKey.UpArrow, true)) { compSelected = Math.Max(0, compSelected - 1); compScrollToSelected = true; }
        var acceptKey = ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false);
        if (acceptKey && compSelected >= 0 && compSelected < count)
        {
            if (compIsCommand) AcceptCommandCompletion(cmdResults[compSelected]);
            else AcceptCompletion(compResults[compSelected]);
            ImGui.CloseCurrentPopup();
            return;
        }
        using (var childScope2 = ImRaii.Child("##pc_atcomp_list", new Vector2(0f, Math.Min(count, 8) * ImGui.GetTextLineHeightWithSpacing() + 6f), false))
        {
            if (childScope2.Success)
            {
                for (var i = 0; i < count; i++)
                {
                    if (compIsCommand)
                    {
                        var c = cmdResults[i];
                        var shortPart = c.ShortCommand.Length > 0 && !string.Equals(c.ShortCommand, c.Command, StringComparison.OrdinalIgnoreCase)
                            ? $" ({c.ShortCommand})"
                            : "";
                        var descPart = c.Description.Length > 0 ? $"  - {c.Description}" : "";
                        if (ImGui.Selectable($"{c.Command}{shortPart}{descPart}##cmd{i}", i == compSelected))
                        {
                            AcceptCommandCompletion(c);
                            ImGui.CloseCurrentPopup();
                            break;
                        }
                        if (i == compSelected && compScrollToSelected) { ImGui.SetScrollHereY(0.5f); compScrollToSelected = false; }
                    }
                    else
                    {
                        var e = compResults[i];
                        var label = string.IsNullOrEmpty(e.GroupTitle) || compGroup != null ? $"{e.Text}##at{i}" : $"{e.Text}  [{e.GroupTitle}]##at{i}";
                        if (ImGui.Selectable(label, i == compSelected))
                        {
                            AcceptCompletion(e);
                            ImGui.CloseCurrentPopup();
                            break;
                        }
                        if (i == compSelected && compScrollToSelected) { ImGui.SetScrollHereY(0.5f); compScrollToSelected = false; }
                    }
                }
            }
        }
    }

    private void AcceptCommandCompletion(CommandEntry entry)
    {
        var cur = text;
        var s = Math.Clamp(compStart, 0, cur.Length);
        var len = Math.Clamp(compLength, 0, cur.Length - s);
        var prefix = cur.Substring(0, s);
        var suffix = cur.Substring(s + len);
        var insert = suffix.Length > 0 && char.IsWhiteSpace(suffix[0]) ? entry.Command : entry.Command + " ";
        var next = prefix + insert + suffix;
        if (Encoding.UTF8.GetByteCount(next) < MaxInputBytes) text = next;
        focusRequested = true;
        moveCursorToEnd = true;
    }

    private void AcceptCompletion(CompletionEntry entry)
    {
        var token = CompletionIndex.FormatToken(entry.Text);
        var cur = text;
        var s = Math.Clamp(compStart, 0, cur.Length);
        var len = Math.Clamp(compLength, 0, cur.Length - s);
        var prefix = cur.Substring(0, s);
        var suffix = cur.Substring(s + len);
        var insert = suffix.Length > 0 && char.IsWhiteSpace(suffix[0]) ? token : token + " ";
        var next = prefix + insert + suffix;
        if (Encoding.UTF8.GetByteCount(next) < MaxInputBytes)
        {
            text = next;
            pendingAt.Add(new PendingAutoTranslate(token, entry.Group, entry.Key, entry.Text));
        }
        focusRequested = true;
        moveCursorToEnd = true;
    }
}
