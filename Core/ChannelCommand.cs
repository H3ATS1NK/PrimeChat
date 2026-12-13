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
            ["/shout"] = SendChannel.Shout, ["/sh"] = SendChannel.Shout,
            ["/freecompany"] = SendChannel.FreeCompany, ["/fc"] = SendChannel.FreeCompany,
            ["/novice"] = SendChannel.NoviceNetwork, ["/n"] = SendChannel.NoviceNetwork,
            ["/beginner"] = SendChannel.NoviceNetwork, ["/b"] = SendChannel.NoviceNetwork,
            ["/pvpteam"] = SendChannel.PvPTeam, ["/pt"] = SendChannel.PvPTeam,
        };
        for (var i = 0; i < 8; i++)
        {
            var n = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var ls = (SendChannel)((int)SendChannel.Ls1 + i);
            d["/linkshell" + n] = ls;
            d["/l" + n] = ls;
            var c = (SendChannel)((int)SendChannel.Cwls1 + i);
            d["/cwlinkshell" + n] = c;
            d["/cwl" + n] = c;
        }
        return d;
    }

    public static bool TryAlone(string? typed, out SendChannel channel, out string? tellTarget) =>
        TryAlone(typed, out channel, out tellTarget, SendChannel.Ls1, SendChannel.Cwls1);

    /// <summary>
    /// True when the whole line is a channel command and nothing else ("/p", "/sh", "/l1", "/l", "/cwl", "/t Name"):
    /// <paramref name="channel"/> is where it switches to, and nothing is sent. Never throws.
    /// </summary>
    public static bool TryAlone(string? typed, out SendChannel channel, out string? tellTarget, SendChannel activeLs, SendChannel activeCwls)
    {
        channel = SendChannel.Say;
        tellTarget = null;
        var raw = typed ?? "";
        if (raw.Length < 2 || raw[0] != '/') return false;
        var t = raw.TrimEnd();
        var space = IndexOfSpace(t);
        if (space < 0)
        {
            if (string.Equals(t, "/linkshell", StringComparison.OrdinalIgnoreCase) || string.Equals(t, "/l", StringComparison.OrdinalIgnoreCase))
            {
                channel = activeLs is >= SendChannel.Ls1 and <= SendChannel.Ls8 ? activeLs : SendChannel.Ls1;
                return true;
            }
            if (string.Equals(t, "/cwlinkshell", StringComparison.OrdinalIgnoreCase) || string.Equals(t, "/cwl", StringComparison.OrdinalIgnoreCase))
            {
                channel = activeCwls is >= SendChannel.Cwls1 and <= SendChannel.Cwls8 ? activeCwls : SendChannel.Cwls1;
                return true;
            }
            return Words.TryGetValue(t, out channel);
        }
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
