// The desktop window's close and pin for tell tabs: chosen by the Core picker (which tab, which action, which tab after),
// asked for on the window's thread and done on the framework thread by the chat window's own path. Names and worlds are
// made up.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class DesktopTellTabsTests
{
    private static readonly DesktopTabAction CloseA = new(DesktopTabActionKind.Close, "a");

    /// <summary>The host's part: tabs the store made, or showed again, go into the saved settings (ChatHost.DrainCreatedTabs).</summary>
    private static void TakeMade(ChatStore s, List<TabDefinition> settings, List<TabDefinition>? hidden = null)
    {
        var made = new List<TabDefinition>();
        if (!s.TryTakeCreatedTabs(made)) return;
        TellTabs.TakeBack(settings, hidden ?? new List<TabDefinition>(), made); // the call ChatHost makes
    }

    private static TabDefinition Normal(string id) => new() { Id = id, Name = id, Channels = new HashSet<ChatChannel> { ChatChannel.Say } };

    private static TabDefinition Tell(string id, string partner, bool pinned = false)
    {
        var t = TabPresets.TellTab(partner);
        t.Id = id;
        t.Pinned = pinned;
        return t;
    }

    /// <summary>A picker that has read these tabs and shows <paramref name="shown"/>.</summary>
    private static DesktopTabPicker Picker(string shown, params TabDefinition[] tabs)
    {
        var p = new DesktopTabPicker(shown);
        p.Read(tabs, 0, false);
        Assert.Equal(shown, p.ShownId);
        return p;
    }

    private static List<TabDefinition> Without(IReadOnlyList<TabDefinition> tabs, string id) => tabs.Where(t => t.Id != id).ToList();

    // ------------------------------------------------------------------ the queue

    [Fact]
    public void Actions_are_done_in_order_on_the_draining_thread_and_busy_until_done()
    {
        var q = new DesktopTabActions();
        Assert.False(q.Busy);
        Assert.True(q.TryQueue(new DesktopTabAction(DesktopTabActionKind.Pin, "a")));
        Assert.True(q.TryQueue(CloseA));
        Assert.True(q.Busy);
        var seen = new List<string>();
        var busyWhileDoing = new List<bool>();
        Assert.Equal(2, q.Drain(a => { seen.Add(a.Kind + ":" + a.TabId); busyWhileDoing.Add(q.Busy); }));
        Assert.Equal(new[] { "Pin:a", "Close:a" }, seen);
        Assert.Equal(new[] { true, true }, busyWhileDoing); // the window waits until ChatUi has done it, not just taken it
        Assert.False(q.Busy);
        Assert.Equal(0, q.Drain(_ => throw new InvalidOperationException("nothing waits")));
    }

    [Fact]
    public void The_queue_is_bounded_and_an_error_is_reported_once_without_stopping_the_rest()
    {
        var q = new DesktopTabActions();
        Assert.False(q.TryQueue(new DesktopTabAction(DesktopTabActionKind.Close, "")));
        for (var i = 0; i < DesktopTabActions.Max; i++) Assert.True(q.TryQueue(new DesktopTabAction(DesktopTabActionKind.Close, "t" + i)));
        Assert.False(q.TryQueue(CloseA));
        var done = 0;
        var reported = new List<string>();
        Assert.Equal(DesktopTabActions.Max, q.Drain(
            a => { if (a.TabId is "t0" or "t3") throw new InvalidOperationException("gone"); done++; },
            (a, ex) => reported.Add(a.TabId + ":" + ex.Message)));
        Assert.Equal(DesktopTabActions.Max - 2, done);
        Assert.Equal(new[] { "t0:gone" }, reported); // one log line, not one per failing click
        Assert.Equal(2, q.Errors);
        Assert.True(q.TryQueue(new DesktopTabAction(DesktopTabActionKind.Pin, "t5")));
        q.Drain(_ => throw new InvalidOperationException("again"), (a, ex) => reported.Add("later"));
        Assert.Single(reported);
        Assert.Equal(3, q.Errors);
        Assert.True(q.TryQueue(CloseA));
        q.Clear();
        Assert.False(q.Busy);
        Assert.Equal(0, q.Drain(_ => { }));
    }

    // ------------------------------------------------------------------ which tab, which action, which tab after

    [Fact]
    public void Ctrl_W_closes_the_tell_tab_on_screen_once_per_press_and_a_held_key_closes_nothing_more()
    {
        var p = Picker("ann", Tell("bo", "Bo Ray@Southmere"), Normal("gen"), Tell("ann", "Ann Lee@Northwind"));
        var first = p.CloseKeyDown(false);
        Assert.Equal(new DesktopTabAction(DesktopTabActionKind.Close, "ann"), first.Action);
        Assert.Equal(TellTabs.ClosedNote("Ann Lee@Northwind"), first.Status);
        Assert.DoesNotContain("Northwind", first.Status);
        for (var i = 0; i < 5; i++) Assert.Equal(DesktopTabPlan.None, p.CloseKeyDown(false)); // key repeats while held
        p.CloseKeyUp();
        Assert.NotNull(p.CloseKeyDown(false).Action); // a new press counts again
    }

    [Fact]
    public void Ctrl_W_closes_nothing_while_the_input_box_holds_a_line()
    {
        // after a close the window shows another tab, and a typed line would follow its channel or person
        var p = Picker("bo", Normal("gen"), Tell("ann", "Ann Lee"), Tell("bo", "Bo Ray"));
        var q = new DesktopTabActions();
        var typed = p.CloseKeyDown(DesktopTabs.HasDraft("see you at the gate"));
        Assert.Null(typed.Action);
        Assert.Equal(DesktopTabs.DraftKeepsTab, typed.Status);
        Assert.Equal(DesktopTabs.DraftKeepsTab, p.Ask(typed, q.TryQueue));
        Assert.False(q.Busy);
        Assert.Equal(DesktopTabPlan.None, p.CloseKeyDown(false)); // still the same press
        p.CloseKeyUp();
        Assert.False(DesktopTabs.HasDraft("   "));               // spaces are not a line (Enter does not send them)
        Assert.False(DesktopTabs.HasDraft(null));
        Assert.Equal(new DesktopTabAction(DesktopTabActionKind.Close, "bo"), p.CloseKeyDown(DesktopTabs.HasDraft("  ")).Action);
        Assert.Equal("Ctrl+W closes a tell tab when the input box is empty.", DesktopTabs.DraftKeepsTab);
    }

    // ------------------------------------------------------------------ where a typed line goes

    /// <summary>The window's order: the tabs are read, then the input box is aimed (RefreshTabs, then ApplyTabChannel).</summary>
    private static DesktopAim ReadThenAim(DesktopTabPicker p, IReadOnlyList<TabDefinition> tabs, long now, bool busy, string? typed)
    {
        p.Read(tabs, now, busy);
        return p.Aim(typed);
    }

    [Fact]
    public void A_line_typed_before_the_x_closes_its_tab_keeps_its_channel_and_person()
    {
        // Ann on screen, a line to Ann typed, the × clicked: the window shows Bo, and the line still goes to Ann
        var tabs = new[] { Normal("gen"), Tell("bo", "Bo Ray@Southmere"), Tell("ann", "Ann Lee@Northwind") };
        var p = Picker("ann", tabs);
        Assert.Equal(DesktopAim.ToTab, p.Aim(""));   // the window's start: the box follows the tab on screen
        Assert.Equal(DesktopAim.None, p.Aim("typed"));     // nothing changed since
        var q = new DesktopTabActions();
        p.Ask(p.CloseClick(1000, 500), q.TryQueue);     // the ×
        q.Drain(_ => { });
        Assert.Equal(DesktopAim.Keep, ReadThenAim(p, Without(tabs, "ann"), 1010, q.Busy, "see you at the gate"));
        Assert.Equal("bo", p.ShownId);
        Assert.Equal(DesktopAim.None, p.Aim("typed"));     // kept: the next read does not flip it
        Assert.Equal(DesktopAim.None, ReadThenAim(p, Without(tabs, "ann"), 4000, false, "see you at the gate"));

        // the line went out (the box is empty): the box follows the tab on screen again, as the chat window does
        p.InputChanged("");
        Assert.Equal(DesktopAim.ToTab, p.Aim(""));
        p.InputChanged("");                               // an empty box that was not kept changes nothing
        Assert.Equal(DesktopAim.None, p.Aim(""));
    }

    [Fact]
    public void A_channel_picked_by_hand_while_the_box_is_kept_stays_when_the_line_is_cleared()
    {
        // kept for Ann after the ×; the player then picks Party by hand (the box, Ctrl+Up/Down, Ctrl+R or the name box)
        var tabs = new[] { Normal("gen"), Tell("bo", "Bo Ray@Southmere"), Tell("ann", "Ann Lee@Northwind") };
        var p = Picker("ann", tabs);
        p.Aim("");
        var q = new DesktopTabActions();
        p.Ask(p.CloseClick(1000, 500), q.TryQueue);
        q.Drain(_ => { });
        Assert.Equal(DesktopAim.Keep, ReadThenAim(p, Without(tabs, "ann"), 1010, q.Busy, "see you at the gate"));
        p.ChannelPicked();
        Assert.Equal(DesktopAim.None, p.Aim("typed"));     // not a re-aim: the box stays as the player set it
        p.InputChanged("");                               // the line cleared (or sent): the player's pick stays
        Assert.Equal(DesktopAim.None, p.Aim(""));
        Assert.True(p.Select(0));                       // the player's next tab pick aims the box as always
        Assert.Equal(DesktopAim.ToTab, p.Aim(""));
    }

    [Fact]
    public void A_kept_box_follows_the_tab_again_once_the_line_is_cleared_by_hand()
    {
        // Ann closed with a line typed: kept for Ann. The player deletes the line and types "hi Bo" on Bo's tab: to Bo.
        var tabs = new[] { Normal("gen"), Tell("bo", "Bo Ray@Southmere"), Tell("ann", "Ann Lee@Northwind") };
        var p = Picker("ann", tabs);
        p.Aim("");
        var q = new DesktopTabActions();
        p.Ask(p.CloseClick(1000, 500), q.TryQueue);     // the ×: lands on Bo
        q.Drain(_ => { });
        Assert.Equal(DesktopAim.Keep, ReadThenAim(p, Without(tabs, "ann"), 1010, q.Busy, "see you at the gate"));
        p.InputChanged("");                               // the box became empty by hand
        Assert.Equal(DesktopAim.ToTab, p.Aim(""));
        Assert.Equal("bo", p.Shown!.Id);
        Assert.Equal(DesktopAim.None, p.Aim("hi Bo")); // typing on keeps Bo
        Assert.Equal(DesktopAim.None, ReadThenAim(p, Without(tabs, "ann"), 5000, false, "hi Bo"));
    }

    [Fact]
    public void A_line_typed_before_the_menus_close_keeps_its_channel_and_person()
    {
        // the menu's "Close tell tab" is the same click as the × (both call CloseByClick); here Bo closes, the first tab
        var tabs = new[] { Tell("bo", "Bo Ray@Southmere"), Normal("gen"), Tell("ann", "Ann Lee@Northwind") };
        var p = Picker("bo", tabs);
        p.Aim("");
        Assert.True(p.MenuOpens(out _));
        var q = new DesktopTabActions();
        var plan = p.CloseClick(5000, 500);
        Assert.Equal(new DesktopTabAction(DesktopTabActionKind.Close, "bo"), plan.Action);
        p.Ask(plan, q.TryQueue);
        q.Drain(_ => { });
        Assert.Equal(DesktopAim.Keep, ReadThenAim(p, Without(tabs, "bo"), 5010, q.Busy, "one more thing"));
        Assert.Equal("gen", p.ShownId);                 // General would aim the box at Say

        // with nothing typed the box follows the tab the close landed on
        var p2 = Picker("bo", tabs);
        p2.Aim("");
        var q2 = new DesktopTabActions();
        p2.Ask(p2.CloseClick(5000, 500), q2.TryQueue);
        q2.Drain(_ => { });
        Assert.Equal(DesktopAim.ToTab, ReadThenAim(p2, Without(tabs, "bo"), 5010, q2.Busy, "   "));
    }

    [Fact]
    public void A_tab_gone_elsewhere_keeps_a_typed_line_where_it_was_typed()
    {
        // closed in the chat window, by R2, or hidden at logout: the window lands on the nearest tab to the left, as the
        // chat window does. Bo here: the line stays Ann's.
        var tabs = new[] { Normal("gen"), Tell("bo", "Bo Ray@Southmere"), Tell("ann", "Ann Lee@Northwind") };
        var p = Picker("ann", tabs);
        p.Aim("");
        Assert.Equal(DesktopAim.Keep, ReadThenAim(p, Without(tabs, "ann"), 2500, false, "see you at the gate"));
        Assert.Equal("bo", p.ShownId);
        Assert.False(p.Select(p.ShownIndex));          // the window shows the landing in its picker: no pick, no re-aim
        Assert.Equal(DesktopAim.None, p.Aim("see you at the gate"));

        // General (Say) on the left: the line does not become Say
        var row = new[] { Normal("gen"), Tell("ann", "Ann Lee@Northwind"), Tell("bo", "Bo Ray@Southmere") };
        var s = Picker("ann", row);
        s.Aim("");
        Assert.Equal(DesktopAim.Keep, ReadThenAim(s, Without(row, "ann"), 2500, false, "see you at the gate"));
        Assert.Equal("gen", s.ShownId);

        var p2 = Picker("ann", tabs);                   // nothing typed: the box follows General
        p2.Aim("");
        Assert.Equal(DesktopAim.ToTab, ReadThenAim(p2, Without(tabs, "ann"), 2500, false, null));
    }

    [Fact]
    public void The_players_own_pick_of_a_tab_aims_the_box_even_over_a_typed_line()
    {
        var tabs = new[] { Normal("gen"), Tell("bo", "Bo Ray@Southmere"), Tell("ann", "Ann Lee@Northwind") };
        var p = Picker("ann", tabs);
        Assert.Equal(DesktopAim.ToTab, p.Aim("typed"));    // the first aim, whatever is typed
        Assert.True(p.Select(1));                       // the picker, Ctrl+Tab or Alt+2
        Assert.Equal(DesktopAim.ToTab, p.Aim("typed"));

        // after a kept aim, picking a tab aims the box again
        Assert.Equal(DesktopAim.Keep, ReadThenAim(p, Without(tabs, "bo"), 2500, false, "typed"));
        Assert.False(p.Select(0));                      // General is already on screen: no change, nothing to aim
        Assert.Equal(DesktopAim.None, p.Aim("typed"));
        Assert.True(p.Select(1));                       // Ann
        Assert.Equal(DesktopAim.ToTab, p.Aim("typed"));
        Assert.Equal(DesktopAim.None, ReadThenAim(p, Without(tabs, "bo"), 5000, false, "typed")); // a poll changes nothing
    }

    [Fact]
    public void A_hidden_tell_tab_is_not_in_the_picker_and_counts_as_gone()
    {
        // the store's row holds no hidden tab (ChatSettings.HiddenTellTabs); the picker lists only shown ones all the same
        var tabs = new[] { Normal("gen"), Tell("bo", "Bo Ray@Southmere"), Tell("ann", "Ann Lee@Northwind") };
        var p = Picker("ann", tabs);
        p.Aim("");
        var hidden = Tell("ann", "Ann Lee@Northwind");
        hidden.Hidden = true;
        Assert.Equal(DesktopAim.Keep, ReadThenAim(p, new[] { tabs[0], tabs[1], hidden }, 2500, false, "see you at the gate"));
        Assert.Equal(new[] { "gen", "bo" }, p.Tabs.Select(t => t.Id));
        Assert.Equal("bo", p.ShownId);
    }

    [Fact]
    public void A_closed_tab_gives_way_to_its_left_neighbour_as_in_the_chat_window_never_to_another_tell_tab_in_front()
    {
        // the first tab is a tell tab: landing on the first tab would put the next Ctrl+W on it
        var tabs = new[] { Tell("bo", "Bo Ray@Southmere"), Normal("gen"), Tell("ann", "Ann Lee@Northwind") };
        var p = Picker("ann", tabs);
        var q = new DesktopTabActions();
        Assert.Equal(TellTabs.ClosedNote("Ann Lee@Northwind"), p.Ask(p.CloseKeyDown(false), q.TryQueue));
        q.Drain(_ => { });
        Assert.True(p.ShouldRead(1, q.Busy));
        Assert.True(p.Read(Without(tabs, "ann"), 1, q.Busy));
        Assert.Equal("gen", p.ShownId);
        p.CloseKeyUp();
        var next = p.CloseKeyDown(false); // on General: nothing to close
        Assert.Null(next.Action);
        Assert.Equal(DesktopTabs.NotATellTab, next.Status);

        // closing the first tab lands on the one after it; closing the only tab leaves none
        var p2 = Picker("bo", tabs);
        var q2 = new DesktopTabActions();
        p2.Ask(p2.CloseKeyDown(false), q2.TryQueue);
        q2.Drain(_ => { });
        p2.Read(Without(tabs, "bo"), 1, q2.Busy);
        Assert.Equal("gen", p2.ShownId);
        var p3 = Picker("only", Tell("only", "Cy Moor"));
        p3.Read(Array.Empty<TabDefinition>(), 1, false);
        Assert.Null(p3.ShownId);
    }

    [Fact]
    public void The_close_is_for_the_tab_on_screen_and_lands_only_after_the_close_is_done()
    {
        var tabs = new[] { Normal("gen"), Tell("bo", "Bo Ray"), Tell("ann", "Ann Lee") };
        var p = Picker("ann", tabs);
        var q = new DesktopTabActions();
        p.Ask(p.CloseKeyDown(false), q.TryQueue);
        Assert.True(q.Busy);
        Assert.False(p.ShouldRead(100, q.Busy));            // waiting for the framework thread
        Assert.False(p.Read(tabs, 100, q.Busy));             // a poll meanwhile: the tab is still there and stays shown
        Assert.Equal("ann", p.ShownId);
        var closed = new List<string>();
        q.Drain(a => closed.Add(a.TabId));
        Assert.Equal(new[] { "ann" }, closed);              // the tab on screen, not the first one
        Assert.True(p.ShouldRead(150, q.Busy));             // done: read at once, not after the 2 s poll
        p.Read(Without(tabs, "ann"), 150, q.Busy);
        Assert.Equal("bo", p.ShownId);
        Assert.False(p.ShouldRead(300, q.Busy));            // read: back to the poll
        Assert.True(p.ShouldRead(150 + DesktopTabPicker.PollMs + 1, q.Busy));
    }

    [Fact]
    public void A_double_click_on_the_x_closes_one_tab()
    {
        var tabs = new[] { Normal("gen"), Tell("bo", "Bo Ray"), Tell("ann", "Ann Lee") };
        var p = Picker("ann", tabs);
        var q = new DesktopTabActions();
        Assert.NotEqual("", p.Ask(p.CloseClick(1000, 500), q.TryQueue));
        q.Drain(_ => { });
        p.Read(Without(tabs, "ann"), 1050, q.Busy);       // the window re-read before the second click
        Assert.Equal("bo", p.ShownId);
        Assert.Equal(DesktopTabPlan.None, p.CloseClick(1200, 500)); // second half of the double-click
        Assert.Equal(new DesktopTabAction(DesktopTabActionKind.Close, "bo"), p.CloseClick(1600, 500).Action); // a new click
    }

    [Fact]
    public void Pin_and_the_menu_belong_to_tell_tabs_only()
    {
        var p = Picker("ann", Normal("gen"), Tell("ann", "Ann Lee"), Tell("cy", "Cy Moor", pinned: true));
        Assert.True(p.MenuOpens(out var pinned));
        Assert.False(pinned);
        var pin = p.TogglePin();
        Assert.Equal(new DesktopTabAction(DesktopTabActionKind.Pin, "ann"), pin.Action);
        Assert.Equal(TellTabs.PinnedNote(true), pin.Status);

        Assert.True(p.Select(2));
        Assert.True(p.MenuOpens(out pinned));
        Assert.True(pinned);
        Assert.Equal(new DesktopTabAction(DesktopTabActionKind.Unpin, "cy"), p.TogglePin().Action);
        Assert.Equal(TellTabs.PinnedNote(false), p.TogglePin().Status);

        Assert.True(p.Select(0));
        Assert.False(p.Select(0));
        Assert.False(p.MenuOpens(out _)); // General: no menu
        Assert.Equal(DesktopTabPlan.None, p.TogglePin());
        Assert.Null(p.CloseClick(5000, 500).Action);
    }

    [Fact]
    public void A_full_queue_says_busy_and_changes_nothing()
    {
        var tabs = new[] { Normal("gen"), Tell("ann", "Ann Lee") };
        var p = Picker("ann", tabs);
        Assert.Equal(DesktopTabs.Busy, p.Ask(p.CloseKeyDown(false), _ => false));
        Assert.False(p.ShouldRead(10, false));             // nothing was asked: no early read
        p.Read(tabs, 10, false);
        Assert.Equal("ann", p.ShownId);
        Assert.Equal("", p.Ask(DesktopTabPlan.None, _ => throw new InvalidOperationException("never queued")));
    }

    [Fact]
    public void The_picker_lists_labels_reads_first_and_keeps_a_tab_closed_elsewhere_out()
    {
        var p = new DesktopTabPicker("gone");
        Assert.True(p.ShouldRead(0, false));
        Assert.True(p.Read(new[] { Normal("gen"), Tell("ann", "Ann Lee@Northwind", pinned: true) }, 0, false));
        Assert.Equal("gen", p.ShownId); // the asked tab is not there: the first
        Assert.Equal(new[] { "gen", "Tells: Ann Lee@Northwind (pinned)" }, p.Labels);
        Assert.False(p.Read(new[] { Normal("gen"), Tell("ann", "Ann Lee@Northwind", pinned: true) }, 1, false)); // same: no rebuild
        Assert.True(p.Read(new[] { Normal("gen"), Tell("ann", "Ann Lee@Northwind") }, 2, false));                // a pin change rebuilds
        Assert.Equal("Tells: Ann Lee@Northwind", p.Labels[1]);
        Assert.True(p.Select(1));
        Assert.True(p.Read(new[] { Normal("gen") }, 3, false)); // closed in the chat window: the nearest tab to its left
        Assert.Equal("gen", p.ShownId);
        Assert.Null(new DesktopTabPicker(null).ShownId);
    }

    [Fact]
    public void Words_and_labels()
    {
        Assert.Equal("Tells: Ann Lee@Northwind", DesktopTabs.Label("Ann Lee", "Ann Lee@Northwind", false));
        Assert.Equal("Tells: Ann Lee@Northwind (pinned)", DesktopTabs.Label("Ann Lee", "Ann Lee@Northwind", true));
        Assert.Equal("General", DesktopTabs.Label("General", null, true)); // only tell tabs pin
        Assert.Null(DesktopTabs.Tooltip(null, false));
        Assert.StartsWith("Hides when you log out; back as you left it at the next tell.", DesktopTabs.Tooltip("Bo Ray", false));
        Assert.EndsWith("Right-click: pin or close (Ctrl+W)", DesktopTabs.Tooltip("Bo Ray", false));
        Assert.StartsWith("Pinned: stays open after you log out.", DesktopTabs.Tooltip("Bo Ray", true));
        Assert.EndsWith("Right-click: unpin or close (Ctrl+W)", DesktopTabs.Tooltip("Bo Ray", true));
        Assert.Equal("Close tell tab (Ctrl+W)", DesktopTabs.CloseButtonTip);
        Assert.Equal("Ctrl+W closes a tell tab. This tab is not one.", DesktopTabs.NotATellTab);
        Assert.True(DesktopTabs.HasTellActions("Bo Ray"));
        Assert.False(DesktopTabs.HasTellActions(null));
    }

    // ------------------------------------------------------------------ with the real store

    [Fact]
    public void Pin_and_close_from_the_desktop_window_end_where_the_chat_windows_do()
    {
        // The framework side as ChatUi does it (SetPinned: flag + SetTabs; CloseTellTab: TellTabs.Hide + SetTabs), driven by
        // what the picker asked for, with the picker reading the store's tab snapshot as the window does.
        var settings = new List<TabDefinition> { Normal("gen") };
        var hidden = new List<TabDefinition>();
        var store = new ChatStore(1000, settings);
        store.Add(Msg(ChatChannel.TellIncoming, "Ann Lee", "first", world: "Northwind"));
        TakeMade(store, settings, hidden);
        var picker = new DesktopTabPicker(null);
        var q = new DesktopTabActions();
        void Apply(DesktopTabAction a)
        {
            var tab = settings.Find(t => t.Id == a.TabId);
            if (!TellTabs.IsPerPerson(tab)) return;
            if (a.Kind == DesktopTabActionKind.Close) TellTabs.Hide(settings, hidden, a.TabId);
            else tab!.Pinned = a.Kind == DesktopTabActionKind.Pin;
            store.SetTabs(settings, hidden);
        }
        long now = 0;
        void Tick() { now += 150; q.Drain(Apply); if (picker.ShouldRead(now, q.Busy)) picker.Read(store.TabsSnapshot(), now, q.Busy); }

        Tick();
        var ann = store.TabsSnapshot().Find(t => t.TellPartner != null)!;
        Assert.True(picker.Select(1));
        Assert.Equal(ann.Id, picker.ShownId);

        picker.Ask(picker.TogglePin(), q.TryQueue);
        Tick();
        Assert.Equal("Tells: " + ann.TellPartner + " (pinned)", picker.Labels[1]);
        Assert.Equal(0, TellTabs.EndSession(settings, hidden)); // pinned from the desktop window: stays at logout

        picker.Ask(picker.CloseKeyDown(false), q.TryQueue);
        Tick();
        Assert.DoesNotContain(store.TabsSnapshot(), t => t.Id == ann.Id);
        Assert.Equal("gen", picker.ShownId);

        store.Add(Msg(ChatChannel.TellIncoming, "Ann Lee", "second", world: "Northwind")); // back at the next tell
        TakeMade(store, settings, hidden);
        var back = store.TabsSnapshot().Find(t => t.TellPartner != null)!;
        var lines = new List<ChatMessage>();
        long v = -1;
        store.CopyFeed(back.Id, lines, ref v);
        Assert.Equal(new[] { "first", "second" }, lines.Select(m => m.PlainText));
    }
}
