// 2026-12-12 tester requests: where the chat window's parts go. Pure (tested); UI/ChatWindow draws it.
using System;

namespace PrimeChat.Core;

/// <summary>Where the tab row (the tabs and the buttons at its end) sits in the chat window.</summary>
public enum TabRowPosition : byte
{
    /// <summary>Above the chat lines (the look before 0.2.2).</summary>
    Top = 0,
    /// <summary>Under the chat lines, right above the input box.</summary>
    Bottom = 1,
}

/// <summary>The chat window's vertical layout, without ImGui.</summary>
public static class WindowLayout
{
    /// <summary>
    /// Where the tab row starts when it sits at the bottom (window-local y, like ImGui's cursor): right above what is drawn
    /// under it (the input bar and the status line), never so high that fewer than minFeedHeight pixels are left for the
    /// chat lines above it. The row is drawn there first, so the tab on screen is settled before the lines and the input
    /// box are drawn, exactly as with the row at the top.
    /// </summary>
    public static float BottomTabRowY(float contentTop, float contentHeight, float tabRowHeight, float belowHeight, float minFeedHeight) =>
        contentTop + Math.Max(Math.Max(0f, minFeedHeight), contentHeight - belowHeight - tabRowHeight);

    /// <summary>The chat lines' height when the tab row is at the bottom: from cursorY (under the search or filter row)
    /// down to the row, less the gap ImGui leaves after the lines. At least one line.</summary>
    public static float FeedHeightAbove(float tabRowY, float cursorY, float itemSpacingY, float lineHeight) =>
        Math.Max(Math.Max(1f, lineHeight), tabRowY - cursorY - itemSpacingY);
}
