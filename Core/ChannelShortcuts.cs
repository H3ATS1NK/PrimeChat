// Pure. The Alt+letter channel shortcuts of the chat window. The letters are the game's own defaults (Keybind > Chat:
// Alt+S Say, Alt+P Party, Alt+Y Yell, Alt+H Shout, Alt+F Free Company, Alt+L Linkshell, Alt+R Reply), so a player's
// habits carry over. Alt+G (Prime Chat's earlier Free Company key) and both Alt+A and Alt+C for Alliance stay.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>Where an Alt+letter channel shortcut goes.</summary>
public enum ChannelShortcut { Say, Party, Alliance, Yell, Shout, FreeCompany, Linkshell, Reply }

public static class ChannelShortcuts
{
    /// <summary>Every shortcut letter (upper case, A to Z, each once) with its target.</summary>
    public static IReadOnlyList<(char Letter, ChannelShortcut Target)> Keys { get; } = Array.AsReadOnly(new[]
    {
        ('S', ChannelShortcut.Say),
        ('P', ChannelShortcut.Party),
        ('A', ChannelShortcut.Alliance),
        ('C', ChannelShortcut.Alliance),
        ('Y', ChannelShortcut.Yell),
        ('H', ChannelShortcut.Shout),
        ('F', ChannelShortcut.FreeCompany),
        ('G', ChannelShortcut.FreeCompany),
        ('L', ChannelShortcut.Linkshell),
        ('R', ChannelShortcut.Reply),
    });

    /// <summary>The keys as shown in the settings and the shortcut table.</summary>
    public const string Summary = "Alt+S / P / A / Y / H / F / L / R";

    /// <summary>The target of Alt+this letter (either case), or null when the letter is no channel shortcut.</summary>
    public static ChannelShortcut? ForLetter(char letter)
    {
        var up = char.ToUpperInvariant(letter);
        foreach (var (l, target) in Keys)
            if (l == up) return target;
        return null;
    }

    /// <summary>The channel of a shortcut; null for Linkshell (the linkshell used last) and Reply (the last tell's sender).</summary>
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
