// docs/dev/DESIGN.md §4.5 / §4.11 TabRuleTests.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class TabRuleTests
{
    private static TabDefinition Tab(params ChatChannel[] channels) => new() { Name = "t", Channels = new HashSet<ChatChannel>(channels) };

    [Fact]
    public void ChannelMembership()
    {
        var m = new TabMatcher(Tab(ChatChannel.Party, ChatChannel.Say));
        Assert.True(m.Matches(Msg(ChatChannel.Party, "A B", "hi")));
        Assert.True(m.Matches(Msg(ChatChannel.Say, "A B", "hi")));
        Assert.False(m.Matches(Msg(ChatChannel.FreeCompany, "A B", "hi")));
        Assert.False(new TabMatcher(Tab()).Matches(Msg(ChatChannel.Say, "A B", "hi")));
    }

    [Fact]
    public void IncludeOnly()
    {
        var t = Tab(ChatChannel.Say);
        t.Rules.Add(new FilterRule { Mode = RuleMode.Include, Pattern = "raid" });
        var m = new TabMatcher(t);
        Assert.True(m.Matches(Msg(ChatChannel.Say, "A B", "anyone for RAID tonight?")));
        Assert.False(m.Matches(Msg(ChatChannel.Say, "A B", "hello")));
    }

    [Fact]
    public void SeveralIncludes_AnyOneMatches()
    {
        var t = Tab(ChatChannel.Say);
        t.Rules.Add(new FilterRule { Pattern = "raid" });
        t.Rules.Add(new FilterRule { Pattern = "map" });
        var m = new TabMatcher(t);
        Assert.True(m.Matches(Msg(ChatChannel.Say, "A B", "doing maps")));
        Assert.True(m.Matches(Msg(ChatChannel.Say, "A B", "raid")));
        Assert.False(m.Matches(Msg(ChatChannel.Say, "A B", "hunt")));
    }

    [Fact]
    public void ExcludeWinsOverInclude()
    {
        var t = Tab(ChatChannel.Say);
        t.Rules.Add(new FilterRule { Mode = RuleMode.Include, Pattern = "raid" });
        t.Rules.Add(new FilterRule { Mode = RuleMode.Exclude, Pattern = "WTS" });
        var m = new TabMatcher(t);
        Assert.False(m.Matches(Msg(ChatChannel.Say, "A B", "WTS raid clears")));
        Assert.True(m.Matches(Msg(ChatChannel.Say, "A B", "raid tonight")));
    }

    [Fact]
    public void ExcludeOnly_KeepsEverythingElse()
    {
        var t = Tab(ChatChannel.Shout);
        t.Rules.Add(new FilterRule { Mode = RuleMode.Exclude, Pattern = "wts" });
        var m = new TabMatcher(t);
        Assert.True(m.Matches(Msg(ChatChannel.Shout, "A B", "hello")));
        Assert.False(m.Matches(Msg(ChatChannel.Shout, "A B", "WTS stuff")));
    }

    [Fact]
    public void SenderVsTextField()
    {
        var t = Tab(ChatChannel.Say);
        t.Rules.Add(new FilterRule { Field = RuleField.Sender, Pattern = "Alice" });
        var m = new TabMatcher(t);
        Assert.True(m.Matches(Msg(ChatChannel.Say, "Alice Doe", "hi")));
        Assert.False(m.Matches(Msg(ChatChannel.Say, "Bob Doe", "hi Alice")));

        var t2 = Tab(ChatChannel.Say);
        t2.Rules.Add(new FilterRule { Field = RuleField.Text, Pattern = "Alice" });
        var m2 = new TabMatcher(t2);
        Assert.True(m2.Matches(Msg(ChatChannel.Say, "Bob Doe", "hi Alice")));
        Assert.False(m2.Matches(Msg(ChatChannel.Say, "Alice Doe", "hi")));
    }

    [Fact]
    public void SenderRuleSeesWorld()
    {
        var t = Tab(ChatChannel.Say);
        t.Rules.Add(new FilterRule { Field = RuleField.Sender, Pattern = "@Phoenix" });
        var m = new TabMatcher(t);
        Assert.True(m.Matches(Msg(ChatChannel.Say, "Alice Doe", "hi", world: "Phoenix", worldId: 56)));
        Assert.False(m.Matches(Msg(ChatChannel.Say, "Alice Doe", "hi")));
        // System lines have no sender: a sender rule never matches them.
        var t2 = Tab(ChatChannel.SystemMessage);
        t2.Rules.Add(new FilterRule { Field = RuleField.Sender, Mode = RuleMode.Exclude, Pattern = "x" });
        Assert.True(new TabMatcher(t2).Matches(Msg(ChatChannel.SystemMessage, "", "x marks the spot")));
    }

    [Fact]
    public void CaseSensitivity()
    {
        var t = Tab(ChatChannel.Say);
        t.Rules.Add(new FilterRule { Pattern = "Raid", CaseSensitive = true });
        var m = new TabMatcher(t);
        Assert.True(m.Matches(Msg(ChatChannel.Say, "A B", "Raid time")));
        Assert.False(m.Matches(Msg(ChatChannel.Say, "A B", "raid time")));

        var tr = Tab(ChatChannel.Say);
        tr.Rules.Add(new FilterRule { Pattern = "^raid", IsRegex = true, CaseSensitive = true });
        Assert.False(new TabMatcher(tr).Matches(Msg(ChatChannel.Say, "A B", "Raid time")));
        tr.Rules[0].CaseSensitive = false;
        Assert.True(new TabMatcher(tr).Matches(Msg(ChatChannel.Say, "A B", "Raid time")));
    }

    [Fact]
    public void Regex()
    {
        var t = Tab(ChatChannel.Say);
        t.Rules.Add(new FilterRule { Pattern = @"\b(lf|lfg)\s*\d", IsRegex = true });
        var m = new TabMatcher(t);
        Assert.True(m.Matches(Msg(ChatChannel.Say, "A B", "LFG 2 for maps")));
        Assert.False(m.Matches(Msg(ChatChannel.Say, "A B", "golf 2")));
        Assert.Empty(m.InvalidRules);
    }

    [Fact]
    public void InvalidRegex_NeverMatches_AndIsReported()
    {
        var t = Tab(ChatChannel.Say);
        t.Rules.Add(new FilterRule { Pattern = "ok" });
        t.Rules.Add(new FilterRule { Pattern = "([unclosed", IsRegex = true, Mode = RuleMode.Exclude });
        var m = new TabMatcher(t);
        Assert.Equal(new[] { 1 }, m.InvalidRules);
        // the invalid exclude never matches, so it never rejects
        Assert.True(m.Matches(Msg(ChatChannel.Say, "A B", "ok ([unclosed")));

        var t2 = Tab(ChatChannel.Say);
        t2.Rules.Add(new FilterRule { Pattern = "*bad", IsRegex = true });
        var m2 = new TabMatcher(t2);
        Assert.Single(m2.InvalidRules);
        Assert.False(m2.Matches(Msg(ChatChannel.Say, "A B", "*bad")));
    }

    [Fact]
    public void DisabledAndEmptyRulesIgnored()
    {
        var t = Tab(ChatChannel.Say);
        t.Rules.Add(new FilterRule { Pattern = "raid", Enabled = false });
        t.Rules.Add(new FilterRule { Pattern = "", Mode = RuleMode.Exclude });
        var m = new TabMatcher(t);
        Assert.True(m.Matches(Msg(ChatChannel.Say, "A B", "hello")));
    }

    [Fact]
    public void TellTab_PartnerBothDirections_WithAndWithoutWorld()
    {
        var tab = TabPresets.TellTab("Alice Doe@Phoenix");
        var m = new TabMatcher(tab);
        Assert.True(m.Matches(Msg(ChatChannel.TellIncoming, "Alice Doe", "hey", world: "Phoenix")));
        Assert.True(m.Matches(Msg(ChatChannel.TellOutgoing, "alice doe", "hi back", world: "Phoenix")));
        // world unknown on the message (same world as the player): name decides
        Assert.True(m.Matches(Msg(ChatChannel.TellIncoming, "Alice Doe", "hey")));
        // different world: someone else
        Assert.False(m.Matches(Msg(ChatChannel.TellIncoming, "Alice Doe", "hey", world: "Lich")));
        Assert.False(m.Matches(Msg(ChatChannel.TellIncoming, "Bob Doe", "hey", world: "Phoenix")));
        // not a tell
        Assert.False(m.Matches(Msg(ChatChannel.Say, "Alice Doe", "hey", world: "Phoenix")));

        var sameWorld = new TabMatcher(TabPresets.TellTab("Alice Doe"));
        Assert.True(sameWorld.Matches(Msg(ChatChannel.TellIncoming, "Alice Doe", "hey")));
        Assert.True(sameWorld.Matches(Msg(ChatChannel.TellIncoming, "Alice Doe", "hey", world: "Lich")));
        Assert.False(sameWorld.Matches(Msg(ChatChannel.TellIncoming, "Alice Other", "hey")));
    }

    [Fact]
    public void TellTabDefaults()
    {
        var t = TabPresets.TellTab("Alice Doe@Phoenix");
        Assert.Equal("Alice Doe", t.Name);
        Assert.Equal("Alice Doe@Phoenix", t.TellPartner);
        Assert.Equal("Alice Doe@Phoenix", t.LastTellTarget);
        Assert.Equal(SendChannel.Tell, t.LastSendChannel);
        Assert.Equal(new[] { ChatChannel.TellOutgoing, ChatChannel.TellIncoming, ChatChannel.GmTell }.OrderBy(c => c), t.Channels.OrderBy(c => c));
    }

    [Fact]
    public void PresetChannelSets_Snapshot()
    {
        static string Snap(string key) => string.Join(",", TabPresets.Create(key).Channels.Select(c => (int)c).OrderBy(v => v));

        Assert.Equal("2,3,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,27,28,29,30,32,36,37,56,57,58,60,62,68,69,71,74,80,101,102,103,104,105,106,107",
            Snap(TabPresets.General));
        Assert.Equal("14,32,74", Snap(TabPresets.Party));
        Assert.Equal("15", Snap(TabPresets.Alliance));
        Assert.Equal("14,15,32,74", Snap(TabPresets.Raid));
        Assert.Equal("24,69,70", Snap(TabPresets.FreeCompany));
        Assert.Equal("16,17,18,19,20,21,22,23,37,101,102,103,104,105,106,107", Snap(TabPresets.Linkshells));
        Assert.Equal("12,13,80", Snap(TabPresets.Tells));
        Assert.Equal("2,3,54,55,56,57,58,59,60,62,64,65,66,67,71,72,73,74,75,76,77,78,79", Snap(TabPresets.SystemLoot));
        Assert.Equal("41,42,43,44,45,46,47,48,49", Snap(TabPresets.Combat));
    }

    [Fact]
    public void PresetFlagsAndNames()
    {
        Assert.Equal(SendChannel.Party, TabPresets.Create(TabPresets.Party).LastSendChannel);
        Assert.Equal(SendChannel.FreeCompany, TabPresets.Create(TabPresets.FreeCompany).LastSendChannel);
        Assert.Equal(SendChannel.Ls1, TabPresets.Create(TabPresets.Linkshells).LastSendChannel);
        Assert.Equal(SendChannel.Tell, TabPresets.Create(TabPresets.Tells).LastSendChannel);
        var sys = TabPresets.Create(TabPresets.SystemLoot);
        Assert.False(sys.FoldSpam); Assert.False(sys.CountUnread);
        var cbt = TabPresets.Create(TabPresets.Combat);
        Assert.False(cbt.FoldSpam); Assert.False(cbt.CountUnread); Assert.False(cbt.ShowChannelTag);
        Assert.Equal("Linkshells / CWLS", TabPresets.Create(TabPresets.Linkshells).Name);
        Assert.Equal(TabPresets.Combat, cbt.PresetKey);

        var unknown = TabPresets.Create("nope");
        Assert.Equal("Tab", unknown.Name);
        Assert.Empty(unknown.Channels);
        Assert.Null(unknown.PresetKey);

        var defaults = TabPresets.Defaults();
        Assert.Equal(new[] { "General", "Party", "Free Company", "Linkshells / CWLS", "Tells", "System / Loot" }, defaults.Select(t => t.Name));
        Assert.Equal(defaults.Count, defaults.Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public void CloneIsDeep()
    {
        var t = TabPresets.Create(TabPresets.Party);
        t.Rules.Add(new FilterRule { Pattern = "x" });
        var c = t.Clone();
        c.Channels.Add(ChatChannel.Say);
        c.Rules[0].Pattern = "y";
        Assert.DoesNotContain(ChatChannel.Say, t.Channels);
        Assert.Equal("x", t.Rules[0].Pattern);
        Assert.Equal(t.Id, c.Id);
    }

    [Fact]
    public void CatastrophicRegex_TimesOutAsNoMatch()
    {
        var t = Tab(ChatChannel.Say);
        t.Rules.Add(new FilterRule { Pattern = "^(a+)+$", IsRegex = true });
        var m = new TabMatcher(t);
        var evil = new string('a', 40) + "!";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(m.Matches(Msg(ChatChannel.Say, "A B", evil)));
        Assert.True(sw.ElapsedMilliseconds < 5000);
    }
}
