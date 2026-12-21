// Pure. The game's chat keys inside Prime Chat's own windows. The game reads its keys only while it has the keyboard;
// while Prime Chat's window has it (typing a line), Prime Chat reads the same keys: the player's own binds from the
// game's Keybind settings (the bridge reads them by the game's names, Game/GameChatKeyReader.cs) first, then the game's
// default letters (Core/ChannelShortcuts.cs). As in the game, a key switches the channel for one message
// ("Temporarily Switch Chat Mode to ..."), and the "Switch Chat Mode to ..." binds (names ending in ALWAYS) for good.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

public enum GameChatKeyKind { Channel, Linkshell, CrossLinkshell, Reply }

/// <summary>One of the game's chat keybinds: its name in the game, what it does, and whether the switch stays.</summary>
public readonly record struct GameChatCommand(string Name, GameChatKeyKind Kind, SendChannel Channel, int Dir, bool Always);

/// <summary>A key (Windows virtual-key code and modifiers) bound to a chat command.</summary>
public readonly record struct GameChatKey(int Vk, bool Ctrl, bool Shift, bool Alt, GameChatCommand Command);

public enum GameKeyGroup { Letter, Digit, Function }

/// <summary>The channel and person to go back to after a one-message switch.</summary>
public sealed class TempChannel
{
    private (SendChannel Channel, string TellTarget)? back;

    public bool Active => back != null;

    /// <summary>A one-message key was pressed on this channel. A second key before the line is sent keeps the first start.</summary>
    public void Begin(SendChannel current, string tellTarget) => back ??= (current, tellTarget ?? "");

    /// <summary>The line was sent, or the box was left empty: where to go back to, once; null when no key was pending.</summary>
    public (SendChannel Channel, string TellTarget)? End()
    {
        var b = back;
        back = null;
        return b;
    }

    /// <summary>The player picked a channel by hand (the picker, a channel command, another tab): that pick stays.</summary>
    public void Cancel() => back = null;
}

public static class GameChatKeys
{
    /// <summary>The game's chat keybind names (Keybind > Chat), each once.</summary>
    public static IReadOnlyList<GameChatCommand> Commands { get; } = BuildCommands();

    /// <summary>The game's default letters, with Alt, for one message (Alt+Shift+L: the linkshell before).</summary>
    public static IReadOnlyList<GameChatKey> Defaults { get; } = BuildDefaults();

    private static IReadOnlyList<GameChatCommand> BuildCommands()
    {
        var list = new List<GameChatCommand>();
        void Channel(string name, SendChannel c, string always)
        {
            list.Add(new GameChatCommand(name, GameChatKeyKind.Channel, c, 0, false));
            list.Add(new GameChatCommand(always, GameChatKeyKind.Channel, c, 0, true));
        }
        void Cycle(GameChatKeyKind kind, string fwd, string rev, string fwdAlways, string revAlways)
        {
            list.Add(new GameChatCommand(fwd, kind, SendChannel.Say, 1, false));
            list.Add(new GameChatCommand(rev, kind, SendChannel.Say, -1, false));
            list.Add(new GameChatCommand(fwdAlways, kind, SendChannel.Say, 1, true));
            list.Add(new GameChatCommand(revAlways, kind, SendChannel.Say, -1, true));
        }
        Channel("CMD_SAY", SendChannel.Say, "CMD_SAY_ALWAYS");
        Channel("CMD_YELL", SendChannel.Yell, "CMD_YELL_ALWAYS");
        Channel("CMD_SHOUT", SendChannel.Shout, "CMD_SHOUT_ALWAYS");
        Channel("CMD_PARTY", SendChannel.Party, "CMD_PARTY_ALWAYS");
        Channel("CMD_ALLIANCE", SendChannel.Alliance, "CMD_ALLIANCE_ALWAYS");
        Channel("CMD_FREECOM", SendChannel.FreeCompany, "CMD_FREECOM_ALWAYS");
        Channel("PVPTEAM_CHAT", SendChannel.PvPTeam, "PVPTEAM_CHAT_ALWAYS");
        Channel("CMD_BEGINNER", SendChannel.NoviceNetwork, "CMD_BEGINNER_ALWAYS");
        for (var i = 0; i < 8; i++)
        {
            var n = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            Channel("CMD_LINKSHELL_" + n, (SendChannel)((int)SendChannel.Ls1 + i), "CMD_LINKSHELL_" + n + "_ALWAYS");
            Channel("CMD_CWLINKSHELL_" + n, (SendChannel)((int)SendChannel.Cwls1 + i), "CMD_CWLINKSHELL_" + n + "_ALWAYS");
        }
        Cycle(GameChatKeyKind.Linkshell, "CMD_LINKSHELL", "CMD_LINKSHELL_REV", "CMD_LINKSHELL_ALWAYS", "CMD_LINKSHELL_REV_ALWAYS");
        Cycle(GameChatKeyKind.CrossLinkshell, "CMD_CWLINKSHELL", "CMD_CWLINKSHELL_REV", "CMD_CWLINKSHELL_ALWAYS", "CMD_CWLINKSHELL_ALWAYS_REV");
        Cycle(GameChatKeyKind.Reply, "CMD_REPLY", "CMD_REPLY_REV", "CMD_REPLY_ALWAYS", "CMD_REPLY_REV_ALWAYS");
        return list.AsReadOnly();
    }

    private static IReadOnlyList<GameChatKey> BuildDefaults()
    {
        var list = new List<GameChatKey>();
        foreach (var (letter, target) in ChannelShortcuts.Keys)
        {
            var cmd = target switch
            {
                ChannelShortcut.Linkshell => new GameChatCommand("", GameChatKeyKind.Linkshell, SendChannel.Say, 1, false),
                ChannelShortcut.CrossLinkshell => new GameChatCommand("", GameChatKeyKind.CrossLinkshell, SendChannel.Say, 1, false),
                ChannelShortcut.Reply => new GameChatCommand("", GameChatKeyKind.Reply, SendChannel.Say, 1, false),
                _ => new GameChatCommand("", GameChatKeyKind.Channel, ChannelShortcuts.Channel(target) ?? SendChannel.Say, 0, false),
            };
            list.Add(new GameChatKey(letter, false, false, true, cmd));
            if (target == ChannelShortcut.Linkshell) list.Add(new GameChatKey(letter, false, true, true, cmd with { Dir = -1 }));
        }
        return list.AsReadOnly();
    }

    /// <summary>A letter (A-Z), a digit (0-9) or F1-F12, by its virtual-key code. Other keys are not read.</summary>
    public static bool TryGroup(int vk, out GameKeyGroup group, out int index)
    {
        if (vk is >= 0x41 and <= 0x5A) { group = GameKeyGroup.Letter; index = vk - 0x41; return true; }
        if (vk is >= 0x30 and <= 0x39) { group = GameKeyGroup.Digit; index = vk - 0x30; return true; }
        if (vk is >= 0x70 and <= 0x7B) { group = GameKeyGroup.Function; index = vk - 0x70; return true; }
        group = GameKeyGroup.Letter;
        index = -1;
        return false;
    }

    /// <summary>
    /// A key Prime Chat may read while its window has the keyboard: a letter or digit only with Ctrl or Alt (alone or
    /// with Shift it is typing), a function key with anything.
    /// </summary>
    public static bool Usable(GameChatKey key) =>
        TryGroup(key.Vk, out var group, out _) && (group == GameKeyGroup.Function || key.Ctrl || key.Alt);

    /// <summary>
    /// The chat key pressed just now, if any: the player's binds first, then the defaults; the modifiers must match
    /// exactly. <paramref name="pressed"/> says whether the key with this virtual-key code went down this frame.
    /// </summary>
    public static GameChatKey? Match(IReadOnlyList<GameChatKey>? fromGame, Func<int, bool> pressed, bool ctrl, bool shift, bool alt)
    {
        return In(fromGame) ?? In(Defaults);

        GameChatKey? In(IReadOnlyList<GameChatKey>? keys)
        {
            if (keys == null) return null;
            for (var i = 0; i < keys.Count; i++)
            {
                var k = keys[i];
                if (k.Ctrl != ctrl || k.Shift != shift || k.Alt != alt || !Usable(k)) continue;
                if (pressed(k.Vk)) return k;
            }
            return null;
        }
    }
}
