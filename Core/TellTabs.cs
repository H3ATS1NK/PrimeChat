// Pure. Per-person tell tabs hide at the end of a game session unless pinned, and reappear at the next tell. See
// docs/dev/DESIGN.md §4.6.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace PrimeChat.Core;

/// <summary>
/// The life of a per-person tell tab (the owner, 2026-12-11: "they should hide the end of a game session and reappear
/// the next tell"). A tell tab is made by the first tell with someone (ChatStore, up to MaxTellTabs shown) or by hand.
/// Closing it, or the end of the game session (logout, or a plugin start at the title screen after the game was closed)
/// for an unpinned one, HIDES it: the tab itself (id, name, options, rules, pin, place in the row) moves to the saved
/// hidden list (ChatSettings.HiddenTellTabs) and nothing of it is lost. The next tell with that person, sent or
/// received, shows it again where it was, with its lines, whether or not auto tell tabs is on, while fewer than
/// MaxTellTabs tell tabs are shown; opening that person's tab by hand shows it too. No line is ever deleted.
///
/// Shown and hidden tabs live in two lists, so every reader of the tab list (tab bar, pad, settings, store, desktop
/// window) sees shown tabs only; <see cref="IsShown"/> is the one test of "this tab is shown" for any place that lists
/// or counts tabs.
/// </summary>
public static class TellTabs
{
    /// <summary>Hidden tabs kept at most; past it the oldest that hold nothing of the player's (default name and options,
    /// no rules, not pinned) are dropped first. A tab the player changed is never dropped.</summary>
    public const int MaxHidden = 100;

    /// <summary>A per-person tell tab (not the shared Tell tab).</summary>
    public static bool IsPerPerson(TabDefinition? t) => t?.TellPartner != null;

    /// <summary>The one test of "this tab is shown": every place that lists or counts tabs (tab bar, cap, the neighbour
    /// after a close, "never zero tabs", the desktop window) uses it.</summary>
    public static bool IsShown(TabDefinition? t) => t != null && !t.Hidden;

    /// <summary>A per-person tell tab that the end of the session hides.</summary>
    public static bool EndsWithSession(TabDefinition? t) => IsShown(t) && IsPerPerson(t) && !t!.Pinned;

    /// <summary>Shown tell tabs (the cap counts these).</summary>
    public static int CountShown(IEnumerable<TabDefinition?>? tabs)
    {
        var n = 0;
        if (tabs != null) foreach (var t in tabs) if (IsShown(t) && IsPerPerson(t)) n++;
        return n;
    }

    /// <summary>Hides the tell tab with this id (the ×, Ctrl+W, R2, the menus, the settings). The shown row never ends up
    /// empty: the default tabs are added. Returns the hidden tab, or null when id is not a shown tell tab.</summary>
    public static TabDefinition? Hide(List<TabDefinition>? shown, List<TabDefinition>? hidden, string? id)
    {
        if (shown == null || hidden == null || id == null) return null;
        var i = shown.FindIndex(t => t != null && t.Id == id);
        if (i < 0 || !IsPerPerson(shown[i])) return null;
        var tab = shown[i];
        shown.RemoveAt(i);
        Park(hidden, tab, i);
        NeverEmpty(shown);
        return tab;
    }

    /// <summary>The session ended (logout, or a start at the title screen), or "Close all tell tabs": hides every shown,
    /// unpinned tell tab. Pinned tabs and all other tabs stay. Returns how many were hidden.</summary>
    public static int EndSession(List<TabDefinition>? shown, List<TabDefinition>? hidden)
    {
        if (shown == null || hidden == null) return 0;
        var n = 0;
        for (var i = 0; i < shown.Count; i++)
        {
            if (!EndsWithSession(shown[i])) continue;
            var tab = shown[i];
            shown.RemoveAt(i);
            Park(hidden, tab, i + n); // its place in the row before any of this round was hidden
            n++;
            i--;
        }
        if (n > 0) NeverEmpty(shown);
        return n;
    }

    /// <summary>A plugin start: the session ended only when no character is logged in (the game was closed or the player
    /// logged out). A reload while logged in hides nothing.</summary>
    public static int AtPluginStart(bool loggedIn, List<TabDefinition>? shown, List<TabDefinition>? hidden) =>
        loggedIn ? 0 : EndSession(shown, hidden);

    /// <summary>The hidden tab for partner, or null.</summary>
    public static TabDefinition? FindHidden(IReadOnlyList<TabDefinition>? hidden, string? partner)
    {
        if (hidden == null || string.IsNullOrWhiteSpace(partner)) return null;
        foreach (var t in hidden)
            if (t?.TellPartner != null && TellTarget.SamePerson(t.TellPartner, partner)) return t;
        return null;
    }

    /// <summary>
    /// The saved settings take the tell tabs the store made or showed again at a tell (ChatHost.DrainCreatedTabs). A tab
    /// that was hidden moves back from the saved hidden list to its old place, as it was, and takes the partner (with the
    /// world it may have learned from the line) and last target from the store's copy; a new tab goes to the end; a shown
    /// tab saved without a world learns it. Returns true when the saved settings changed.
    /// </summary>
    public static bool TakeBack(List<TabDefinition>? shown, List<TabDefinition>? hidden, IEnumerable<TabDefinition>? made)
    {
        if (shown == null || made == null) return false;
        var changed = false;
        foreach (var t in made)
        {
            if (t == null) continue;
            var have = shown.Find(x => x != null && x.Id == t.Id);
            if (have == null)
            {
                var back = Show(shown, hidden, t.Id);
                if (back == null) shown.Add(t);
                else
                {
                    back.TellPartner = t.TellPartner;
                    back.LastTellTarget = t.LastTellTarget;
                }
                changed = true;
            }
            else if (have.TellPartner != null && t.TellPartner != null && have.TellPartner != t.TellPartner
                     && (TellTarget.SamePerson(have.TellPartner, t.TellPartner)
                         || (TellTarget.IsQualified(t.TellPartner) && !have.TellPartner.Contains('@')
                             && t.TellPartner.StartsWith(have.TellPartner + "@", StringComparison.OrdinalIgnoreCase))))
            {
                have.TellPartner = t.TellPartner;
                have.LastTellTarget = t.LastTellTarget;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>Shows a hidden tab again at its old place (or at the end): by id (the store showed it at a tell) or, when
    /// id is null, by partner (opened by hand). Returns the tab now shown, or null when none was hidden.</summary>
    public static TabDefinition? Show(List<TabDefinition>? shown, List<TabDefinition>? hidden, string? id, string? partner = null)
    {
        if (shown == null || hidden == null) return null;
        var tab = id != null ? hidden.Find(t => t != null && t.Id == id) : FindHidden(hidden, partner);
        if (tab == null) return null;
        hidden.Remove(tab);
        var at = Math.Clamp(tab.HiddenAt < 0 ? shown.Count : tab.HiddenAt, 0, shown.Count);
        tab.Hidden = false;
        tab.HiddenAt = -1;
        shown.Insert(at, tab);
        return tab;
    }

    /// <summary>Settings as loaded: every hidden list entry is marked hidden, a tab marked hidden in the shown list moves to
    /// the hidden list, a hidden tab whose person also has a shown tab is dropped (the shown one wins), and the hidden list
    /// is trimmed to MaxHidden. Returns true when anything changed.</summary>
    public static bool Normalise(List<TabDefinition>? shown, List<TabDefinition>? hidden)
    {
        if (shown == null || hidden == null) return false;
        var changed = hidden.RemoveAll(t => t == null || t.TellPartner == null) > 0;
        for (var i = 0; i < shown.Count; i++)
        {
            var t = shown[i];
            if (t == null || !t.Hidden) continue;
            shown.RemoveAt(i);
            if (t.TellPartner != null) Park(hidden, t, i);
            i--;
            changed = true;
        }
        foreach (var t in hidden) if (!t.Hidden) { t.Hidden = true; changed = true; }
        changed |= hidden.RemoveAll(h => shown.Exists(s => s?.TellPartner != null && TellTarget.SamePerson(s.TellPartner, h.TellPartner))) > 0;
        changed |= Trim(hidden);
        return changed;
    }

    private static void Park(List<TabDefinition> hidden, TabDefinition tab, int at)
    {
        tab.Hidden = true;
        tab.HiddenAt = at;
        hidden.RemoveAll(h => h != null && (h.Id == tab.Id || TellTarget.SamePerson(h.TellPartner, tab.TellPartner)));
        hidden.Add(tab); // newest last
        Trim(hidden);
    }

    private static bool Trim(List<TabDefinition> hidden)
    {
        var changed = false;
        for (var i = 0; hidden.Count > MaxHidden && i < hidden.Count; i++)
        {
            if (!IsPlain(hidden[i])) continue;
            hidden.RemoveAt(i--);
            changed = true;
        }
        return changed;
    }

    /// <summary>A tell tab as the store makes it: nothing the player chose would be lost with it.</summary>
    private static bool IsPlain(TabDefinition t)
    {
        if (t.Pinned || t.Rules.Count > 0) return false;
        var fresh = TabPresets.TellTab(t.TellPartner ?? "");
        return string.Equals(t.Name, fresh.Name, StringComparison.Ordinal) && t.SameRouting(fresh)
               && t.CountUnread == fresh.CountUnread && t.FoldSpam == fresh.FoldSpam && t.ShowChannelTag == fresh.ShowChannelTag;
    }

    private static void NeverEmpty(List<TabDefinition> shown)
    {
        if (!shown.Exists(IsShown)) shown.AddRange(TabPresets.Defaults());
    }

    // ------------------------------------------------------------------ what the player is told

    /// <summary>The status line after the session's tell tabs were hidden ("" for none).</summary>
    public static string PutAwayNote(int n) => n <= 0 ? ""
        : (n == 1 ? "1 tell tab from your last session is hidden." : n.ToString(CultureInfo.InvariantCulture) + " tell tabs from your last session are hidden.")
          + " Each comes back as you left it at the next tell with that person. Pin a tab (right-click it) to keep it open.";

    /// <summary>The tab menu's pin item, in the chat window and in the desktop window.</summary>
    public const string PinItem = "Pin (stays open after you log out)";

    /// <summary>The tab menu's close item, in the chat window, the settings and the desktop window.</summary>
    public const string CloseItem = "Close tell tab";

    /// <summary>The status line after the player pinned or unpinned a tell tab.</summary>
    public static string PinnedNote(bool pinned) =>
        pinned ? "Pinned: this tell tab stays open after you log out." : "Unpinned: this tell tab hides when you log out.";

    /// <summary>The status line when Ctrl+W (R2 on the pad) is pressed on a tab that is not a tell tab. For both windows.</summary>
    public static string NotATellTabNote(bool pad) => (pad ? "R2" : "Ctrl+W") + " closes a tell tab. This tab is not one.";

    /// <summary>A tell tab's tooltip line: what happens to it at logout. For both windows.</summary>
    public static string TabTip(bool pinned) =>
        pinned ? "Pinned: stays open after you log out." : "Hides when you log out; back as you left it at the next tell.";

    /// <summary>The status line after the player closed a tell tab.</summary>
    public static string ClosedNote(string partner) =>
        "Tell tab with " + Name(partner) + " hidden. It comes back as you left it at the next tell with them.";

    /// <summary>The status line after "Close all tell tabs".</summary>
    public static string ClosedAllNote(int n, int pinnedLeft)
    {
        if (n <= 0) return pinnedLeft > 0 ? "Only pinned tell tabs are open. Unpin a tab (right-click it) to close it with the others." : "There are no tell tabs.";
        var s = n == 1 ? "1 tell tab hidden." : n.ToString(CultureInfo.InvariantCulture) + " tell tabs hidden.";
        s += " Each comes back as you left it at the next tell with that person.";
        if (pinnedLeft > 0) s += pinnedLeft == 1 ? " The pinned one stays." : " Pinned ones stay.";
        return s;
    }

    /// <summary>Ctrl+W or R2 pressed while the input box holds typed text: nothing is closed, so the line cannot move to
    /// another person or channel.</summary>
    public static string KeyNeedsEmptyInputNote(bool pad) =>
        pad ? "R2 closes a tell tab when the input box is empty." : "Ctrl+W closes a tell tab when the input box is empty.";

    /// <summary>Ctrl+W and R2 may close the tab on screen only while the input box holds no typed text.</summary>
    public static bool KeyMayClose(string? draft) => string.IsNullOrWhiteSpace(draft);

    private static string Name(string? partner)
    {
        var p = (partner ?? "").Trim();
        var at = p.IndexOf('@');
        return at < 0 ? p : p.Substring(0, at);
    }
}

/// <summary>
/// Where a typed line goes when the tab on screen changes. Only the player's own pick of a tab (a click, L1 / R1,
/// Alt+1..9, Ctrl+Tab, the "»" menu, a menu's Open or Select), as recorded where it happens (Core.TabLanding,
/// TakePick), moves a box that holds a typed line to that tab's channel and person. Every other change (the tab on
/// screen closed, hidden at logout, Close all, removed, and each step ImGui takes to land after that) keeps the line's
/// channel and person, so it can never go to another person or to Say or Party. An empty box always follows the tab.
/// </summary>
public static class InputAim
{
    /// <summary>True when the input box takes the new tab's channel and person: the player picked the tab, or the box is
    /// empty. picked: TabLanding.TakePick for the new tab (or true for a window's first tab).</summary>
    public static bool FollowsTab(bool picked, string? draft) => picked || string.IsNullOrWhiteSpace(draft);

    /// <summary>The one aim rule for every automatic change of the box's channel or person (the tab on screen changed, its
    /// partner learned a world): allowed unless a typed line is kept on its own aim (aimKept, set when FollowsTab said
    /// no). An empty box always follows.</summary>
    public static bool MayFollow(bool aimKept, string? draft) => !aimKept || string.IsNullOrWhiteSpace(draft);
}
