// Pure. The desktop window's close and pin for tell tabs: the same two actions as the chat window's tab menu, asked for
// on the window's thread and done on the framework thread by ChatUi.CloseTellTab / ChatUi.SetPinned (the one path).
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

public enum DesktopTabActionKind { Close, Pin, Unpin }

/// <summary>A close or pin the player asked for in the desktop window, for the tab with this id.</summary>
public readonly record struct DesktopTabAction(DesktopTabActionKind Kind, string TabId);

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

    /// <summary>An action is waiting or being done; the window reads the tabs again once this is false.</summary>
    public bool Busy { get { lock (gate) return waiting.Count > 0 || applying; } }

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
    /// An action that throws is dropped; the ones after it still run.</summary>
    public int Drain(Action<DesktopTabAction> apply)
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
                catch (Exception) { /* the tab is gone or the UI is closing: nothing to undo */ }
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

/// <summary>What the desktop window shows and does for its tab picker; the words are the chat window's (TellTabs).</summary>
public static class DesktopTabs
{
    /// <summary>The keyboard shortcut shown next to "Close tell tab", as in the chat window's tab menu.</summary>
    public const string CloseKey = "Ctrl+W";

    /// <summary>A per-person tell tab: it has the close button, Ctrl+W and the pin and close menu.</summary>
    public static bool HasTellActions(string? tellPartner) => tellPartner != null;

    /// <summary>The tab's name in the picker. A pinned tell tab says so (the chat window draws a pin on the tab).</summary>
    public static string Label(string name, string? tellPartner, bool pinned) =>
        tellPartner == null ? name ?? "" : "Tells: " + tellPartner + (pinned ? " (pinned)" : "");

    /// <summary>The picker's tooltip on a tell tab (null on other tabs): what happens at logout, and where pin and close are.</summary>
    public static string? Tooltip(string? tellPartner, bool pinned) => tellPartner == null ? null
        : (pinned ? "Pinned: stays after you log out." : "Put away when you log out; back with its lines at the next tell.")
          + "\nRight-click: " + (pinned ? "unpin" : "pin") + " or close (" + CloseKey + ")";

    /// <summary>The close button's tooltip.</summary>
    public const string CloseButtonTip = TellTabs.CloseItem + " (" + CloseKey + ")";

    /// <summary>Ctrl+W, the close button or the menu's close item on the tab shown: the action to queue (null on a tab
    /// that is not a tell tab) and the status line.</summary>
    public static (DesktopTabAction? Action, string Status) Close(string? tabId, string? tellPartner) =>
        HasTellActions(tellPartner) && !string.IsNullOrEmpty(tabId)
            ? (new DesktopTabAction(DesktopTabActionKind.Close, tabId!), TellTabs.ClosedNote(tellPartner!))
            : (null, CloseKey + " closes a tell tab. This tab is not one.");

    /// <summary>The menu's pin item set to <paramref name="pinned"/>: the action to queue (null on a tab that is not a tell
    /// tab) and the status line.</summary>
    public static (DesktopTabAction? Action, string Status) Pin(string? tabId, string? tellPartner, bool pinned) =>
        HasTellActions(tellPartner) && !string.IsNullOrEmpty(tabId)
            ? (new DesktopTabAction(pinned ? DesktopTabActionKind.Pin : DesktopTabActionKind.Unpin, tabId!), TellTabs.PinnedNote(pinned))
            : (null, "");
}
