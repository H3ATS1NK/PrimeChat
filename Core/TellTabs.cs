// Pure. Per-person tell tabs belong to one game session unless pinned. See docs/dev/DESIGN.md §4.6.
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>
/// The life of a per-person tell tab: made by the first tell with someone (ChatStore, up to MaxTellTabs), closed by the
/// player at any time, put away when the game session ends (logout, or a plugin start at the title screen after the
/// game was closed) unless pinned, and made again with its earlier lines by the next tell with that person. Closing
/// or putting away a tab never deletes a line: the lines stay in the store and in the saved history.
/// </summary>
public static class TellTabs
{
    /// <summary>A per-person tell tab (not the shared Tells tab).</summary>
    public static bool IsPerPerson(TabDefinition? t) => t?.TellPartner != null;

    /// <summary>A per-person tell tab that the end of the session puts away.</summary>
    public static bool EndsWithSession(TabDefinition? t) => t?.TellPartner != null && !t.Pinned;

    /// <summary>The session ended: removes every unpinned per-person tell tab from tabs and returns how many. A set that
    /// held only such tabs gets the default tabs, so the window never has none.</summary>
    public static int EndSession(List<TabDefinition>? tabs)
    {
        if (tabs == null) return 0;
        var n = tabs.RemoveAll(EndsWithSession);
        if (n > 0 && tabs.Count == 0) tabs.AddRange(TabPresets.Defaults());
        return n;
    }

    /// <summary>The status line after the session's tell tabs were put away ("" for none).</summary>
    public static string PutAwayNote(int n) => n <= 0 ? ""
        : (n == 1 ? "1 tell tab from your last session was put away." : n.ToString(System.Globalization.CultureInfo.InvariantCulture) + " tell tabs from your last session were put away.")
          + " A tab comes back with its lines at the next tell. Pin a tab (right-click it) to keep it.";

    /// <summary>The tab menu's pin item, in the chat window and in the desktop window.</summary>
    public const string PinItem = "Pin (stays after you log out)";

    /// <summary>The tab menu's close item, in the chat window, the settings and the desktop window.</summary>
    public const string CloseItem = "Close tell tab";

    /// <summary>The status line after the player pinned or unpinned a tell tab.</summary>
    public static string PinnedNote(bool pinned) =>
        pinned ? "Pinned: this tell tab stays after you log out." : "Unpinned: this tell tab is put away when you log out.";

    /// <summary>The status line after the player closed a tell tab.</summary>
    public static string ClosedNote(string partner) =>
        "Tell tab with " + Name(partner) + " closed. It comes back with its lines at the next tell.";

    private static string Name(string? partner)
    {
        var p = (partner ?? "").Trim();
        var at = p.IndexOf('@');
        return at < 0 ? p : p.Substring(0, at);
    }
}
