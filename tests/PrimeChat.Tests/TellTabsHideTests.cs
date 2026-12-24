// 0.2.1 review fixes for tell tabs (brief 58): a closed or put-away tell tab HIDES and REAPPEARS as it was; the note is
// seen; "Close all" spares pinned tabs; a typed line never moves to another person; never zero tabs. Made-up names and
// worlds only.
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class TellTabsHideTests
{
    internal static TabDefinition Tab(string id, params ChatChannel[] ch) =>
        new() { Id = id, Name = id, Channels = new HashSet<ChatChannel>(ch) };

    internal static ChatMessage In(string who, string world, string text) => Msg(ChatChannel.TellIncoming, who, text, world: world);
    internal static ChatMessage Out(string who, string world, string text) => Msg(ChatChannel.TellOutgoing, who, text, world: world, me: true);

    internal static List<string> Feed(ChatStore s, string tab)
    {
        var l = new List<ChatMessage>();
        long v = -1;
        s.CopyFeed(tab, l, ref v);
        return l.Select(m => m.PlainText).ToList();
    }

    internal static TabDefinition? Shown(ChatStore s, string partner) =>
        s.TabsSnapshot().Find(t => t.TellPartner != null && TellTarget.SamePerson(t.TellPartner, partner));

    /// <summary>ChatHost.DrainCreatedTabs: a tab the store showed again moves back from the saved hidden list to its place;
    /// a new one is added at the end.</summary>
    internal static void Drain(ChatStore s, List<TabDefinition> shown, List<TabDefinition> hidden)
    {
        var made = new List<TabDefinition>();
        if (!s.TryTakeCreatedTabs(made)) return;
        TellTabs.TakeBack(shown, hidden, made); // the same call as ChatHost.DrainCreatedTabs
    }

    /// <summary>The end of a session as ChatHost does it: hide, then hand the store both lists.</summary>
    internal static int Logout(ChatStore s, List<TabDefinition> shown, List<TabDefinition> hidden)
    {
        var n = TellTabs.EndSession(shown, hidden);
        s.SetTabs(shown, hidden);
        return n;
    }

    // ------------------------------------------------------------------ M2 + S2: hide and reappear as it was

    [Fact]
    public void A_hand_opened_tab_comes_back_at_the_next_tell_with_auto_tell_tabs_off()
    {
        var hidden = new List<TabDefinition>();
        var ann = TabPresets.TellTab("Ann Lee@Northwind"); // "Open tell tab" by hand
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say), ann };
        var s = new ChatStore(1000, shown, autoTellTabs: false, maxTellTabs: 8, hiddenTellTabs: hidden);
        s.Add(In("Ann Lee", "Northwind", "1"));

        Assert.Equal(1, Logout(s, shown, hidden));
        Assert.Null(Shown(s, "Ann Lee@Northwind"));
        Assert.Single(hidden);

        s.Add(In("Ann Lee", "Northwind", "2"));
        var back = Shown(s, "Ann Lee@Northwind")!;
        Assert.Equal(ann.Id, back.Id);
        Assert.Equal(new[] { "1", "2" }, Feed(s, back.Id));
        Drain(s, shown, hidden);
        Assert.Equal(new[] { "gen", ann.Id }, shown.Select(t => t.Id));
        Assert.Empty(hidden);
        Assert.False(shown[1].Hidden);
    }

    [Fact]
    public void A_hidden_tab_comes_back_with_its_name_options_rules_place_and_id()
    {
        var hidden = new List<TabDefinition>();
        var ann = TabPresets.TellTab("Ann Lee@Northwind");
        ann.Name = "Bestie";
        ann.FoldSpam = false;
        ann.CountUnread = false;
        ann.Rules.Add(new FilterRule { Field = RuleField.Text, Mode = RuleMode.Exclude, Pattern = "spoiler" });
        var shown = new List<TabDefinition> { ann, Tab("gen", ChatChannel.Say), Tab("party", ChatChannel.Party) }; // moved first
        var s = new ChatStore(1000, shown, hiddenTellTabs: hidden);
        s.Add(In("Ann Lee", "Northwind", "hello"));

        Logout(s, shown, hidden);
        Assert.Equal(new[] { "gen", "party" }, shown.Select(t => t.Id));
        s.Add(In("Ann Lee", "Northwind", "spoiler alert"));
        s.Add(In("Ann Lee", "Northwind", "back again"));

        var back = s.TabsSnapshot();
        Assert.Equal(ann.Id, back[0].Id); // first again, as the player put it
        Assert.Equal("Bestie", back[0].Name);
        Assert.False(back[0].FoldSpam);
        Assert.False(back[0].CountUnread);
        Assert.Single(back[0].Rules);
        Assert.Equal(new[] { "hello", "back again" }, Feed(s, ann.Id)); // its rule still applies
        Drain(s, shown, hidden);
        Assert.Equal(new[] { ann.Id, "gen", "party" }, shown.Select(t => t.Id));
        Assert.Equal("Bestie", shown[0].Name);
    }

    [Fact]
    public void A_closed_tab_also_hides_and_comes_back_as_it_was_at_a_tell_you_send()
    {
        var hidden = new List<TabDefinition>();
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say) };
        var s = new ChatStore(1000, shown, hiddenTellTabs: hidden);
        s.Add(In("Bo Ray", "Northwind", "a"));
        Drain(s, shown, hidden);
        var bo = shown[1];
        bo.Name = "Bo";
        s.SetTabs(shown, hidden);

        Assert.Same(bo, TellTabs.Hide(shown, hidden, bo.Id)); // the ×, the menu, Ctrl+W, R2, the settings
        s.SetTabs(shown, hidden);
        Assert.Null(Shown(s, "Bo Ray@Northwind"));

        s.Add(Out("Bo Ray", "Northwind", "b"));
        var back = Shown(s, "Bo Ray@Northwind")!;
        Assert.Equal(bo.Id, back.Id);
        Assert.Equal("Bo", back.Name);
        Assert.Equal(new[] { "a", "b" }, Feed(s, bo.Id));
        Assert.Equal(0, s.UnreadCount(bo.Id));
    }

    [Fact]
    public void Opening_a_hidden_persons_tab_by_hand_shows_the_hidden_one()
    {
        var hidden = new List<TabDefinition>();
        var ann = TabPresets.TellTab("Ann Lee@Northwind");
        ann.Name = "Ann (crafter)";
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say), ann };
        TellTabs.EndSession(shown, hidden);
        Assert.Null(TellTabs.Show(shown, hidden, null, "Ann Lee"));
        var back = TellTabs.Show(shown, hidden, null, "Ann Lee@Northwind")!; // ChatUi.OpenTellTab
        Assert.Equal(ann.Id, back.Id);
        Assert.Equal("Ann (crafter)", back.Name);
        Assert.Equal(1, shown.IndexOf(back));
        Assert.Null(TellTabs.Show(shown, hidden, null, "Ann Lee"));
        Assert.Contains("TellTabs.Show(tabs, s.HiddenTellTabs, null, partner)", TestSource.Body(TestSource.Read("UI", "ChatUi.cs"), "internal void OpenTellTab("));
    }

    [Fact]
    public void The_cap_counts_shown_tabs_only_and_a_hidden_tab_waits_for_room()
    {
        var hidden = new List<TabDefinition>();
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say) };
        foreach (var p in new[] { "Ann Lee@Northwind", "Bo Ray@Northwind", "Cy Moe@Northwind" }) shown.Add(TabPresets.TellTab(p));
        var s = new ChatStore(1000, shown, autoTellTabs: true, maxTellTabs: 2, hiddenTellTabs: hidden);
        Logout(s, shown, hidden);
        Assert.Equal(3, hidden.Count);
        Assert.Equal(0, TellTabs.CountShown(shown));

        s.Add(In("Dee Fox", "Northwind", "d")); // three hidden tabs do not use up the cap
        s.Add(In("Eve Ash", "Southmere", "e"));
        Drain(s, shown, hidden);
        Assert.Equal(2, TellTabs.CountShown(shown));

        s.Add(In("Ann Lee", "Northwind", "a1")); // two shown: Ann's tab stays hidden, the line is kept
        Assert.Null(Shown(s, "Ann Lee@Northwind"));
        Assert.Equal(1, s.TellTabsRefused);
        Assert.Equal(3, s.HiddenTellTabsSnapshot().Count);

        TellTabs.Hide(shown, hidden, shown.Find(t => t.TellPartner == "Dee Fox@Northwind")!.Id);
        s.SetTabs(shown, hidden);
        s.Add(In("Ann Lee", "Northwind", "a2"));
        var ann = Shown(s, "Ann Lee@Northwind")!;
        Assert.Equal(new[] { "a1", "a2" }, Feed(s, ann.Id));
        Assert.Equal(2, s.TabsSnapshot().Count(TellTabs.IsPerPerson));
    }

    [Fact]
    public void Tabs_saved_by_0200_are_hidden_whole_at_the_first_start_never_lost()
    {
        // what 0.2.0.0 wrote: tell tabs in Tabs, no hidden list, no Hidden or HiddenAt fields
        const string v4 = "{\"Tabs\":[{\"Id\":\"g1\",\"Name\":\"General\",\"Channels\":[10]},"
            + "{\"Id\":\"t1\",\"Name\":\"My mentor\",\"TellPartner\":\"Ann Lee@Northwind\",\"Channels\":[12,13],\"FoldSpam\":false,"
            + "\"Rules\":[{\"Pattern\":\"hi\",\"Mode\":0}]},"
            + "{\"Id\":\"t2\",\"Name\":\"Bo Ray\",\"TellPartner\":\"Bo Ray@Southmere\",\"Channels\":[12,13]}]}";
        var json = new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace };
        var s = JsonConvert.DeserializeObject<ChatSettings>(v4, json)!;
        Assert.False(TellTabs.Normalise(s.Tabs, s.HiddenTellTabs)); // loads unchanged

        Assert.Equal(2, TellTabs.AtPluginStart(loggedIn: false, s.Tabs, s.HiddenTellTabs));
        Assert.Equal(new[] { "g1" }, s.Tabs.Select(t => t.Id));

        var again = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(s), json)!; // saved and loaded
        Assert.False(TellTabs.Normalise(again.Tabs, again.HiddenTellTabs));
        var mentor = again.HiddenTellTabs.Single(t => t.Id == "t1");
        Assert.True(mentor.Hidden);
        Assert.Equal(1, mentor.HiddenAt);
        Assert.Equal("My mentor", mentor.Name);
        Assert.False(mentor.FoldSpam);
        Assert.Equal("hi", mentor.Rules.Single().Pattern);
        Assert.Equal(2, again.HiddenTellTabs.Single(t => t.Id == "t2").HiddenAt);
    }
    // ------------------------------------------------------------------ S1: "Close all tell tabs"

    [Fact]
    public void Close_all_hides_unpinned_tell_tabs_keeps_pinned_ones_and_says_where_they_went()
    {
        var pinned = TabPresets.TellTab("Ann Lee@Northwind");
        pinned.Pinned = true;
        var shown = new List<TabDefinition> { pinned, TabPresets.TellTab("Bo Ray@Northwind"), TabPresets.TellTab("Cy Moe@Northwind") };
        var hidden = new List<TabDefinition>();
        Assert.Equal(2, TellTabs.EndSession(shown, hidden));
        Assert.Equal(new[] { pinned.Id }, shown.Select(t => t.Id)); // the pinned tab is never hidden, and the row is not empty
        Assert.Equal(2, hidden.Count);
        Assert.Equal("2 tell tabs hidden. Each comes back as you left it at the next tell with that person. The pinned one stays.",
            TellTabs.ClosedAllNote(2, 1));
        Assert.StartsWith("Only pinned tell tabs are open.", TellTabs.ClosedAllNote(0, 1));

        var body = TestSource.Body(TestSource.Read("UI", "ChatUi.cs"), "internal void CloseAllTellTabs(");
        Assert.Contains("TellTabs.EndSession(s.Tabs, s.HiddenTellTabs)", body);
        Assert.Contains("TellTabs.ClosedAllNote(", body);
        Assert.DoesNotContain("RemoveAll", body);
    }

    // ------------------------------------------------------------------ N4: never zero tabs; the shown predicate

    [Fact]
    public void Closing_the_last_tab_of_a_row_of_tell_tabs_leaves_the_default_tabs()
    {
        var ann = TabPresets.TellTab("Ann Lee@Northwind");
        var shown = new List<TabDefinition> { ann };
        var hidden = new List<TabDefinition>();
        Assert.NotNull(TellTabs.Hide(shown, hidden, ann.Id));
        Assert.Equal(TabPresets.Defaults().Select(t => t.Name), shown.Select(t => t.Name));
        Assert.Null(TellTabs.Hide(shown, hidden, shown[0].Id)); // not a tell tab: never hidden
        Assert.Null(TellTabs.Hide(shown, hidden, "nope"));
    }

    [Fact]
    public void IsShown_is_false_for_a_hidden_tab_and_the_store_never_shows_one()
    {
        var ann = TabPresets.TellTab("Ann Lee@Northwind");
        Assert.True(TellTabs.IsShown(ann));
        Assert.False(TellTabs.IsShown(null));
        ann.Hidden = true;
        Assert.False(TellTabs.IsShown(ann));
        var s = new ChatStore(1000, new[] { Tab("gen", ChatChannel.Say), ann });
        Assert.Equal(new[] { "gen" }, s.TabsSnapshot().Select(t => t.Id));
        Assert.Equal(0, TellTabs.CountShown(new[] { ann }));
    }

    [Fact]
    public void Loading_moves_a_hidden_tab_out_of_the_row_and_drops_a_hidden_twin_of_a_shown_tab()
    {
        var a = TabPresets.TellTab("Ann Lee@Northwind");
        a.Hidden = true;
        var bShown = TabPresets.TellTab("Bo Ray@Northwind");
        var bHidden = TabPresets.TellTab("Bo Ray@Northwind");
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say), a, bShown };
        var hidden = new List<TabDefinition> { bHidden };
        Assert.True(TellTabs.Normalise(shown, hidden));
        Assert.Equal(new[] { "gen", bShown.Id }, shown.Select(t => t.Id));
        Assert.Equal(new[] { a.Id }, hidden.Select(t => t.Id));
    }

    [Fact]
    public void The_hidden_list_drops_only_plain_tabs_past_its_limit()
    {
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say) };
        var hidden = new List<TabDefinition>();
        var edited = TabPresets.TellTab("Zed Old@Northwind");
        edited.Name = "Zed (friend)";
        shown.Add(edited);
        TellTabs.EndSession(shown, hidden); // the oldest hidden tab, edited by the player
        for (var i = 0; i < TellTabs.MaxHidden + 5; i++)
        {
            shown.Add(TabPresets.TellTab("Pat Num" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "@Northwind"));
            TellTabs.EndSession(shown, hidden);
        }
        Assert.Equal(TellTabs.MaxHidden, hidden.Count);
        Assert.Contains(hidden, t => t.Id == edited.Id);
        Assert.DoesNotContain(hidden, t => t.TellPartner == "Pat Num0@Northwind");
    }

    internal static int Count(string s, string what)
    {
        var n = 0;
        for (var i = s.IndexOf(what, StringComparison.Ordinal); i >= 0; i = s.IndexOf(what, i + what.Length, StringComparison.Ordinal)) n++;
        return n;
    }
    // ------------------------------------------------------------------ the game-side drain (refuter A, S1: PB1)

    [Fact]
    public void The_saved_row_takes_a_tab_back_at_its_old_place_and_drops_its_hidden_twin()
    {
        var ann = TabPresets.TellTab("Ann Lee@Northwind");
        ann.Name = "Bestie";
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say), ann, Tab("party", ChatChannel.Party) };
        var hidden = new List<TabDefinition>();
        var s = new ChatStore(1000, shown, hiddenTellTabs: hidden);
        TellTabs.Hide(shown, hidden, ann.Id);
        s.SetTabs(shown, hidden);
        s.Add(In("Ann Lee", "Northwind", "back")); // the store shows the same qualified partner again
        var made = new List<TabDefinition>();
        Assert.True(s.TryTakeCreatedTabs(made));

        Assert.True(TellTabs.TakeBack(shown, hidden, made));
        Assert.Equal(new[] { "gen", ann.Id, "party" }, shown.Select(t => t.Id)); // its old place, not the end
        Assert.Same(ann, shown[1]); // the saved tab itself, as it was
        Assert.Equal("Bestie", shown[1].Name);
        Assert.Equal("Ann Lee@Northwind", shown[1].TellPartner);
        Assert.False(shown[1].Hidden);
        Assert.Empty(hidden); // no twin left behind

        // a brand-new tab goes to the end; a saved tab without a world learns it; nothing new changes nothing
        var bo = TabPresets.TellTab("Bo Ray@Eastmarch");
        Assert.True(TellTabs.TakeBack(shown, hidden, new[] { bo }));
        Assert.Same(bo, shown[^1]);
        var cy = TabPresets.TellTab("Cy Dale");
        shown.Add(cy);
        var learned = cy.Clone();
        learned.TellPartner = "Cy Dale@Westfall";
        Assert.True(TellTabs.TakeBack(shown, hidden, new[] { learned }));
        Assert.Equal("Cy Dale@Westfall", cy.TellPartner);
        Assert.False(TellTabs.TakeBack(shown, hidden, new[] { learned }));

        // the game side makes exactly this call
        var drain = TestSource.Body(TestSource.Read("Game", "ChatHost.cs"), "private void DrainCreatedTabs()");
        Assert.Contains("if (!TellTabs.TakeBack(Settings.Tabs, Settings.HiddenTellTabs, createdTabs)) return;", drain);
        Assert.DoesNotContain("Tabs.Add(", drain);
    }
}
