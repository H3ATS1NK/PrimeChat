// 2026-12-12 a player: "could add from which alliance the message is from". Core/AllianceLetters.cs.
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class AllianceLetterTests
{
    private static ChatMessage Line(string name, byte group, ChatChannel ch = ChatChannel.Alliance, uint world = 0) => new()
    {
        Time = T0, Channel = ch, SenderName = name, SenderWorldId = world, SenderAlliance = group,
        Segments = new[] { Segment.Plain("pull left") },
    };

    // ---- the game's slot list (FFXIVClientStructs GroupManager.Group.AllianceGroupIndices: slot -> group number, 0 = A)

    [Fact]
    public void A_normal_alliance_maps_three_slots()
    {
        var by = new byte[AllianceLetters.MaxGroups];
        Assert.True(AllianceLetters.SlotGroups(true, false, new byte[] { 1, 0, 2, 0, 0, 0 }, by));
        Assert.Equal(new byte[] { 2, 1, 3, 0, 0, 0 }, by); // your party is B, the first other block A, the second C
    }

    [Fact]
    public void A_small_group_alliance_maps_six_slots()
    {
        var by = new byte[AllianceLetters.MaxGroups];
        Assert.True(AllianceLetters.SlotGroups(true, true, new byte[] { 3, 0, 1, 2, 4, 5 }, by));
        Assert.Equal(new byte[] { 4, 1, 2, 3, 5, 6 }, by);
    }

    [Theory]
    [InlineData(new byte[] { 0, 0, 2, 0, 0, 0 }, false)] // a letter twice
    [InlineData(new byte[] { 0, 1, 3, 0, 0, 0 }, false)] // a letter past C in a 3x8 alliance
    [InlineData(new byte[] { 0xFF, 1, 2, 0, 0, 0 }, false)] // not filled in
    [InlineData(new byte[] { 0, 1 }, false)] // too short
    public void A_list_that_is_not_one_letter_per_slot_gives_no_letters(byte[] game, bool small)
    {
        var by = new byte[AllianceLetters.MaxGroups];
        Array.Fill(by, (byte)9);
        Assert.False(AllianceLetters.SlotGroups(true, small, game, by));
        Assert.All(by, b => Assert.Equal(0, b));
    }

    [Fact]
    public void No_alliance_no_letters()
    {
        var by = new byte[AllianceLetters.MaxGroups];
        Assert.False(AllianceLetters.SlotGroups(false, false, new byte[] { 0, 1, 2, 0, 0, 0 }, by));
        Assert.All(by, b => Assert.Equal(0, b));
        Assert.Equal(0, AllianceLetters.SlotCount(false, true));
    }

    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(7, false, 1)]
    [InlineData(8, false, 2)]
    [InlineData(15, false, 2)]
    [InlineData(16, false, -1)] // a 3x8 alliance uses 16 of the 20
    [InlineData(0, true, 1)]
    [InlineData(4, true, 2)]
    [InlineData(19, true, 5)]
    [InlineData(-1, true, -1)]
    public void Each_block_of_the_alliance_list_is_the_next_slot(int index, bool small, int slot)
        => Assert.Equal(slot, AllianceLetters.SlotOfAllianceMember(index, small));

    // ---- who is in which

    private static readonly RosterEntry[] Roster =
    {
        new("Ada Rook", 73, 24, 2),
        new("Bel Marsh", 40, 21, 1),
        new("Cyr Vale", 40, 38, 3),
        new("Cyr Vale", 91, 25, 1), // the same name on another world
        new("Dex Fold", 40, 20, 0), // in the list, group not known
    };

    [Fact]
    public void The_sender_is_found_by_name_and_home_world()
    {
        Assert.Equal(1, AllianceLetters.GroupOf(Roster, "Bel Marsh", 40));
        Assert.Equal(3, AllianceLetters.GroupOf(Roster, "Cyr Vale", 40));
        Assert.Equal(1, AllianceLetters.GroupOf(Roster, "Cyr Vale", 91));
        Assert.Equal(0, AllianceLetters.GroupOf(Roster, "Bel Marsh", 41)); // another world: not them
        Assert.Equal(0, AllianceLetters.GroupOf(Roster, "Dex Fold", 40));
        Assert.Equal(0, AllianceLetters.GroupOf(Roster, "Eve Stone", 40));
        Assert.Equal(0, AllianceLetters.GroupOf(null, "Ada Rook", 73));
        Assert.Equal(0, AllianceLetters.GroupOf(Roster, "", 73));
    }

    [Fact]
    public void A_line_without_a_world_needs_a_name_only_one_member_has()
    {
        Assert.Equal(2, AllianceLetters.GroupOf(Roster, "Ada Rook", 0)); // your own lines carry no world
        Assert.Equal(0, AllianceLetters.GroupOf(Roster, "Cyr Vale", 0)); // two of them: never guessed
    }

    // ---- what a line shows

    [Theory]
    [InlineData((byte)1, "(A) ")]
    [InlineData((byte)3, "(C) ")]
    [InlineData((byte)6, "(F) ")]
    [InlineData((byte)0, "")]
    [InlineData((byte)7, "")]
    public void The_tag_is_the_letter(byte group, string tag) => Assert.Equal(tag, AllianceLetters.Tag(group));

    [Fact]
    public void Only_alliance_lines_with_the_setting_on_show_it()
    {
        Assert.Equal("(B) ", AllianceLetters.For(Line("Ada Rook", 2), true));
        Assert.Equal("", AllianceLetters.For(Line("Ada Rook", 2), false));
        Assert.Equal("", AllianceLetters.For(Line("Ada Rook", 2, ChatChannel.Party), true));
        Assert.Equal("", AllianceLetters.For(Line("Ada Rook", 0), true));
        Assert.Equal("", AllianceLetters.For(null, true));
    }

    [Fact]
    public void The_sender_prefix_carries_the_letter_before_the_job_and_name()
    {
        var jobs = JobTable.From(new (uint, string, byte)[] { (24, "WHM", 4) });
        var m = new ChatMessage
        {
            Time = T0, Channel = ChatChannel.Alliance, SenderName = "Ada Rook", SenderJob = 24, SenderAlliance = 2,
            Segments = new[] { Segment.Plain("hi") },
        };
        var who = SenderPrefix.Of(m, true, PartyTagMode.ColourAndJob, jobs, allianceLetters: true);
        Assert.Equal("(B) ", who.Alliance);
        Assert.Equal("(B) WHM Ada Rook: ", who.ToString());
        Assert.Equal("WHM Ada Rook: ", SenderPrefix.Of(m, true, PartyTagMode.ColourAndJob, jobs).ToString());
        Assert.Equal("", default(SenderPrefix).Alliance);
    }

    [Fact]
    public void The_desktop_window_shows_it_too()
    {
        var msgs = new[] { Line("Ada Rook", 3) };
        var rows = new[] { new DisplayRow(RowKind.Message, 0, 1, true, default, default) };
        var rtf = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { AllianceTags = true, ShowTimestamps = false });
        Assert.Contains("(C) Ada Rook", rtf);
        var off = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { AllianceTags = false, ShowTimestamps = false });
        Assert.DoesNotContain("(C)", off);
    }

    // ---- kept and saved

    [Fact]
    public void The_letter_is_kept_in_history()
    {
        var back = HistoryCodec.Decode(HistoryCodec.Encode(Line("Ada Rook", 2)))!;
        Assert.Equal(2, back.SenderAlliance);
        Assert.DoesNotContain("\"al\"", HistoryCodec.Encode(Line("Ada Rook", 0)));
        Assert.Equal(0, HistoryCodec.Decode("{\"v\":1,\"t\":1,\"c\":15,\"n\":\"Ada Rook\"}")!.SenderAlliance); // lines saved before
        Assert.Equal(0, HistoryCodec.Decode("{\"v\":1,\"t\":1,\"c\":15,\"n\":\"Ada Rook\",\"al\":40}")!.SenderAlliance);
    }

    [Fact]
    public void The_setting_is_on_by_default_and_saved()
    {
        Assert.True(new ChatSettings().AllianceTags);
        var back = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(new ChatSettings { AllianceTags = false }))!;
        Assert.False(back.AllianceTags);
        Assert.True(JsonConvert.DeserializeObject<ChatSettings>("{}")!.AllianceTags);
    }

    [Fact]
    public void The_capture_reads_it_from_the_roster_on_alliance_lines_only()
    {
        var capture = TestSource.Read("Game", "ChatCapture.cs");
        Assert.Contains("var alliance = channel == ChatChannel.Alliance ? AllianceLetters.GroupOf(members, name, worldId) : (byte)0;", capture);
        Assert.Contains("SenderAlliance = alliance,", capture);
        var roster = TestSource.Read("Game", "PartyRoster.cs");
        Assert.Contains("AllianceLetters.SlotGroups(g.IsAlliance, small, g.AllianceGroupIndices, slotGroups)", roster);
        Assert.Contains("AllianceLetters.SlotOfAllianceMember(i, small)", roster);
        var settings = TestSource.Read("UI", "SettingsWindow.cs");
        Assert.Contains("s.AllianceTags", settings);
    }
}
