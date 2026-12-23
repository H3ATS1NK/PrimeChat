// Same-sender grouping (2026-12-12): the name once, later lines under the first line's text; 60 s window.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class SenderGroupingTests
{
    private static readonly HashSet<long> NoExpanded = new();

    private static string Headers(List<ChatMessage> msgs, DisplayOptions o)
    {
        var rows = new List<DisplayRow>();
        RowBuilder.Build(msgs, o, 0, NoExpanded, rows);
        return string.Concat(rows.Where(r => r.Kind == RowKind.Message).Select(r => r.ShowHeader ? "H" : "c"));
    }

    private static DisplayOptions Defaults() => new ChatSettings().ToDisplayOptions(new TabDefinition(), TimeZoneInfo.Utc);

    private static DisplayOptions NoDayLines() => new ChatSettings { DayDividers = false }.ToDisplayOptions(new TabDefinition(), TimeZoneInfo.Utc);

    [Fact]
    public void DefaultIsOnWithASixtySecondWindow()
    {
        var s = new ChatSettings();
        Assert.True(s.GroupConsecutive);
        Assert.Equal(60, s.GroupWindowSeconds);
        Assert.Equal(TimeSpan.FromSeconds(60), Defaults().GroupWindow);
        Assert.Equal(TimeSpan.FromSeconds(60), new DisplayOptions().GroupWindow);
    }

    [Fact]
    public void LinesWithinTheWindowShowTheNameOnce()
    {
        var msgs = WithIds(
            At(0, ChatChannel.Say, "Tam Doe", "one"),
            At(20, ChatChannel.Say, "Tam Doe", "two"),
            At(80, ChatChannel.Say, "Tam Doe", "three"),   // 60 s after "two": still the group
            At(141, ChatChannel.Say, "Tam Doe", "four"));  // 61 s: the name again
        Assert.Equal("HccH", Headers(msgs, Defaults()));
    }

    [Fact]
    public void AnotherLineOrChannelBetweenStartsANewGroup()
    {
        var msgs = WithIds(
            At(0, ChatChannel.Say, "Tam Doe", "one"),
            At(5, ChatChannel.Say, "Ivy Lark", "hi"),
            At(10, ChatChannel.Say, "Tam Doe", "two"),
            At(12, ChatChannel.Party, "Tam Doe", "party"),
            At(14, ChatChannel.Say, "Tam Doe", "three"),
            At(16, ChatChannel.Say, "Tam Doe", "four"));
        Assert.Equal("HHHHHc", Headers(msgs, Defaults()));
    }

    [Fact]
    public void SettingOffShowsEveryName()
    {
        var s = new ChatSettings { GroupConsecutive = false };
        var msgs = WithIds(At(0, ChatChannel.Say, "Tam Doe", "one"), At(1, ChatChannel.Say, "Tam Doe", "two"));
        Assert.Equal("HH", Headers(msgs, s.ToDisplayOptions(new TabDefinition(), TimeZoneInfo.Utc)));
    }

    [Fact]
    public void TellTabGroupsEachDirection()
    {
        // a tell tab with one partner: what they sent groups, what you sent groups (the game names the partner on both)
        var tab = TabPresets.TellTab("Ivy Lark@Brightmoor");
        var store = new ChatStore(500, new[] { tab });
        store.Add(Msg(ChatChannel.TellIncoming, "Ivy Lark", "hey", T0, world: "Brightmoor"));
        store.Add(Msg(ChatChannel.TellIncoming, "Ivy Lark", "you there?", T0.AddSeconds(4), world: "Brightmoor"));
        store.Add(Msg(ChatChannel.TellOutgoing, "Ivy Lark", "yes", T0.AddSeconds(9), world: "Brightmoor", me: true));
        store.Add(Msg(ChatChannel.TellOutgoing, "Ivy Lark", "one sec", T0.AddSeconds(11), world: "Brightmoor", me: true));
        store.Add(Msg(ChatChannel.TellIncoming, "Ivy Lark", "ok", T0.AddSeconds(15), world: "Brightmoor"));
        var feed = new List<ChatMessage>();
        long seen = -1;
        store.CopyFeed(tab.Id, feed, ref seen);
        Assert.Equal(5, feed.Count);
        Assert.Equal("HcHcH", Headers(feed, new ChatSettings().ToDisplayOptions(tab, TimeZoneInfo.Utc)));
    }

    [Fact]
    public void MigrationMovesOnlyTheOldDefault()
    {
        var s = new ChatSettings { GroupWindowSeconds = 180 };
        var v = 5;
        Assert.True(ConfigMigration.Apply(ref v, s));
        Assert.Equal(60, s.GroupWindowSeconds);

        var chosen = new ChatSettings { GroupWindowSeconds = 120 };
        v = 5;
        ConfigMigration.Apply(ref v, chosen);
        Assert.Equal(120, chosen.GroupWindowSeconds);
    }

    [Theory]
    [InlineData(ChatChannel.Say, "", "Tam Doe", ": ")]
    [InlineData(ChatChannel.TellOutgoing, ">> ", "Tam Doe", ": ")]
    [InlineData(ChatChannel.TellIncoming, "", "Tam Doe", " >> ")]
    [InlineData(ChatChannel.CustomEmote, "", "Tam Doe", " ")]
    public void PrefixPerChannel(ChatChannel ch, string lead, string name, string sep)
    {
        var p = SenderPrefix.Of(Msg(ch, "Tam Doe", "x"), textMarks: true);
        Assert.True(p.Shown);
        Assert.Equal(lead, p.Lead);
        Assert.Equal(name, p.Name);
        Assert.Equal(sep, p.Sep);
        Assert.Equal(lead + name + sep, p.ToString());
    }

    [Fact]
    public void OnlyStyledRpActionsAndSystemLinesOmitTheirPrefix()
    {
        Assert.False(SenderPrefix.Of(Msg(ChatChannel.SystemMessage, "", "x"), true).Shown);
        var action = Msg(ChatChannel.Say, "Tam Doe", "*waves*");
        Assert.True(SenderPrefix.Of(action, true).Shown);
        Assert.False(SenderPrefix.Of(action, true, rpMode: true).Shown);
        Assert.True(SenderPrefix.Of(action, false, rpMode: true).Shown);
        Assert.True(SenderPrefix.Of(action, false).Shown);
        Assert.Equal("Tam Doe@Brightmoor", SenderPrefix.Of(Msg(ChatChannel.Say, "Tam Doe", "x", world: "Brightmoor"), true).Name);
    }

    private static (List<ChatMessage> Msgs, List<DisplayRow> Rows) Pair()
    {
        var msgs = WithIds(At(0, ChatChannel.Say, "Tam Doe", "first"), At(30, ChatChannel.Say, "Tam Doe", "second"));
        var rows = new List<DisplayRow>();
        RowBuilder.Build(msgs, NoDayLines(), 0, NoExpanded, rows);
        return (msgs, rows);
    }

    [Fact]
    public void DesktopGroupedLineKeepsTimeAndTagAndStartsUnderTheText()
    {
        var (msgs, rows) = Pair();
        var measured = new List<string>();
        var style = new DesktopFeedStyle { MeasureTwips = s => { measured.Add(s); return s.Length * 100; } };
        var rtf = DesktopRtf.BuildFeed(msgs, rows, 0, style);

        var time = msgs[1].Time.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        // time "HH:mm " (6) + "[S] " (4) + "Tam Doe: " (9) = 19 characters at 100 twips each
        Assert.Equal(new[] { time + " ", "[S] ", "Tam Doe: " }, measured);
        Assert.Contains(@"\pard\fi-1900\li1900\tx1900\cf1 " + time + @" \cf4 [S] \tab", rtf);
        var second = rtf.Substring(rtf.IndexOf(@"\fi-1900", StringComparison.Ordinal));
        Assert.DoesNotContain("Tam Doe", second);           // the name once
        Assert.Contains("second", second);
        Assert.Equal(1, CountOf(rtf, "Tam Doe"));
    }

    [Fact]
    public void DesktopWithoutAMeasureIndentsAsBefore()
    {
        var (msgs, rows) = Pair();
        var rtf = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle());
        Assert.Contains(@"\pard\li360", rtf);
        Assert.Equal(1, CountOf(rtf, "Tam Doe"));
    }

    [Fact]
    public void ParagraphFormatIsResetForEveryRow()
    {
        // a hanging indent must not leak into the next row: every row starts with \pard
        var msgs = WithIds(At(0, ChatChannel.Say, "Tam Doe", "a"), At(5, ChatChannel.Say, "Tam Doe", "b"), At(9, ChatChannel.Say, "Ivy Lark", "c"));
        var rows = new List<DisplayRow>();
        RowBuilder.Build(msgs, NoDayLines(), 0, NoExpanded, rows);
        var rtf = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { MeasureTwips = s => 500 });
        Assert.Equal(3, CountOf(rtf, @"\pard"));
        Assert.DoesNotContain(@"\li0", rtf);
    }

    [Fact]
    public void DesktopHoverNamesTheSenderOfAGroupedLine()
    {
        var (msgs, rows) = Pair();
        var lineRows = new List<int>();
        DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle(), lineRows);
        Assert.Null(DesktopRtf.SenderTip(msgs, rows, lineRows, 0, true));          // the name is on the line
        Assert.Equal("Tam Doe", DesktopRtf.SenderTip(msgs, rows, lineRows, 1, true));
    }

    private static int CountOf(string s, string part)
    {
        var n = 0;
        for (var i = s.IndexOf(part, StringComparison.Ordinal); i >= 0; i = s.IndexOf(part, i + part.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
