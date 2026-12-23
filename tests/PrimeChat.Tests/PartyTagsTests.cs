// Party tags and the duty entry line (2026-12-12). Job rows mirror the game's ClassJob sheet (read with Lumina, 12 Dec 2026).
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class PartyTagsTests
{
    // (id, Abbreviation, Role) as the sheet has them: tanks 1, melee 2, ranged and casters 3, healers 4, crafters/gatherers 0
    private static JobTable Jobs() => JobTable.From(new (uint, string, byte)[]
    {
        (1, "GLA", 1), (8, "CRP", 0), (16, "MIN", 0), (19, "PLD", 1), (20, "MNK", 2), (21, "WAR", 1), (23, "BRD", 3),
        (24, "WHM", 4), (25, "BLM", 3), (27, "SMN", 3), (28, "SCH", 4), (38, "DNC", 3), (41, "VPR", 2), (42, "PCT", 3),
        (43, "BST", 2),
    });

    private static ChatMessage From(string name, byte job, ChatChannel ch = ChatChannel.Party, uint world = 0) => new()
    {
        Time = T0, Channel = ch, SenderName = name, SenderWorldId = world, SenderJob = job,
        Segments = new[] { Segment.Plain("hi") },
    };

    [Theory]
    [InlineData((byte)1, PartyRole.Tank)]
    [InlineData((byte)2, PartyRole.Dps)]
    [InlineData((byte)3, PartyRole.Dps)]
    [InlineData((byte)4, PartyRole.Healer)]
    [InlineData((byte)0, PartyRole.None)]
    [InlineData((byte)9, PartyRole.None)]
    public void The_sheet_role_byte_maps_to_the_three_game_roles(byte sheet, PartyRole role) => Assert.Equal(role, PartyTags.RoleOf(sheet));

    [Fact]
    public void The_job_table_gives_short_names_roles_and_icons()
    {
        var j = Jobs();
        Assert.Equal("WHM", j.Abbreviation(24));
        Assert.Equal(PartyRole.Healer, j.Role(24));
        Assert.Equal(PartyRole.Tank, j.Role(21));
        Assert.Equal(PartyRole.Dps, j.Role(42));
        Assert.Equal(PartyRole.None, j.Role(8));
        Assert.Equal(62124u, j.Icon(24));
        Assert.Equal(62143u, j.Icon(43));
        Assert.Equal(0u, j.Icon(99)); // beyond the sheet
        Assert.Equal(0u, j.Icon(2));  // a gap in the rows
        Assert.False(j.Knows(0));
        Assert.Equal("", JobTable.Empty.Abbreviation(24));
        Assert.Same(JobTable.Empty, JobTable.From(null));
    }

    [Fact]
    public void Each_mode_marks_the_name_as_chosen()
    {
        var j = Jobs();
        var m = From("Ada Rook", 24);
        Assert.False(PartyTags.For(m, PartyTagMode.Off, j).Shown);

        var c = PartyTags.For(m, PartyTagMode.Colour, j);
        Assert.Equal(PartyTags.HealerRgba, c.Colour);
        Assert.Equal("", c.Text);
        Assert.Equal(0u, c.Icon);

        var t = PartyTags.For(m, PartyTagMode.ColourAndJob, j);
        Assert.Equal(PartyTags.HealerRgba, t.Colour);
        Assert.Equal("WHM ", t.Text);

        var i = PartyTags.For(m, PartyTagMode.ColourAndIcon, j);
        Assert.Equal("", i.Text);
        Assert.Equal(62124u, i.Icon);
    }

    [Fact]
    public void No_job_no_table_or_an_unknown_job_shows_nothing()
    {
        var j = Jobs();
        Assert.False(PartyTags.For(From("Ada Rook", 0), PartyTagMode.ColourAndJob, j).Shown);
        Assert.False(PartyTags.For(From("Ada Rook", 24), PartyTagMode.ColourAndJob, null).Shown);
        Assert.False(PartyTags.For(From("Ada Rook", 24), PartyTagMode.ColourAndJob, JobTable.Empty).Shown);
        Assert.False(PartyTags.For(From("Ada Rook", 77), PartyTagMode.ColourAndJob, j).Shown);
        Assert.False(PartyTags.For(From("", 24, ChatChannel.SystemMessage), PartyTagMode.ColourAndJob, j).Shown);
    }

    [Fact]
    public void A_crafter_gets_the_short_name_but_keeps_the_channel_colour()
    {
        var t = PartyTags.For(From("Ada Rook", 8), PartyTagMode.ColourAndJob, Jobs());
        Assert.Null(t.Colour);
        Assert.Equal("CRP ", t.Text);
    }

    [Fact]
    public void The_roster_matches_name_and_home_world()
    {
        var roster = new[]
        {
            new RosterEntry("Ada Rook", 33, 24),
            new RosterEntry("Ada Rook", 40, 21), // a namesake on another world
            new RosterEntry("Bo Finch", 33, 38),
        };
        Assert.Equal(24, PartyTags.JobOf(roster, "Ada Rook", 33));
        Assert.Equal(21, PartyTags.JobOf(roster, "Ada Rook", 40));
        Assert.Equal(0, PartyTags.JobOf(roster, "Ada Rook", 77)); // same name, other world: not in the party
        Assert.Equal(0, PartyTags.JobOf(roster, "Ada Rook", 0));  // no world and two namesakes: no guess
        Assert.Equal(38, PartyTags.JobOf(roster, "Bo Finch", 0)); // your own lines have no world: one name, one member
        Assert.Equal(0, PartyTags.JobOf(roster, "bo finch", 33)); // names are exact
        Assert.Equal(0, PartyTags.JobOf(roster, "Cy Vale", 33));
        Assert.Equal(0, PartyTags.JobOf(System.Array.Empty<RosterEntry>(), "Ada Rook", 33));
        Assert.Equal(0, PartyTags.JobOf(null, "Ada Rook", 33));
        Assert.Equal(0, PartyTags.JobOf(new[] { new RosterEntry("Ada Rook", 33, 0) }, "Ada Rook", 33)); // no job yet
    }

    [Fact]
    public void The_sender_prefix_carries_the_job_before_the_name()
    {
        var j = Jobs();
        var who = SenderPrefix.Of(From("Ada Rook", 24), false, PartyTagMode.ColourAndJob, j);
        Assert.Equal("WHM Ada Rook: ", who.ToString());
        Assert.Equal("WHM ", who.Job);
        var tell = SenderPrefix.Of(From("Ada Rook", 24, ChatChannel.TellOutgoing), false, PartyTagMode.ColourAndJob, j);
        Assert.Equal(">> WHM Ada Rook: ", tell.ToString());
        Assert.Equal("Ada Rook: ", SenderPrefix.Of(From("Ada Rook", 24), false).ToString()); // the old call: no tag
        Assert.Equal("Ada Rook: ", SenderPrefix.Of(From("Ada Rook", 24), false, PartyTagMode.ColourAndIcon, j).ToString());
    }

    [Fact]
    public void The_job_is_kept_in_history()
    {
        var m = From("Ada Rook", 24, ChatChannel.Party, 33);
        var line = HistoryCodec.Encode(m);
        Assert.Contains("\"j\":24", line);
        Assert.Equal(24, HistoryCodec.Decode(line)!.SenderJob);
        Assert.DoesNotContain("\"j\"", HistoryCodec.Encode(From("Ada Rook", 0)));
        Assert.Equal(0, HistoryCodec.Decode("{\"v\":1,\"t\":1,\"c\":14,\"n\":\"Ada Rook\"}")!.SenderJob); // lines saved before
        Assert.Equal(0, HistoryCodec.Decode("{\"v\":1,\"t\":1,\"c\":14,\"n\":\"Ada Rook\",\"j\":-3}")!.SenderJob);
    }

    [Fact]
    public void The_settings_default_to_colour_and_job_and_the_duty_line_on()
    {
        Assert.Equal(PartyTagMode.ColourAndJob, new ChatSettings().PartyTags);
        Assert.True(new ChatSettings().DutyEntryLine);
        var empty = JsonConvert.DeserializeObject<ChatSettings>("{}")!;
        Assert.Equal(PartyTagMode.ColourAndJob, empty.PartyTags);
        Assert.True(empty.DutyEntryLine);
        var back = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(new ChatSettings { PartyTags = PartyTagMode.ColourAndIcon, DutyEntryLine = false }))!;
        Assert.Equal(PartyTagMode.ColourAndIcon, back.PartyTags);
        Assert.False(back.DutyEntryLine);
        var bad = JsonConvert.DeserializeObject<ChatSettings>("{\"PartyTags\":200}")!;
        bad.RepairLayout();
        Assert.Equal(PartyTagMode.ColourAndJob, bad.PartyTags);
    }

    [Fact]
    public void The_desktop_window_shows_the_job_as_text_in_the_role_colour()
    {
        var j = Jobs();
        var msgs = new[] { From("Ada Rook", 21) };
        var rows = new[] { new DisplayRow(RowKind.Message, 0, 1, true, default, default) };
        var rtf = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { PartyTags = PartyTagMode.ColourAndIcon, Jobs = j, ShowTimestamps = false });
        Assert.Contains("WAR Ada Rook", rtf);
        Assert.Contains(@"\red106\green168\blue255", rtf); // the tank colour in the colour table
        var plain = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { PartyTags = PartyTagMode.Off, Jobs = j, ShowTimestamps = false });
        Assert.DoesNotContain("WAR", plain);
    }

    private const uint Pink = 0xF096BEFF, Gold = 0xE6C478FF;

    [Fact]
    public void A_colour_the_player_picked_wins_over_the_role_colour_on_the_name()
    {
        var tag = PartyTags.For(From("Ada Rook", 24), PartyTagMode.ColourAndJob, Jobs());
        Assert.Equal(PartyTags.HealerRgba, PartyTags.NameColour(tag, null));
        Assert.Null(PartyTags.NameColour(tag, Pink));
        Assert.Null(PartyTags.NameColour(default, null)); // no tag, no colour

        // the order on real lines: your own say and a tell partner's tell keep the picked colour; others get the role
        var own = new OwnColours(Pink, new Dictionary<string, uint> { ["Bo Finch"] = Gold });
        var mine = new ChatMessage { Time = T0, Channel = ChatChannel.Say, SenderName = "Ada Rook", SenderJob = 24, FromLocalPlayer = true, Segments = new[] { Segment.Plain("hello") } };
        var tell = new ChatMessage { Time = T0, Channel = ChatChannel.TellIncoming, SenderName = "Bo Finch", SenderJob = 21, Segments = new[] { Segment.Plain("hey") } };
        var party = From("Cy Vale", 21);
        Assert.Null(PartyTags.NameColour(PartyTags.For(mine, PartyTagMode.Colour, Jobs()), own.For(mine)));
        Assert.Null(PartyTags.NameColour(PartyTags.For(tell, PartyTagMode.Colour, Jobs()), own.For(tell)));
        Assert.Equal(PartyTags.TankRgba, PartyTags.NameColour(PartyTags.For(party, PartyTagMode.Colour, Jobs()), own.For(party)));
    }

    [Fact]
    public void The_desktop_window_keeps_the_name_out_of_the_role_colour_when_the_player_picked_one()
    {
        var mine = new ChatMessage { Time = T0, Channel = ChatChannel.Say, SenderName = "Ada Rook", SenderJob = 24, FromLocalPlayer = true, Segments = new[] { Segment.Plain("hello") } };
        var msgs = new[] { mine };
        var rows = new[] { new DisplayRow(RowKind.Message, 0, 1, true, default, default) };
        var style = new DesktopFeedStyle { PartyTags = PartyTagMode.ColourAndJob, Jobs = Jobs(), ShowTimestamps = false, Own = new OwnColours(Pink, null) };
        var rtf = DesktopRtf.BuildFeed(msgs, rows, 0, style);
        Assert.Contains(@" WHM \cf2 Ada Rook\cf2 : ", rtf); // the job in the role colour, the name as on any line
        Assert.DoesNotContain("WHM Ada Rook", rtf);
        var plain = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { PartyTags = PartyTagMode.ColourAndJob, Jobs = Jobs(), ShowTimestamps = false });
        Assert.Contains("WHM Ada Rook", plain); // no picked colour: job and name in the role colour
    }

    [Fact]
    public void The_chat_window_gives_the_name_the_picked_colour_at_draw_time()
    {
        var layout = TestSource.Read("UI", "LineLayout.cs");
        Assert.Contains("var nameKind = party.Colour.HasValue ? RunColour.Role : RunColour.Channel;", layout);
        var feed = TestSource.Read("UI", "FeedView.cs");
        Assert.Contains("RunColour.Role => own.HasValue ? channelCol : run.Colour,", feed);
        Assert.Contains("var own = ui.Own.For(m);", feed);
    }

    [Fact]
    public void The_chat_window_draws_the_tag_and_keeps_its_width_on_grouped_lines()
    {
        var layout = TestSource.Read("UI", "LineLayout.cs");
        Assert.Contains("var who = SenderPrefix.Of(m, style.TextMarks, style.PartyTags, style.Jobs, style.AllianceTags, isRp);", layout);
        Assert.Contains("if (party.Icon != 0) AddIcon(party.Icon, senderLink);", layout);
        Assert.Contains("| ((int)PartyTags << 5) | (Jobs is { Count: > 0 } ? 256 : 0) | (AllianceTags ? 512 : 0);", layout); // a mode change re-measures
        var feed = TestSource.Read("UI", "FeedView.cs");
        Assert.Contains("if (ui.Host.TryGetIcon(run.Icon, false, out var tex, out _))", feed);
        var settings = TestSource.Read("UI", "SettingsWindow.cs");
        Assert.Contains("Choice(\"Party names\", \"##pc_partytags\", (int)s.PartyTags", settings);
        Assert.Contains("s.DutyEntryLine", settings);
        var capture = TestSource.Read("Game", "ChatCapture.cs");
        Assert.Contains("var (job, alliance) = GroupFacts(name, worldId, channel);", capture);
        Assert.Contains("SenderJob = job,", capture);
        Assert.Contains("m.OriginalSender.ExtractText()", capture); // another plugin's marks on a name never reach the name
    }

    // ------------------------------------------------------------------ duty entry line

    private const uint Overworld = 129, Navel = 206, NavelDuty = 66, Bozja = 920, BozjaDuty = 735, Delubrum = 936, DelubrumDuty = 760;

    private static uint Settle(DutyEntry d, uint territory, uint duty)
    {
        uint said = 0;
        for (var i = 0; i < DutyEntry.SettleTicks + 2; i++)
        {
            var r = d.Observe(true, true, territory, duty);
            if (r != 0) { Assert.Equal(0u, said); said = r; }
        }
        return said;
    }

    [Fact]
    public void Entering_a_duty_says_it_once_and_the_start_is_silent()
    {
        var d = new DutyEntry();
        Assert.Equal(0u, d.Observe(true, true, Navel, NavelDuty)); // already there when Prime Chat starts
        Assert.Equal(0u, Settle(d, Navel, NavelDuty));
        Assert.Equal(0u, Settle(d, Overworld, 0));
        Assert.Equal(0u, d.Observe(true, false, Navel, 0)); // the loading screen
        Assert.Equal(NavelDuty, Settle(d, Navel, NavelDuty));
        Assert.Equal(0u, Settle(d, Navel, NavelDuty));
        Assert.Equal(0u, Settle(d, Overworld, 0));
        Assert.Equal(NavelDuty, Settle(d, Navel, NavelDuty)); // the same duty again: a new visit
    }

    [Fact]
    public void The_live_duty_id_that_comes_late_is_the_one_named()
    {
        var d = new DutyEntry();
        Settle(d, Overworld, 0);
        Assert.Equal(0u, d.Observe(true, true, Navel, 0)); // the territory first, its duty a moment later
        uint said = 0;
        for (var i = 0; i < DutyEntry.SettleTicks; i++) said |= d.Observe(true, true, Navel, i < 5 ? 0u : 999u);
        Assert.Equal(999u, said);
    }

    [Fact]
    public void A_duty_known_only_after_settling_is_named_then_and_a_duty_inside_a_duty_too()
    {
        var d = new DutyEntry();
        Settle(d, Overworld, 0);
        Assert.Equal(0u, Settle(d, Bozja, 0));
        Assert.Equal(BozjaDuty, d.Observe(true, true, Bozja, BozjaDuty));
        Assert.Equal(DelubrumDuty, Settle(d, Delubrum, DelubrumDuty)); // straight from one duty into another
    }

    [Fact]
    public void Logging_out_forgets_the_place()
    {
        var d = new DutyEntry();
        Settle(d, Overworld, 0);
        Assert.Equal(0u, d.Observe(false, false, 0, 0));
        Assert.Equal(0u, Settle(d, Navel, NavelDuty)); // logged in inside a duty: the start, no line
    }

    [Fact]
    public void The_line_and_the_duty_choice()
    {
        Assert.Equal("Entering the Navel.", DutyEntry.Text("the Navel"));
        Assert.Equal("", DutyEntry.Text("  "));
        Assert.Equal("", DutyEntry.Text(null));
        Assert.Equal(7u, DutyEntry.Resolve(10, 7, 10, 3));  // the live duty names this territory
        Assert.Equal(3u, DutyEntry.Resolve(10, 7, 11, 3));  // the live duty is another territory's: the territory's own
        Assert.Equal(3u, DutyEntry.Resolve(10, 0, 0, 3));
        Assert.Equal(0u, DutyEntry.Resolve(10, 0, 0, 0));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("{}", true)]
    [InlineData("{\"Version\":2,\"ChatContentMessage\":true}", true)]
    [InlineData("{\"$type\":\"PartyIcons.Configuration.Settings, PartyIcons\",\"Version\":2,\"ChatContentMessage\":false}", false)]
    [InlineData("not json", true)]
    [InlineData("[1,2]", true)]
    public void PartyIcons_prints_its_line_unless_its_setting_is_off(string? json, bool prints) =>
        Assert.Equal(prints, DutyEntry.PartyIconsPrintsIt(json));

    [Fact]
    public void The_host_posts_the_line_locally_and_leaves_it_to_PartyIcons_when_it_prints_one()
    {
        var host = TestSource.Read("Game", "ChatHost.cs");
        var body = TestSource.Body(host, "private void DutyEntryLine()");
        Assert.Contains("!Settings.DutyEntryLine || PartyIconsPrintsDutyLine()", body);
        Assert.Contains("Store.Add(msg);", body);
        Assert.DoesNotContain("Send(", body); // shown here only
    }
}
