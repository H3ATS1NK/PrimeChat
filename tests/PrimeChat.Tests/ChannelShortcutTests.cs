// Alt+letter channel shortcuts follow the game's own keys (a tester pressed Alt+F for Free Company and got the tab
// filter). The letters are pure Core; the chat window's wiring is checked in its source text.
using PrimeChat.Core;
using Xunit;

public class ChannelShortcutTests
{
    private static string Src(string rel)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine(dir!, rel));
    }

    [Theory]
    [InlineData('S', ChannelShortcut.Say)]
    [InlineData('P', ChannelShortcut.Party)]
    [InlineData('A', ChannelShortcut.Alliance)]
    [InlineData('Y', ChannelShortcut.Yell)]
    [InlineData('H', ChannelShortcut.Shout)]
    [InlineData('F', ChannelShortcut.FreeCompany)]
    [InlineData('L', ChannelShortcut.Linkshell)]
    [InlineData('R', ChannelShortcut.Reply)]
    public void The_games_own_letters_switch_the_channel(char letter, ChannelShortcut expected)
    {
        Assert.Equal(expected, ChannelShortcuts.ForLetter(letter));
        Assert.Equal(expected, ChannelShortcuts.ForLetter(char.ToLowerInvariant(letter)));
    }

    [Fact]
    public void Alt_G_still_goes_to_free_company_for_players_used_to_it() =>
        Assert.Equal(ChannelShortcut.FreeCompany, ChannelShortcuts.ForLetter('G'));

    [Fact]
    public void Alt_C_is_the_cross_world_linkshell_as_in_the_game() => // seen in game: not Alliance, as one wiki page says
        Assert.Equal(ChannelShortcut.CrossLinkshell, ChannelShortcuts.ForLetter('C'));

    [Theory]
    [InlineData('U')] // next unread tab
    [InlineData('1')]
    [InlineData('Z')]
    public void Other_keys_are_no_channel_shortcut(char letter) => Assert.Null(ChannelShortcuts.ForLetter(letter));

    [Fact]
    public void Each_letter_is_listed_once()
    {
        var letters = ChannelShortcuts.Keys.Select(k => k.Letter).ToList();
        Assert.Equal(letters.Count, letters.Distinct().Count());
        Assert.All(letters, l => Assert.InRange(l, 'A', 'Z'));
    }

    [Theory]
    [InlineData(ChannelShortcut.Say, SendChannel.Say)]
    [InlineData(ChannelShortcut.Party, SendChannel.Party)]
    [InlineData(ChannelShortcut.Alliance, SendChannel.Alliance)]
    [InlineData(ChannelShortcut.Yell, SendChannel.Yell)]
    [InlineData(ChannelShortcut.Shout, SendChannel.Shout)]
    [InlineData(ChannelShortcut.FreeCompany, SendChannel.FreeCompany)]
    public void A_plain_channel_shortcut_names_its_channel(ChannelShortcut s, SendChannel expected) =>
        Assert.Equal(expected, ChannelShortcuts.Channel(s));

    [Theory]
    [InlineData(ChannelShortcut.Linkshell)] // the linkshell used last: the input bar knows it
    [InlineData(ChannelShortcut.CrossLinkshell)]
    [InlineData(ChannelShortcut.Reply)]     // the last tell's sender
    public void Linkshell_and_reply_have_no_fixed_channel(ChannelShortcut s) => Assert.Null(ChannelShortcuts.Channel(s));

    // ---- Alt+L / Alt+Shift+L: the game cycles forward / back through the linkshells you are in

    private static Func<SendChannel, bool> In(params SendChannel[] joined) => c => joined.Contains(c);

    [Fact]
    public void From_another_channel_Alt_L_goes_to_the_linkshell_used_last() =>
        Assert.Equal(SendChannel.Ls3, ChannelShortcuts.NextLinkshell(SendChannel.Say, SendChannel.Ls3, 1, In(SendChannel.Ls1, SendChannel.Ls3)));

    [Fact]
    public void On_a_linkshell_Alt_L_goes_to_the_next_one_you_are_in_and_wraps()
    {
        var joined = In(SendChannel.Ls1, SendChannel.Ls3, SendChannel.Ls8);
        Assert.Equal(SendChannel.Ls3, ChannelShortcuts.NextLinkshell(SendChannel.Ls1, SendChannel.Ls1, 1, joined));
        Assert.Equal(SendChannel.Ls8, ChannelShortcuts.NextLinkshell(SendChannel.Ls3, SendChannel.Ls3, 1, joined));
        Assert.Equal(SendChannel.Ls1, ChannelShortcuts.NextLinkshell(SendChannel.Ls8, SendChannel.Ls8, 1, joined));
    }

    [Fact]
    public void With_Shift_it_goes_back()
    {
        var joined = In(SendChannel.Ls1, SendChannel.Ls3, SendChannel.Ls8);
        Assert.Equal(SendChannel.Ls8, ChannelShortcuts.NextLinkshell(SendChannel.Ls1, SendChannel.Ls1, -1, joined));
        Assert.Equal(SendChannel.Ls1, ChannelShortcuts.NextLinkshell(SendChannel.Ls3, SendChannel.Ls3, -1, joined));
    }

    [Fact]
    public void From_another_channel_a_linkshell_you_left_is_skipped() =>
        Assert.Equal(SendChannel.Ls5, ChannelShortcuts.NextLinkshell(SendChannel.Party, SendChannel.Ls2, 1, In(SendChannel.Ls5)));

    [Fact]
    public void With_one_linkshell_it_stays_there() =>
        Assert.Equal(SendChannel.Ls2, ChannelShortcuts.NextLinkshell(SendChannel.Ls2, SendChannel.Ls2, 1, In(SendChannel.Ls2)));

    [Fact]
    public void When_the_linkshells_are_not_known_it_is_the_one_used_last_as_before()
    {
        Assert.Equal(SendChannel.Ls4, ChannelShortcuts.NextLinkshell(SendChannel.Say, SendChannel.Ls4, 1, In()));
        Assert.Equal(SendChannel.Ls4, ChannelShortcuts.NextLinkshell(SendChannel.Ls4, SendChannel.Ls4, 1, In()));
        Assert.Equal(SendChannel.Ls1, ChannelShortcuts.NextLinkshell(SendChannel.Say, SendChannel.Cwls2, -1, In())); // never a non-linkshell
    }

    [Fact]
    public void The_chat_window_cycles_linkshells_with_Alt_L_and_Alt_Shift_L()
    {
        var code = Src("UI/ChatWindow.cs");
        Assert.Contains("ChannelShortcuts.NextLinkshell(ui.Input.Channel, ui.Input.ActiveLinkshell, cmd.Dir, joined)", code);
        Assert.Contains("Func<SendChannel, bool> joined = c => ui.Host.SendChannelName(c) != null;", code);
    }

    [Fact]
    public void The_chat_window_takes_its_channel_keys_from_the_list_and_Alt_F_is_no_longer_the_filter()
    {
        var code = Src("UI/ChatWindow.cs");
        Assert.Contains("GameChatKeys.Match(ui.Host.GameChatKeys, GameKeyPressed, ctrl, shift, alt)", code);
        Assert.DoesNotContain("if (ImGui.IsKeyPressed(ImGuiKey.F, false)) ToggleFilter();", code);
        // the filter moved to Ctrl+Shift+F, and Ctrl+F alone stays the search
        Assert.Contains("if (ctrl && shift && !alt && ImGui.IsKeyPressed(ImGuiKey.F, false)) ToggleFilter();", code);
        Assert.Contains("if (ctrl && !shift && ImGui.IsKeyPressed(ImGuiKey.F, false)) ui.Search.Toggle();", code);
    }

    [Fact]
    public void Nothing_shown_to_the_player_still_calls_Alt_F_the_filter()
    {
        foreach (var file in new[] { "UI/ChatWindow.cs", "UI/TabBar.cs", "UI/SettingsWindow.cs", "README.md" })
        {
            var text = Src(file);
            Assert.DoesNotContain("(Alt+F)", text);
            Assert.DoesNotContain("| Alt+F |", text);
            Assert.DoesNotContain("(\"Alt+F\"", text);
            Assert.DoesNotContain("H/G/L/R", text);
            Assert.DoesNotContain("H / G / L / R", text);
        }
    }
}
