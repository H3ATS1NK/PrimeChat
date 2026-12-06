// docs/dev/DESIGN.md §4.7 / §4.11 RowBuilderTests + SpamClassifierTests.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class RowBuilderTests
{
    private static readonly HashSet<long> NoExpanded = new();

    private static DisplayOptions Opts(bool dividers = false, int minRun = 2, TimeZoneInfo? tz = null,
        Dictionary<SpamCategory, SpamMode>? spam = null, bool applySpam = true, bool group = true) => new()
    {
        GroupConsecutive = group,
        GroupWindow = TimeSpan.FromMinutes(3),
        DayDividers = dividers,
        FoldMinRun = minRun,
        TimeZone = tz ?? TimeZoneInfo.Utc,
        ApplySpam = applySpam,
        LootKeywords = new[] { "You obtain" },
        Spam = spam ?? new Dictionary<SpamCategory, SpamMode>
        {
            [SpamCategory.Loot] = SpamMode.Fold,
            [SpamCategory.Combat] = SpamMode.Hide,
            [SpamCategory.LootRolls] = SpamMode.Fold,
        },
    };

    private static List<DisplayRow> Build(List<ChatMessage> msgs, DisplayOptions o, long firstUnread = 0, HashSet<long>? expanded = null)
    {
        var rows = new List<DisplayRow> { new(RowKind.DayDivider, 99, 0, false, SpamCategory.None, default) }; // must be cleared
        RowBuilder.Build(msgs, o, firstUnread, expanded ?? NoExpanded, rows);
        return rows;
    }

    private static string Shape(List<DisplayRow> rows) => string.Join(" ", rows.Select(r => r.Kind switch
    {
        RowKind.Message => (r.ShowHeader ? "H" : "c") + r.Index,
        RowKind.FoldSummary => "F" + r.Index + "x" + r.Count,
        RowKind.DayDivider => "D" + r.Index,
        RowKind.UnreadMarker => "U" + r.Index,
        _ => "?",
    }));

    [Fact]
    public void SameSenderWithinWindow_Groups()
    {
        var msgs = WithIds(
            At(0, ChatChannel.Party, "Alice Doe", "a"),
            At(30, ChatChannel.Party, "alice doe", "b"),
            At(200, ChatChannel.Party, "Alice Doe", "c"));
        Assert.Equal("H0 c1 c2", Shape(Build(msgs, Opts())));
    }

    [Fact]
    public void GroupBreaks_OnWindowChannelWorldOrSender()
    {
        var msgs = WithIds(
            At(0, ChatChannel.Party, "Alice Doe", "a"),
            At(500, ChatChannel.Party, "Alice Doe", "window exceeded"),
            At(501, ChatChannel.Say, "Alice Doe", "other channel"),
            Msg(ChatChannel.Say, "Alice Doe", "other world", T0.AddSeconds(502), worldId: 56, world: "Phoenix"),
            At(503, ChatChannel.Say, "Bob Doe", "other sender"),
            At(504, ChatChannel.SystemMessage, "", "sys1"),
            At(505, ChatChannel.SystemMessage, "", "sys2"));
        Assert.Equal("H0 H1 H2 H3 H4 H5 H6", Shape(Build(msgs, Opts())));
        // grouping off
        Assert.Equal("H0 H1", Shape(Build(WithIds(At(0, ChatChannel.Party, "A B", "a"), At(1, ChatChannel.Party, "A B", "b")), Opts(group: false))));
    }

    [Fact]
    public void HiddenMessagesVanish_AndGroupingContinuesAcross()
    {
        var msgs = WithIds(
            At(0, ChatChannel.Party, "Alice Doe", "a"),
            At(1, ChatChannel.Damage, "", "hit"),
            At(2, ChatChannel.Party, "Alice Doe", "b"));
        Assert.Equal("H0 c2", Shape(Build(msgs, Opts())));
        // ApplySpam off (tab FoldSpam=false): everything shown
        Assert.Equal("H0 H1 H2", Shape(Build(msgs, Opts(applySpam: false))));
    }

    [Fact]
    public void FoldRunAtLeastMin_OneSummaryWithCount()
    {
        var msgs = WithIds(
            At(0, ChatChannel.Say, "A B", "hi"),
            At(1, ChatChannel.LootNotice, "", "loot1"),
            At(2, ChatChannel.SystemMessage, "", "You obtain 3 gil."),
            At(3, ChatChannel.Damage, "", "hidden in between"),
            At(4, ChatChannel.LootNotice, "", "loot3"),
            At(5, ChatChannel.Say, "A B", "bye"));
        var o = Opts();
        var rows = Build(msgs, o);
        Assert.Equal("H0 F1x3 H5", Shape(rows));
        Assert.Equal(SpamCategory.Loot, rows[1].Category);
        var members = new List<int>();
        RowBuilder.FoldMembers(msgs, o, rows[1], members);
        Assert.Equal(new[] { 1, 2, 4 }, members);
    }

    [Fact]
    public void FoldRunBelowMin_Shown()
    {
        var msgs = WithIds(
            At(0, ChatChannel.Say, "A B", "hi"),
            At(1, ChatChannel.LootNotice, "", "loot1"),
            At(2, ChatChannel.Say, "A B", "bye"),
            At(3, ChatChannel.LootNotice, "", "l2"),
            At(4, ChatChannel.LootNotice, "", "l3"));
        Assert.Equal("H0 H1 H2 H3 H4", Shape(Build(msgs, Opts(minRun: 3))));
        Assert.Equal("H0 H1 H2 F3x2", Shape(Build(msgs, Opts(minRun: 2))));
    }

    [Fact]
    public void DifferentFoldCategories_AreSeparateRuns()
    {
        var msgs = WithIds(
            At(1, ChatChannel.LootNotice, "", "l1"),
            At(2, ChatChannel.LootNotice, "", "l2"),
            At(3, ChatChannel.LootRoll, "", "r1"),
            At(4, ChatChannel.LootRoll, "", "r2"));
        Assert.Equal("F0x2 F2x2", Shape(Build(msgs, Opts())));
    }

    [Fact]
    public void ExpandedFold_ShowsMessages()
    {
        var msgs = WithIds(
            At(1, ChatChannel.LootNotice, "", "l1"),
            At(2, ChatChannel.LootNotice, "", "l2"),
            At(3, ChatChannel.LootNotice, "", "l3"));
        var expanded = new HashSet<long> { msgs[0].Id };
        Assert.Equal("H0 H1 H2", Shape(Build(msgs, Opts(), expanded: expanded)));
    }

    [Fact]
    public void DayDividerAtLocalMidnight()
    {
        // UTC+2 fixed zone: 21:59 UTC = 23:59 local, 22:01 UTC = 00:01 local next day.
        var tz = TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2");
        var d0 = new DateTimeOffset(2026, 12, 5, 21, 59, 0, TimeSpan.Zero);
        var msgs = WithIds(
            Msg(ChatChannel.Say, "A B", "late", d0),
            Msg(ChatChannel.Say, "A B", "after midnight", d0.AddMinutes(2)));
        var rows = Build(msgs, Opts(dividers: true, tz: tz));
        Assert.Equal("D0 H0 D1 H1", Shape(rows)); // the divider also breaks the group
        Assert.Equal(new DateOnly(2026, 12, 5), rows[0].Day);
        Assert.Equal(new DateOnly(2026, 12, 6), rows[2].Day);

        // Same instants in UTC: one day, grouped.
        Assert.Equal("D0 H0 c1", Shape(Build(msgs, Opts(dividers: true, tz: TimeZoneInfo.Utc))));
    }

    [Fact]
    public void FoldRunsBreakAtDayChange()
    {
        var d0 = new DateTimeOffset(2026, 12, 5, 23, 59, 0, TimeSpan.Zero);
        var msgs = WithIds(
            Msg(ChatChannel.LootNotice, "", "a", d0),
            Msg(ChatChannel.LootNotice, "", "b", d0.AddSeconds(10)),
            Msg(ChatChannel.LootNotice, "", "c", d0.AddMinutes(2)),
            Msg(ChatChannel.LootNotice, "", "d", d0.AddMinutes(3)));
        Assert.Equal("D0 F0x2 D2 F2x2", Shape(Build(msgs, Opts(dividers: true))));
    }

    [Fact]
    public void UnreadMarker_BeforeFirstUnread()
    {
        var msgs = WithIds(
            At(0, ChatChannel.Party, "A B", "a"),
            At(1, ChatChannel.Party, "A B", "b"),
            At(2, ChatChannel.Party, "A B", "c"));
        Assert.Equal("H0 U1 H1 c2", Shape(Build(msgs, Opts(), firstUnread: msgs[1].Id)));
        Assert.Equal("H0 c1 c2", Shape(Build(msgs, Opts(), firstUnread: 0)));
        // first unread already trimmed away (id below the list): marker before the first row
        msgs.RemoveAt(0);
        Assert.Equal("U0 H0 c1", Shape(Build(msgs, Opts(), firstUnread: 1)));
    }

    [Fact]
    public void UnreadMarker_WhenFirstUnreadIsHidden_GoesBeforeNextVisible()
    {
        var msgs = WithIds(
            At(0, ChatChannel.Party, "A B", "a"),
            At(1, ChatChannel.Damage, "", "hidden"),
            At(2, ChatChannel.Party, "A B", "b"));
        Assert.Equal("H0 U2 H2", Shape(Build(msgs, Opts(), firstUnread: msgs[1].Id)));
    }

    [Fact]
    public void UnreadMarker_WhenFirstUnreadIsFolded()
    {
        var msgs = WithIds(
            At(0, ChatChannel.LootNotice, "", "read1"),
            At(1, ChatChannel.LootNotice, "", "read2"),
            At(2, ChatChannel.LootNotice, "", "new1"),
            At(3, ChatChannel.LootNotice, "", "new2"));
        // the run splits at the first unread so the marker sits between two folds
        Assert.Equal("F0x2 U2 F2x2", Shape(Build(msgs, Opts(), firstUnread: msgs[2].Id)));
        // first unread starts the run: marker before the whole fold
        Assert.Equal("U0 F0x4", Shape(Build(msgs, Opts(), firstUnread: msgs[0].Id)));
    }

    [Fact]
    public void UnreadMarkerAfterDayDivider()
    {
        var msgs = WithIds(At(0, ChatChannel.Party, "A B", "a"));
        Assert.Equal("D0 U0 H0", Shape(Build(msgs, Opts(dividers: true), firstUnread: msgs[0].Id)));
    }

    [Fact]
    public void EmptyAndNullInputs()
    {
        var rows = new List<DisplayRow>();
        RowBuilder.Build(new List<ChatMessage>(), Opts(), 0, NoExpanded, rows);
        Assert.Empty(rows);
        RowBuilder.Build(null!, null!, 0, null!, rows);
        Assert.Empty(rows);
    }

    [Fact]
    public void SettingsBuildOptions()
    {
        var s = new ChatSettings { GroupWindowSeconds = 99999, FoldMinRun = 0 };
        var tab = TabPresets.Create(TabPresets.SystemLoot);
        var o = s.ToDisplayOptions(tab, TimeZoneInfo.Utc);
        Assert.False(o.ApplySpam);
        Assert.Equal(TimeSpan.FromHours(1), o.GroupWindow);
        Assert.Equal(2, o.FoldMinRun);
        Assert.Equal(SpamMode.Hide, o.Spam[SpamCategory.Combat]);
    }
}

public class SpamClassifierTests
{
    [Theory]
    [InlineData(ChatChannel.LootNotice, SpamCategory.Loot)]
    [InlineData(ChatChannel.LootRoll, SpamCategory.LootRolls)]
    [InlineData(ChatChannel.Damage, SpamCategory.Combat)]
    [InlineData(ChatChannel.Miss, SpamCategory.Combat)]
    [InlineData(ChatChannel.Action, SpamCategory.Combat)]
    [InlineData(ChatChannel.Item, SpamCategory.Combat)]
    [InlineData(ChatChannel.Healing, SpamCategory.Combat)]
    [InlineData(ChatChannel.GainBuff, SpamCategory.Combat)]
    [InlineData(ChatChannel.GainDebuff, SpamCategory.Combat)]
    [InlineData(ChatChannel.LoseBuff, SpamCategory.Combat)]
    [InlineData(ChatChannel.LoseDebuff, SpamCategory.Combat)]
    [InlineData(ChatChannel.Crafting, SpamCategory.Crafting)]
    [InlineData(ChatChannel.Gathering, SpamCategory.Gathering)]
    [InlineData(ChatChannel.GatheringSystemMessage, SpamCategory.Gathering)]
    [InlineData(ChatChannel.Progress, SpamCategory.Progress)]
    [InlineData(ChatChannel.StandardEmote, SpamCategory.Emotes)]
    [InlineData(ChatChannel.CustomEmote, SpamCategory.None)]
    [InlineData(ChatChannel.NPCDialogue, SpamCategory.Npc)]
    [InlineData(ChatChannel.NPCDialogueAnnouncements, SpamCategory.Npc)]
    [InlineData(ChatChannel.FreeCompanyLoginLogout, SpamCategory.LoginLogout)]
    [InlineData(ChatChannel.PvpTeamLoginLogout, SpamCategory.LoginLogout)]
    [InlineData(ChatChannel.PeriodicRecruitmentNotification, SpamCategory.Recruitment)]
    [InlineData(ChatChannel.Say, SpamCategory.None)]
    [InlineData(ChatChannel.Party, SpamCategory.None)]
    [InlineData(ChatChannel.SystemMessage, SpamCategory.None)]
    public void ChannelMapping(ChatChannel channel, SpamCategory expected)
    {
        Assert.Equal(expected, SpamClassifier.Classify(TestUtil.Msg(channel, "", "hello"), new[] { "You obtain" }));
    }

    [Fact]
    public void LootKeyword_OnSystemMessageOnly()
    {
        var kw = new[] { "You obtain", " obtains " };
        Assert.Equal(SpamCategory.Loot, SpamClassifier.Classify(TestUtil.Msg(ChatChannel.SystemMessage, "", "you obtain a Potion."), kw));
        Assert.Equal(SpamCategory.Loot, SpamClassifier.Classify(TestUtil.Msg(ChatChannel.SystemMessage, "", "Alice Doe obtains a Potion."), kw));
        Assert.Equal(SpamCategory.None, SpamClassifier.Classify(TestUtil.Msg(ChatChannel.Say, "A B", "You obtain nothing"), kw));
        Assert.Equal(SpamCategory.None, SpamClassifier.Classify(TestUtil.Msg(ChatChannel.SystemMessage, "", "You obtain a Potion."), null));
        Assert.Equal(SpamCategory.None, SpamClassifier.Classify(TestUtil.Msg(ChatChannel.SystemMessage, "", "Welcome"), new[] { "" }));
        Assert.Equal(SpamCategory.None, SpamClassifier.Classify(null!, kw));
    }
}
