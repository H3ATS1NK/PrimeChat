// Refuter round on 09c39ed (tools/publish/build1-refuter-primechat-raid-tabs.md), finding 1 and 2: the Raid tab could
// stay on Alliance outside a duty after a plugin load or a reconnect inside an alliance raid, or after a hand pick in
// another tab while the leave change waited; and a stale "channel from before" could survive. The rule is now
// state-based: a starting point checks every tab against where the player is, a change with no channel from before
// falls back to the tab's own (never Alliance outside an alliance), and a hand pick keeps only its own tab.
using System;
using System.Collections.Generic;
using System.Linq;
using PrimeChat.Core;
using Xunit;

public class RaidTabsRound2Tests
{
    private static readonly GroupFacts OutsideFc = new(true, DutyKind.None, false, false, true);
    private static readonly GroupFacts OutsideNoFc = new(true, DutyKind.None, false, false, false);
    private static readonly GroupFacts Dungeon = new(true, DutyKind.OneParty, true, false, true);
    private static readonly GroupFacts AllianceRaid = new(true, DutyKind.Alliance, true, true, true);
    private static readonly GroupFacts Solo = new(true, DutyKind.Solo, false, false, true);
    private static readonly GroupFacts Loading = default;

    private static void Tick(AutoChannelDriver d, bool loggedIn, GroupFacts f, ref long now, ChatSettings s, int frames = 10)
    {
        for (var i = 0; i < frames; i++, now += 300) d.Observe(loggedIn, loggedIn ? 7UL : 0UL, f, now, s);
    }

    private static AutoChannelStep Be(AutoChannelDriver d, GroupFacts f, ref long now, ChatSettings s, IList<TabDefinition> tabs,
        TabDefinition? current = null, bool busy = false)
    {
        Tick(d, true, f, ref now, s);
        return d.Deliver(busy, s, tabs, current);
    }

    private static TabDefinition Raid() => TabPresets.Create(TabPresets.Raid);

    // ------------------------------------------------------------------ finding 1: plugin load or reconnect inside

    [Fact]
    public void F1_plugin_loaded_inside_an_alliance_raid_then_leaving_gives_Party()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); raid.LastSendChannel = SendChannel.Alliance; // saved while in the raid
        var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();                                  // the plugin (re)loads here
        Be(d, AllianceRaid, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);         // in the alliance it is right
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);            // no channel from before: its own, never Alliance
        Assert.Empty(d.Before);
    }

    [Fact]
    public void F1_reconnect_inside_the_raid_then_leaving_gives_Party()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        Be(d, AllianceRaid, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        Tick(d, false, Loading, ref now, s);                              // disconnected: logged out
        Be(d, AllianceRaid, ref now, s, tabs);                            // back in the raid: a starting point
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
    }

    [Fact]
    public void F1_reconnect_and_log_in_outside_puts_Party_back_and_it_does_not_stick()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        Be(d, AllianceRaid, ref now, s, tabs);
        Tick(d, false, Loading, ref now, s);                              // disconnected in the raid
        var r = Be(d, OutsideFc, ref now, s, tabs, raid);                 // logs in outside
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
        Assert.Equal(SendChannel.Party, r.CurrentChannel);
        Assert.Contains("no alliance", r.Line);
        Be(d, Dungeon, ref now, s, tabs);                                 // a later duty
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);            // never Alliance again
    }

    [Fact]
    public void F1_the_starting_check_waits_for_a_free_box_and_respects_the_switch()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); raid.LastSendChannel = SendChannel.Alliance;
        var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs, busy: true);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);         // the box is busy: waits
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);

        var off = new ChatSettings { AutoChannel = false };
        raid.LastSendChannel = SendChannel.Alliance;
        var d2 = new AutoChannelDriver();
        Be(d2, OutsideFc, ref now, off, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);         // switched off: nothing moves
    }

    [Fact]
    public void F1_the_starting_check_changes_only_what_cannot_be_right_here()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); raid.LastSendChannel = SendChannel.Alliance;
        var alliance = TabPresets.Create(TabPresets.Alliance);
        var party = TabPresets.Create(TabPresets.Party); party.LastSendChannel = SendChannel.Say;
        var tell = TabPresets.TellTab("Ann Lee");
        var tabs = new List<TabDefinition> { raid, alliance, party, tell };
        var d = new AutoChannelDriver();
        Be(d, Dungeon, ref now, s, tabs);                                 // loaded inside a dungeon
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
        Assert.Equal(SendChannel.Alliance, alliance.LastSendChannel);     // the Alliance tab is alliance by design
        Assert.Equal(SendChannel.Say, party.LastSendChannel);             // a starting point is not a change
        Assert.Equal(SendChannel.Tell, tell.LastSendChannel);
        var d2 = new AutoChannelDriver();
        raid.LastSendChannel = SendChannel.Alliance;
        Be(d2, AllianceRaid, ref now, s, tabs);                           // loaded in an alliance: Alliance is right
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
    }

    // ------------------------------------------------------------------ finding 1: a hand pick in another tab

    [Fact]
    public void F1_a_hand_pick_in_another_tab_while_the_leave_change_waits_does_not_cancel_it()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var general = TabPresets.Create(TabPresets.General);
        var tabs = new List<TabDefinition> { general, raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        Be(d, AllianceRaid, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        Be(d, OutsideFc, ref now, s, tabs, busy: true);                   // leaving while typing: the change waits
        general.LastSendChannel = SendChannel.Ls2; d.HandChoice(general.Id); // a pick in General
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);            // the Raid tab still gets its channel back
        Assert.Equal(SendChannel.Ls2, general.LastSendChannel);           // the picked tab keeps the pick
        Assert.Empty(d.Before);
    }

    [Fact]
    public void F1_a_hand_pick_in_the_first_moments_after_leaving_is_kept()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        Be(d, AllianceRaid, ref now, s, tabs);
        d.Observe(true, 7, OutsideFc, now, s);                            // just left: the new place is not held yet
        raid.LastSendChannel = SendChannel.Say; d.HandChoice(raid.Id);
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Say, raid.LastSendChannel);
    }

    [Fact]
    public void F1_a_hand_pick_long_before_a_change_does_not_shield_the_tab_from_it()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        raid.LastSendChannel = SendChannel.Say; d.HandChoice(raid.Id);    // nothing forming: a normal pick
        Be(d, AllianceRaid, ref now, s, tabs);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Say, raid.LastSendChannel);              // its channel from before the raid
    }

    [Fact]
    public void F1_a_hand_pick_during_a_blip_that_came_to_nothing_does_not_shield_a_later_change()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        d.Observe(true, 7, Dungeon, now, s);                              // a moment that looks like a duty
        raid.LastSendChannel = SendChannel.Say; d.HandChoice(raid.Id);
        Be(d, OutsideFc, ref now, s, tabs);                               // it came to nothing
        Be(d, AllianceRaid, ref now, s, tabs);                            // a real change later
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
    }

    // ------------------------------------------------------------------ finding 2: no stale "channel from before"

    [Fact]
    public void F2_a_change_dropped_by_the_switch_leaves_no_old_channel_behind()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        Be(d, Dungeon, ref now, s, tabs);
        Assert.NotEmpty(d.Before);
        s.AutoChannel = false;                                            // switched off inside
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Empty(d.Before);                                           // outside, nothing waiting: forgotten
        s.AutoChannel = true;
        raid.LastSendChannel = SendChannel.Say; d.HandChoice(raid.Id);    // the player's channel now
        Be(d, Dungeon, ref now, s, tabs);
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Say, raid.LastSendChannel);              // not the one from before the earlier duty
    }

    [Fact]
    public void F2_Alliance_is_never_remembered_as_the_channel_to_go_back_to()
    {
        long now = 0; var s = new ChatSettings();
        var raid = Raid(); var tabs = new List<TabDefinition> { raid };
        var d = new AutoChannelDriver();
        Be(d, OutsideFc, ref now, s, tabs);
        raid.LastSendChannel = SendChannel.Alliance; d.HandChoice(raid.Id); // picked by hand outside (no alliance here)
        Be(d, Dungeon, ref now, s, tabs);
        Be(d, OutsideFc, ref now, s, tabs);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
    }

    // ------------------------------------------------------------------ fuzz with load and disconnect points

    [Fact]
    public void Fuzz_4000_runs_with_loads_and_disconnects_never_leave_Alliance_outside()
    {
        var places = new[] { OutsideFc, OutsideNoFc, Dungeon, AllianceRaid, Solo, Loading };
        var picks = new[] { SendChannel.Say, SendChannel.Party, SendChannel.FreeCompany, SendChannel.Ls1, SendChannel.Yell };
        var failures = new List<string>();
        for (var run = 0; run < 4000 && failures.Count < 5; run++)
        {
            var rng = new Random(run);
            var s = new ChatSettings();
            if (rng.Next(4) == 0) s.AutoChannelOutside = SendChannel.Say;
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
                switch (rng.Next(12))
                {
                    case 0: d = new AutoChannelDriver(); log.Add("load"); break;                 // plugin load or update
                    case 1: loggedIn = false; log.Add("logout"); break;                           // disconnect
                    case 2: loggedIn = true; log.Add("login"); break;
                    case 3:
                    {
                        var t = tabs[rng.Next(tabs.Count)];
                        t.LastSendChannel = picks[rng.Next(picks.Length)];
                        d.HandChoice(t.Id);
                        log.Add("pick " + t.Name);
                        break;
                    }
                    default: place = places[rng.Next(places.Length)]; log.Add(place.Duty + "/" + place.Ready); break;
                }
                var frames = rng.Next(1, 12);
                for (var f = 0; f < frames; f++, now += rng.Next(50, 600)) d.Observe(loggedIn, loggedIn ? 7UL : 0UL, place, now, s);
                var busy = rng.Next(4) == 0;
                var snapshot = tabs.Select(t => t.LastSendChannel).ToArray();
                d.Deliver(busy, s, tabs, tabs[0]);
                if ((busy || !d.Settled) && !snapshot.SequenceEqual(tabs.Select(t => t.LastSendChannel)))
                    failures.Add($"run {run} step {step}: changed while busy or unsettled ({string.Join(", ", log)})");
                var cur = d.Decider.Current;
                if (!loggedIn || !d.Settled || busy || d.Decider.HasPending) continue;
                if (cur is not (Placement.Outside or Placement.OutsideNoFc or Placement.Party)) continue;
                foreach (var t in tabs)
                    if (t.LastSendChannel == SendChannel.Alliance && AutoChannel.Shows(t, SendChannel.Party))
                        failures.Add($"run {run} step {step}: {t.Name} on Alliance in {cur} ({string.Join(", ", log)})");
                if (AutoChannel.IsOutside(cur) && d.Before.Count > 0)
                    failures.Add($"run {run} step {step}: channels from before kept outside ({string.Join(", ", log)})");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
