// The game's chat keys inside Prime Chat: the player's own binds (read from the game's Keybind settings) come first,
// the game's default letters after them; a key switches the channel for one message, as in the game, unless it is one
// of the game's "switch chat mode" (always) binds.
using PrimeChat.Core;
using Xunit;

public class GameChatKeyTests
{
    private static string Src(string rel)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine(dir!, rel));
    }

    private static GameChatCommand Cmd(string name) => GameChatKeys.Commands.Single(c => c.Name == name);

    // ---- the game's keybind names

    [Theory]
    [InlineData("CMD_SAY", SendChannel.Say)]
    [InlineData("CMD_YELL", SendChannel.Yell)]
    [InlineData("CMD_SHOUT", SendChannel.Shout)]
    [InlineData("CMD_PARTY", SendChannel.Party)]
    [InlineData("CMD_ALLIANCE", SendChannel.Alliance)]
    [InlineData("CMD_FREECOM", SendChannel.FreeCompany)]
    [InlineData("PVPTEAM_CHAT", SendChannel.PvPTeam)]
    [InlineData("CMD_BEGINNER", SendChannel.NoviceNetwork)]
    [InlineData("CMD_LINKSHELL_1", SendChannel.Ls1)]
    [InlineData("CMD_LINKSHELL_8", SendChannel.Ls8)]
    [InlineData("CMD_CWLINKSHELL_1", SendChannel.Cwls1)]
    [InlineData("CMD_CWLINKSHELL_8", SendChannel.Cwls8)]
    public void A_channel_bind_names_its_channel_for_one_message(string name, SendChannel channel)
    {
        var c = Cmd(name);
        Assert.Equal(GameChatKeyKind.Channel, c.Kind);
        Assert.Equal(channel, c.Channel);
        Assert.False(c.Always);
    }

    [Theory]
    [InlineData("CMD_SAY_ALWAYS", SendChannel.Say)]
    [InlineData("CMD_PARTY_ALWAYS", SendChannel.Party)]
    [InlineData("CMD_FREECOM_ALWAYS", SendChannel.FreeCompany)]
    [InlineData("PVPTEAM_CHAT_ALWAYS", SendChannel.PvPTeam)]
    [InlineData("CMD_BEGINNER_ALWAYS", SendChannel.NoviceNetwork)]
    [InlineData("CMD_LINKSHELL_3_ALWAYS", SendChannel.Ls3)]
    [InlineData("CMD_CWLINKSHELL_3_ALWAYS", SendChannel.Cwls3)]
    public void An_always_bind_switches_for_good(string name, SendChannel channel)
    {
        var c = Cmd(name);
        Assert.Equal(channel, c.Channel);
        Assert.True(c.Always);
    }

    [Theory]
    [InlineData("CMD_LINKSHELL", GameChatKeyKind.Linkshell, 1, false)]
    [InlineData("CMD_LINKSHELL_REV", GameChatKeyKind.Linkshell, -1, false)]
    [InlineData("CMD_LINKSHELL_ALWAYS", GameChatKeyKind.Linkshell, 1, true)]
    [InlineData("CMD_LINKSHELL_REV_ALWAYS", GameChatKeyKind.Linkshell, -1, true)]
    [InlineData("CMD_CWLINKSHELL", GameChatKeyKind.CrossLinkshell, 1, false)]
    [InlineData("CMD_CWLINKSHELL_REV", GameChatKeyKind.CrossLinkshell, -1, false)]
    [InlineData("CMD_CWLINKSHELL_ALWAYS", GameChatKeyKind.CrossLinkshell, 1, true)]
    [InlineData("CMD_CWLINKSHELL_ALWAYS_REV", GameChatKeyKind.CrossLinkshell, -1, true)]
    [InlineData("CMD_REPLY", GameChatKeyKind.Reply, 1, false)]
    [InlineData("CMD_REPLY_REV", GameChatKeyKind.Reply, -1, false)]
    [InlineData("CMD_REPLY_ALWAYS", GameChatKeyKind.Reply, 1, true)]
    [InlineData("CMD_REPLY_REV_ALWAYS", GameChatKeyKind.Reply, -1, true)]
    public void Cycling_binds_have_a_direction(string name, GameChatKeyKind kind, int dir, bool always)
    {
        var c = Cmd(name);
        Assert.Equal(kind, c.Kind);
        Assert.Equal(dir, c.Dir);
        Assert.Equal(always, c.Always);
    }

    [Fact]
    public void Every_bind_name_is_listed_once() =>
        Assert.Equal(GameChatKeys.Commands.Count, GameChatKeys.Commands.Select(c => c.Name).Distinct().Count());

    // ---- which keys Prime Chat may read while its window has the keyboard

    [Theory]
    [InlineData(0x46, false, false, true, true)]   // Alt+F
    [InlineData(0x46, true, false, false, true)]   // Ctrl+F
    [InlineData(0x4C, false, true, true, true)]    // Alt+Shift+L
    [InlineData(0x46, false, false, false, false)] // F alone: that is typing
    [InlineData(0x46, false, true, false, false)]  // Shift+F: typing
    [InlineData(0x31, false, false, true, true)]   // Alt+1
    [InlineData(0x7A, false, false, false, true)]  // F11 alone: no typing key
    [InlineData(0x0D, false, false, true, false)]  // Alt+Enter: not a key Prime Chat reads
    [InlineData(0, false, false, true, false)]     // not bound
    public void Only_a_key_with_Ctrl_or_Alt_or_a_function_key_counts(int vk, bool ctrl, bool shift, bool alt, bool usable) =>
        Assert.Equal(usable, GameChatKeys.Usable(new GameChatKey(vk, ctrl, shift, alt, Cmd("CMD_SAY"))));

    [Theory]
    [InlineData(0x41, GameKeyGroup.Letter, 0)]
    [InlineData(0x5A, GameKeyGroup.Letter, 25)]
    [InlineData(0x30, GameKeyGroup.Digit, 0)]
    [InlineData(0x39, GameKeyGroup.Digit, 9)]
    [InlineData(0x70, GameKeyGroup.Function, 0)]
    [InlineData(0x7B, GameKeyGroup.Function, 11)]
    public void A_key_code_is_a_letter_a_digit_or_a_function_key(int vk, GameKeyGroup group, int index)
    {
        Assert.True(GameChatKeys.TryGroup(vk, out var g, out var i));
        Assert.Equal(group, g);
        Assert.Equal(index, i);
    }

    [Theory]
    [InlineData(0x0D)]
    [InlineData(0x20)]
    [InlineData(0xBF)]
    [InlineData(0x7C)] // F13
    public void Other_key_codes_are_not_read(int vk) => Assert.False(GameChatKeys.TryGroup(vk, out _, out _));

    // ---- the defaults and the player's own binds

    [Fact]
    public void The_defaults_are_the_games_letters_with_Alt_for_one_message()
    {
        GameChatKey Key(char letter, bool shift = false) => GameChatKeys.Defaults.Single(k => k.Vk == letter && k.Shift == shift);
        Assert.All(GameChatKeys.Defaults, k => { Assert.True(k.Alt); Assert.False(k.Ctrl); Assert.False(k.Command.Always); });
        Assert.Equal(SendChannel.Say, Key('S').Command.Channel);
        Assert.Equal(SendChannel.FreeCompany, Key('F').Command.Channel);
        Assert.Equal(SendChannel.FreeCompany, Key('G').Command.Channel);
        Assert.Equal(SendChannel.Alliance, Key('A').Command.Channel);
        Assert.Equal((GameChatKeyKind.CrossLinkshell, 1), (Key('C').Command.Kind, Key('C').Command.Dir));
        Assert.Equal((GameChatKeyKind.Linkshell, 1), (Key('L').Command.Kind, Key('L').Command.Dir));
        Assert.Equal((GameChatKeyKind.Linkshell, -1), (Key('L', shift: true).Command.Kind, Key('L', shift: true).Command.Dir));
        Assert.Equal(GameChatKeyKind.Reply, Key('R').Command.Kind);
    }

    private static Func<int, bool> Down(int vk) => k => k == vk;

    [Fact]
    public void With_no_binds_read_from_the_game_the_defaults_apply()
    {
        var hit = GameChatKeys.Match(Array.Empty<GameChatKey>(), Down('F'), ctrl: false, shift: false, alt: true);
        Assert.Equal(SendChannel.FreeCompany, hit!.Value.Command.Channel);
    }

    [Fact]
    public void The_players_own_bind_wins_over_a_default_on_the_same_key()
    {
        var mine = new[] { new GameChatKey('F', false, false, true, Cmd("CMD_SAY_ALWAYS")) }; // Alt+F rebound to Say
        var hit = GameChatKeys.Match(mine, Down('F'), false, false, true);
        Assert.Equal(SendChannel.Say, hit!.Value.Command.Channel);
        Assert.True(hit.Value.Command.Always);
    }

    [Fact]
    public void A_rebound_key_works_and_the_modifiers_must_match_exactly()
    {
        var mine = new[] { new GameChatKey('X', true, false, true, Cmd("CMD_FREECOM")) }; // Ctrl+Alt+X
        Assert.Equal(SendChannel.FreeCompany, GameChatKeys.Match(mine, Down('X'), true, false, true)!.Value.Command.Channel);
        Assert.Null(GameChatKeys.Match(mine, Down('X'), false, false, true)); // Alt+X alone is something else
        Assert.Null(GameChatKeys.Match(mine, Down('X'), true, true, true));
    }

    [Fact]
    public void A_bind_without_Ctrl_or_Alt_is_never_read_so_typing_stays_typing()
    {
        var mine = new[] { new GameChatKey('S', false, false, false, Cmd("CMD_SAY")) };
        Assert.Null(GameChatKeys.Match(mine, Down('S'), false, false, false));
    }

    [Fact]
    public void No_key_down_is_no_match() =>
        Assert.Null(GameChatKeys.Match(Array.Empty<GameChatKey>(), _ => false, false, false, true));

    // ---- one message, then back (Core TempChannel)

    [Fact]
    public void A_key_for_one_message_goes_back_after_the_line_is_sent()
    {
        var t = new TempChannel();
        t.Begin(SendChannel.Party, "");
        Assert.True(t.Active);
        Assert.Equal((SendChannel.Party, ""), t.End());
        Assert.False(t.Active);
        Assert.Null(t.End());
    }

    [Fact]
    public void A_second_key_before_sending_still_goes_back_to_where_it_started()
    {
        var t = new TempChannel();
        t.Begin(SendChannel.Party, "");
        t.Begin(SendChannel.Say, ""); // Alt+S, then Alt+F: back to Party after the line
        Assert.Equal((SendChannel.Party, ""), t.End());
    }

    [Fact]
    public void A_tell_remembers_its_person()
    {
        var t = new TempChannel();
        t.Begin(SendChannel.Tell, "Some One@World");
        Assert.Equal((SendChannel.Tell, "Some One@World"), t.End());
    }

    [Fact]
    public void A_pick_by_hand_stays()
    {
        var t = new TempChannel();
        t.Begin(SendChannel.Party, "");
        t.Cancel(); // the picker, a channel command, another tab
        Assert.Null(t.End());
    }

    // ---- cross-world linkshells cycle like linkshells

    [Fact]
    public void The_cross_world_key_cycles_through_the_ones_you_are_in()
    {
        Func<SendChannel, bool> joined = c => c is SendChannel.Cwls2 or SendChannel.Cwls5;
        Assert.Equal(SendChannel.Cwls5, ChannelShortcuts.NextCrossLinkshell(SendChannel.Say, SendChannel.Cwls5, 1, joined));
        Assert.Equal(SendChannel.Cwls2, ChannelShortcuts.NextCrossLinkshell(SendChannel.Cwls5, SendChannel.Cwls5, 1, joined));
        Assert.Equal(SendChannel.Cwls5, ChannelShortcuts.NextCrossLinkshell(SendChannel.Cwls2, SendChannel.Cwls2, -1, joined));
        Assert.Equal(SendChannel.Cwls1, ChannelShortcuts.NextCrossLinkshell(SendChannel.Say, SendChannel.Ls3, 1, _ => false));
    }

    // ---- wiring (Game/ and UI/ are not compiled by the tests)

    [Fact]
    public void The_chat_window_reads_the_games_binds_then_the_defaults()
    {
        var code = Src("UI/ChatWindow.cs");
        Assert.Contains("GameChatKeys.Match(ui.Host.GameChatKeys, GameKeyPressed, ctrl, shift, alt)", code);
        Assert.Contains("ui.Input.SetChannelFromKey(", code);
        Assert.Contains("IReadOnlyList<GameChatKey> GameChatKeys => Array.Empty<GameChatKey>();", Src("Contracts/Contracts.cs"));
    }

    [Fact]
    public void The_input_goes_back_after_a_line_and_a_pick_by_hand_stays()
    {
        var code = Src("UI/InputBar.cs");
        Assert.Contains("once.Begin(channel, tellTarget);", code);
        Assert.Contains("var back = once.End();", code);
        Assert.Contains("once.Cancel();", code);
        Assert.Contains("public bool ChannelKeysOneMessage { get; set; } = true;", Src("Core/ChatSettings.cs"));
    }

    [Fact]
    public void The_bridge_reads_the_binds_from_the_game_by_name()
    {
        var code = Src("Game/GameChatKeyReader.cs");
        Assert.Contains("GetKeybindByName(", code);
        Assert.Contains("foreach (var command in GameChatKeys.Commands)", code);
    }

    [Fact]
    public void The_desktop_window_has_the_channel_keys_too()
    {
        var code = Src("Game/DesktopWindowHost.cs");
        Assert.Contains("GameChatKeys.Match(host.ChatKeys, vk => vk == code, e.Control, e.Shift, e.Alt)", code);
        Assert.Contains("GoBackAfterKey();", code);
    }
}
