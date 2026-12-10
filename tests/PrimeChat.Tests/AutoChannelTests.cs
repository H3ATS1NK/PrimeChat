// 2026-12-10 auto channel (brief 21): the input box's default channel follows where the player is.
// Each design rule has a test that fails without it; the duty table uses the game's own sheet values (ContentFinderCondition,
// ContentMemberType) as dumped with Lumina and checked against the ffxiv-datamining export (see the report in tools/publish).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class AutoChannelTests
{
    private const long T = AutoChannel.StableMs;

    private static ChatSettings On() => new();

    /// <summary>Feeds one placement long enough to count; returns what the last frame returned.</summary>
    private static AutoChannelChange? Hold(AutoChannel a, Placement p, ref long now, bool text = false, ChatSettings? s = null)
    {
        s ??= On();
        AutoChannelChange? last = null;
        for (var i = 0; i <= 4; i++)
        {
            var r = a.Update(p, now, text, s);
            if (r != null) last = r;
            now += T / 3;
        }
        return last;
    }

    private static AutoChannel Started(Placement p, ref long now)
    {
        var a = new AutoChannel();
        Assert.Null(Hold(a, p, ref now));
        Assert.Equal(p, a.Current);
        return a;
    }

    // ------------------------------------------------------------------ the table brief 21 asks for

    public static IEnumerable<object?[]> Table => new[]
    {
        // before, after, text in box, hand choice in between, expected channel (null = nothing changes)
        new object?[] { Placement.Outside, Placement.Party, false, false, SendChannel.Party },
        new object?[] { Placement.Outside, Placement.Alliance, false, false, SendChannel.Alliance },
        new object?[] { Placement.Party, Placement.Outside, false, false, SendChannel.FreeCompany },
        new object?[] { Placement.Alliance, Placement.Outside, false, false, SendChannel.FreeCompany },
        new object?[] { Placement.Party, Placement.Alliance, false, false, SendChannel.Alliance },
        new object?[] { Placement.Alliance, Placement.Party, false, false, SendChannel.Party },
        new object?[] { Placement.Outside, Placement.Hold, false, false, null },          // solo duty, PvP, Gold Saucer
        new object?[] { Placement.Outside, Placement.Party, true, false, null },          // waits while the box holds text
        new object?[] { Placement.Outside, Placement.Party, false, true, SendChannel.Party }, // hand pick before: the change still comes
        new object?[] { Placement.Outside, Placement.Outside, false, false, null },       // no change, nothing
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Table_before_after_text_hand_expected(Placement before, Placement after, bool text, bool hand, SendChannel? expected)
    {
        long now = 0;
        var a = Started(before, ref now);
        if (hand) a.HandChoice();
        var r = Hold(a, after, ref now, text);
        Assert.Equal(expected, r?.Target);
    }

    // ------------------------------------------------------------------ rule 1: only when the situation changes

    [Fact]
    public void Rule1_same_situation_never_changes_again_no_timer()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        Assert.NotNull(Hold(a, Placement.Party, ref now));
        for (var i = 0; i < 10_000; i++, now += 100)
            Assert.Null(a.Update(Placement.Party, now, false, On()));
    }

    [Fact]
    public void Rule1_first_situation_after_load_is_a_starting_point_not_a_change()
    {
        long now = 0;
        var a = new AutoChannel();
        Assert.Null(Hold(a, Placement.Party, ref now)); // a plugin reload inside a dungeon changes nothing
        Assert.Equal(Placement.Party, a.Current);
    }

    [Fact]
    public void Rule1_a_short_blip_does_not_count()
    {
        long now = 0;
        var a = Started(Placement.Party, ref now);
        Assert.Null(a.Update(Placement.Hold, now, false, On())); // party list empty for a moment
        now += T - 1;
        Assert.Null(a.Update(Placement.Party, now, false, On()));
        Assert.Null(Hold(a, Placement.Party, ref now));
        Assert.Equal(Placement.Party, a.Current);
    }

    [Fact]
    public void Rule1_loading_screens_are_not_a_situation()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        for (var i = 0; i < 100; i++, now += 100) Assert.Null(a.Update(Placement.Unknown, now, false, On()));
        Assert.Equal(Placement.Outside, a.Current);
    }

    [Fact]
    public void Rule1_waits_while_the_box_holds_text_then_applies_when_empty()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        Assert.Null(Hold(a, Placement.Party, ref now, text: true));
        Assert.True(a.HasPending);
        var r = a.Update(Placement.Party, now, false, On());
        Assert.Equal(SendChannel.Party, r?.Target);
        Assert.Null(a.Update(Placement.Party, now + 1, false, On()));
    }

    // ------------------------------------------------------------------ rule 2: a hand choice stays

    [Fact]
    public void Rule2_hand_pick_while_a_change_waits_keeps_that_tab_only()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        Hold(a, Placement.Party, ref now, text: true);
        a.HandChoice("picked");
        Assert.True(a.HasPending); // the change still comes for the other tabs
        var r = Hold(a, Placement.Party, ref now);
        Assert.Equal(SendChannel.Party, r?.Target);
        Assert.Equal(new[] { "picked" }, r!.Keep);
    }

    [Fact]
    public void Rule2_hand_pick_after_a_change_stays_until_the_next_change()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        var tab = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.General), LastSendChannel = SendChannel.FreeCompany };
        var before = new Dictionary<string, SendChannel>();
        AutoChannel.ApplyToTabs(new[] { tab }, Hold(a, Placement.Party, ref now)!, before);
        Assert.Equal(SendChannel.Party, tab.LastSendChannel);
        tab.LastSendChannel = SendChannel.Ls1; a.HandChoice(); // the player picks LS1
        Assert.Null(Hold(a, Placement.Party, ref now));
        Assert.Equal(SendChannel.Ls1, tab.LastSendChannel);
        AutoChannel.ApplyToTabs(new[] { tab }, Hold(a, Placement.Outside, ref now)!, before);
        Assert.Equal(SendChannel.FreeCompany, tab.LastSendChannel);
    }

    // ------------------------------------------------------------------ rule 3: it only sets the default, never sends

    [Fact]
    public void Rule3_the_auto_channel_code_never_sends()
    {
        var root = Root();
        var core = File.ReadAllText(Path.Combine(root, "Core", "AutoChannel.cs"));
        var watch = File.ReadAllText(Path.Combine(root, "Game", "GroupWatch.cs"));
        var input = File.ReadAllText(Path.Combine(root, "UI", "InputBar.cs"));
        var step = Body(input, "private void StepAutoChannel()");
        foreach (var src in new[] { core, watch, step })
        {
            Assert.DoesNotContain("Send(", src);
            Assert.DoesNotContain("ProcessChatBox", src);
            Assert.DoesNotContain("OutgoingBuilder", src);
        }
    }

    // ------------------------------------------------------------------ rule 4: a setting, a channel per situation, one line

    [Fact]
    public void Rule4_setting_off_changes_nothing_and_on_again_acts_only_on_a_new_change()
    {
        long now = 0;
        var off = new ChatSettings { AutoChannel = false };
        var a = Started(Placement.Outside, ref now);
        Assert.Null(Hold(a, Placement.Party, ref now, s: off));
        Assert.Null(Hold(a, Placement.Party, ref now)); // switched back on: the old change is not replayed
        Assert.NotNull(Hold(a, Placement.Outside, ref now));
    }

    [Fact]
    public void Rule4_switching_off_drops_a_change_that_was_waiting_for_the_box()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        Assert.Null(Hold(a, Placement.Party, ref now, text: true)); // waiting while the player types
        Assert.True(a.HasPending);
        var off = new ChatSettings { AutoChannel = false };
        Assert.Null(a.Update(Placement.Party, now, false, off)); // switched off, box now empty: nothing
        Assert.Null(a.Update(Placement.Party, now + 1, false, On())); // and switching on again does not replay it
    }

    [Fact]
    public void Rule4_each_situation_uses_its_own_chosen_channel()
    {
        var s = new ChatSettings { AutoChannelOutside = SendChannel.Ls2, AutoChannelParty = SendChannel.Say, AutoChannelAlliance = SendChannel.Party };
        Assert.Equal(SendChannel.Ls2, AutoChannel.TargetFor(Placement.Outside, s));
        Assert.Equal(SendChannel.Ls2, AutoChannel.TargetFor(Placement.OutsideNoFc, s)); // not FC: works without a Free Company
        Assert.Equal(SendChannel.Say, AutoChannel.TargetFor(Placement.Party, s));
        Assert.Equal(SendChannel.Party, AutoChannel.TargetFor(Placement.Alliance, s));
        var d = new ChatSettings();
        Assert.True(d.AutoChannel);
        Assert.Equal(SendChannel.FreeCompany, d.AutoChannelOutside);
        Assert.Equal(SendChannel.Party, d.AutoChannelParty);
        Assert.Equal(SendChannel.Alliance, d.AutoChannelAlliance);
    }

    [Fact]
    public void Rule4_the_quiet_line_names_the_channel_and_why()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        var r = Hold(a, Placement.Alliance, ref now)!;
        var line = AutoChannel.StatusLine(r.Target!.Value, r.Reason);
        Assert.Contains("Alliance", line);
        Assert.Contains("alliance", r.Reason);
        Assert.Contains("Settings", line);
    }

    [Fact]
    public void Rule4_tell_emote_echo_are_not_offered_and_a_saved_one_is_ignored()
    {
        Assert.False(AutoChannel.Choosable(SendChannel.Tell));
        Assert.False(AutoChannel.Choosable(SendChannel.Emote));
        Assert.False(AutoChannel.Choosable(SendChannel.Echo));
        Assert.True(AutoChannel.Choosable(SendChannel.Cwls3));
        Assert.Null(AutoChannel.TargetFor(Placement.Party, new ChatSettings { AutoChannelParty = SendChannel.Tell }));
    }

    [Fact]
    public void Rule4_settings_survive_a_save_and_load()
    {
        var s = new ChatSettings { AutoChannel = false, AutoChannelOutside = SendChannel.Ls1, AutoChannelParty = SendChannel.Say, AutoChannelAlliance = SendChannel.Party };
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(s);
        var back = Newtonsoft.Json.JsonConvert.DeserializeObject<ChatSettings>(json)!;
        Assert.False(back.AutoChannel);
        Assert.Equal(SendChannel.Ls1, back.AutoChannelOutside);
        Assert.Equal(SendChannel.Say, back.AutoChannelParty);
        Assert.Equal(SendChannel.Party, back.AutoChannelAlliance);
        var old = Newtonsoft.Json.JsonConvert.DeserializeObject<ChatSettings>("{}")!; // a 0.2.0.0 config: the owner's defaults
        Assert.True(old.AutoChannel);
    }

    // ------------------------------------------------------------------ rule 5: never a channel that does not exist

    public static IEnumerable<object[]> Places => new[]
    {
        //                 duty                 party  alliance FC     expected
        new object[] { DutyKind.None,      false, false, true,  Placement.Outside },
        new object[] { DutyKind.None,      true,  false, false, Placement.OutsideNoFc },
        new object[] { DutyKind.OneParty,  true,  false, true,  Placement.Party },
        new object[] { DutyKind.OneParty,  false, false, true,  Placement.Hold },     // Trust / Duty Support / Explorer / solo
        new object[] { DutyKind.Alliance,  true,  true,  true,  Placement.Alliance },
        new object[] { DutyKind.Alliance,  true,  false, true,  Placement.Alliance }, // the sheet says alliance raid: a flag reading false does not win
        new object[] { DutyKind.Alliance,  false, false, true,  Placement.Hold },
        new object[] { DutyKind.Alliance,  false, true,  true,  Placement.Alliance },
        new object[] { DutyKind.Field,     true,  false, true,  Placement.Party },
        new object[] { DutyKind.Field,     false, false, true,  Placement.Hold },
        new object[] { DutyKind.Solo,      true,  false, true,  Placement.Hold },
        new object[] { DutyKind.PvP,       true,  true,  true,  Placement.Hold },
        new object[] { DutyKind.Other,     true,  true,  true,  Placement.Hold },     // Ocean Fishing, Gold Saucer
    };

    [Theory]
    [MemberData(nameof(Places))]
    public void Rule5_placement_from_facts(DutyKind duty, bool party, bool alliance, bool fc, Placement expected) =>
        Assert.Equal(expected, AutoChannel.Place(new GroupFacts(true, duty, party, alliance, fc)));

    [Fact]
    public void Rule5_not_ready_is_unknown()
    {
        Assert.Equal(Placement.Unknown, AutoChannel.Place(default));
        Assert.Equal(Placement.Unknown, AutoChannel.Place(new GroupFacts(false, DutyKind.OneParty, true, false, true)));
    }

    [Fact]
    public void Rule5_alliance_channel_only_in_an_alliance()
    {
        var s = new ChatSettings { AutoChannelParty = SendChannel.Alliance, AutoChannelOutside = SendChannel.Alliance };
        Assert.Null(AutoChannel.TargetFor(Placement.Party, s));
        Assert.Null(AutoChannel.TargetFor(Placement.Outside, s));
        Assert.Null(AutoChannel.TargetFor(Placement.Hold, s));
    }

    [Fact]
    public void Rule5_no_free_company_puts_back_the_channel_from_before_the_duty()
    {
        long now = 0;
        var a = Started(Placement.OutsideNoFc, ref now);
        var tab = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.General), LastSendChannel = SendChannel.NoviceNetwork };
        var before = new Dictionary<string, SendChannel>();
        AutoChannel.ApplyToTabs(new[] { tab }, Hold(a, Placement.Party, ref now)!, before);
        Assert.Equal(SendChannel.Party, tab.LastSendChannel);
        AutoChannel.ApplyToTabs(new[] { tab }, Hold(a, Placement.Alliance, ref now)!, before);
        var back = Hold(a, Placement.OutsideNoFc, ref now)!;
        Assert.Null(back.Target);
        AutoChannel.ApplyToTabs(new[] { tab }, back, before);
        Assert.Equal(SendChannel.NoviceNetwork, tab.LastSendChannel); // never FC without a Free Company
        Assert.Empty(before);
    }

    [Fact]
    public void Rule5_no_free_company_and_nothing_remembered_leaves_the_channel()
    {
        long now = 0;
        var a = Started(Placement.Party, ref now); // loaded inside the duty: nothing was remembered
        var tab = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.General), LastSendChannel = SendChannel.Party };
        var r = Hold(a, Placement.OutsideNoFc, ref now)!;
        Assert.Empty(AutoChannel.ApplyToTabs(new[] { tab }, r, new Dictionary<string, SendChannel>()));
        Assert.Equal(SendChannel.Party, tab.LastSendChannel);
    }

    // ------------------------------------------------------------------ which tabs follow

    [Fact]
    public void Tabs_follow_only_when_they_show_the_channel_and_tell_tabs_never()
    {
        var general = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.General), LastSendChannel = SendChannel.FreeCompany };
        var ls = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.Linkshells), LastSendChannel = SendChannel.Ls1 };
        var fc = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.FreeCompany), LastSendChannel = SendChannel.FreeCompany };
        var party = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.Raid), LastSendChannel = SendChannel.Party };
        var tell = new TabDefinition { Channels = new HashSet<ChatChannel>(Channels.All), TellPartner = "A B", LastSendChannel = SendChannel.Tell };
        var tabs = new[] { general, ls, fc, party, tell };
        var before = new Dictionary<string, SendChannel>();
        var changed = AutoChannel.ApplyToTabs(tabs, new AutoChannelChange(Placement.Outside, Placement.Alliance, SendChannel.Alliance, "x"), before);
        Assert.Equal(new[] { general, party }, changed);
        Assert.Equal(SendChannel.Ls1, ls.LastSendChannel);
        Assert.Equal(SendChannel.FreeCompany, fc.LastSendChannel);
        Assert.Equal(SendChannel.Tell, tell.LastSendChannel);
        changed = AutoChannel.ApplyToTabs(tabs, new AutoChannelChange(Placement.Alliance, Placement.Outside, SendChannel.FreeCompany, "x"), before);
        Assert.Equal(new[] { general, party }, changed); // the Raid tab does not show FC lines: its channel from before the duty
        Assert.Equal(SendChannel.Party, party.LastSendChannel);
    }

    [Fact]
    public void A_tab_showing_only_cross_world_party_still_counts_as_showing_party()
    {
        var t = new TabDefinition { Channels = new HashSet<ChatChannel> { ChatChannel.CrossParty } };
        Assert.True(AutoChannel.Shows(t, SendChannel.Party));
        Assert.False(AutoChannel.Shows(t, SendChannel.Alliance));
    }

    [Fact]
    public void Logout_resets_so_the_next_login_is_a_starting_point()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        a.Reset();
        Assert.Null(Hold(a, Placement.Party, ref now));
    }

    // ------------------------------------------------------------------ rule 6: game state is read on the game thread only

    [Fact]
    public void Rule6_group_facts_are_read_in_the_framework_update_only()
    {
        var root = Root();
        var host = File.ReadAllText(Path.Combine(root, "Game", "ChatHost.cs"));
        var update = Body(host, "private void OnUpdate(IFramework fw)");
        Assert.Contains("groupWatch.Read(", update);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(host, @"groupWatch\.Read\("));
        var all = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !new[] { "tests", "obj", "bin", "scratch" }.Any(d => f.Contains(Path.DirectorySeparatorChar + d + Path.DirectorySeparatorChar)))
            .Where(f => File.ReadAllText(f).Contains("groupWatch.Read(") || File.ReadAllText(f).Contains("Svc.Party"))
            .Select(Path.GetFileName).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "ChatHost.cs", "GroupWatch.cs" }, all);
    }

    // ------------------------------------------------------------------ the duty table (sheet values, two sources)

    // cfc id, name, ContentType, ContentMemberType MembersPerParty, PartyCount, expected
    public static IEnumerable<object[]> Duties => new[]
    {
        // one party: 4-player dungeons and trials
        D(4, "Sastasha", 2, 4, 1, DutyKind.OneParty),
        D(1, "the Thousand Maws of Toto-Rak", 2, 4, 1, DutyKind.OneParty),
        D(6, "Haukke Manor", 2, 4, 1, DutyKind.OneParty),
        D(9, "the Sunken Temple of Qarn", 2, 4, 1, DutyKind.OneParty),
        D(10, "the Wanderer's Palace", 2, 4, 1, DutyKind.OneParty),
        D(14, "Amdapor Keep", 2, 4, 1, DutyKind.OneParty),
        D(56, "the Bowl of Embers", 4, 4, 1, DutyKind.OneParty),
        // one party: 8-player trials and raids (no alliance chat)
        D(57, "the Navel", 4, 4, 1, DutyKind.OneParty),
        D(72, "the Whorleater (Hard)", 4, 8, 1, DutyKind.OneParty),
        D(93, "the Binding Coil of Bahamut - Turn 1", 5, 8, 1, DutyKind.OneParty),
        D(280, "the Unending Coil of Bahamut (Ultimate)", 28, 8, 1, DutyKind.OneParty),
        // alliance
        D(92, "the Labyrinth of the Ancients", 5, 8, 3, DutyKind.Alliance),
        D(102, "Syrcus Tower", 5, 8, 3, DutyKind.Alliance),
        D(111, "the World of Darkness", 5, 8, 3, DutyKind.Alliance),
        D(120, "the Void Ark", 5, 8, 3, DutyKind.Alliance),
        D(168, "the Weeping City of Mhach", 5, 8, 3, DutyKind.Alliance),
        D(220, "Dun Scaith", 5, 8, 3, DutyKind.Alliance),
        D(281, "the Royal City of Rabanastre", 5, 8, 3, DutyKind.Alliance),
        D(550, "the Ridorana Lighthouse", 5, 8, 3, DutyKind.Alliance),
        D(636, "the Orbonne Monastery", 5, 8, 3, DutyKind.Alliance),
        D(700, "the Copied Factory", 5, 8, 3, DutyKind.Alliance),
        D(736, "the Puppets' Bunker", 5, 8, 3, DutyKind.Alliance),
        D(760, "Delubrum Reginae", 29, 8, 3, DutyKind.Alliance),
        D(761, "Delubrum Reginae (Savage)", 29, 8, 6, DutyKind.Alliance),
        // field operations
        D(283, "the Forbidden Land, Eureka Anemos", 26, 8, 144, DutyKind.Field),
        D(735, "the Bozjan Southern Front", 29, 8, 72, DutyKind.Field),
        // PvP, solo, other
        D(127, "the Borderland Ruins (Secure)", 6, 8, 9, DutyKind.PvP),
        D(835, "the Palaistra", 6, 5, 2, DutyKind.PvP),
        D(151, "Avoid Area of Effect Attacks", 20, 1, 1, DutyKind.Solo),
        D(481, "Chocobo Race: Tutorial", 19, 1, 1, DutyKind.Other),
        D(0, "(no duty: a city)", 0, 0, 0, DutyKind.None),
    };

    private static object[] D(uint cfc, string name, uint ct, int members, int parties, DutyKind k) => new object[] { cfc, name, ct, members, parties, k };

    [Theory]
    [MemberData(nameof(Duties))]
    public void Duty_kind_from_the_sheets(uint cfc, string name, uint contentType, int members, int parties, DutyKind expected)
    {
        Assert.False(string.IsNullOrEmpty(name));
        Assert.Equal(expected, AutoChannel.Classify(cfc, contentType, members, parties));
    }

    [Fact]
    public void Ocean_fishing_three_parties_is_not_an_alliance()
    {
        // ContentMemberType 25: 3 parties of 8, but Disciples of the Land (ContentType 16)
        Assert.Equal(DutyKind.Other, AutoChannel.Classify(1, AutoChannel.ContentTypeDisciplesOfTheLand, 8, 3));
    }

    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    private static string Body(string src, string signature)
    {
        var i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + signature);
        var open = src.IndexOf('{', i);
        var depth = 0;
        for (var j = open; j < src.Length; j++)
        {
            if (src[j] == '{') depth++;
            else if (src[j] == '}' && --depth == 0) return src.Substring(open, j - open + 1);
        }
        return src.Substring(open);
    }
}
