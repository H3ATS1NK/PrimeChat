// Pure. 0.2.1 review fix (refuter A, M1): which tab a chat window shows, and whether the player picked it. ImGui lands in
// two steps after a tab leaves the row (its own most recent tab for a frame, then the one asked for), and a guess from
// "the tab before is still there" took the second step for the player's pick. Here the player's picks are recorded where
// they happen, and the tab bar chooses every landing itself.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>
/// The tab on screen in a window with a tab row (the chat window's tab bar; the pop-out can use the same). The window
/// tells it the player's picks (<see cref="Pick"/> for a key or menu, <see cref="Clicked"/> for a click on a tab) and,
/// once per frame after drawing the row, what ImGui shows (<see cref="Frame"/>). When the tab on screen leaves the row
/// (closed, hidden, Close all, logout, removed), it lands on the nearest tab to the left that is still there, at once,
/// and ignores whatever ImGui shows until ImGui shows that tab. <see cref="TakePick"/> says whether a change of the tab
/// on screen was the player's pick: only a pick may re-aim a kept input line (InputAim.FollowsTab).
/// </summary>
public sealed class TabLanding
{
    private readonly List<string> lastRow = new();
    private int lastIndex = -1;
    private string? picked;

    /// <summary>The tab on screen (null before the first frame or with no tabs).</summary>
    public string? Current { get; private set; }

    /// <summary>The tab asked of ImGui (SetSelected) until ImGui shows it: a pick, or a landing.</summary>
    public string? Pending { get; private set; }

    /// <summary>The player asked for a tab by a key, the "»" menu or another menu: it is shown next and it is their pick.</summary>
    public void Pick(string? tabId)
    {
        if (tabId == null) return;
        Pending = tabId;
        picked = tabId;
    }

    /// <summary>The player clicked a tab (ImGui selects it by itself): their pick; any landing in flight gives way.</summary>
    public void Clicked(string? tabId)
    {
        if (tabId == null) return;
        Pending = null;
        picked = tabId;
    }

    /// <summary>
    /// Once per frame after the row was drawn. imguiShown: the tab ImGui shows this frame (null for none); row: the tabs
    /// now. Returns the tab on screen.
    /// </summary>
    public string? Frame(string? imguiShown, IReadOnlyList<TabDefinition?> row)
    {
        if (row == null || row.Count == 0)
        {
            Current = Pending = null;
            Remember(row);
            return null;
        }
        if (Pending != null && IndexOf(row, Pending) < 0)
        {
            if (picked == Pending) picked = null; // a pick of a tab that is not in the row never counts later
            Pending = null;
        }
        else if (Pending != null && Pending == imguiShown) Pending = null;
        if (Current != null && IndexOf(row, Current) < 0)
        {
            // the tab on screen left the row: land on the nearest tab to its left that is still there (else to its right)
            var land = Landing(row);
            Current = land;
            if (land != imguiShown) Pending = land;
        }
        else if (Pending == null && imguiShown != null && IndexOf(row, imguiShown) >= 0)
            Current = imguiShown; // a click, or the first frame
        else if (Current == null)
            Current = imguiShown != null && IndexOf(row, imguiShown) >= 0 ? imguiShown : row[0]?.Id;
        Remember(row);
        return Current;
    }

    /// <summary>The tab on screen changed to tabId: true when the player picked it. Any change uses the pick up, so a pick
    /// never carries over to a later automatic change.</summary>
    public bool TakePick(string? tabId)
    {
        var p = tabId != null && picked == tabId;
        picked = null;
        return p;
    }

    private string? Landing(IReadOnlyList<TabDefinition?> row)
    {
        for (var i = Math.Min(lastIndex - 1, lastRow.Count - 1); i >= 0; i--)
            if (IndexOf(row, lastRow[i]) >= 0) return lastRow[i];
        for (var i = Math.Max(lastIndex + 1, 0); i < lastRow.Count; i++)
            if (IndexOf(row, lastRow[i]) >= 0) return lastRow[i];
        for (var i = 0; i < row.Count; i++)
            if (row[i] != null) return row[i]!.Id;
        return null;
    }

    private void Remember(IReadOnlyList<TabDefinition?>? row)
    {
        lastRow.Clear();
        lastIndex = -1;
        if (row == null) return;
        for (var i = 0; i < row.Count; i++)
        {
            var id = row[i]?.Id ?? "";
            lastRow.Add(id);
            if (id == Current) lastIndex = i;
        }
    }

    private static int IndexOf(IReadOnlyList<TabDefinition?> row, string? id)
    {
        if (id == null) return -1;
        for (var i = 0; i < row.Count; i++)
            if (row[i]?.Id == id) return i;
        return -1;
    }
}
