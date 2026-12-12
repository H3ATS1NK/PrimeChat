// Pure: no Dalamud / game types in this folder.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>
/// 2026-12-12 (a player: "the /s or /p alone don't switch to the channel and i use those a lot"). In the game, a channel
/// command sent with no message switches the chat channel and sends nothing. Prime Chat handed "/p" to the game, which
/// switched only the game's own (hidden) channel, so Prime Chat's channel stayed where it was.
///
/// The list is the game's own: the commands whose help text in the TextCommand sheet says "Typing /x without a message
/// switches the default chat mode to [...]": /say /s (row 102), /party /p (105), /alliance /a (119), /yell /y (117),
/// /freecompany /fc (115), /novice /n /beginner /b (101), /pvpteam /pt (91), /cwlinkshell1-8 /cwl1-8 (13-20), and
/// /tell /t with a name and no message (104). Not here, so still handed to the game as typed: /shout /sh and
/// /linkshell1-8 /l1-8 (their help text does not say they switch), /linkshell /l and /cwlinkshell /cwl (they switch to
/// "your active" shell, which Prime Chat cannot read yet), /echo, /reply and the rest.
/// </summary>
public static class ChannelCommand
{
    private static readonly Dictionary<string, SendChannel> Words = Build();

    private static Dictionary<string, SendChannel> Build()
    {
        var d = new Dictionary<string, SendChannel>(StringComparer.OrdinalIgnoreCase)
        {
            ["/say"] = SendChannel.Say, ["/s"] = SendChannel.Say,
            ["/party"] = SendChannel.Party, ["/p"] = SendChannel.Party,
            ["/alliance"] = SendChannel.Alliance, ["/a"] = SendChannel.Alliance,
            ["/yell"] = SendChannel.Yell, ["/y"] = SendChannel.Yell,
            ["/freecompany"] = SendChannel.FreeCompany, ["/fc"] = SendChannel.FreeCompany,
            ["/novice"] = SendChannel.NoviceNetwork, ["/n"] = SendChannel.NoviceNetwork,
            ["/beginner"] = SendChannel.NoviceNetwork, ["/b"] = SendChannel.NoviceNetwork,
            ["/pvpteam"] = SendChannel.PvPTeam, ["/pt"] = SendChannel.PvPTeam,
        };
        for (var i = 0; i < 8; i++)
        {
            var c = (SendChannel)((int)SendChannel.Cwls1 + i);
            var n = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            d["/cwlinkshell" + n] = c;
            d["/cwl" + n] = c;
        }
        return d;
    }

    /// <summary>
    /// True when the whole line is a channel command and nothing else ("/p", " /FC "): <paramref name="channel"/> is where
    /// it switches to, and nothing is sent. For "/tell First Last[@World]" or "/t ..." with no message, channel is Tell
    /// and <paramref name="tellTarget"/> the person. False for every line with a message and every other command, which
    /// go out as typed. Never throws.
    /// </summary>
    public static bool TryAlone(string? typed, out SendChannel channel, out string? tellTarget)
    {
        channel = SendChannel.Say;
        tellTarget = null;
        var t = (typed ?? "").Trim();
        if (t.Length < 2 || t[0] != '/') return false;
        var space = IndexOfSpace(t);
        if (space < 0) return Words.TryGetValue(t, out channel);
        var cmd = t.Substring(0, space);
        if (!string.Equals(cmd, "/tell", StringComparison.OrdinalIgnoreCase) && !string.Equals(cmd, "/t", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = t.Substring(space + 1).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return false; // a third word is the message: that is a tell, sent as typed
        var target = parts[0] + " " + parts[1];
        if (!TellTarget.TryParse(target, out _, out _)) return false;
        channel = SendChannel.Tell;
        tellTarget = target;
        return true;
    }

    private static int IndexOfSpace(string s)
    {
        for (var i = 0; i < s.Length; i++)
            if (char.IsWhiteSpace(s[i])) return i;
        return -1;
    }
}
