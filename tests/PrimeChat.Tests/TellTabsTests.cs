// Tell tabs: easy to close, put away when the game session ends unless pinned, made again with their earlier lines at
// the next tell. Names are made up.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class TellTabsTests
{
    private static TabDefinition Tab(string id, params ChatChannel[] ch) =>
        new() { Id = id, Name = id, Channels = new HashSet<ChatChannel>(ch) };

    private static List<string> Feed(ChatStore s, string tab)
    {
        var l = new List<ChatMessage>();
        long v = -1;
        s.CopyFeed(tab, l, ref v);
        return l.Select(m => m.PlainText).ToList();
    }

    private static List<string> All(ChatStore s)
    {
        var l = new List<ChatMessage>();
        s.CopyAll(l);
        return l.Select(m => m.PlainText).ToList();
    }

    private static TabDefinition? TellTabFor(ChatStore s, string partner) =>
        s.TabsSnapshot().Find(t => t.TellPartner != null && TellTarget.SamePerson(t.TellPartner, partner));

    private static ChatMessage In(string who, string world, string text) => Msg(ChatChannel.TellIncoming, who, text, world: world);
    private static ChatMessage Out(string who, string world, string text) => Msg(ChatChannel.TellOutgoing, who, text, world: world, me: true);

    /// <summary>The host's part: tabs the store made go into the saved settings (ChatHost.DrainCreatedTabs).</summary>
    private static void Drain(ChatStore s, List<TabDefinition> settings)
    {
        var made = new List<TabDefinition>();
        if (!s.TryTakeCreatedTabs(made)) return;
        foreach (var t in made) if (settings.Find(x => x.Id == t.Id) == null) settings.Add(t);
    }

    /// <summary>The player closes a tab: the UI removes it from the settings and hands the store the new set.</summary>
    private static void Close(ChatStore s, List<TabDefinition> settings, string id)
    {
        settings.RemoveAll(t => t.Id == id);
        s.SetTabs(settings);
    }

    // ------------------------------------------------------------------ closing

    [Fact]
    public void Closed_tab_is_gone_its_lines_stay_and_the_next_incoming_tell_brings_it_back_with_them_in_order()
    {
        var settings = new List<TabDefinition> { Tab("gen", ChatChannel.Say) };
        var s = new ChatStore(1000, settings, autoTellTabs: true, maxTellTabs: 8);
        s.Add(In("Ann Lee", "Northwind", "1"));
        s.Add(Out("Ann Lee", "Northwind", "2"));
        Drain(s, settings);
        var ann = TellTabFor(s, "Ann Lee@Northwind")!;
        Assert.Equal(new[] { "1", "2" }, Feed(s, ann.Id));

        Close(s, settings, ann.Id);
        Assert.Null(TellTabFor(s, "Ann Lee@Northwind"));
        Assert.Equal(new[] { "1", "2" }, All(s)); // nothing deleted

        s.Add(In("Ann Lee", "Northwind", "3"));
        var again = TellTabFor(s, "Ann Lee@Northwind")!;
        Assert.Equal(new[] { "1", "2", "3" }, Feed(s, again.Id));
        Assert.Equal(1, s.UnreadCount(again.Id)); // only the new line is unread, not the ones read before
    }

    [Fact]
    public void A_tell_you_send_also_brings_a_closed_tab_back_with_the_earlier_lines()
    {
        var settings = new List<TabDefinition> { Tab("gen", ChatChannel.Say) };
        var s = new ChatStore(1000, settings);
        s.Add(In("Bo Ray", "Northwind", "a"));
        Drain(s, settings);
        Close(s, settings, TellTabFor(s, "Bo Ray@Northwind")!.Id);

        s.Add(Out("Bo Ray", "Northwind", "b"));
        var again = TellTabFor(s, "Bo Ray@Northwind")!;
        Assert.Equal(new[] { "a", "b" }, Feed(s, again.Id));
        Assert.Equal(0, s.UnreadCount(again.Id));
    }

    [Fact]
    public void Lines_only_the_closed_tab_showed_are_kept_against_later_spam()
    {
        // No other tab shows tells: while the tab is closed its lines sit in the "no tab" log. Made again, the tab takes
        // them back into the main log, so a fight's worth of lines no tab shows cannot push them out afterwards.
        var settings = new List<TabDefinition> { Tab("gen", ChatChannel.Say) };
        var s = new ChatStore(1000, settings, autoTellTabs: false);
        s.Add(In("Cy Moe", "Northwind", "early"));
        s.AutoTellTabs = true;
        s.Add(In("Cy Moe", "Northwind", "later"));
        var cy = TellTabFor(s, "Cy Moe@Northwind")!;
        Assert.Equal(new[] { "early", "later" }, Feed(s, cy.Id));

        for (var i = 0; i < s.UnroutedCapacity * 2; i++) s.Add(Msg(ChatChannel.Damage, "", "hit " + i));
        Assert.Contains("early", All(s));
        settings.Add(cy);
        s.SetTabs(settings); // a later settings change rebuilds the tab from the logs
        Assert.Equal(new[] { "early", "later" }, Feed(s, cy.Id));
    }

    // ------------------------------------------------------------------ the end of a session

    [Fact]
    public void Session_end_puts_away_unpinned_tell_tabs_and_keeps_pinned_ones_and_normal_tabs()
    {
        var shared = Tab("tells", ChatChannel.TellIncoming, ChatChannel.TellOutgoing);
        var ann = TabPresets.TellTab("Ann Lee@Northwind");
        var bo = TabPresets.TellTab("Bo Ray@Northwind");
        bo.Pinned = true;
        var tabs = new List<TabDefinition> { Tab("gen", ChatChannel.Say), shared, ann, bo };
        var hiddenList = new List<TabDefinition>();

        Assert.Equal(1, TellTabs.EndSession(tabs, hiddenList));
        Assert.Equal(new[] { "gen", "tells", bo.Id }, tabs.Select(t => t.Id));
        Assert.True(tabs[2].Clone().Pinned); // a pin survives the copies the store and the settings window make
        Assert.Equal(0, TellTabs.EndSession(tabs, hiddenList));
        Assert.Equal(0, TellTabs.EndSession(null, hiddenList));
    }

    [Fact]
    public void Next_session_a_tell_brings_the_tab_back_with_the_restored_history_in_order()
    {
        // session 1
        var settings = new List<TabDefinition> { Tab("gen", ChatChannel.Say) };
        var s1 = new ChatStore(1000, settings);
        s1.Add(In("Ann Lee", "Northwind", "s1-a"));
        s1.Add(Out("Ann Lee", "Northwind", "s1-b"));
        s1.Add(In("Bo Ray", "Northwind", "s1-c"));
        Drain(s1, settings);
        TellTabFor(s1, "Bo Ray@Northwind")!.Pinned = true; // a snapshot copy: pin the saved one
        settings.Find(t => t.TellPartner == "Bo Ray@Northwind")!.Pinned = true;
        var saved = new List<ChatMessage>();
        s1.CopyAll(saved);
        var history = saved.Select(m => Msg(m.Channel, m.SenderName, m.PlainText, m.Time, world: m.SenderWorld, me: m.FromLocalPlayer)).ToList();

        // logout / game closed
        var hiddenTabs = new List<TabDefinition>();
        Assert.Equal(1, TellTabs.EndSession(settings, hiddenTabs));

        // session 2: the store starts from the saved tabs, history is restored, then Ann sends a tell
        var s2 = new ChatStore(1000, settings, hiddenTellTabs: hiddenTabs);
        Assert.Null(TellTabFor(s2, "Ann Lee@Northwind"));
        Assert.True(TellTabFor(s2, "Bo Ray@Northwind")!.Pinned);
        s2.AddHistory(history);
        s2.Add(In("Ann Lee", "Northwind", "s2-a"));
        var ann = TellTabFor(s2, "Ann Lee@Northwind")!;
        Assert.Equal(new[] { "s1-a", "s1-b", "s2-a" }, Feed(s2, ann.Id));
        Assert.Equal(new[] { "s1-c" }, Feed(s2, TellTabFor(s2, "Bo Ray@Northwind")!.Id));
    }

    [Fact]
    public void A_tab_made_while_history_is_being_restored_still_gets_the_restored_lines_once()
    {
        var s = new ChatStore(1000, new[] { Tab("gen", ChatChannel.Say) });
        s.Add(In("Ann Lee", "Northwind", "now")); // the tab exists before the restore splices in
        s.AddHistory(new[] { In("Ann Lee", "Northwind", "old") });
        Assert.Equal(new[] { "old", "now" }, Feed(s, TellTabFor(s, "Ann Lee@Northwind")!.Id));
    }

    // ------------------------------------------------------------------ the cap and namesakes

    [Fact]
    public void The_cap_holds_across_closing_and_reopening()
    {
        var settings = new List<TabDefinition> { Tab("gen", ChatChannel.Say) };
        var s = new ChatStore(1000, settings, autoTellTabs: true, maxTellTabs: 2);
        s.Add(In("Ann Lee", "Northwind", "a1"));
        s.Add(In("Bo Ray", "Northwind", "b1"));
        Drain(s, settings);
        Close(s, settings, TellTabFor(s, "Ann Lee@Northwind")!.Id);

        s.Add(In("Cy Moe", "Northwind", "c1")); // takes the free place
        Drain(s, settings);
        s.Add(In("Ann Lee", "Northwind", "a2")); // full again: refused, the line is kept
        Assert.Null(TellTabFor(s, "Ann Lee@Northwind"));
        Assert.Equal(1, s.TellTabsRefused);
        Assert.Equal(2, s.TabsSnapshot().Count(t => t.TellPartner != null));

        Close(s, settings, TellTabFor(s, "Bo Ray@Northwind")!.Id);
        s.Add(In("Ann Lee", "Northwind", "a3"));
        Assert.Equal(new[] { "a1", "a2", "a3" }, Feed(s, TellTabFor(s, "Ann Lee@Northwind")!.Id));
        Assert.Equal(2, s.TabsSnapshot().Count(t => t.TellPartner != null));
    }

    [Fact]
    public void Namesakes_on_two_worlds_stay_two_tabs_also_when_made_again()
    {
        var settings = new List<TabDefinition> { Tab("gen", ChatChannel.Say) };
        var s = new ChatStore(1000, settings);
        s.Add(In("Ann Lee", "Northwind", "from northwind"));
        s.Add(In("Ann Lee", "Southmere", "from southmere"));
        Drain(s, settings);
        var tells = s.TabsSnapshot().Where(t => t.TellPartner != null).ToList();
        Assert.Equal(new[] { "Ann Lee@Northwind", "Ann Lee@Southmere" }, tells.Select(t => t.TellPartner));

        foreach (var t in tells) Close(s, settings, t.Id);
        Assert.Equal(1, TellTabs.EndSession(new List<TabDefinition> { TabPresets.TellTab("Ann Lee@Southmere") }, new List<TabDefinition>()));
        s.Add(Out("Ann Lee", "Southmere", "to southmere"));
        s.Add(In("Ann Lee", "Northwind", "northwind again"));
        Assert.Equal(new[] { "from southmere", "to southmere" }, Feed(s, TellTabFor(s, "Ann Lee@Southmere")!.Id));
        Assert.Equal(new[] { "from northwind", "northwind again" }, Feed(s, TellTabFor(s, "Ann Lee@Northwind")!.Id));
    }

    [Fact]
    public void Pinning_does_not_rebuild_or_empty_the_tab()
    {
        var settings = new List<TabDefinition> { Tab("gen", ChatChannel.Say) };
        var s = new ChatStore(1000, settings);
        s.Add(In("Ann Lee", "Northwind", "x"));
        Drain(s, settings);
        var ann = settings.Find(t => t.TellPartner != null)!;
        var before = s.FeedVersion(ann.Id);
        Assert.True(ann.SameRouting(ann.Clone()));
        ann.Pinned = true;
        s.SetTabs(settings);
        Assert.Equal(new[] { "x" }, Feed(s, ann.Id));
        Assert.True(TellTabFor(s, "Ann Lee@Northwind")!.Pinned);
        Assert.NotEqual(0, before);
    }

    // ------------------------------------------------------------------ edges and notes

    [Fact]
    public void Putting_away_never_leaves_the_window_without_a_tab()
    {
        var tabs = new List<TabDefinition> { TabPresets.TellTab("Ann Lee@Northwind") };
        var hiddenList = new List<TabDefinition>();
        Assert.Equal(1, TellTabs.EndSession(tabs, hiddenList));
        Assert.Equal(TabPresets.Defaults().Select(t => t.Name), tabs.Select(t => t.Name));
        Assert.DoesNotContain(tabs, t => t.TellPartner != null);
    }

    [Fact]
    public void Notes_name_the_person_without_the_world_and_say_the_tab_comes_back()
    {
        Assert.Equal("", TellTabs.PutAwayNote(0));
        Assert.StartsWith("1 tell tab from your last session is hidden.", TellTabs.PutAwayNote(1));
        Assert.StartsWith("3 tell tabs from your last session are hidden.", TellTabs.PutAwayNote(3));
        Assert.Contains("Pin a tab", TellTabs.PutAwayNote(2));
        var closed = TellTabs.ClosedNote("Ann Lee@Northwind");
        Assert.Contains("Ann Lee", closed);
        Assert.DoesNotContain("Northwind", closed);
        Assert.Contains("comes back as you left it at the next tell with them", closed);
        Assert.False(TellTabs.IsPerPerson(TabPresets.Create(TabPresets.Tells)));
        Assert.True(TellTabs.EndsWithSession(TabPresets.TellTab("Bo Ray")));
    }

    // ------------------------------------------------------------------ wiring (the game side is not unit-testable)

    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

    [Fact]
    public void Every_close_control_goes_through_one_close_path()
    {
        Assert.Contains("if (closeId != null) ui.CloseTellTab(closeId);", Src("UI/TabBar.cs"));
        Assert.Contains("ui.CloseTellTab(tab.Id); ImGui.CloseCurrentPopup();", Src("UI/TabBar.cs"));
        Assert.Contains("ui.SetPinned(tab.Id, pinned)", Src("UI/TabBar.cs"));
        Assert.Contains("SecondaryButton(\"Close tell tab\")) { ui.CloseTellTab(tab.Id); return; }", Src("UI/SettingsWindow.cs"));
        Assert.Contains("ImGui.IsKeyPressed(ImGuiKey.W, false)) ui.CloseCurrentTellTab();", Src("UI/ChatWindow.cs"));
        Assert.Contains("if (Has(p, GamepadButtons.R2)) ui.CloseCurrentTellTab(pad: true);", Src("UI/PadNav.cs"));
        Assert.Contains("R2 close tell tab", Src("UI/PadNav.cs")); // the controller hints say it
    }

    [Fact]
    public void The_session_ends_at_logout_and_at_a_start_on_the_title_screen()
    {
        var host = Src("Game/ChatHost.cs");
        var logout = host.Substring(host.IndexOf("private void OnLogout(", StringComparison.Ordinal));
        logout = logout.Substring(0, logout.IndexOf("catch", StringComparison.Ordinal));
        Assert.Contains("EndTellSession();", logout);
        Assert.Contains("var n = TellTabs.EndSession(Settings.Tabs, Settings.HiddenTellTabs);", host);
        Assert.Contains("SettingsChanged(tabsChanged: true);", host);

        var plugin = Src("Plugin.cs");
        Assert.Contains("putAway = TellTabs.AtPluginStart(Svc.ClientState.IsLoggedIn, s.Tabs, s.HiddenTellTabs);", plugin);
        Assert.True(plugin.IndexOf("putAway = TellTabs.AtPluginStart", StringComparison.Ordinal)
                    < plugin.IndexOf("Store = new ChatStore(", StringComparison.Ordinal)); // before the store sees the tabs
    }
}
