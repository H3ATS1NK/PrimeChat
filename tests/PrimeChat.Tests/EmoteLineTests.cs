// 0.2.1 chat format, part 3: /me and action lines (the owner, 2026-12-11). Invented names only.
using PrimeChat.Core;
using Xunit;

public class EmoteLineTests
{
    [Theory]
    [InlineData("/me waves", "/em waves")]
    [InlineData("/ME waves", "/em waves")]
    [InlineData("  /me  *bows deeply*", "  /em  *bows deeply*")]
    [InlineData("/me", "/me")] // the game's own Me emote (TextCommand 424)
    [InlineData("  /me  ", "  /me  ")]
    [InlineData("/me motion", "/me motion")] // the game's subcommand: the motion only
    [InlineData("/ME Motion", "/ME Motion")]
    [InlineData("/me bw", "/me bw")] // German client
    [InlineData("/me animation", "/me animation")] // French client
    [InlineData("/me motions", "/em motions")]
    [InlineData("/me motion slowly", "/em motion slowly")]
    [InlineData("/meow", "/meow")]
    [InlineData("/em waves", "/em waves")]
    [InlineData("hello /me there", "hello /me there")]
    [InlineData("/mes", "/mes")]
    public void MeBecomesTheGamesEmoteCommand(string typed, string expected) => Assert.Equal(expected, OutgoingBuilder.MeToEmote(typed));

    [Fact]
    public void MeIsSentAsEmoteWithTheTextAsTyped()
    {
        var line = OutgoingBuilder.Prepare("/me *She would walk away*", SendChannel.Say, null, null, null, null);
        Assert.Equal(SendRejectReason.None, line.Reject);
        Assert.Equal("/em *She would walk away*", string.Concat(line.Parts.Select(p => p.Text)));
    }

    [Theory]
    [InlineData(SendChannel.Say, "/em hugs you")]
    [InlineData(SendChannel.Shout, "/em hugs you")]
    [InlineData(SendChannel.Yell, "/em hugs you")]
    [InlineData(SendChannel.Emote, "/em hugs you")]
    [InlineData(SendChannel.Party, "/p *hugs you*")]
    [InlineData(SendChannel.FreeCompany, "/fc *hugs you*")]
    [InlineData(SendChannel.Ls1, "/l1 *hugs you*")]
    [InlineData(SendChannel.Cwls2, "/cwl2 *hugs you*")]
    [InlineData(SendChannel.Alliance, "/a *hugs you*")]
    [InlineData(SendChannel.Echo, "/e *hugs you*")]
    public void MeTextStaysInTheConversationItWasTypedIn(SendChannel channel, string sent)
    {
        var line = OutgoingBuilder.Prepare("/me hugs you", channel, null, null, null, null);
        Assert.Equal(SendRejectReason.None, line.Reject);
        Assert.Equal(sent, string.Concat(line.Parts.Select(p => p.Text)));
    }

    [Fact]
    public void MeTextInATellGoesToThePartnerNeverToSay()
    {
        var line = OutgoingBuilder.Prepare("/me hugs you", SendChannel.Tell, "Bo Example@Northwind", null, null, null);
        Assert.Equal(SendRejectReason.None, line.Reject);
        Assert.Equal("/t Bo Example@Northwind *hugs you*", string.Concat(line.Parts.Select(p => p.Text)));
        // the game's own Me emote stays a command in any channel
        Assert.Equal("/me motion", string.Concat(OutgoingBuilder.Prepare("/me motion", SendChannel.Tell, "Bo Example@Northwind", null, null, null).Parts.Select(p => p.Text)));
        Assert.Equal("/me", string.Concat(OutgoingBuilder.Prepare("/me", SendChannel.Party, null, null, null, null).Parts.Select(p => p.Text)));
    }

    [Theory]
    [InlineData("*She would walk away*", true)]
    [InlineData("**She would walk away**", true)]
    [InlineData("  *waves*  ", true)]
    [InlineData("*waves _slowly_*", true)]
    [InlineData("*waves* hello", false)]
    [InlineData("hello *waves*", false)]
    [InlineData("*a* *b*", false)]
    [InlineData("*unclosed", false)]
    [InlineData("**", false)]
    [InlineData("*She would walk away *", true)]  // the owner's example: a space before the closing star
    [InlineData("**She would walk away **", true)]
    [InlineData("* spaced *", false)]
    [InlineData("2 * 3 *", false)]
    [InlineData("*waves* and *grins *", false)]
    [InlineData("plain", false)]
    public void ActionText(string text, bool expected) => Assert.Equal(expected, ActionLines.IsActionText(text));

    [Fact]
    public void ActionLinesKeepTheSpeakerAndOnlySpeechChannelsCount()
    {
        var say = TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*She would walk away*");
        Assert.True(say.IsActionLine);
        Assert.Equal("Ann Fenwick", say.SenderName); // the speaker stays on the message: the line's menu, search and copy name them
        Assert.True(TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*She would walk away *").IsActionLine);
        Assert.True(TestUtil.Msg(ChatChannel.TellIncoming, "Ann Fenwick", "*hugs*").IsActionLine);
        Assert.True(TestUtil.Msg(ChatChannel.Party, "Ann Fenwick", "*hugs*").IsActionLine);
        Assert.False(TestUtil.Msg(ChatChannel.CustomEmote, "Ann Fenwick", "*hugs*").IsActionLine); // /em already reads "Name text"
        Assert.False(TestUtil.Msg(ChatChannel.SystemMessage, "", "*hugs*").IsActionLine);
        Assert.False(TestUtil.Msg(ChatChannel.Echo, "Ann Fenwick", "*hugs*").IsActionLine);
        var withLink = new ChatMessage
        {
            Channel = ChatChannel.Say, SenderName = "Ann Fenwick", Time = TestUtil.T0,
            Segments = new[] { Segment.Plain("*gives "), new Segment { Text = "Potion", Link = LinkInfo.ForItem(4551, false) }, Segment.Plain("*") },
        };
        Assert.False(withLink.IsActionLine);
    }

    [Fact]
    public void EmoteAndActionLinesNeverFoldUnderTheSpeakersEarlierLine()
    {
        var w = TimeSpan.FromMinutes(3);
        var a = TestUtil.At(0, ChatChannel.Say, "Ann Fenwick", "hello");
        var act = TestUtil.At(5, ChatChannel.Say, "Ann Fenwick", "*waves*");
        var b = TestUtil.At(10, ChatChannel.Say, "Ann Fenwick", "again");
        Assert.False(RowBuilder.SameGroup(a, act, w));
        Assert.False(RowBuilder.SameGroup(act, b, w));
        var e1 = TestUtil.At(0, ChatChannel.CustomEmote, "Ann Fenwick", "waves.");
        var e2 = TestUtil.At(5, ChatChannel.CustomEmote, "Ann Fenwick", "bows.");
        Assert.False(RowBuilder.SameGroup(e1, e2, w));
        Assert.True(RowBuilder.SameGroup(a, b, w)); // ordinary lines still group
    }

    [Fact]
    public void DesktopFeedDrawsActionLinesInBoldWithoutTheName()
    {
        var m = TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*She would walk away*");
        m.Id = 1;
        var msgs = new List<ChatMessage> { m };
        var rows = new List<DisplayRow>();
        RowBuilder.Build(msgs, new DisplayOptions(), 0, new HashSet<long>(), rows);
        var rtf = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle());
        // the owner, 2026-12-11: "* would indicate an emote without character name first"; no name before it or after it
        Assert.Contains(@"\b She would walk away", rtf);
        Assert.DoesNotContain("Ann Fenwick", rtf);
    }

    [Fact]
    public void ChatWindowDrawsActionLinesWithoutTheName()
    {
        // UI/LineLayout.cs is not compiled into the tests: its source must hold no name piece for an action line
        var src = TestSource.Read("UI", "LineLayout.cs");
        Assert.Contains("if (m.SenderName.Length > 0 && !action)", src);
        Assert.DoesNotContain("if (action)", src);
        Assert.DoesNotContain("? \">> \" + m.SenderDisplay : m.SenderDisplay", src);
    }
}
