// Pure. The Alt+letter channel shortcuts of the chat window. The letters are the game's own defaults (Keybind > Chat,
// seen in game 2026-12-21: Alt+S Say, Alt+P Party, Alt+A Alliance, Alt+Y Yell, Alt+H Shout, Alt+F Free Company,
// Alt+L Linkshell, Alt+C Cross-world Linkshell, Alt+R Reply), so a player's habits carry over. Alt+G (Prime Chat's
// earlier Free Company key) stays.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>Where an Alt+letter channel shortcut goes.</summary>
public enum ChannelShortcut { Say, Party, Alliance, Yell, Shout, FreeCompany, Linkshell, CrossLinkshell, Reply }

public static class ChannelShortcuts
{
    /// <summary>Every shortcut letter (upper case, A to Z, each once) with its target.</summary>
    public static IReadOnlyList<(char Letter, ChannelShortcut Target)> Keys { get; } = Array.AsReadOnly(new[]
    {
        ('S', ChannelShortcut.Say),
        ('P', ChannelShortcut.Party),
        ('A', ChannelShortcut.Alliance),
        ('Y', ChannelShortcut.Yell),
        ('H', ChannelShortcut.Shout),
        ('F', ChannelShortcut.FreeCompany),
        ('G', ChannelShortcut.FreeCompany),
        ('L', ChannelShortcut.Linkshell),
        ('C', ChannelShortcut.CrossLinkshell),
        ('R', ChannelShortcut.Reply),
    });

    /// <summary>The keys as shown in the settings and the shortcut table.</summary>
    public const string Summary = "Alt+S / P / A / Y / H / F / L / C / R";

    /// <summary>The target of Alt+this letter (either case), or null when the letter is no channel shortcut.</summary>
    public static ChannelShortcut? ForLetter(char letter)
    {
        var up = char.ToUpperInvariant(letter);
        foreach (var (l, target) in Keys)
            if (l == up) return target;
        return null;
    }

    /// <summary>
    /// Alt+L (dir 1) / Alt+Shift+L (dir -1), as in the game: from another channel, the linkshell used last; on a
    /// linkshell, the next one you are in (wrapping). A linkshell you are not in is skipped. When none is known to be
    /// joined (not logged in, or the names are not read yet) it is the linkshell used last.
    /// </summary>
    public static SendChannel NextLinkshell(SendChannel current, SendChannel last, int dir, Func<SendChannel, bool> joined) =>
        NextShell(SendChannel.Ls1, current, last, dir, joined);

    /// <summary>The same for the cross-world linkshell key.</summary>
    public static SendChannel NextCrossLinkshell(SendChannel current, SendChannel last, int dir, Func<SendChannel, bool> joined) =>
        NextShell(SendChannel.Cwls1, current, last, dir, joined);

    private static SendChannel NextShell(SendChannel first, SendChannel current, SendChannel last, int dir, Func<SendChannel, bool> joined)
    {
        bool IsShell(SendChannel c) => c >= first && (int)c < (int)first + 8;
        if (!IsShell(last)) last = first;
        var onShell = IsShell(current);
        if (!onShell && joined(last)) return last;
        var step = dir < 0 ? -1 : 1;
        var from = (onShell ? current : last) - first;
        for (var i = 1; i <= 8; i++)
        {
            var c = (SendChannel)((int)first + ((from + step * i) % 8 + 8) % 8);
            if (joined(c)) return c;
        }
        return onShell ? current : last;
    }

    /// <summary>The channel of a shortcut; null for Linkshell and CrossLinkshell (the one used last) and Reply (the last tell's sender).</summary>
    public static SendChannel? Channel(ChannelShortcut s) => s switch
    {
        ChannelShortcut.Say => SendChannel.Say,
        ChannelShortcut.Party => SendChannel.Party,
        ChannelShortcut.Alliance => SendChannel.Alliance,
        ChannelShortcut.Yell => SendChannel.Yell,
        ChannelShortcut.Shout => SendChannel.Shout,
        ChannelShortcut.FreeCompany => SendChannel.FreeCompany,
        _ => null,
    };
}
