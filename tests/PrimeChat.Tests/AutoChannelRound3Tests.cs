// 2026-12-10 auto channel, re-check R1: the logout reset never ran (the window is not drawn while logged out). The
// situation is now followed in ChatHost's framework tick (AutoChannelDriver.Observe, every frame, window drawn or not)
// and reset on logout or on a different character; the input box only delivers. Plus D5's one missed planted fault.
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class AutoChannelRound3Tests
{
    private static readonly GroupFacts OutsideFc = new(true, DutyKind.None, false, false, true);
    private static readonly GroupFacts OutsideNoFc = new(true, DutyKind.None, false, false, false);
    private static readonly GroupFacts Dungeon = new(true, DutyKind.OneParty, true, false, true);

    private static void Tick(AutoChannelDriver d, bool loggedIn, ulong who, GroupFacts f, ref long now, ChatSettings s, int frames = 10)
    {
        for (var i = 0; i < frames; i++, now += 300) d.Observe(loggedIn, who, f, now, s);
    }

    [Fact]
    public void R1_character_switch_without_a_drawn_logout_frame_is_a_starting_point()
    {
        long now = 0;
        var s = new ChatSettings();
        var d = new AutoChannelDriver();
        var tab = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.General), LastSendChannel = SendChannel.Say };
        var tabs = new[] { tab };
        Tick(d, true, 111, OutsideNoFc, ref now, s);            // first character, no Free Company
        Assert.False(d.Deliver(false, s, tabs, tab).TabsChanged);
        Tick(d, true, 222, OutsideFc, ref now, s);              // other character (the box was never drawn in between)
        var r = d.Deliver(false, s, tabs, tab);
        Assert.False(r.TabsChanged);                             // a login never changes the channel
        Assert.Equal(SendChannel.Say, tab.LastSendChannel);      // the last choice stays
        Tick(d, true, 222, Dungeon, ref now, s);                 // the first real change does
        Assert.Equal(SendChannel.Party, d.Deliver(false, s, tabs, tab).CurrentChannel);
    }

    [Fact]
    public void R1_logout_seen_by_the_tick_forgets_the_old_characters_duty_channels()
    {
        long now = 0;
        var s = new ChatSettings();
        var d = new AutoChannelDriver();
        var tab = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.General), LastSendChannel = SendChannel.Ls2 };
        var tabs = new[] { tab };
        Tick(d, true, 111, OutsideNoFc, ref now, s);
        Tick(d, true, 111, Dungeon, ref now, s);
        d.Deliver(false, s, tabs, tab);                          // Party; LS2 remembered for the way out
        Assert.NotEmpty(d.Before);
        Tick(d, false, 0, default, ref now, s);                  // disconnect: only the tick sees it
        Assert.Empty(d.Before);
        Tick(d, true, 333, OutsideNoFc, ref now, s);             // another character without a Free Company
        Assert.False(d.Deliver(false, s, tabs, tab).TabsChanged);
        Assert.Equal(SendChannel.Party, tab.LastSendChannel);    // not put back to the first character's LS2
    }

    [Fact]
    public void R1_deliver_does_nothing_while_logged_out()
    {
        long now = 0;
        var s = new ChatSettings();
        var d = new AutoChannelDriver();
        var tab = new TabDefinition { Channels = TabPresets.ChannelsOf(TabPresets.General) };
        Tick(d, true, 111, OutsideFc, ref now, s);
        Tick(d, true, 111, Dungeon, ref now, s);
        Tick(d, false, 0, default, ref now, s);
        Assert.False(d.Deliver(false, s, new[] { tab }, tab).TabsChanged);
    }

    [Fact]
    public void R1_the_situation_is_followed_in_the_framework_tick_and_the_box_only_delivers()
    {
        var root = Root();
        var host = File.ReadAllText(Path.Combine(root, "Game", "ChatHost.cs"));
        var update = Body(host, "private void OnUpdate(IFramework fw)");
        Assert.Contains("autoChannel.Observe(loggedIn, loggedIn ? Svc.PlayerState.ContentId : 0UL, groupFacts,", Regex.Replace(update, @"\s+", " "));
        var input = File.ReadAllText(Path.Combine(root, "UI", "InputBar.cs"));
        Assert.DoesNotContain(".Observe(", input);
        Assert.DoesNotContain("auto.Step(", input);
        Assert.Contains("auto.Deliver(boxBusy,", Body(input, "private void StepAutoChannel()"));
    }

    // D5: the planted fault that was not caught (territory link and named-by-duty swapped). In today's data they never
    // both hold a value, so this pins the order with a case where they do.
    [Fact]
    public void D5_the_territory_link_comes_before_the_duty_rows_that_name_the_territory()
    {
        Assert.Equal(DutyKind.OneParty, AutoChannel.ResolveKind(5, 0, 0, DutyKind.None, DutyKind.OneParty, DutyKind.Other));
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
