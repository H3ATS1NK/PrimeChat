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
    public void Alt_C_is_alliance_too() =>
        Assert.Equal(ChannelShortcut.Alliance, ChannelShortcuts.ForLetter('C'));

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
    [InlineData(ChannelShortcut.Reply)]     // the last tell's sender
    public void Linkshell_and_reply_have_no_fixed_channel(ChannelShortcut s) => Assert.Null(ChannelShortcuts.Channel(s));

    [Fact]
    public void The_chat_window_takes_its_channel_keys_from_the_list_and_Alt_F_is_no_longer_the_filter()
    {
        var code = Src("UI/ChatWindow.cs");
        Assert.Contains("foreach (var (letter, target) in ChannelShortcuts.Keys)", code);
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
