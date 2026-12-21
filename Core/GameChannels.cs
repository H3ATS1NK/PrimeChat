// Pure. The game's own chat channel keys, pressed from the game world while Prime Chat replaces the game's chat: the
// game switches its (hidden) chat box to that channel and focuses it. The bridge sees the switch
// (RaptureShellModule.ChangeChatChannel) and the focus (the redirect) a moment apart; the channel waits here in between,
// so Prime Chat's input gets the keyboard and the channel. Any key the player bound in the game works, since the game
// reads the key itself.
namespace PrimeChat.Core;

public static class GameChannels
{
    // The game's numbers: 0 Tell, 1 Say, 2 Party, 3 Alliance, 4 Yell, 5 Shout, 6 Free Company, 7 PvP Team,
    // 8 Novice Network, 9-16 cross-world linkshells 1-8, 19-26 linkshells 1-8 (17 and 18 are not chat channels here).
    private const int FirstCwls = 9, FirstLs = 19, Shells = 8;

    /// <summary>
    /// The send channel of a game channel number; null for Tell (it needs a person: the tell path) and unknown numbers.
    /// A linkshell may come as its own number, or as the first linkshell's number with the index (0-7) beside it.
    /// </summary>
    public static SendChannel? FromGame(int channel, uint linkshellIndex)
    {
        switch (channel)
        {
            case 1: return SendChannel.Say;
            case 2: return SendChannel.Party;
            case 3: return SendChannel.Alliance;
            case 4: return SendChannel.Yell;
            case 5: return SendChannel.Shout;
            case 6: return SendChannel.FreeCompany;
            case 7: return SendChannel.PvPTeam;
            case 8: return SendChannel.NoviceNetwork;
        }
        if (channel is >= FirstCwls and < FirstCwls + Shells) return (SendChannel)((int)SendChannel.Cwls1 + Shell(channel - FirstCwls, linkshellIndex));
        if (channel is >= FirstLs and < FirstLs + Shells) return (SendChannel)((int)SendChannel.Ls1 + Shell(channel - FirstLs, linkshellIndex));
        return null;
    }

    private static int Shell(int fromNumber, uint index) => fromNumber == 0 && index < Shells ? (int)index : fromNumber;
}

/// <summary>The channel of a game channel key, kept from the game's switch until the redirect that follows it.</summary>
public sealed class GameChannelKey
{
    /// <summary>How long after the game's switch a focus of its chat box still counts as that key press.</summary>
    public const long FreshMs = 750;

    private SendChannel? waiting;
    private bool waitingAlways;
    private long notedAt;

    /// <summary>
    /// The game switched its chat channel (no person attached). always: the game changed its chat mode for good (a
    /// "Switch Chat Mode to ..." key), not for one message. Tell and unknown numbers clear what waited.
    /// </summary>
    public void Note(int gameChannel, uint linkshellIndex, bool always, long now)
    {
        waiting = GameChannels.FromGame(gameChannel, linkshellIndex);
        waitingAlways = always;
        notedAt = now;
    }

    /// <summary>The game's chat box got the focus: the channel of the key pressed just now, once; null when there was none.</summary>
    public (SendChannel Channel, bool Always)? Take(long now)
    {
        var c = waiting;
        waiting = null;
        return c is { } channel && now - notedAt <= FreshMs && now >= notedAt ? (channel, waitingAlways) : null;
    }
}
