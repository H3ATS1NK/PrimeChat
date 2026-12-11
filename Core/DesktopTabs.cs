// Pure. The desktop window's close and pin for tell tabs: the same two actions as the chat window's tab menu, chosen
// here (which tab, which action, which tab after), asked for on the window's thread and done on the framework thread
// by ChatUi.CloseTellTab / ChatUi.SetPinned (the one path).
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

public enum DesktopTabActionKind { Close, Pin, Unpin }

/// <summary>A close or pin the player asked for in the desktop window, for the tab with this id.</summary>
public readonly record struct DesktopTabAction(DesktopTabActionKind Kind, string TabId);

/// <summary>What a press or click in the desktop window comes to: the action to queue (null: none), the status line
/// ("" leaves it as it is), and the tab to show once a closed tab is gone (null: the first tab).</summary>
public readonly record struct DesktopTabPlan(DesktopTabAction? Action, string Status, string? LandOn)
{
    public static readonly DesktopTabPlan None = new(null, "", null);
}

/// <summary>What the input box does when the tab on screen changed: nothing (no change), aim at the new tab's channel or
/// person, or keep its channel and person because a typed line was there and the player did not pick the tab.</summary>
public enum DesktopAim { None, ToTab, Keep }

/// <summary>
/// From the desktop window's thread to the framework thread: the window queues what the player clicked or pressed, the
/// framework thread hands each action to ChatUi in order. Nothing here changes a tab. Thread-safe.
/// </summary>
public sealed class DesktopTabActions
{
    /// <summary>More than this many waiting actions are refused (a stuck framework thread cannot grow the queue).</summary>
    public const int Max = 8;

    private readonly object gate = new();
    private readonly Queue<DesktopTabAction> waiting = new();
    private bool applying;
    private bool errorReported;

    /// <summary>An action is waiting or being done; the window reads the tabs again once this is false.</summary>
    public bool Busy { get { lock (gate) return waiting.Count > 0 || applying; } }

    /// <summary>Actions that threw (the first one is reported, see <see cref="Drain"/>).</summary>
    public int Errors { get; private set; }

    /// <summary>Window thread: queue an action. False for an empty tab id or a full queue.</summary>
    public bool TryQueue(DesktopTabAction action)
    {
        if (string.IsNullOrEmpty(action.TabId)) return false;
        lock (gate)
        {
            if (waiting.Count >= Max) return false;
            waiting.Enqueue(action);
            return true;
        }
    }

    /// <summary>Framework thread: hand every waiting action to <paramref name="apply"/>, oldest first. Returns how many.
    /// An action that throws is dropped and the ones after it still run; the first error of this queue's life goes to
    /// <paramref name="onError"/> (one log line, not one per click), the rest are only counted.</summary>
    public int Drain(Action<DesktopTabAction> apply, Action<DesktopTabAction, Exception>? onError = null)
    {
        DesktopTabAction[] batch;
        lock (gate)
        {
            if (waiting.Count == 0) return 0;
            batch = waiting.ToArray();
            waiting.Clear();
            applying = true;
        }
        try
        {
            foreach (var a in batch)
            {
                try { apply(a); }
                catch (Exception ex)
                {
                    Errors++;
                    if (errorReported) continue;
                    errorReported = true;
                    try { onError?.Invoke(a, ex); } catch (Exception) { /* reporting must not stop the rest */ }
                }
            }
        }
        finally { lock (gate) applying = false; }
        return batch.Length;
    }

    /// <summary>Plugin unload: drop what is waiting.</summary>
    public void Clear()
    {
        lock (gate) waiting.Clear();
    }
}

/// <summary>What the desktop window shows for a tab; the words are the chat window's (TellTabs).</summary>
public static class DesktopTabs
{
    /// <summary>The keyboard shortcut shown next to "Close tell tab", as in the chat window's tab menu.</summary>
    public const string CloseKey = "Ctrl+W";

    /// <summary>The status line for Ctrl+W on a tab that is not a tell tab.</summary>
    public const string NotATellTab = CloseKey + " closes a tell tab. This tab is not one.";

    /// <summary>The status line for Ctrl+W while the input box holds a line.</summary>
    public const string DraftKeepsTab = CloseKey + " closes a tell tab when the input box is empty.";

    /// <summary>The input box holds a line (spaces alone are not one: Enter does not send them).</summary>
    public static bool HasDraft(string? inputText) => !string.IsNullOrWhiteSpace(inputText);

    /// <summary>The status line when the queue is full (the framework thread is not running for a moment).</summary>
    public const string Busy = "Busy. Try again in a moment.";

    /// <summary>The close button's tooltip.</summary>
    public const string CloseButtonTip = TellTabs.CloseItem + " (" + CloseKey + ")";

    /// <summary>A per-person tell tab: it has the close button, Ctrl+W and the pin and close menu.</summary>
    public static bool HasTellActions(string? tellPartner) => tellPartner != null;

    /// <summary>The tab's name in the picker. A pinned tell tab says so (the chat window draws a pin on the tab).</summary>
    public static string Label(string name, string? tellPartner, bool pinned) =>
        tellPartner == null ? name ?? "" : "Tells: " + tellPartner + (pinned ? " (pinned)" : "");

    /// <summary>The picker's tooltip on a tell tab (null on other tabs): what happens at logout, and where pin and close are.</summary>
    public static string? Tooltip(string? tellPartner, bool pinned) => tellPartner == null ? null
        : (pinned ? "Pinned: stays after you log out." : "Put away when you log out; back with its lines at the next tell.")
          + "\nRight-click: " + (pinned ? "unpin" : "pin") + " or close (" + CloseKey + ")";
}

/// <summary>
/// The desktop window's tab picker, window thread only: the tabs it lists, the one on screen, and every close and pin
/// choice (which tab, which action, which tab after). The window draws it and passes clicks and keys in; nothing here
/// changes a tab (the framework thread does, through <see cref="DesktopTabActions"/> and ChatUi).
/// </summary>
public sealed class DesktopTabPicker
{
    /// <summary>The window reads the store's tabs at least this often (a tab made or closed in the chat window).</summary>
    public const long PollMs = 2000;

    private readonly List<TabDefinition> tabs = new();
    private readonly List<string> labels = new();
    private string? landOn;      // where a close the queue took lands, once the closed tab is gone
    private bool readSoon;       // a close or pin was queued: read the tabs as soon as the queue is done
    private bool closeKeyHeld;   // Ctrl+W is down: its repeats close nothing
    private bool clickClosed;
    private long lastClickCloseAt;
    private bool everRead;
    private long readAt;
    private string? aimedFor;    // the tab the input box's channel and person were last set from
    private bool shownPicked = true; // the tab on screen is the player's pick (or the window's start), not a close's
    private bool everShown;
    private bool kept;           // the last aim kept the box for a typed line (it follows the tab again once that line is sent)

    public DesktopTabPicker(string? shownId) => ShownId = shownId;

    /// <summary>The tabs as last read (TabsSnapshot copies; window thread only).</summary>
    public IReadOnlyList<TabDefinition> Tabs => tabs;
    /// <summary>The picker's item texts, one per tab.</summary>
    public IReadOnlyList<string> Labels => labels;
    /// <summary>The tab on screen.</summary>
    public string? ShownId { get; private set; }
    public int ShownIndex => ShownId == null ? -1 : tabs.FindIndex(t => t.Id == ShownId);
    public TabDefinition? Shown { get { var i = ShownIndex; return i >= 0 ? tabs[i] : null; } }

    /// <summary>Read the store's tabs now: at the start, as soon as a close or pin this window asked for is done, and
    /// every <see cref="PollMs"/>.</summary>
    public bool ShouldRead(long nowMs, bool actionsBusy) =>
        !everRead || tabs.Count == 0 || (readSoon && !actionsBusy) || nowMs - readAt > PollMs;

    /// <summary>
    /// The store's tabs (TabsSnapshot). Returns true when the list changed (the picker's items are rebuilt). The tab on
    /// screen stays while it exists; once a closed tab is gone, the window shows the tab its close landed on (the left
    /// neighbour, as the chat window does), else the first tab.
    /// </summary>
    public bool Read(IReadOnlyList<TabDefinition> snapshot, long nowMs, bool actionsBusy)
    {
        everRead = true;
        readAt = nowMs;
        if (!actionsBusy) readSoon = false;
        var same = snapshot.Count == tabs.Count;
        for (var i = 0; same && i < snapshot.Count; i++) same = Same(snapshot[i], tabs[i]);
        if (!same)
        {
            tabs.Clear();
            labels.Clear();
            foreach (var t in snapshot)
            {
                tabs.Add(t);
                labels.Add(DesktopTabs.Label(t.Name, t.TellPartner, t.Pinned));
            }
        }
        if (ShownIndex < 0)
        {
            var gone = ShownId != null && everShown; // a close, or the tab went away elsewhere: not the player's pick
            ShownId = landOn != null && tabs.Exists(t => t.Id == landOn) ? landOn : tabs.Count > 0 ? tabs[0].Id : null;
            if (gone) shownPicked = false;
        }
        everShown |= ShownId != null;
        if (!actionsBusy) landOn = null; // every close asked for is done: the next close sets its own
        return !same;
    }

    private static bool Same(TabDefinition a, TabDefinition b) =>
        a.Id == b.Id && a.Name == b.Name && a.TellPartner == b.TellPartner && a.Pinned == b.Pinned
        && a.FoldSpam == b.FoldSpam && a.ShowChannelTag == b.ShowChannelTag
        && (a.Channels ?? new HashSet<ChatChannel>()).SetEquals(b.Channels ?? new HashSet<ChatChannel>());

    /// <summary>The picker's selection (also Ctrl+Tab and Alt+1..9). True when the tab on screen changed.</summary>
    public bool Select(int index)
    {
        if (index < 0 || index >= tabs.Count || tabs[index].Id == ShownId) return false;
        ShownId = tabs[index].Id;
        shownPicked = true;
        return true;
    }

    /// <summary>
    /// After the tab on screen changed (and once at the start): aim the input box at the tab (its channel, or the tell
    /// tab's person) when the player picked the tab or nothing is typed; KEEP the box's channel and person when the tab
    /// changed by a close or went away elsewhere while a line was typed, so the line goes where it was typed. A kept aim
    /// stays until the player picks a tab or the box is empty (<see cref="InputEmptied"/>). <see cref="DesktopAim.None"/> when the box was already set for this tab.
    /// </summary>
    public DesktopAim Aim(bool draftTyped)
    {
        var t = Shown;
        if (t == null || t.Id == aimedFor) return DesktopAim.None;
        var keep = !shownPicked && aimedFor != null && draftTyped;
        aimedFor = t.Id;
        kept = keep;
        return keep ? DesktopAim.Keep : DesktopAim.ToTab;
    }

    /// <summary>The input box is empty: its line was sent or cleared by hand. A box kept for that line follows the tab on
    /// screen again at the next <see cref="Aim"/> (the chat window does the same after sending a kept line).</summary>
    public void InputEmptied()
    {
        if (kept) aimedFor = null;
        kept = false;
    }

    /// <summary>The player set the channel or the person by hand (the channel box, Ctrl+Up/Down, Ctrl+R, the name box): a
    /// kept box is theirs now, so emptying it later leaves their pick (<see cref="InputEmptied"/> does nothing). Not a
    /// re-aim: the box stays as they set it.</summary>
    public void ChannelPicked() => kept = false;

    /// <summary>Ctrl+W went down. While it is held the key repeats; only the first press closes (as the chat window,
    /// which ignores repeats), until <see cref="CloseKeyUp"/>. While the input box holds a line
    /// (<paramref name="draftTyped"/>), the key closes nothing: after a close the window shows another tab, and the
    /// line would follow that tab's channel or person.</summary>
    public DesktopTabPlan CloseKeyDown(bool draftTyped)
    {
        if (closeKeyHeld) return DesktopTabPlan.None;
        closeKeyHeld = true;
        if (draftTyped) return new DesktopTabPlan(null, DesktopTabs.DraftKeepsTab, null);
        return CloseShown();
    }

    /// <summary>Ctrl+W came up, or the window lost the keyboard (the next press counts again).</summary>
    public void CloseKeyUp() => closeKeyHeld = false;

    /// <summary>The × or the menu's close item. A second close click within <paramref name="doubleClickMs"/> of the last
    /// is the second half of a double-click and closes nothing.</summary>
    public DesktopTabPlan CloseClick(long nowMs, int doubleClickMs)
    {
        if (clickClosed && nowMs - lastClickCloseAt < Math.Max(0, doubleClickMs)) return DesktopTabPlan.None;
        var plan = CloseShown();
        if (plan.Action != null) { clickClosed = true; lastClickCloseAt = nowMs; }
        return plan;
    }

    /// <summary>Close the tell tab on screen; it lands on its left neighbour (the right one when it is first).</summary>
    private DesktopTabPlan CloseShown()
    {
        var i = ShownIndex;
        if (i < 0 || !TellTabs.IsPerPerson(tabs[i])) return new DesktopTabPlan(null, DesktopTabs.NotATellTab, null);
        var land = i > 0 ? tabs[i - 1].Id : tabs.Count > 1 ? tabs[1].Id : null;
        return new DesktopTabPlan(new DesktopTabAction(DesktopTabActionKind.Close, tabs[i].Id), TellTabs.ClosedNote(tabs[i].TellPartner!), land);
    }

    /// <summary>The menu's pin item: pin the tell tab on screen, or unpin it when it is pinned.</summary>
    public DesktopTabPlan TogglePin()
    {
        var t = Shown;
        if (!TellTabs.IsPerPerson(t)) return DesktopTabPlan.None;
        var pin = !t!.Pinned;
        return new DesktopTabPlan(new DesktopTabAction(pin ? DesktopTabActionKind.Pin : DesktopTabActionKind.Unpin, t.Id), TellTabs.PinnedNote(pin), null);
    }

    /// <summary>The right-click menu opens only on a tell tab; <paramref name="pinned"/> ticks its pin item.</summary>
    public bool MenuOpens(out bool pinned)
    {
        var t = Shown;
        pinned = t?.Pinned == true;
        return TellTabs.IsPerPerson(t);
    }

    /// <summary>Hand the plan's action to the queue. Returns the status line to show ("" leaves it). Only when the queue
    /// took it: the tabs are read again as soon as it is done, and a close lands where the plan says.</summary>
    public string Ask(DesktopTabPlan plan, Func<DesktopTabAction, bool> tryQueue)
    {
        if (plan.Action is not { } a) return plan.Status;
        if (!tryQueue(a)) return DesktopTabs.Busy;
        readSoon = true;
        if (plan.LandOn != null) landOn = plan.LandOn;
        return plan.Status;
    }
}
