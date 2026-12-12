// Pure. 0.2.1 review fix (LAYOUT F2, N3): the chat window's time column, testable without ImGui.
using System;
using System.Globalization;

namespace PrimeChat.Core;

/// <summary>
/// One column for the time at the start of a line: every time takes the width of the widest time the clock format can
/// show, so the channel tags after it start at one x on every line. The widest is measured, never guessed: every digit
/// in every place, and both AM and PM on the 12-hour clock (fonts differ in which digit or which of AM / PM is widest).
/// </summary>
public static class TimeColumn
{
    /// <summary>The .NET format of a line's time.</summary>
    public static string Format(bool h24, bool seconds) =>
        h24 ? (seconds ? "HH:mm:ss" : "HH:mm") : (seconds ? "h:mm:ss tt" : "h:mm tt");

    /// <summary>A line's time as shown (invariant culture, so "AM" / "PM").</summary>
    public static string Text(DateTimeOffset local, bool h24, bool seconds) =>
        local.ToString(Format(h24, seconds), CultureInfo.InvariantCulture);

    /// <summary>
    /// The column's width: the widest of "dd:dd" (or "dd:dd:dd"), with " AM" or " PM" on the 12-hour clock, over every
    /// digit d, plus the space after the time. measure: the width of a string in the font the time is drawn in. Ten (or
    /// twenty) measures; the caller keeps the result per font and format.
    /// </summary>
    public static float Width(bool h24, bool seconds, Func<string, float> measure) =>
        Width(h24, seconds, TimestampClock.Local, measure);

    public static float Width(bool h24, bool seconds, TimestampClock clock, Func<string, float> measure)
    {
        var w = 0f;
        var suffixes = h24 ? new[] { "" } : new[] { " AM", " PM" };
        var zone = clock switch
        {
            TimestampClock.ServerUtc => " ST",
            TimestampClock.Eorzea => " ET",
            _ => "",
        };
        for (var d = '0'; d <= '9'; d++)
        {
            var digits = new string(d, 2) + ":" + new string(d, 2) + (seconds ? ":" + new string(d, 2) : "");
            foreach (var s in suffixes) w = Math.Max(w, measure(digits + s + zone + " "));
        }
        return w;
    }
}
