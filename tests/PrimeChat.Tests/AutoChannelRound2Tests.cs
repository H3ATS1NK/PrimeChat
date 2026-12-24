// 2026-12-10 auto channel, Refuter round (tools/publish/build1-refuter-primechat-autochannel.md):
// F1/C1 a waiting change is worked out when delivered, never replayed; F2/C4 the duty comes from the game's live duty id
// and from the duty rows that name a territory; F3 a focused box counts as busy; C7 the glue in InputBar and GroupWatch
// is now Core code (AutoChannelDriver, AutoChannel.Facts) with tests, plus checks that the glue passes the right values.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class AutoChannelRound2Tests
{
    private const long T = AutoChannel.StableMs;

    private static AutoChannelChange? Hold(AutoChannel a, Placement p, ref long now, bool text = false, ChatSettings? s = null)
    {
        s ??= new ChatSettings();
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
        return a;
    }

    // ------------------------------------------------------------------ F1 (C1): never deliver a change whose situation ended

    [Fact]
    public void F1_leave_with_text_requeue_send_in_the_first_second_stays_on_party()
    {
        long now = 0;
        var a = Started(Placement.Party, ref now);                     // in a dungeon
        Assert.Null(Hold(a, Placement.Outside, ref now, text: true)); // left (kicked) with text in the box: owed
        for (var i = 0; i < 20; i++, now += 100)                      // loading screen into the next duty
            Assert.Null(a.Update(Placement.Unknown, now, false, new ChatSettings())); // line sent during loading: nothing
        for (var i = 0; i < 10; i++, now += 100)                      // first second inside, box now empty
            Assert.Null(a.Update(Placement.Party, now, false, new ChatSettings()));
        Assert.Null(Hold(a, Placement.Party, ref now));                 // settled in the duty: back where it started
        Assert.False(a.HasPending);
    }

    [Fact]
    public void F1_a_waiting_change_is_not_delivered_on_a_loading_screen()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        Hold(a, Placement.Party, ref now, text: true);
        Assert.Null(a.Update(Placement.Unknown, now, false, new ChatSettings())); // box emptied while loading out
        Assert.True(a.HasPending);
    }

    [Fact]
    public void F1_a_waiting_change_is_not_delivered_while_a_new_situation_is_being_held()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        Hold(a, Placement.Party, ref now, text: true);           // owed: Party
        Assert.Null(a.Update(Placement.Alliance, now, false, new ChatSettings())); // alliance forming, not yet settled
        now += T;
        var r = a.Update(Placement.Alliance, now, false, new ChatSettings());
        Assert.Equal(SendChannel.Alliance, r?.Target);           // worked out for the situation now, not Party
    }

    [Fact]
    public void F1_the_change_uses_the_settings_at_delivery()
    {
        long now = 0;
        var a = Started(Placement.Outside, ref now);
        Hold(a, Placement.Party, ref now, text: true);
        var r = a.Update(Placement.Party, now, false, new ChatSettings { AutoChannelParty = SendChannel.Ls3 });
        Assert.Equal(SendChannel.Ls3, r?.Target);
    }

    [Fact]
    public void F1_remembered_channels_are_forgotten_on_return_even_for_tabs_that_did_not_follow()
    {
        var party = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.Party), LastSendChannel = SendChannel.Say };
        var before = new Dictionary<string, SendChannel>();
        AutoChannel.ApplyToTabs(new[] { party }, new AutoChannelChange(Placement.OutsideNoFc, Placement.Party, SendChannel.Party, "x"), before);
        Assert.True(before.ContainsKey(party.Id));
        AutoChannel.ApplyToTabs(new[] { party }, new AutoChannelChange(Placement.Party, Placement.Outside, SendChannel.FreeCompany, "x"), before);
        Assert.Empty(before); // the Party tab does not show FC and did not follow, yet its old channel is gone
        before["deleted-tab"] = SendChannel.Say;
        AutoChannel.ApplyToTabs(Array.Empty<TabDefinition>(), new AutoChannelChange(Placement.Party, Placement.OutsideNoFc, null, "x"), before);
        Assert.Empty(before);
    }

    // ------------------------------------------------------------------ F2 (C4): the duty from the live duty state

    [Fact]
    public void F2_heaven_on_high_has_no_territory_link_but_counts_as_one_party()
    {
        // TerritoryType 770 links to no duty; ContentFinderCondition 540 (Heaven-on-High floors 1-10, 4 x 1) names it
        var kind540 = AutoChannel.Classify(540, 21, 4, 1);
        Assert.Equal(DutyKind.OneParty, AutoChannel.ResolveKind(770, 540, 770, kind540, DutyKind.None, null)); // live id
        Assert.Equal(DutyKind.OneParty, AutoChannel.ResolveKind(770, 0, 0, DutyKind.None, DutyKind.None, kind540)); // named by duty row
    }

    [Fact]
    public void F2_a_stale_live_duty_id_never_makes_a_city_a_duty()
    {
        Assert.Equal(DutyKind.None, AutoChannel.ResolveKind(129, 4, 1036, DutyKind.OneParty, DutyKind.None, null));
    }

    [Fact]
    public void F2_live_duty_id_wins_over_the_territory_link_when_it_names_the_territory()
    {
        // one arena territory, many duty rows (ranked, casual, custom): the live one decides
        Assert.Equal(DutyKind.PvP, AutoChannel.ResolveKind(1032, 835, 1032, DutyKind.PvP, DutyKind.Other, DutyKind.Other));
        Assert.Equal(DutyKind.OneParty, AutoChannel.ResolveKind(1036, 0, 0, DutyKind.None, DutyKind.OneParty, null));
    }

    [Fact]
    public void F2_duty_rows_that_disagree_about_a_territory_mean_leave_alone()
    {
        Assert.Equal(DutyKind.OneParty, AutoChannel.Agree(new[] { DutyKind.OneParty, DutyKind.OneParty }));
        Assert.Equal(DutyKind.Other, AutoChannel.Agree(new[] { DutyKind.OneParty, DutyKind.Alliance }));
        Assert.Null(AutoChannel.Agree(Array.Empty<DutyKind>()));
    }

    // ------------------------------------------------------------------ F3: a focused box counts as busy

    [Theory]
    [InlineData(0, 0, false, false, false, false)]
    [InlineData(3, 0, false, false, false, true)]
    [InlineData(0, 1, false, false, false, true)]  // an item link alone
    [InlineData(0, 0, true, false, false, true)]   // text about to be put in
    [InlineData(0, 0, false, true, false, true)]   // F3: focused and empty (about to type, IME composing)
    [InlineData(0, 0, false, false, true, true)]   // the chat key was just redirected to the box
    public void F3_box_busy(int text, int links, bool queued, bool focused, bool coming, bool expected) =>
        Assert.Equal(expected, AutoChannelDriver.BoxBusy(text, links, queued, focused, coming));

    [Fact]
    public void F3_a_change_waits_while_the_box_is_focused_and_applies_after_leaving_it()
    {
        long now = 0;
        var d = new AutoChannelDriver();
        var s = new ChatSettings();
        var tab = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.General), LastSendChannel = SendChannel.FreeCompany };
        var tabs = new[] { tab };
        var outside = new GroupFacts(true, DutyKind.None, true, false, true);
        var duty = new GroupFacts(true, DutyKind.OneParty, true, false, true);
        for (var i = 0; i < 5; i++, now += 500) d.Step(true, outside, now, false, s, tabs, tab);
        var focused = AutoChannelDriver.BoxBusy(0, 0, false, true, false);
        for (var i = 0; i < 10; i++, now += 500) Assert.Null(d.Step(true, duty, now, focused, s, tabs, tab).CurrentChannel);
        Assert.Equal(SendChannel.FreeCompany, tab.LastSendChannel);
        var r = d.Step(true, duty, now, false, s, tabs, tab);
        Assert.Equal(SendChannel.Party, r.CurrentChannel);
        Assert.Contains("Party", r.Line);
        Assert.True(r.TabsChanged);
    }

    // ------------------------------------------------------------------ C7: the glue, now in Core

    [Fact]
    public void C7_facts_party_of_one_is_no_party()
    {
        Assert.False(AutoChannel.Facts(true, true, false, true, DutyKind.OneParty, false, 1, false, true).InParty);
        Assert.False(AutoChannel.Facts(true, true, false, true, DutyKind.OneParty, false, 0, false, true).InParty);
        Assert.True(AutoChannel.Facts(true, true, false, true, DutyKind.OneParty, false, 2, false, true).InParty);
    }

    [Fact]
    public void C7_facts_pvp_flag_wins()
    {
        Assert.Equal(DutyKind.PvP, AutoChannel.Facts(true, true, false, true, DutyKind.None, true, 0, false, true).Duty);
        Assert.Equal(DutyKind.PvP, AutoChannel.Facts(true, true, false, true, DutyKind.Alliance, true, 8, true, true).Duty);
    }

    [Theory]
    [InlineData(false, true, false, true)]  // logged out
    [InlineData(true, false, false, true)]  // character not loaded
    [InlineData(true, true, true, true)]    // loading screen
    [InlineData(true, true, false, false)]  // no local player
    public void C7_facts_not_ready(bool loggedIn, bool loaded, bool between, bool hasPlayer) =>
        Assert.False(AutoChannel.Facts(loggedIn, loaded, between, hasPlayer, DutyKind.OneParty, false, 4, false, true).Ready);

    [Fact]
    public void C7_facts_ready_carries_alliance_and_fc()
    {
        var f = AutoChannel.Facts(true, true, false, true, DutyKind.Alliance, false, 8, true, false);
        Assert.True(f.Ready);
        Assert.True(f.InAlliance);
        Assert.False(f.HasFreeCompany);
        Assert.Equal(DutyKind.Alliance, f.Duty);
    }

    [Fact]
    public void C7_driver_logout_resets_so_the_next_login_is_a_starting_point()
    {
        long now = 0;
        var d = new AutoChannelDriver();
        var s = new ChatSettings();
        var tab = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.General), LastSendChannel = SendChannel.Say };
        var tabs = new[] { tab };
        var outside = new GroupFacts(true, DutyKind.None, false, false, true);
        var duty = new GroupFacts(true, DutyKind.OneParty, true, false, true);
        for (var i = 0; i < 5; i++, now += 500) d.Step(true, outside, now, false, s, tabs, tab);
        for (var i = 0; i < 5; i++, now += 500) d.Step(true, duty, now, false, s, tabs, tab); // Party, remembers Say
        Assert.NotEmpty(d.Before);
        d.Step(false, default, now, false, s, tabs, tab);                                     // logout
        Assert.Empty(d.Before);
        Assert.Equal(Placement.Unknown, d.Decider.Current);
        for (var i = 0; i < 5; i++, now += 500)                                                // login outside: no change
            Assert.False(d.Step(true, outside, now, false, s, tabs, tab).TabsChanged);
    }

    [Fact]
    public void C7_driver_changes_off_screen_tabs_without_a_line()
    {
        long now = 0;
        var d = new AutoChannelDriver();
        var s = new ChatSettings();
        var ls = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.Linkshells), LastSendChannel = SendChannel.Ls1 };
        var general = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.General), LastSendChannel = SendChannel.FreeCompany };
        var tabs = new[] { ls, general };
        for (var i = 0; i < 5; i++, now += 500) d.Step(true, new GroupFacts(true, DutyKind.None, false, false, true), now, false, s, tabs, ls);
        AutoChannelStep last = default;
        for (var i = 0; i < 5; i++, now += 500)
        {
            var r = d.Step(true, new GroupFacts(true, DutyKind.OneParty, true, false, true), now, false, s, tabs, ls);
            if (r.TabsChanged) last = r;
        }
        Assert.True(last.TabsChanged);
        Assert.Null(last.CurrentChannel);
        Assert.Null(last.Line);
        Assert.Equal(SendChannel.Party, general.LastSendChannel);
        Assert.Equal(SendChannel.Ls1, ls.LastSendChannel);
    }

    // checks that the remaining glue passes the right values (each fails if the value is dropped or replaced)

    [Fact]
    public void C7_input_bar_passes_text_links_queued_focus_and_redirect_into_box_busy()
    {
        var step = Body(Src("UI/InputBar.cs"), "private void StepAutoChannel()");
        var call = Regex.Match(step, @"AutoChannelDriver\.BoxBusy\((?<a>[^;]*)\);").Groups["a"].Value;
        var args = Regex.Replace(call, @"\s+", " ");
        Assert.Equal("text.Length, pending.Count + pendingAt.Count, pendingAppend != null || pendingReplace != null || stagedRemainder != null, active, focusRequested || slash.Waiting || slash.PendingInsert || gameKeyFrames > 0", args);
        Assert.Contains("auto.Deliver(boxBusy, host.Settings, host.Settings.Tabs, ui.CurrentTab);", Regex.Replace(step, @"\s+", " "));
    }

    [Fact]
    public void C7_every_hand_pick_in_the_input_bar_tells_the_driver()
    {
        var src = Src("UI/InputBar.cs");
        Assert.Contains("auto.HandChoice(ui.CurrentTab?.Id)", Body(src, "public void SetChannel(SendChannel c, string? target, bool focus)"));
        Assert.Contains("auto.HandChoice(ui.CurrentTab?.Id)", Body(src, "public void CycleChannel(int dir)"));
        // both pickers (the full list and the compact tag's tray) pick through PickFromPicker, which tells the driver
        Assert.Contains("auto.HandChoice(ui.CurrentTab?.Id)", Body(src, "private void PickFromPicker(SendChannel c)"));
        Assert.Contains("if (ImGui.Selectable(SendChannels.Label(c), selected)) PickFromPicker(c);", Body(src, "private void DrawChannelList()"));
        Assert.Contains("PickFromPicker(c);", Body(src, "private void TrayEntry(SendChannel c)"));
        // every place that assigns the box's channel is a hand pick, a tab load, or the driver's result
        var assigns = Regex.Matches(src, @"\bchannel = [^=]").Count;
        // field start value, SetChannel, LoadTab x2, CycleChannel, picker, StepAutoChannel; and a channel key for one
        // message with its way back (SetChannelFromKey, GoBackAfterKey), which is no lasting pick
        Assert.Equal(9, assigns);
    }

    [Fact]
    public void C7_group_watch_passes_the_raw_reads_into_facts()
    {
        var src = Regex.Replace(Src("Game/GroupWatch.cs"), @"\s+", " ");
        Assert.Contains("return AutoChannel.Facts(loggedIn, playerLoaded, betweenAreas, true, kind, Svc.ClientState.IsPvP, party.Length, party.IsAlliance, fcTag, deferFcCheck);", src);
        Assert.Contains("var betweenAreas = Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51];", src);
        Assert.Contains("var playerLoaded = loggedIn && Svc.PlayerState.IsLoaded;", src);
        Assert.Contains("AutoChannel.ResolveKind(terr, liveCfc, cachedLiveCfcTerritory, cachedLiveKind, cachedTerritoryKind, named)", src);
        Assert.Contains("gm->CurrentContentFinderConditionId", src);
    }

    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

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
