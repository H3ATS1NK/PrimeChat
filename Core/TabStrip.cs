// 2026-12-06 user request: "there's barely ever space for the tabs".
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PrimeChat.Core;

/// <summary>
/// The tab strip's layout, without ImGui (testable): the strip never wraps, scrolls or clips. Full names when every tab
/// fits; short names for all when they don't; and when even those don't fit, the tabs that don't go into the "»" menu at
/// the end of the strip. The active tab is always on the strip.
/// </summary>
public static class TabStrip
{
    private static readonly Regex Numbered = new(@"^(?<word>.*?)\s*(?<n>\d+)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>A shorter label for a tight strip ("General" -> "Gen", "Free Company" -> "FC", "Linkshell 1" -> "LS1").
    /// Tell tabs (partner set) use the partner's first name. Returns the name itself when nothing shorter fits.</summary>
    public static string ShortName(string? name, bool tellTab = false)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) return n;
        if (tellTab)
        {
            var sp = n.IndexOf(' ');
            return sp > 0 ? n.Substring(0, sp) : n;
        }
        var key = n.ToLowerInvariant();
        switch (key)
        {
            case "general": return "Gen";
            case "free company": return "FC";
            case "party": return "Pty";
            case "alliance": return "Ally";
            case "tell": case "tells": return "Tell";
            case "system / loot": case "system/loot": return "Sys";
            case "system": return "Sys";
            case "loot": return "Loot";
            case "combat": return "Cbt";
            case "linkshells / cwls": return "LS";
            case "novice network": return "NN";
            case "say": return "Say";
            case "shout": return "Sh";
            case "yell": return "Yell";
        }
        Match m;
        try { m = Numbered.Match(n); }
        catch (RegexMatchTimeoutException) { m = Match.Empty; }
        if (m.Success)
        {
            var w = m.Groups["word"].Value.Trim().ToLowerInvariant();
            var num = m.Groups["n"].Value;
            if (w is "linkshell" or "ls") return "LS" + num;
            if (w is "cross-world linkshell" or "cross world linkshell" or "cwls" or "cwlinkshell") return "CW" + num;
        }
        // several words: initials ("Hunt Train Spam" -> "HTS"); one long word: its first four letters
        var words = n.Split(new[] { ' ', '/', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        string s;
        if (words.Length > 1)
        {
            var chars = new char[Math.Min(words.Length, 4)];
            for (var i = 0; i < chars.Length; i++) chars[i] = char.ToUpperInvariant(words[i][0]);
            s = new string(chars);
        }
        else s = n.Length > 5 ? n.Substring(0, 4) : n;
        return s.Length < n.Length ? s : n;
    }

    /// <summary>The unread badge text: "1".."99", "99+" above.</summary>
    public static string BadgeText(int unread) => unread > 99 ? "99+" : unread.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// 2026-12-11 (the owner: "Pty is so much bigger than Sys even though they're both 3 letters"). A tab's width on the
    /// strip: its label (the name, plus the pin of a pinned tell tab) and equal frame padding on both sides, plus the close
    /// button of a tell tab. Nothing else: the unread count is drawn on the tab's corner and takes no width, so a tab
    /// never changes width when a line arrives or is read, and tabs to its right never move.
    /// Until 0.2.1 every tab that counted unread lines kept an empty "99+" slot after its name, so Party was wider than
    /// System / Loot (which does not count) with the same three letters.
    /// The unread arguments are taken, and ignored, so the contract is visible where the width is worked out.
    /// </summary>
    public static float TabWidth(float labelW, float framePadX, bool tell, float closeW, bool countUnread, int unread)
    {
        _ = countUnread;
        _ = unread;
        // ImGui's TabItemCalcSize: label + padding on both sides, then the close button (inner spacing + font size) on a
        // closable tab, or 1 px on any other
        return labelW + framePadX * 2 + (tell ? closeW : 1f);
    }

    /// <summary>
    /// The text ImGui draws on a tab: room for the pin of a pinned tell tab (pinPad, spaces; "" for none) and the name.
    /// Nothing about unread lines is ever part of it (the 0.2.0 cause of unequal widths was an empty "99+" slot here):
    /// the count is drawn above the tab's corner (TabBar.DrawBadge) and takes no width.
    /// </summary>
    public static string LabelText(string name, string pinPad) => (pinPad ?? "") + (name ?? "");

    /// <summary>
    /// The lowest the unread pill may reach (screen y) on a tab whose top edge is tabTop: the top of the name's text box
    /// (tabTop + framePadY) plus part of the room the font leaves above its letters (0.10 of the font size; capitals and
    /// ascenders start below it). The pill is drawn up from there into the space above the tab, so it never covers a
    /// letter of the name.
    /// </summary>
    public static float BadgeBottom(float tabTop, float framePadY, float fontSize) => tabTop + framePadY + fontSize * 0.10f;

    /// <summary>The ImGui label of a tab: the shown text and the tab's id after "###", so a rename keeps the tab.</summary>
    public static string LabelId(string text, string tabId) => text + "###" + tabId;

    /// <summary>The result: Short = use short names; Visible[i] = tab i is on the strip (else in the "»" menu).</summary>
    public readonly record struct Result(bool Short, bool[] Visible, int Hidden);

    /// <summary>
    /// fullW[i] / shortW[i]: tab i's width with its full / short label. gap: space between tabs. avail: the strip's width
    /// for tabs (the fixed buttons at the end already taken off). menuW: the "»" button's width. active: the tab that
    /// must stay on the strip (-1: none). Tabs keep their order; the first ones that fit stay, the rest go to the menu.
    /// </summary>
    public static Result Layout(IReadOnlyList<float> fullW, IReadOnlyList<float> shortW, float gap, float avail, float menuW, int active)
    {
        var count = fullW.Count;
        var visible = new bool[count];
        if (count == 0) return new Result(false, visible, 0);
        if (Total(fullW, gap) <= avail) { Array.Fill(visible, true); return new Result(false, visible, 0); }
        if (Total(shortW, gap) <= avail) { Array.Fill(visible, true); return new Result(true, visible, 0); }

        // overflow: the active tab first, then the others in order while they fit next to the "»" button
        var room = avail - menuW - gap;
        var used = 0f;
        var placed = 0;
        if (active >= 0 && active < count)
        {
            visible[active] = true;
            used = shortW[active];
            placed = 1;
        }
        for (var i = 0; i < count; i++)
        {
            if (i == active) continue;
            var w = shortW[i] + (placed > 0 ? gap : 0);
            if (used + w > room) break; // keep the order: everything after the first that doesn't fit goes to the menu
            visible[i] = true;
            used += w;
            placed++;
        }
        var hidden = 0;
        foreach (var v in visible) if (!v) hidden++;
        return new Result(true, visible, hidden);
    }

    private static float Total(IReadOnlyList<float> w, float gap)
    {
        var t = 0f;
        for (var i = 0; i < w.Count; i++) t += w[i] + (i > 0 ? gap : 0);
        return t;
    }
}
