// 0.2.1 review fix (tell tabs N3): the three test gaps the planted faults showed (pinning rebuild, the real Tell preset,
// a logged-in reload). Made-up names only.
using PrimeChat.Core;
using Xunit;
using static TellTabsHideTests;

public class TellTabsGapTests
{
    [Fact]
    public void A_reload_while_logged_in_hides_nothing_and_the_plugin_asks_only_through_AtPluginStart()
    {
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say), TabPresets.TellTab("Ann Lee@Northwind") };
        var hidden = new List<TabDefinition>();
        Assert.Equal(0, TellTabs.AtPluginStart(loggedIn: true, shown, hidden));
        Assert.Equal(2, shown.Count);
        Assert.Empty(hidden);

        var plugin = TestSource.Read("Plugin.cs");
        Assert.Equal(1, Count(plugin, "TellTabs.AtPluginStart(Svc.ClientState.IsLoggedIn,"));
        Assert.Equal(0, Count(plugin, "TellTabs.EndSession("));
        Assert.Equal(0, Count(plugin, "TellTabs.Hide("));
    }



    [Fact]
    public void Pin_hidden_and_place_are_never_routing_so_pinning_never_rebuilds_a_tab()
    {
        var a = TabPresets.TellTab("Ann Lee@Northwind");
        var b = a.Clone();
        b.Pinned = true;
        b.Hidden = true;
        b.HiddenAt = 4;
        b.Name = "Ann";
        Assert.True(a.SameRouting(b));

        // In the store a pin keeps the compiled matcher and the feed; a rebuild would compile a new matcher and re-match
        // both logs. Seen from outside: the tab's list of invalid rules is the same object (an exclude rule with a broken
        // pattern gives the matcher its own list; it never matches, so the line still shows).
        a.Rules.Add(new FilterRule { Mode = RuleMode.Exclude, IsRegex = true, Pattern = "(" });
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say), a };
        var s = new ChatStore(1000, shown);
        s.Add(In("Ann Lee", "Northwind", "x"));
        var rulesBefore = s.InvalidRules(a.Id);
        Assert.Single(rulesBefore);
        a.Pinned = true;
        s.SetTabs(shown);
        Assert.Same(rulesBefore, s.InvalidRules(a.Id));
        Assert.Equal(new[] { "x" }, Feed(s, a.Id));
    }

    [Fact]
    public void The_real_shared_Tell_preset_tab_stays_at_the_end_of_a_session()
    {
        var shared = TabPresets.Create(TabPresets.Tells);
        var shown = new List<TabDefinition> { TabPresets.Create(TabPresets.General), shared, TabPresets.TellTab("Ann Lee@Northwind") };
        var hidden = new List<TabDefinition>();
        Assert.Equal(1, TellTabs.EndSession(shown, hidden));
        Assert.Contains(shared, shown);
        Assert.DoesNotContain(shared, hidden);
        Assert.Equal(0, TellTabs.EndSession(new List<TabDefinition> { shared }, hidden));
    }
}
