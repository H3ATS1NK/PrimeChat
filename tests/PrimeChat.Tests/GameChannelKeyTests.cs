// The game's own chat channel keys pressed from the game world (Alt+S, Alt+F, the player's own rebinds): the game
// switches its hidden chat box to that channel and focuses it; Prime Chat's input takes the keyboard and must take the
// channel too. The channel numbers are the game's (RaptureShellModule.ChangeChatChannel).
using PrimeChat.Core;
using Xunit;

public class GameChannelKeyTests
{
    private static string Src(string rel)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine(dir!, rel));
    }

    [Theory]
    [InlineData(1, SendChannel.Say)]
    [InlineData(2, SendChannel.Party)]
    [InlineData(3, SendChannel.Alliance)]
    [InlineData(4, SendChannel.Yell)]
    [InlineData(5, SendChannel.Shout)]
    [InlineData(6, SendChannel.FreeCompany)]
    [InlineData(7, SendChannel.PvPTeam)]
    [InlineData(8, SendChannel.NoviceNetwork)]
    [InlineData(9, SendChannel.Cwls1)]
    [InlineData(16, SendChannel.Cwls8)]
    [InlineData(19, SendChannel.Ls1)]
    [InlineData(26, SendChannel.Ls8)]
    public void A_game_channel_number_names_its_send_channel(int game, SendChannel expected) =>
        Assert.Equal(expected, GameChannels.FromGame(game, 0));

    [Theory]
    [InlineData(19, 3u, SendChannel.Ls4)]   // the first linkshell's number with the linkshell's index beside it
    [InlineData(9, 7u, SendChannel.Cwls8)]
    [InlineData(21, 2u, SendChannel.Ls3)]   // the number already says which: the index agrees
    [InlineData(21, 0u, SendChannel.Ls3)]
    public void A_linkshell_index_beside_the_first_linkshells_number_picks_that_linkshell(int game, uint index, SendChannel expected) =>
        Assert.Equal(expected, GameChannels.FromGame(game, index));

    [Theory]
    [InlineData(0)]    // Tell: it needs a person, the tell path handles it
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(27)]
    [InlineData(-1)]
    [InlineData(1001)]
    public void Tell_and_unknown_numbers_are_no_channel(int game) => Assert.Null(GameChannels.FromGame(game, 0));

    [Fact]
    public void An_index_past_eight_linkshells_is_ignored() => Assert.Equal(SendChannel.Ls1, GameChannels.FromGame(19, 8));

    // ---- the key's channel waits for the redirect that follows it, and only that one

    [Fact]
    public void The_channel_of_a_key_pressed_just_now_is_taken_once()
    {
        var k = new GameChannelKey();
        k.Note(6, 0, always: false, now: 1000);
        Assert.Equal((SendChannel.FreeCompany, false), k.Take(now: 1030));
        Assert.Null(k.Take(now: 1040)); // a second Enter keeps Prime Chat's own channel
    }

    [Fact]
    public void A_channel_the_game_set_long_ago_is_not_a_key_press()
    {
        var k = new GameChannelKey();
        k.Note(2, 0, always: true, now: 1000); // e.g. the game restoring its channel at login
        Assert.Null(k.Take(now: 1000 + GameChannelKey.FreshMs + 1));
        Assert.Null(k.Take(now: 1010)); // and it is gone
    }

    [Fact]
    public void The_last_key_wins()
    {
        var k = new GameChannelKey();
        k.Note(1, 0, always: false, now: 1000);
        k.Note(19, 2, always: true, now: 1010);
        Assert.Equal((SendChannel.Ls3, true), k.Take(now: 1020)); // a "switch chat mode" key: it stays
    }

    [Fact]
    public void A_tell_or_unknown_channel_clears_what_waited()
    {
        var k = new GameChannelKey();
        k.Note(1, 0, always: false, now: 1000);
        k.Note(0, 0, always: false, now: 1005); // the Reply key: the tell path takes over
        Assert.Null(k.Take(now: 1010));
    }

    [Fact]
    public void Nothing_waits_at_the_start() => Assert.Null(new GameChannelKey().Take(now: 5));

    // ---- wiring (Game/ and UI/ are not compiled by the tests)

    [Fact]
    public void The_bridge_notes_the_games_channel_change_and_hands_it_over_with_the_focus()
    {
        var focus = Src("Game/InputFocus.cs");
        Assert.Contains("channelKey.Note(channel, linkshellIndex, setChatType != 0, Environment.TickCount64);", focus);
        Assert.Contains("if (channelKey.Take(now) is { } keyChannel)", focus);
        Assert.Contains("ui.SwitchChannelFromGame(keyChannel.Channel, keyChannel.Always);", focus);
        var ui = Src("UI/ChatUi.cs");
        Assert.Contains("public void SwitchChannelFromGame(SendChannel channel, bool always)", ui);
        Assert.Contains("void SwitchChannelFromGame(SendChannel channel, bool always) => FocusInputFromGameKey();", Src("Contracts/Contracts.cs"));
    }
}
