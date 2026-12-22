// Refuter re-check of 25781f2 (tools/publish/build1-refuter-primechat-raid-tabs.md, "Re-check"): Alliance is allowed
// exactly when the game's alliance flag says an alliance exists (the place table only chooses the default); the tabs are
// checked on every new place or alliance state and when the switch comes back on; the draw path allocates nothing.
using System;
using System.Collections.Generic;
using System.Linq;
using PrimeChat.Core;
using Xunit;

// Run the allocation measurement outside parallel test collections.
[CollectionDefinition("Idle draw", DisableParallelization = true)]
public sealed class IdleDrawCollection { }

[Collection("Idle draw")]
public class RaidTabsRound3Tests
{
    private static readonly GroupFacts OutsideFc = new(true, DutyKind.None, false, false, true);
    private static readonly GroupFacts OutsidePremadeAlliance = new(true, DutyKind.None, true, true, true);
    private static readonly GroupFacts PvPAlliance = new(true, DutyKind.PvP, true, true, true);
    private static readonly GroupFacts Dungeon = new(true, DutyKind.OneParty, true, false, true);
    private static readonly GroupFacts AllianceRaid = new(true, DutyKind.Alliance, true, true, true);
    private static readonly GroupFacts RaidPartyOnly = new(true, DutyKind.Alliance, true, false, true);
    private static readonly GroupFacts RaidAlone = new(true, DutyKind.Alliance, false, false, true);
    private static readonly GroupFacts Loading = default;

    private static AutoChannelStep Be(AutoChannelDriver d, GroupFacts f, ref long now, ChatSettings s, IList<TabDefinition> tabs,
        bool busy = false, int frames = 10)
    {
        for (var i = 0; i < frames; i++, now += 300) d.Observe(true, 7, f, now, s);
        return d.Deliver(busy, s, tabs, tabs[0]);
    }

    private static TabDefinition Raid(SendChannel c = SendChannel.Party)
    {
        var t = TabPresets.Create(TabPresets.Raid);
        t.LastSendChannel = c;
        return t;
    }

    // ------------------------------------------------------------------ R2: the game's alliance flag decides

    [Fact]
    public void R2_login_outside_in_a_premade_alliance_keeps_Alliance()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(SendChannel.Alliance); var tabs = new List<TabDefinition> { raid };
        Be(new AutoChannelDriver(), OutsidePremadeAlliance, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
    }

    [Fact]
    public void R2_login_in_PvP_with_an_alliance_keeps_Alliance()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(SendChannel.Alliance); var tabs = new List<TabDefinition> { raid };
        Be(new AutoChannelDriver(), PvPAlliance, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
    }

    [Fact]
    public void R2_a_premade_alliance_picked_by_hand_comes_back_after_the_raid_and_goes_when_the_alliance_does()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsidePremadeAlliance, ref now, s, tabs);
        raid.LastSendChannel = SendChannel.Alliance; d.HandChoice(raid.Id);   // the player's choice, an alliance exists
        Be(d, AllianceRaid, ref now, s, tabs);
        Be(d, OutsidePremadeAlliance, ref now, s, tabs);                       // out, the alliance still together
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        Be(d, OutsideFc, ref now, s, tabs);                                    // the alliance breaks up
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
    }

    [Fact]
    public void R2_without_an_alliance_flag_Alliance_still_goes_at_the_starting_point()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(SendChannel.Alliance); var tabs = new List<TabDefinition> { raid };
        Be(new AutoChannelDriver(), OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
    }

    [Fact]
    public void R2_a_short_flicker_of_the_alliance_flag_changes_nothing()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsidePremadeAlliance, ref now, s, tabs);
        raid.LastSendChannel = SendChannel.Alliance; d.HandChoice(raid.Id);
        Be(d, OutsideFc, ref now, s, tabs, frames: 2);                         // 0.6 s without the flag
        Be(d, OutsidePremadeAlliance, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
    }

    // ------------------------------------------------------------------ R1: inside the duty, and the switch

    [Fact]
    public void R1_alone_in_the_raid_keeps_Alliance_by_the_sheet_and_outside_it_goes()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var alliance = TabPresets.Create(TabPresets.Alliance);
        var tabs = new List<TabDefinition> { raid, alliance };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        Be(d, AllianceRaid, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        Be(d, RaidAlone, ref now, s, tabs);                                    // everyone left after the last boss
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);              // an alliance raid by the sheet: allowed
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
        Assert.Equal(SendChannel.Alliance, alliance.LastSendChannel);          // the Alliance tab keeps its one channel
    }

    [Fact]
    public void R1_party_duty_set_to_a_channel_the_tab_lacks_gives_the_nearest_it_has()
    {
        long now = 0; var s = new ChatSettings { AutoChannelParty = SendChannel.Say };
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsidePremadeAlliance, ref now, s, tabs);
        raid.LastSendChannel = SendChannel.Alliance; d.HandChoice(raid.Id);    // a working choice in a pre-made alliance
        Be(d, Dungeon, ref now, s, tabs);                                      // a dungeon: party duty is Say, no alliance
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);                 // Raid shows no Say: Party
    }

    [Fact]
    public void R1_switched_off_in_the_raid_then_on_outside_checks_the_tabs()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        Be(d, AllianceRaid, ref now, s, tabs);
        s.AutoChannel = false;
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);              // off: nothing moves
        s.AutoChannel = true;
        var r = d.Deliver(false, s, tabs, raid);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);                 // on again: checked at once
        Assert.Contains("no alliance", r.Line);
    }

    [Fact]
    public void R1_the_check_waits_for_a_free_box()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsidePremadeAlliance, ref now, s, tabs);
        raid.LastSendChannel = SendChannel.Alliance; d.HandChoice(raid.Id);
        Be(d, OutsideFc, ref now, s, tabs, busy: true);                        // the alliance breaks up while typing
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        d.Deliver(false, s, tabs, raid);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
    }

    [Fact]
    public void R1_a_new_place_with_no_change_of_its_own_still_checks_the_tabs()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        Be(d, Dungeon, ref now, s, tabs);
        raid.LastSendChannel = SendChannel.Alliance; d.HandChoice(raid.Id);   // picked by hand, no alliance here
        Be(d, new GroupFacts(true, DutyKind.OneParty, false, false, true), ref now, s, tabs); // the party left: leave alone
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);                 // but not on a channel that cannot work
    }

    [Fact]
    public void R1_switched_off_and_on_in_the_same_place_checks_the_tabs()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        s.AutoChannel = false;
        Be(d, OutsideFc, ref now, s, tabs);
        raid.LastSendChannel = SendChannel.Alliance;                           // while off, anything goes
        Be(d, OutsideFc, ref now, s, tabs);
        s.AutoChannel = true;
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
    }

    // ------------------------------------------------------------------ the flag has no second source: robust to a wrong one

    private static readonly GroupFacts RaidFlagStuckFalse = new(true, DutyKind.Alliance, true, false, true);
    private static readonly GroupFacts OutsideFlagStuckTrue = new(true, DutyKind.None, false, true, true);
    private static readonly GroupFacts DungeonFlagStuckTrue = new(true, DutyKind.OneParty, true, true, true);

    [Fact]
    public void W1_flag_stuck_false_inside_an_alliance_raid_still_sends_Alliance()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var alliance = TabPresets.Create(TabPresets.Alliance);
        var tabs = new List<TabDefinition> { raid, alliance };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        Be(d, RaidFlagStuckFalse, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        Assert.Equal(SendChannel.Alliance, alliance.LastSendChannel);
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
    }

    [Fact]
    public void W1_login_inside_an_alliance_raid_with_the_flag_false_keeps_Alliance()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(SendChannel.Alliance); var tabs = new List<TabDefinition> { raid };
        Be(new AutoChannelDriver(), RaidFlagStuckFalse, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        Be(new AutoChannelDriver(), RaidAlone, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
    }

    [Fact]
    public void W1_flag_stuck_true_outside_never_makes_Prime_Chat_choose_Alliance()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var general = TabPresets.Create(TabPresets.General);
        var tabs = new List<TabDefinition> { general, raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFlagStuckTrue, ref now, s, tabs);
        Be(d, DungeonFlagStuckTrue, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);                 // a one-party duty: Party by place
        Be(d, OutsideFlagStuckTrue, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
        Assert.Equal(SendChannel.FreeCompany, general.LastSendChannel);
        // only a channel the player chose stays: an Alliance picked by hand is kept (the game's own rejection at worst)
        raid.LastSendChannel = SendChannel.Alliance; d.HandChoice(raid.Id);
        Be(d, OutsideFlagStuckTrue, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        foreach (var p in new[] { Placement.Outside, Placement.OutsideNoFc, Placement.Party, Placement.Hold })
            Assert.NotEqual(SendChannel.Alliance, AutoChannel.TargetFor(p, new ChatSettings { AutoChannelOutside = SendChannel.Alliance, AutoChannelParty = SendChannel.Alliance }));
    }

    // ------------------------------------------------------------------ R3: no allocation on the draw path

    [Fact]
    public void R3_an_idle_draw_allocates_nothing()
    {
        long now = 0; var s = new ChatSettings();
        var tabs = new List<TabDefinition> { TabPresets.Create(TabPresets.General), Raid(), TabPresets.Create(TabPresets.Alliance) };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        void DrawIdleFrames()
        {
            for (var i = 0; i < 10_000; i++, now += 16)
            {
                d.Observe(true, 7, OutsideFc, now, s);
                d.Deliver(i % 2 == 0, s, tabs, tabs[0]);
            }
        }

        DrawIdleFrames(); // Warm the same alternating busy/free path measured below.
        var before = GC.GetAllocatedBytesForCurrentThread();
        DrawIdleFrames();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    // ------------------------------------------------------------------ fuzz with the alliance flag

    [Fact]
    public void Fuzz_4000_runs_Alliance_only_where_the_game_says_an_alliance_exists()
    {
        var places = new[] { OutsideFc, OutsidePremadeAlliance, PvPAlliance, Dungeon, AllianceRaid, RaidPartyOnly, RaidAlone, Loading };
        var picks = new[] { SendChannel.Say, SendChannel.Party, SendChannel.FreeCompany, SendChannel.Ls1 };
        var failures = new List<string>();
        for (var run = 0; run < 4000 && failures.Count < 5; run++)
        {
            var rng = new Random(10_000 + run);
            var s = new ChatSettings();
            if (rng.Next(4) == 0) s.AutoChannelOutside = SendChannel.Say;
            if (rng.Next(4) == 0) s.AutoChannelParty = SendChannel.Say;
            var oldParty = TabPresets.Create(TabPresets.Party); oldParty.Channels.Add(ChatChannel.Alliance);
            var tabs = new List<TabDefinition>
            {
                TabPresets.Create(TabPresets.General), TabPresets.Create(TabPresets.Party), TabPresets.Create(TabPresets.Alliance),
                TabPresets.Create(TabPresets.Raid), oldParty,
            };
            foreach (var t in tabs) if (rng.Next(3) == 0 && AutoChannel.Shows(t, SendChannel.Alliance)) t.LastSendChannel = SendChannel.Alliance;
            var d = new AutoChannelDriver();
            long now = 0;
            var loggedIn = true;
            var place = places[rng.Next(places.Length)];
            var log = new List<string>();
            for (var step = 0; step < 60; step++)
            {
                switch (rng.Next(14))
                {
                    case 0: d = new AutoChannelDriver(); log.Add("load"); break;
                    case 1: loggedIn = false; log.Add("logout"); break;
                    case 2: loggedIn = true; log.Add("login"); break;
                    case 3: s.AutoChannel = !s.AutoChannel; log.Add("switch " + s.AutoChannel); break;
                    case 4:
                    {
                        var t = tabs[rng.Next(tabs.Count)];
                        // a hand pick of Alliance only where the game has an alliance (elsewhere it is the player's own
                        // choice until the next change, which this check does not cover)
                        t.LastSendChannel = d.AllianceNow == true && rng.Next(2) == 0 ? SendChannel.Alliance : picks[rng.Next(picks.Length)];
                        d.HandChoice(t.Id);
                        log.Add("pick " + t.Name + " " + t.LastSendChannel);
                        break;
                    }
                    default: place = places[rng.Next(places.Length)]; log.Add(place.Duty + "/" + place.InParty + "/" + place.InAlliance + "/" + place.Ready); break;
                }
                var frames = rng.Next(1, 12);
                for (var f = 0; f < frames; f++, now += rng.Next(50, 600)) d.Observe(loggedIn, loggedIn ? 7UL : 0UL, place, now, s);
                var busy = rng.Next(4) == 0;
                var snapshot = tabs.Select(t => t.LastSendChannel).ToArray();
                d.Deliver(busy, s, tabs, tabs[0]);
                if (busy && !snapshot.SequenceEqual(tabs.Select(t => t.LastSendChannel)))
                    failures.Add($"run {run} step {step}: changed while the box was busy ({string.Join(", ", log)})");
                if (!loggedIn || busy || !s.AutoChannel || d.Decider.HasPending || d.Decider.Current == Placement.Unknown) continue;
                if (d.AllianceNow != false) continue;
                // no alliance (held): no tab that shows party lines may be on Alliance, whatever the place
                foreach (var t in tabs)
                    if (t.LastSendChannel == SendChannel.Alliance && AutoChannel.Shows(t, SendChannel.Party))
                        failures.Add($"run {run} step {step}: {t.Name} on Alliance in {d.Decider.Current} with no alliance ({string.Join(", ", log)})");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
