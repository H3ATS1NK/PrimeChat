// 2026-12-12 a player: "the /s or /p alone don't switch to the channel and i use those a lot".
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class ChannelCommandTests
{
    [Fact]
    public void Reproduction_SlashPAloneWentToTheGameAsALine()
    {
        // before: "/p" was a line like any other, handed to the game as typed; Prime Chat's channel stayed on Say
        var line = OutgoingBuilder.Build("/p", SendChannel.Say, null, null);
        Assert.True(line.Ok);
        Assert.Equal("/p", line.PreviewText);
        // now: the input bar asks first, and "/p" alone is a switch to Party that sends nothing
        Assert.True(ChannelCommand.TryAlone("/p", out var c, out var who));
        Assert.Equal(SendChannel.Party, c);
        Assert.Null(who);
    }

    [Theory]
    [InlineData("/s", SendChannel.Say)]
    [InlineData("/say", SendChannel.Say)]
    [InlineData("/p", SendChannel.Party)]
    [InlineData("/party", SendChannel.Party)]
    [InlineData("/a", SendChannel.Alliance)]
    [InlineData("/alliance", SendChannel.Alliance)]
    [InlineData("/y", SendChannel.Yell)]
    [InlineData("/yell", SendChannel.Yell)]
    [InlineData("/sh", SendChannel.Shout)]
    [InlineData("/shout", SendChannel.Shout)]
    [InlineData("/fc", SendChannel.FreeCompany)]
    [InlineData("/freecompany", SendChannel.FreeCompany)]
    [InlineData("/n", SendChannel.NoviceNetwork)]
    [InlineData("/novice", SendChannel.NoviceNetwork)]
    [InlineData("/b", SendChannel.NoviceNetwork)]
    [InlineData("/beginner", SendChannel.NoviceNetwork)]
    [InlineData("/pt", SendChannel.PvPTeam)]
    [InlineData("/pvpteam", SendChannel.PvPTeam)]
    [InlineData("/l1", SendChannel.Ls1)]
    [InlineData("/linkshell1", SendChannel.Ls1)]
    [InlineData("/l8", SendChannel.Ls8)]
    [InlineData("/linkshell8", SendChannel.Ls8)]
    [InlineData("/l", SendChannel.Ls1)]
    [InlineData("/cwl1", SendChannel.Cwls1)]
    [InlineData("/cwlinkshell1", SendChannel.Cwls1)]
    [InlineData("/cwl8", SendChannel.Cwls8)]
    [InlineData("/cwlinkshell8", SendChannel.Cwls8)]
    [InlineData("/cwl", SendChannel.Cwls1)]
    [InlineData("/P  ", SendChannel.Party)]
    [InlineData("/FC", SendChannel.FreeCompany)]
    public void TheGamesSwitchingCommandsSwitch(string typed, SendChannel expected)
    {
        Assert.True(ChannelCommand.TryAlone(typed, out var c, out var who));
        Assert.Equal(expected, c);
        Assert.Null(who);
    }

    [Theory]
    [InlineData("/p omw")]          // with a message: sent once, as typed
    [InlineData("/s hello there")]
    [InlineData("/cwl1 hi")]
    [InlineData("/sh hello")]
    [InlineData("/l1 hi")]
    [InlineData("/e")]
    [InlineData("/r")]
    [InlineData("/em")]
    [InlineData("/l9")]
    [InlineData("/cwl9")]
    [InlineData("/pp")]
    [InlineData("p")]
    [InlineData("/")]
    [InlineData(" /p")]
    [InlineData("  /s")]
    [InlineData(" /fc")]
    [InlineData(" /tell Ab Cd")]
    [InlineData("")]
    [InlineData(null)]
    public void EverythingElseGoesOutAsTyped(string? typed) => Assert.False(ChannelCommand.TryAlone(typed, out _, out _));

    [Theory]
    [InlineData("/t Ab Cd@Ragnarok", "Ab Cd@Ragnarok")]
    [InlineData("/tell Ab Cd", "Ab Cd")]
    [InlineData("/TELL  Ab  Cd@Ragnarok ", "Ab Cd@Ragnarok")]
    public void ATellWithNoMessageSwitchesToThatPerson(string typed, string target)
    {
        Assert.True(ChannelCommand.TryAlone(typed, out var c, out var who));
        Assert.Equal(SendChannel.Tell, c);
        Assert.Equal(target, who);
    }

    [Theory]
    [InlineData("/t Ab Cd@Ragnarok hi")]   // a message: the tell is sent
    [InlineData("/t <t>")]                 // the game's own target placeholder: handed to the game
    [InlineData("/t Ab")]
    [InlineData("/tell")]
    public void ATellWithAMessageOrNoNameGoesOutAsTyped(string typed) => Assert.False(ChannelCommand.TryAlone(typed, out _, out _));

    [Fact]
    public void TheSettingIsOnByDefaultAndSaved()
    {
        Assert.True(new ChatSettings().ChannelCommandSwitches);
        var json = JsonConvert.SerializeObject(new ChatSettings { ChannelCommandSwitches = false });
        Assert.False(JsonConvert.DeserializeObject<ChatSettings>(json)!.ChannelCommandSwitches);
    }

    // ---- wiring the offline tests cannot run (read from the plugin's source)

    private static string Code(params string[] parts)
    {
        var code = Regex.Replace(TestSource.Read(parts), @"//.*?$", "", RegexOptions.Multiline);
        return Regex.Replace(code, @"/\*.*?\*/", "", RegexOptions.Singleline);
    }

    [Fact]
    public void BothInputsAskBeforeAnythingIsSent()
    {
        var bar = TestSource.Body(Code("UI", "InputBar.cs"), "private void TrySend(");
        var ask = bar.IndexOf("ChannelCommand.TryAlone(route.Text", StringComparison.Ordinal);
        var route = bar.IndexOf("var route = Route(typed);", StringComparison.Ordinal);
        Assert.True(route > 0 && route < ask);
        Assert.True(ask < bar.IndexOf("ui.Host.Send(line)", StringComparison.Ordinal));
        Assert.True(bar.IndexOf("slash.Guard(typed)", StringComparison.Ordinal) < ask); // the '/' key's own check stays first
        var desk = Code("Game", "DesktopWindowHost.cs");
        var enter = TestSource.Body(desk, "private void OnInputKeyDown(");
        var deskAsk = enter.IndexOf("if (TakeChannelCommand(route.Text)) return;", StringComparison.Ordinal);
        var deskRoute = enter.IndexOf("var route = Route(text);", StringComparison.Ordinal);
        Assert.True(deskRoute > 0 && deskRoute < deskAsk);
        Assert.True(deskAsk < enter.IndexOf("host.Sends.TryQueue(", StringComparison.Ordinal));
        Assert.Contains("ChannelCommand.TryAlone(text", TestSource.Body(desk, "private bool TakeChannelCommand("));
    }
}
