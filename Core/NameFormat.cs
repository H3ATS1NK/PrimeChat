// Pure.
namespace PrimeChat.Core;

public enum NameDisplayMode : byte
{
    Full = 0,
    FirstInitial = 1,
    LastInitial = 2,
    Initials = 3,
    FollowGame = 4,
}

/// <summary>Formats "First Last" or "First Last@World" player names like FFXIV's LogNameType options.</summary>
public static class NameFormat
{
    /// <summary>Maps FFXIV's LogNameType (0=Full, 1=Last initial, 2=First initial, 3=Initials) to NameDisplayMode.</summary>
    public static NameDisplayMode Resolve(NameDisplayMode mode, int gameLogNameType)
    {
        if (mode != NameDisplayMode.FollowGame) return mode;
        return gameLogNameType switch
        {
            1 => NameDisplayMode.LastInitial,
            2 => NameDisplayMode.FirstInitial,
            3 => NameDisplayMode.Initials,
            _ => NameDisplayMode.Full,
        };
    }

    public static string Apply(string? display, NameDisplayMode mode, int gameLogNameType = 0)
    {
        if (string.IsNullOrEmpty(display)) return "";
        var effective = Resolve(mode, gameLogNameType);
        if (effective == NameDisplayMode.Full) return display;

        var at = display.IndexOf('@');
        var namePart = at < 0 ? display : display.Substring(0, at);
        var worldSuffix = at < 0 ? "" : display.Substring(at);

        var sp = namePart.IndexOf(' ');
        if (sp <= 0 || sp >= namePart.Length - 1) return display;

        var first = namePart.Substring(0, sp).Trim();
        var last = namePart.Substring(sp + 1).Trim();
        if (first.Length == 0 || last.Length == 0) return display;

        var formatted = effective switch
        {
            NameDisplayMode.FirstInitial => first[0] + ". " + last,
            NameDisplayMode.LastInitial => first + " " + last[0] + ".",
            NameDisplayMode.Initials => first[0] + ". " + last[0] + ".",
            _ => namePart,
        };
        return formatted + worldSuffix;
    }
}
