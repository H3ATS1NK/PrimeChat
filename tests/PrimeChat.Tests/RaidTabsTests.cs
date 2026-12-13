// Party / Alliance / Raid presets (tools/publish/primechat-raid-tabs-report.md). Names are made up.
using System.IO;
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class RaidTabsTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Core", "Tabs.cs"))) d = d.Parent;
        return d!.FullName;
    }

    private static List<ChatMessage> Feed(ChatStore s, string tab)
    {
        var l = new List<ChatMessage>();
        long v = -1;
        s.CopyFeed(tab, l, ref v);
        return l;
    }

    private static TabDefinition WithId(TabDefinition t, string id) { t.Id = id; return t; }

    // ------------------------------------------------------------------ claim 1-3: the three presets

    [Fact]
    public void C1_Party_preset_is_party_only_and_sends_to_party()
    {
        var t = TabPresets.Create(TabPresets.Party);
        Assert.Equal("Party", t.Name);
        Assert.Contains(ChatChannel.Party, t.Channels);
        Assert.Contains(ChatChannel.CrossParty, t.Channels);
        Assert.DoesNotContain(ChatChannel.Alliance, t.Channels);
        Assert.Equal(SendChannel.Party, t.LastSendChannel);
    }

    [Fact]
    public void C2_Alliance_preset_is_alliance_only_sends_to_alliance_and_needs_no_tag()
    {
        var t = TabPresets.Create(TabPresets.Alliance);
        Assert.Equal("Alliance", t.Name);
        Assert.Equal(new[] { ChatChannel.Alliance }, t.Channels);
        Assert.Equal(SendChannel.Alliance, t.LastSendChannel);
        Assert.False(t.ShowChannelTag);
        Assert.True(t.CountUnread);
    }

    [Fact]
    public void C3_Raid_preset_shows_party_and_alliance_with_tags_and_starts_on_party()
    {
        var t = TabPresets.Create(TabPresets.Raid);
        Assert.Equal("Raid", t.Name);
        foreach (var c in new[] { ChatChannel.Party, ChatChannel.CrossParty, ChatChannel.Alliance })
            Assert.Contains(c, t.Channels);
        Assert.Equal(SendChannel.Party, t.LastSendChannel);
        Assert.True(t.ShowChannelTag);
        Assert.True(t.CountUnread);
    }

    // ------------------------------------------------------------------ claim 4: telling the two apart

    [Fact]
    public void C4_party_and_alliance_lines_carry_different_tags()
    {
        Assert.Equal("P", Channels.ShortTag(ChatChannel.Party));
        Assert.Equal("P", Channels.ShortTag(ChatChannel.CrossParty));
        Assert.Equal("A", Channels.ShortTag(ChatChannel.Alliance));
    }

    // ------------------------------------------------------------------ claim 5: dice, ready checks, countdowns, loot rolls

    [Fact]
    public void C5_dice_go_to_Party_and_Raid_not_Alliance()
    {
        Assert.Contains(ChatChannel.RandomNumber, TabPresets.ChannelsOf(TabPresets.Party));
        Assert.Contains(ChatChannel.RandomNumber, TabPresets.ChannelsOf(TabPresets.Raid));
        Assert.DoesNotContain(ChatChannel.RandomNumber, TabPresets.ChannelsOf(TabPresets.Alliance));
    }

    [Fact]
    public void C5_system_lines_stay_out_of_the_group_tabs_and_in_System_Loot()
    {
        foreach (var key in new[] { TabPresets.Party, TabPresets.Alliance, TabPresets.Raid })
        {
            var s = TabPresets.ChannelsOf(key);
            Assert.DoesNotContain(ChatChannel.SystemMessage, s);
            Assert.DoesNotContain(ChatChannel.LootRoll, s);
            Assert.DoesNotContain(ChatChannel.LootNotice, s);
        }
        var sys = TabPresets.ChannelsOf(TabPresets.SystemLoot);
        Assert.Contains(ChatChannel.SystemMessage, sys);
        Assert.Contains(ChatChannel.LootRoll, sys);
    }

    // ------------------------------------------------------------------ claim 6-7: order and defaults

    [Fact]
    public void C6_add_tab_order_puts_Alliance_and_Raid_right_after_Party()
    {
        Assert.Equal(new[] { "general", "party", "alliance", "raid", "fc", "ls", "tells", "system", "combat", "roleplay" },
            TabPresets.All.Select(p => p.Key));
        Assert.Equal("Raid", TabPresets.NameOf(TabPresets.Raid));
    }

    [Fact]
    public void C7_a_new_player_gets_the_same_six_tabs_with_the_split_Party_tab()
    {
        var d = TabPresets.Defaults();
        Assert.Equal(new[] { "general", "party", "fc", "ls", "tells", "system" }, d.Select(t => t.PresetKey));
        Assert.DoesNotContain(ChatChannel.Alliance, d[1].Channels);
        Assert.Contains(ChatChannel.Alliance, d[0].Channels); // General still shows alliance chat
    }

    // ------------------------------------------------------------------ claim 8: routing, time order, unread

    [Fact]
    public void C8_lines_route_to_their_tabs_and_Raid_keeps_time_order()
    {
        var party = WithId(TabPresets.Create(TabPresets.Party), "p");
        var alliance = WithId(TabPresets.Create(TabPresets.Alliance), "a");
        var raid = WithId(TabPresets.Create(TabPresets.Raid), "r");
        var s = new ChatStore(1000, new[] { party, alliance, raid });
        s.Add(Msg(ChatChannel.Party, "Ann Lee", "p1"));
        s.Add(Msg(ChatChannel.Alliance, "Bo Ray", "a1"));
        s.Add(Msg(ChatChannel.CrossParty, "Cy Moe", "p2"));
        s.Add(Msg(ChatChannel.Alliance, "Bo Ray", "a2"));
        Assert.Equal(new[] { "p1", "p2" }, Feed(s, "p").Select(m => m.PlainText));
        Assert.Equal(new[] { "a1", "a2" }, Feed(s, "a").Select(m => m.PlainText));
        Assert.Equal(new[] { "p1", "a1", "p2", "a2" }, Feed(s, "r").Select(m => m.PlainText));
    }

    [Fact]
    public void C8_each_tab_counts_its_own_unread_lines()
    {
        var s = new ChatStore(1000, new[]
        {
            WithId(TabPresets.Create(TabPresets.Party), "p"), WithId(TabPresets.Create(TabPresets.Alliance), "a"),
            WithId(TabPresets.Create(TabPresets.Raid), "r"),
        });
        s.SetActiveTab("p");
        s.Add(Msg(ChatChannel.Party, "Ann Lee", "p1"));
        s.Add(Msg(ChatChannel.Alliance, "Bo Ray", "a1"));
        s.Add(Msg(ChatChannel.Alliance, "Bo Ray", "a2"));
        Assert.Equal(0, s.UnreadCount("p"));
        Assert.Equal(2, s.UnreadCount("a"));
        Assert.Equal(3, s.UnreadCount("r"));
    }

    // ------------------------------------------------------------------ claim 9-11: the send channel by place

    private static readonly ChatSettings S = new();

    private static List<TabDefinition> Go(TabDefinition[] tabs, Placement from, Placement to, Dictionary<string, SendChannel> before) =>
        AutoChannel.ApplyToTabs(tabs, new AutoChannelChange(from, to, AutoChannel.TargetFor(to, S), "x"), before);

    [Fact]
    public void C9_Raid_tab_party_in_a_one_party_duty_alliance_in_an_alliance_raid_back_to_its_own_channel_outside()
    {
        var raid = TabPresets.Create(TabPresets.Raid);
        raid.LastSendChannel = SendChannel.Say; // what the player had outside
        var tabs = new[] { raid };
        var before = new Dictionary<string, SendChannel>();
        Go(tabs, Placement.Outside, Placement.Party, before);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
        Go(tabs, Placement.Party, Placement.Outside, before);
        Assert.Equal(SendChannel.Say, raid.LastSendChannel); // FC is not shown in this tab: its own channel comes back
        Go(tabs, Placement.Outside, Placement.Alliance, before);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        Go(tabs, Placement.Alliance, Placement.Outside, before);
        Assert.Equal(SendChannel.Say, raid.LastSendChannel); // never Alliance left behind outside a duty
        Assert.Empty(before);
    }

    [Fact]
    public void C9_a_new_Raid_tab_returns_to_Party_after_an_alliance_raid()
    {
        var raid = TabPresets.Create(TabPresets.Raid);
        var tabs = new[] { raid };
        var before = new Dictionary<string, SendChannel>();
        Go(tabs, Placement.Outside, Placement.Alliance, before);
        Assert.Equal(SendChannel.Alliance, raid.LastSendChannel);
        Go(tabs, Placement.Alliance, Placement.Outside, before);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel);
    }

    [Fact]
    public void C10_Party_tab_stays_party_in_an_alliance_raid_and_Alliance_tab_stays_alliance_in_a_dungeon()
    {
        var party = TabPresets.Create(TabPresets.Party);
        var alliance = TabPresets.Create(TabPresets.Alliance);
        var tabs = new[] { party, alliance };
        var before = new Dictionary<string, SendChannel>();
        Go(tabs, Placement.Outside, Placement.Alliance, before);
        Assert.Equal(SendChannel.Party, party.LastSendChannel);
        Assert.Equal(SendChannel.Alliance, alliance.LastSendChannel);
        Go(tabs, Placement.Alliance, Placement.Outside, before);
        Go(tabs, Placement.Outside, Placement.Party, before);
        Assert.Equal(SendChannel.Party, party.LastSendChannel);
        Assert.Equal(SendChannel.Alliance, alliance.LastSendChannel);
    }

    [Fact]
    public void C11_a_hand_pick_in_the_duty_lasts_until_the_duty_ends_then_the_channel_from_before_comes_back()
    {
        var raid = TabPresets.Create(TabPresets.Raid);
        var tabs = new[] { raid };
        var before = new Dictionary<string, SendChannel>();
        Go(tabs, Placement.Outside, Placement.Alliance, before);
        raid.LastSendChannel = SendChannel.Party; // picked by hand inside the raid
        Go(tabs, Placement.Alliance, Placement.Outside, before);
        Assert.Equal(SendChannel.Party, raid.LastSendChannel); // its channel from before the raid (a new tab: Party)
    }

    [Fact]
    public void C11_a_tab_that_shows_the_outside_channel_still_takes_it()
    {
        var general = TabPresets.Create(TabPresets.General);
        general.LastSendChannel = SendChannel.Say;
        var tabs = new[] { general };
        var before = new Dictionary<string, SendChannel>();
        Go(tabs, Placement.Outside, Placement.Party, before);
        Go(tabs, Placement.Party, Placement.Outside, before);
        Assert.Equal(SendChannel.FreeCompany, general.LastSendChannel);
    }

    [Fact]
    public void C11_a_duty_to_duty_change_leaves_tabs_that_cannot_show_it_alone()
    {
        var party = TabPresets.Create(TabPresets.Party);
        party.LastSendChannel = SendChannel.Say;
        var tabs = new[] { party };
        var before = new Dictionary<string, SendChannel> { [party.Id] = SendChannel.Ls1 };
        Go(tabs, Placement.Party, Placement.Alliance, before);
        Assert.Equal(SendChannel.Say, party.LastSendChannel);
    }

    // ------------------------------------------------------------------ claim 12: saved tabs never change by themselves

    [Fact]
    public void C12_an_old_combined_Party_tab_is_recognised_and_a_new_one_is_not()
    {
        var old = TabPresets.Create(TabPresets.Party);
        old.Channels.Add(ChatChannel.Alliance);
        Assert.True(TabPresets.IsOldCombinedParty(old));
        Assert.False(TabPresets.IsOldCombinedParty(TabPresets.Create(TabPresets.Party)));
        Assert.False(TabPresets.IsOldCombinedParty(TabPresets.Create(TabPresets.Raid)));
        Assert.False(TabPresets.IsOldCombinedParty(new TabDefinition { Channels = new HashSet<ChatChannel> { ChatChannel.Alliance } }));
        Assert.False(TabPresets.IsOldCombinedParty(null));
    }

    [Fact]
    public void C12_only_the_reset_button_rewrites_a_saved_tab_from_its_preset()
    {
        var root = Root();
        var hits = new List<string>();
        foreach (var f in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            if (rel.StartsWith("tests/") || rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
            var text = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(text, @"TabPresets\.(Create|ChannelsOf)\(\s*\w+\.PresetKey"))
                hits.Add(rel + ": " + m.Value);
        }
        Assert.Equal(new[] { "UI/SettingsWindow.cs: TabPresets.Create(tab.PresetKey" }, hits);
        var config = File.ReadAllText(Path.Combine(root, "Configuration.cs"));
        Assert.DoesNotContain("TabPresets", config);
    }

    [Fact]
    public void C12_settings_shows_the_split_line_under_an_old_Party_tab()
    {
        var src = File.ReadAllText(Path.Combine(Root(), "UI", "SettingsWindow.cs"));
        Assert.Matches(@"if \(TabPresets\.IsOldCombinedParty\(tab\)\)\s*\r?\n\s*Hint\(""This Party tab also shows alliance chat", src);
    }
}
