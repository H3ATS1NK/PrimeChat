// 0.2.1 chat format, part 3: /me and action lines (the owner, 2026-12-11). Invented names only.
using PrimeChat.Core;
using Xunit;

public class EmoteLineTests
{
    [Theory]
    [InlineData("/me waves", "/em waves")]
    [InlineData("/ME waves", "/em waves")]
    [InlineData("  /me  *bows deeply*", "  /me  *bows deeply*")]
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

        var plainSay = OutgoingBuilder.Prepare(" /me waves", SendChannel.Say, null, null, null, null);
        Assert.Equal("/s /me waves", string.Concat(plainSay.Parts.Select(p => p.Text)));
        var plainParty = OutgoingBuilder.Prepare(" /me waves", SendChannel.Party, null, null, null, null);
        Assert.Equal("/p /me waves", string.Concat(plainParty.Parts.Select(p => p.Text)));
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
    [InlineData("**She would walk away**", false)]  // bold text, not an emote: keeps the name (Hydra 3, F4)
    [InlineData("***loud***", false)]
    [InlineData("  *waves*  ", true)]
    [InlineData("*waves _slowly_*", true)]
    [InlineData("*waves* hello", false)]
    [InlineData("hello *waves*", false)]
    [InlineData("*a* *b*", false)]
    [InlineData("*unclosed", false)]
    [InlineData("**", false)]
    [InlineData("*She would walk away *", true)]  // the owner's example: a space before the closing star
    [InlineData("**She would walk away **", false)]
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
        // a crowd needs the name: shout, yell and GM lines are never action lines (Hydra 3, F4)
        Assert.False(TestUtil.Msg(ChatChannel.Shout, "Ann Fenwick", "*hugs*").IsActionLine);
        Assert.False(TestUtil.Msg(ChatChannel.Yell, "Ann Fenwick", "*hugs*").IsActionLine);
        Assert.False(TestUtil.Msg(ChatChannel.GmSay, "Ann Fenwick", "*hugs*").IsActionLine);
        Assert.False(TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "**WTS gil**").IsActionLine);
        Assert.True(TestUtil.Msg(ChatChannel.FreeCompany, "Ann Fenwick", "*hugs*").IsActionLine);
        Assert.True(TestUtil.Msg(ChatChannel.NoviceNetwork, "Ann Fenwick", "*hugs*").IsActionLine);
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

    [Theory]
    [InlineData("*waves*", "waves", true)]
    [InlineData("**bold**", "bold", false)]
    [InlineData("**", "**", false)]
    [InlineData("*waves* hello", "waves hello", false)]
    public void Desktop_switching_rp_mode_updates_existing_sender_and_hover(string original, string visible, bool action)
    {
        var (msgs, rows) = Feed(TestUtil.Msg(ChatChannel.FreeCompany, "Ann Fenwick", original));
        foreach (var rp in new[] { false, true, false })
        {
            var lineRows = new List<int>();
            var style = new DesktopFeedStyle { RpMode = rp };
            var text = BoxText(DesktopRtf.BuildFeed(msgs, rows, 0, style, lineRows));
            var hidden = rp && action;
            Assert.Contains(visible, text);
            Assert.Equal(!hidden, text.Contains("Ann Fenwick"));
            var line = lineRows.IndexOf(rows.FindIndex(row => row.Kind == RowKind.Message));
            Assert.True(line >= 0);
            Assert.Equal(hidden ? "Ann Fenwick" : null, DesktopRtf.SenderTip(msgs, rows, lineRows, line, style.TextMarks, rp));
            Assert.Equal(original, msgs[0].PlainText);
        }
    }

    [Fact]
    public void DesktopFeedDrawsRpActionLinesInBoldWithoutTheName()
    {
        var m = TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*She would walk away*");
        m.Id = 1;
        var msgs = new List<ChatMessage> { m };
        var rows = new List<DisplayRow>();
        RowBuilder.Build(msgs, new DisplayOptions(), 0, new HashSet<long>(), rows);
        var rtf = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { RpMode = true });
        // the owner, 2026-12-11: "* would indicate an emote without character name first"; no name before it or after it
        Assert.Contains(@"\b She would walk away", rtf);
        Assert.DoesNotContain("Ann Fenwick", rtf);
    }

    [Fact]
    public void ChatWindowDrawsActionLinesWithoutTheName()
    {
        // UI/LineLayout.cs is not compiled into the tests: its source must hold no name piece for an action line
        var src = TestSource.Read("UI", "LineLayout.cs");
        Assert.Contains("var who = SenderPrefix.Of(m, style.TextMarks, style.PartyTags, style.Jobs, style.AllianceTags, isRp);", src); // Core.SenderPrefix leaves the name off an action line
        Assert.Contains("if (who.Shown)", src);
        Assert.DoesNotContain("if (action)", src);
        Assert.DoesNotContain("? \">> \" + m.SenderDisplay : m.SenderDisplay", src);
    }

    // ---- review fixes (owner-fixes-refuter-primechat.md F3, F7) ----

    private static (List<ChatMessage> Msgs, List<DisplayRow> Rows) Feed(params ChatMessage[] ms)
    {
        var msgs = new List<ChatMessage>();
        for (var i = 0; i < ms.Length; i++) { ms[i].Id = i + 1; msgs.Add(ms[i]); }
        var rows = new List<DisplayRow>();
        RowBuilder.Build(msgs, new DisplayOptions(), 0, new HashSet<long>(), rows);
        return (msgs, rows);
    }

    [Fact]
    public void One_rule_decides_when_a_window_leaves_the_name_off()
    {
        var act = TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*She would walk away*");
        Assert.False(ActionLines.HidesName(act, textMarks: true, rpMode: false));
        Assert.True(ActionLines.HidesName(act, textMarks: true, rpMode: true));
        Assert.False(ActionLines.HidesName(act, textMarks: false, rpMode: true));   // marks off: every line as typed, name first
        var em = TestUtil.Msg(ChatChannel.CustomEmote, "Ann Fenwick", "*waves*");
        Assert.False(ActionLines.HidesName(em, textMarks: true, rpMode: true));     // /em reads "Name text"
        Assert.False(ActionLines.HidesName(TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "hello"), textMarks: true, rpMode: true));
    }

    [Fact]
    public void Desktop_feed_keeps_the_name_with_text_marks_off_and_on_custom_emotes()
    {
        var (msgs, rows) = Feed(TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*She would walk away*"));
        var off = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { RpMode = true, TextMarks = false });
        Assert.True(off.IndexOf("Ann Fenwick: ", StringComparison.Ordinal) is var at and >= 0 && off.IndexOf("*She would walk away*", StringComparison.Ordinal) > at, off);
        var (emMsgs, emRows) = Feed(TestUtil.Msg(ChatChannel.CustomEmote, "Ann Fenwick", "waves."));
        var em = DesktopRtf.BuildFeed(emMsgs, emRows, 0, new DesktopFeedStyle { RpMode = true });
        Assert.True(em.IndexOf("Ann Fenwick ", StringComparison.Ordinal) is var n and >= 0 && em.IndexOf("waves.", StringComparison.Ordinal) > n, em);
    }

    [Fact]
    public void Desktop_feed_names_the_player_when_pointing_at_an_action_line()
    {
        var (msgs, rows) = Feed(
            TestUtil.Msg(ChatChannel.Say, "Bo Ray", "hello"),
            TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*She would walk away*"));
        var pars = new List<int>();
        DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { RpMode = true }, pars);
        Assert.Equal(rows.Count, pars.Count); // one line end per row here: no message has a line break
        int ParOf(int msg) => pars.FindIndex(r => rows[r].Kind == RowKind.Message && rows[r].Index == msg);
        Assert.Equal("Ann Fenwick", DesktopRtf.SenderTip(msgs, rows, pars, ParOf(1), textMarks: true, rpMode: true));
        Assert.Null(DesktopRtf.SenderTip(msgs, rows, pars, ParOf(0), textMarks: true, rpMode: true));   // the name is on the line
        Assert.Null(DesktopRtf.SenderTip(msgs, rows, pars, ParOf(1), textMarks: false, rpMode: true));  // marks off: name on the line
        Assert.Null(DesktopRtf.SenderTip(msgs, rows, pars, pars.Count, textMarks: true, rpMode: true));  // past the end
    }

    [Fact]
    public void Both_windows_lead_from_an_action_line_to_its_player()
    {
        var layout = TestSource.Read("UI", "LineLayout.cs");
        Assert.Contains("var isRp = style.Aesthetic == ChatAesthetic.Storybook;", layout);
        var menu = TestSource.Read("UI", "LinkInteraction.cs");
        Assert.Contains("var nameless = m.SenderName.Length > 0 && ActionLines.HidesName(m, ui.Style.TextMarks, ui.Style.Aesthetic == ChatAesthetic.Storybook);", menu);
        Assert.Contains("PlayerItems(LinkInfo.ForPlayer(m.SenderName, m.SenderWorldId, m.SenderTellWorld), m);", menu);
        // the nameless line's menu does not repeat "Search this sender" / "Send X a tell" under the player's menu (Refuter 2, N8)
        Assert.Contains("if (m.SenderName.Length > 0 && !nameless)", menu);
        Assert.Contains("            case LinkKind.Player:\n                PlayerItems(link, m);", menu.Replace("\r\n", "\n"));
        foreach (var item in new[] { "\"Send a tell\"", "\"Invite to party\"", "\"Game player menu...\"", "\"Target\"", "\"Hide this player in this tab\"", "\"Search their messages\"" })
            Assert.Contains(item, TestSource.Body(menu, "private void PlayerItems(LinkInfo link, ChatMessage m)"));
        var host = TestSource.Read("Game", "DesktopWindowHost.cs");
        Assert.Contains("feed.Rtf = DesktopRtf.BuildFeed(lines, displayRows, firstRow, style, feedLineRows);", host);
        Assert.Contains("feedBreaks = DesktopRtf.LineBreaks(feed.Text);", host);
        Assert.Contains("var line = DesktopRtf.LineAt(feedBreaks, feed.GetCharIndexFromPosition(at));", host);
        Assert.Contains("feed.MouseMove += (_, e) => Guard(() => FeedHover(e.Location));", host);
        Assert.Contains("tips.SetToolTip(feed, DesktopRtf.SenderTip(lines, displayRows, feedLineRows, line, feedMarks, feedRpMode));", host);
        Assert.Contains("var who = SenderPrefix.Of(m, style.TextMarks,", TestSource.Read("Core", "DesktopWindow.cs"));
    }

    // ---- Refuter 2, N1: a message with a line break must not shift the hover ----

    /// <summary>What a RichTextBox's Text shows for this feed, as measured on 11 Dec 2026 (the game's .NET 10.0.14, msftedit
    /// 10.0.26100.9949, a box set up as the desktop feed, handle created): \par is '\n', \line a vertical tab (0x0B), the last
    /// \par nothing; escaped characters as themselves, other control words dropped. Written apart from the feed's own
    /// counter, so the two are checked against each other.</summary>
    private static string BoxText(string rtf)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < rtf.Length; i++)
        {
            var c = rtf[i];
            if (c is '{' or '}') continue;
            if (c != '\\') { sb.Append(c); continue; }
            var n = rtf[i + 1];
            if (n is '\\' or '{' or '}') { sb.Append(n); i++; continue; }
            if (n == '\'') { sb.Append('?'); i += 3; continue; }
            var j = i + 1;
            while (j < rtf.Length && char.IsAsciiLetter(rtf[j])) j++;
            var word = rtf.Substring(i + 1, j - i - 1);
            while (j < rtf.Length && (char.IsAsciiDigit(rtf[j]) || rtf[j] == '-')) j++;
            if (j < rtf.Length && rtf[j] == ' ') j++;
            if (word == "par") sb.Append('\n');
            else if (word == "line") sb.Append((char)11);
            else if (word == "u") { sb.Append('?'); if (j < rtf.Length && rtf[j] == '?') j++; }
            i = j - 1;
        }
        if (sb.Length > 0 && sb[^1] == '\n') sb.Length--;   // the last \par makes no character
        return sb.ToString();
    }

    [Fact]
    public void Desktop_hover_names_the_right_player_after_a_multi_line_message()
    {
        var (msgs, rows) = Feed(
            TestUtil.Msg(ChatChannel.Say, "Bo Ray", "hello"),
            TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*She would walk away*"),
            TestUtil.Msg(ChatChannel.Echo, "", "two\nlines \\par {here}"),
            TestUtil.Msg(ChatChannel.Say, "Cy Moor", "next day"),
            TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*waves*"),
            TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*three\nline\naction*"),
            TestUtil.Msg(ChatChannel.Say, "Bo Ray", "last"));
        var lineRows = new List<int>();
        var rtf = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { RpMode = true }, lineRows);
        var text = BoxText(rtf);
        var breaks = DesktopRtf.LineBreaks(text);
        Assert.Equal(3, text.Count(c => c == (char)11));     // the three line breaks inside messages
        Assert.Equal(breaks.Length + 1, lineRows.Count);      // a row per paragraph; the last one has no '\n' after it
        string? TipAt(string words)
        {
            var at = text.IndexOf(words, StringComparison.Ordinal);
            Assert.True(at >= 0, words);
            return DesktopRtf.SenderTip(msgs, rows, lineRows, DesktopRtf.LineAt(breaks, at), textMarks: true, rpMode: true);
        }
        Assert.Null(TipAt("hello"));
        Assert.Equal("Ann Fenwick", TipAt("She would walk away"));
        Assert.Null(TipAt("two"));
        Assert.Null(TipAt("lines"));
        Assert.Null(TipAt("next day"));                // Cy's name is on the line
        Assert.Equal("Ann Fenwick", TipAt("waves"));
        Assert.Equal("Ann Fenwick", TipAt("three"));        // every line of a multi-line action line
        Assert.Equal("Ann Fenwick", TipAt("action"));
        Assert.Null(TipAt("last"));                         // Bo's name is on the line
    }

    [Fact]
    public void A_lines_own_line_end_belongs_to_it()
    {
        var breaks = DesktopRtf.LineBreaks("ab\ncd\n\nef");
        Assert.Equal(new[] { 2, 5, 6 }, breaks);
        Assert.Equal(0, DesktopRtf.LineAt(breaks, 0));
        Assert.Equal(0, DesktopRtf.LineAt(breaks, 2));
        Assert.Equal(1, DesktopRtf.LineAt(breaks, 3));
        Assert.Equal(1, DesktopRtf.LineAt(breaks, 5));
        Assert.Equal(2, DesktopRtf.LineAt(breaks, 6));
        Assert.Equal(3, DesktopRtf.LineAt(breaks, 7));
        Assert.Empty(DesktopRtf.LineBreaks(null));
        Assert.Equal(0, DesktopRtf.LineAt(Array.Empty<int>(), 5));
    }

    [Fact]
    public void The_action_channels_are_exactly_the_speech_channels_named_in_the_readme()
    {
        // say, party (and cross-world party), alliance, FC, linkshells (and cross-world ones), PvP team, novice network, tells
        var expected = new HashSet<ushort> { 10, 12, 13, 14, 15, 24, 27, 32, 36, 37, 101, 102, 103, 104, 105, 106, 107 };
        for (ushort v = 16; v <= 23; v++) expected.Add(v);
        Assert.Contains((ushort)ChatChannel.PvPTeam, expected);
        var actual = new HashSet<ushort>();
        for (var v = 0; v <= ushort.MaxValue; v++)
            if (ActionLines.IsActionChannel((ChatChannel)v)) actual.Add((ushort)v);
        Assert.Equal(expected.OrderBy(x => x), actual.OrderBy(x => x));
        var readme = TestSource.Read("README.md").Replace("\r\n", "\n");
        Assert.Contains("In say, party, alliance, FC, linkshell, PvP team, novice network and tells", readme);
    }
}
