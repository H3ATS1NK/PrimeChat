// Pure.
using System;
using System.Globalization;

namespace PrimeChat.Core;

public enum TimestampClock : byte
{
    Local = 0,
    ServerUtc = 1,
    Eorzea = 2,
}

/// <summary>Formats message timestamps as Local, Server Time (UTC), or Eorzea Time.</summary>
public static class ClockFormat
{
    public static string Format(DateTimeOffset utc, TimestampClock clock, bool h24, bool seconds, bool longDate)
    {
        switch (clock)
        {
            case TimestampClock.ServerUtc:
            {
                var st = utc.ToUniversalTime();
                var fmt = TimeColumn.Format(h24, seconds);
                if (longDate) fmt = "yyyy-MM-dd " + fmt;
                return st.ToString(fmt, CultureInfo.InvariantCulture) + " ST";
            }
            case TimestampClock.Eorzea:
            {
                // 1 Eorzea day = 70 real minutes (4200 s) -> 1 real second = 3600 / 175 Eorzea seconds.
                var ezTotal = (long)Math.Floor(utc.ToUnixTimeSeconds() * 3600.0 / 175.0);
                var daySec = ((ezTotal % 86400) + 86400) % 86400;
                var hh = (int)(daySec / 3600);
                var mm = (int)((daySec % 3600) / 60);
                var ss = (int)(daySec % 60);
                var dt = new DateTime(2000, 1, 1, hh, mm, ss, DateTimeKind.Unspecified);
                var timeStr = dt.ToString(TimeColumn.Format(h24, seconds), CultureInfo.InvariantCulture) + " ET";
                if (!longDate) return timeStr;
                return utc.ToLocalTime().ToString("yyyy-MM-dd ", CultureInfo.InvariantCulture) + timeStr;
            }
            default:
            {
                var local = utc.ToLocalTime();
                var fmt = TimeColumn.Format(h24, seconds);
                if (longDate) fmt = "yyyy-MM-dd " + fmt;
                return local.ToString(fmt, CultureInfo.InvariantCulture);
            }
        }
    }
}
