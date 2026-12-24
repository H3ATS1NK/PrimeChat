// Pure. The desktop window's close and pin for tell tabs: the same two actions as the chat window's tab menu, chosen
// here (which tab, which action; the landing and the input box's aim are the chat window's Core, TabLanding and
// AimKeep), asked for on the window's thread and done on the framework thread by ChatUi.CloseTellTab / ChatUi.SetPinned
// (the one path).
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

public enum DesktopTabActionKind { Close, Pin, Unpin }

/// <summary>A close or pin the player asked for in the desktop window, for the tab with this id.</summary>
public readonly record struct DesktopTabAction(DesktopTabActionKind Kind, string TabId);

/// <summary>What a press or click in the desktop window comes to: the action to queue (null: none) and the status line
/// ("" leaves it as it is). Where the window lands after a close is TabLanding's choice, as in the chat window.</summary>
public readonly record struct DesktopTabPlan(DesktopTabAction? Action, string Status)
{
    public static readonly DesktopTabPlan None = new(null, "");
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

    /// <summary>The status line for Ctrl+W on a tab that is not a tell tab (the chat window's words).</summary>
    public static readonly string NotATellTab = TellTabs.NotATellTabNote(false);

    /// <summary>The status line for Ctrl+W while the input box holds a line (the chat window's words).</summary>
    public static readonly string DraftKeepsTab = TellTabs.KeyNeedsEmptyInputNote(false);

    /// <summary>The input box holds a line (spaces alone are not one: Enter does not send them).</summary>
    public static bool HasDraft(string? inputText) => !TellTabs.KeyMayClose(inputText);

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
        : TellTabs.TabTip(pinned)
          + "\nRight-click: " + (pinned ? "unpin" : "pin") + " or close (" + CloseKey + ")";
}

/// <summary>
/// The desktop window's tab picker, window thread only: the tabs it lists, the one on screen, and every close and pin
/// choice (which tab, which action). The window draws it and passes clicks and keys in; nothing here
/// changes a tab (the framework thread does, through <see cref="DesktopTabActions"/> and ChatUi).
/// </summary>
public sealed class DesktopTabPicker
{
    /// <summary>The window reads the store's tabs at least this often (a tab made or closed in the chat window).</summary>
    public const long PollMs = 2000;

    private readonly List<TabDefinition> tabs = new();
    private readonly List<string> labels = new();
    // the chat window's Core for the tab on screen and the input box's aim: TabLanding records the player's picks and
    // chooses every landing; AimKeep holds a typed line's own channel and person (InputAim.FollowsTab)
    private readonly TabLanding landing = new();
    private readonly AimKeep keep = new();
    private bool readSoon;       // a close or pin was queued: read the tabs as soon as the queue is done
    private bool closeKeyHeld;   // Ctrl+W is down: its repeats close nothing
    private bool clickClosed;
    private long lastClickCloseAt;
    private bool everRead;
    private long readAt;
    private string? aimedFor;    // the tab the input box was last aimed (or kept) for; null: aim at the next tab shown

    public DesktopTabPicker(string? shownId) => ShownId = shownId;

    /// <summary>The tabs as last read (TabsSnapshot copies, shown tabs only; window thread only).</summary>
    public IReadOnlyList<TabDefinition> Tabs => tabs;
    /// <summary>The picker's item texts, one per tab.</summary>
    public IReadOnlyList<string> Labels => labels;
    /// <summary>The tab on screen.</summary>
    public string? ShownId { get; private set; }
    public TabDefinition? CommandTab => keep.CommandTab(Shown);
    public int ShownIndex => ShownId == null ? -1 : tabs.FindIndex(t => t.Id == ShownId);
    public TabDefinition? Shown { get { var i = ShownIndex; return i >= 0 ? tabs[i] : null; } }

    /// <summary>Read the store's tabs now: at the start, as soon as a close or pin this window asked for is done, and
    /// every <see cref="PollMs"/>.</summary>
    public bool ShouldRead(long nowMs, bool actionsBusy) =>
        !everRead || tabs.Count == 0 || (readSoon && !actionsBusy) || nowMs - readAt > PollMs;

    /// <summary>
    /// The store's tabs (TabsSnapshot); only shown tabs are listed (<see cref="TellTabs.IsShown"/>). Returns true when the
    /// list changed (the picker's items are rebuilt). The tab on screen stays while it is in the row; once it leaves
    /// (closed here or in the chat window, hidden at logout), the window lands where the chat window does: the nearest
    /// tab to its left that is still there (<see cref="TabLanding"/>).
    /// </summary>
    public bool Read(IReadOnlyList<TabDefinition> snapshot, long nowMs, bool actionsBusy)
    {
        everRead = true;
        readAt = nowMs;
        if (!actionsBusy) readSoon = false;
        var row = new List<TabDefinition>(snapshot.Count);
        foreach (var t in snapshot) if (TellTabs.IsShown(t)) row.Add(t);
        var same = row.Count == tabs.Count;
        for (var i = 0; same && i < row.Count; i++) same = Same(row[i], tabs[i]);
        if (same)
        {
            // Keep selection and labels intact when only the active send channel changed.
            for (int i = 0; i < row.Count; ++i) tabs[i].LastSendChannel = row[i].LastSendChannel;
        }
        else
        {
            tabs.Clear();
            labels.Clear();
            foreach (var t in row)
            {
                tabs.Add(t);
                labels.Add(DesktopTabs.Label(t.Name, t.TellPartner, t.Pinned));
            }
        }
        ShownId = landing.Frame(ShownId, tabs); // the picker shows the tab on screen; a landing replaces a tab that left
        return !same;
    }

    private static bool Same(TabDefinition a, TabDefinition b) =>
        a.Id == b.Id && a.Name == b.Name && a.TellPartner == b.TellPartner && a.Pinned == b.Pinned
        && a.FoldSpam == b.FoldSpam && a.ShowChannelTag == b.ShowChannelTag
        && (a.Channels ?? new HashSet<ChatChannel>()).SetEquals(b.Channels ?? new HashSet<ChatChannel>());

    /// <summary>The player's pick of a tab: the picker, Ctrl+Tab, Alt+1..9, Ctrl+R. Recorded as their pick
    /// (<see cref="TabLanding.Pick"/>). The window showing a landing selects that tab in the picker too; it is the tab on
    /// screen already, so it changes nothing and is no pick. True when the tab on screen changed.</summary>
    public bool Select(int index)
    {
        if (index < 0 || index >= tabs.Count || tabs[index].Id == ShownId) return false;
        landing.Pick(tabs[index].Id);
        ShownId = landing.Frame(tabs[index].Id, tabs); // the picker shows it at once
        return true;
    }

    /// <summary>
    /// After the tab on screen changed (and once at the start): the chat window's aim rule. The input box takes the tab's
    /// channel (or the tell tab's person) when the player picked the tab or nothing is typed
    /// (<see cref="InputAim.FollowsTab"/> with the recorded pick, <see cref="TabLanding.TakePick"/>); else the typed line
    /// keeps its channel and person (<see cref="AimKeep"/>) until the player picks a tab, the box is empty
    /// (<see cref="InputChanged"/>) or the player sets the channel or person by hand (<see cref="ChannelPicked"/>).
    /// <see cref="DesktopAim.None"/> when the box was already set for this tab.
    /// </summary>
    public DesktopAim Aim(string? draft)
    {
        var t = Shown;
        if (t == null || t.Id == aimedFor) return DesktopAim.None;
        var picked = landing.TakePick(t.Id) | aimedFor == null; // the window's first tab, or after a release: follow
        aimedFor = t.Id;
        return keep.TabChanged(InputAim.FollowsTab(picked, draft), t) ? DesktopAim.ToTab : DesktopAim.Keep;
    }

    /// <summary>The input box's text changed. True once, when a kept box became empty (its line was sent, which clears it,
    /// or cleared by hand): the keep ends and the next <see cref="Aim"/> aims the box at the tab on screen.</summary>
    public bool InputChanged(string? draft)
    {
        if (!keep.ReleaseIfEmpty(draft)) return false;
        aimedFor = null;
        return true;
    }

    /// <summary>The player set the channel or the person by hand (the channel box, Ctrl+Up/Down, Ctrl+R, the name box): a
    /// kept box is theirs now, and emptying it later leaves their pick (<see cref="AimKeep.HandPick"/>: no re-aim).</summary>
    public void ChannelPicked() => keep.HandPick();

    /// <summary>Ctrl+W went down. While it is held the key repeats; only the first press closes (as the chat window,
    /// which ignores repeats), until <see cref="CloseKeyUp"/>. While the input box holds a line
    /// (<paramref name="draftTyped"/>), the key closes nothing, as in the chat window.</summary>
    public DesktopTabPlan CloseKeyDown(bool draftTyped)
    {
        if (closeKeyHeld) return DesktopTabPlan.None;
        closeKeyHeld = true;
        if (draftTyped) return new DesktopTabPlan(null, DesktopTabs.DraftKeepsTab);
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

    /// <summary>Close the tell tab on screen. Where the window lands once it is gone is <see cref="TabLanding"/>'s choice.</summary>
    private DesktopTabPlan CloseShown()
    {
        var i = ShownIndex;
        if (i < 0 || !TellTabs.IsPerPerson(tabs[i])) return new DesktopTabPlan(null, DesktopTabs.NotATellTab);
        return new DesktopTabPlan(new DesktopTabAction(DesktopTabActionKind.Close, tabs[i].Id), TellTabs.ClosedNote(tabs[i].TellPartner!));
    }

    /// <summary>The menu's pin item: pin the tell tab on screen, or unpin it when it is pinned.</summary>
    public DesktopTabPlan TogglePin()
    {
        var t = Shown;
        if (!TellTabs.IsPerPerson(t)) return DesktopTabPlan.None;
        var pin = !t!.Pinned;
        return new DesktopTabPlan(new DesktopTabAction(pin ? DesktopTabActionKind.Pin : DesktopTabActionKind.Unpin, t.Id), TellTabs.PinnedNote(pin));
    }

    /// <summary>The right-click menu opens only on a tell tab; <paramref name="pinned"/> ticks its pin item.</summary>
    public bool MenuOpens(out bool pinned)
    {
        var t = Shown;
        pinned = t?.Pinned == true;
        return TellTabs.IsPerPerson(t);
    }

    /// <summary>Hand the plan's action to the queue. Returns the status line to show ("" leaves it). Only when the queue
    /// took it: the tabs are read again as soon as it is done.</summary>
    public string Ask(DesktopTabPlan plan, Func<DesktopTabAction, bool> tryQueue)
    {
        if (plan.Action is not { } a) return plan.Status;
        if (!tryQueue(a)) return DesktopTabs.Busy;
        readSoon = true;
        return plan.Status;
    }
}
