// The desktop window's close and pin for tell tabs: asked for on the window's thread, done on the framework thread by
// the chat window's own path. Names and worlds are made up.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class DesktopTellTabsTests
{
    private static readonly DesktopTabAction CloseA = new(DesktopTabActionKind.Close, "a");

    /// <summary>The host's part: tabs the store made go into the saved settings (ChatHost.DrainCreatedTabs).</summary>
    private static void TakeMade(ChatStore s, List<TabDefinition> settings)
    {
        var made = new List<TabDefinition>();
        if (!s.TryTakeCreatedTabs(made)) return;
        foreach (var t in made) if (settings.Find(x => x.Id == t.Id) == null) settings.Add(t);
    }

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
    public void The_queue_is_bounded_refuses_an_empty_id_and_an_error_does_not_stop_the_rest()
    {
        var q = new DesktopTabActions();
        Assert.False(q.TryQueue(new DesktopTabAction(DesktopTabActionKind.Close, "")));
        for (var i = 0; i < DesktopTabActions.Max; i++) Assert.True(q.TryQueue(new DesktopTabAction(DesktopTabActionKind.Close, "t" + i)));
        Assert.False(q.TryQueue(CloseA));
        var done = 0;
        Assert.Equal(DesktopTabActions.Max, q.Drain(a => { if (a.TabId == "t0") throw new InvalidOperationException("gone"); done++; }));
        Assert.Equal(DesktopTabActions.Max - 1, done);
        Assert.False(q.Busy);
        Assert.True(q.TryQueue(CloseA));
        q.Clear();
        Assert.False(q.Busy);
        Assert.Equal(0, q.Drain(_ => { }));
    }

    [Fact]
    public void Close_on_a_tell_tab_asks_for_the_close_and_says_what_the_chat_window_says()
    {
        var (action, status) = DesktopTabs.Close("t1", "Ann Lee@Northwind");
        Assert.Equal(new DesktopTabAction(DesktopTabActionKind.Close, "t1"), action);
        Assert.Equal(TellTabs.ClosedNote("Ann Lee@Northwind"), status);
        Assert.DoesNotContain("Northwind", status);

        var (none, why) = DesktopTabs.Close("gen", null); // Ctrl+W on another tab: nothing is closed
        Assert.Null(none);
        Assert.Equal("Ctrl+W closes a tell tab. This tab is not one.", why);
        Assert.Null(DesktopTabs.Close(null, null).Action);
        Assert.Null(DesktopTabs.Close("", "Ann Lee").Action);
    }

    [Fact]
    public void Pin_asks_for_pin_or_unpin_only_on_a_tell_tab()
    {
        var (pin, pinned) = DesktopTabs.Pin("t1", "Bo Ray", true);
        Assert.Equal(new DesktopTabAction(DesktopTabActionKind.Pin, "t1"), pin);
        Assert.Equal(TellTabs.PinnedNote(true), pinned);
        var (unpin, unpinned) = DesktopTabs.Pin("t1", "Bo Ray", false);
        Assert.Equal(new DesktopTabAction(DesktopTabActionKind.Unpin, "t1"), unpin);
        Assert.Equal(TellTabs.PinnedNote(false), unpinned);
        Assert.Null(DesktopTabs.Pin("gen", null, true).Action);
        Assert.Equal("", DesktopTabs.Pin("gen", null, true).Status);
    }

    [Fact]
    public void The_picker_shows_a_pinned_tell_tab_and_its_tooltip_says_what_logout_does()
    {
        Assert.Equal("Tells: Ann Lee@Northwind", DesktopTabs.Label("Ann Lee", "Ann Lee@Northwind", false));
        Assert.Equal("Tells: Ann Lee@Northwind (pinned)", DesktopTabs.Label("Ann Lee", "Ann Lee@Northwind", true));
        Assert.Equal("General", DesktopTabs.Label("General", null, true)); // only tell tabs pin

        Assert.Null(DesktopTabs.Tooltip(null, false));
        Assert.StartsWith("Put away when you log out; back with its lines at the next tell.", DesktopTabs.Tooltip("Bo Ray", false));
        Assert.EndsWith("Right-click: pin or close (Ctrl+W)", DesktopTabs.Tooltip("Bo Ray", false));
        Assert.StartsWith("Pinned: stays after you log out.", DesktopTabs.Tooltip("Bo Ray", true));
        Assert.EndsWith("Right-click: unpin or close (Ctrl+W)", DesktopTabs.Tooltip("Bo Ray", true));
        Assert.Equal("Close tell tab (Ctrl+W)", DesktopTabs.CloseButtonTip);
        Assert.True(DesktopTabs.HasTellActions("Bo Ray"));
        Assert.False(DesktopTabs.HasTellActions(null));
    }

    [Fact]
    public void Pin_and_close_from_the_desktop_window_end_where_the_chat_windows_do()
    {
        // The framework side as ChatUi does it (SetPinned: flag + SetTabs; CloseTellTab: remove + SetTabs), driven by
        // what the desktop window queued, with the window reading the store's tab snapshot as its picker does.
        var settings = new List<TabDefinition> { new() { Id = "gen", Name = "General", Channels = new HashSet<ChatChannel> { ChatChannel.Say } } };
        var store = new ChatStore(1000, settings);
        store.Add(Msg(ChatChannel.TellIncoming, "Ann Lee", "first", world: "Northwind"));
        TakeMade(store, settings);
        var ann = store.TabsSnapshot().Find(t => t.TellPartner != null)!;
        var q = new DesktopTabActions();
        void Apply(DesktopTabAction a)
        {
            var tab = settings.Find(t => t.Id == a.TabId);
            if (!TellTabs.IsPerPerson(tab)) return;
            if (a.Kind == DesktopTabActionKind.Close) settings.Remove(tab!);
            else tab!.Pinned = a.Kind == DesktopTabActionKind.Pin;
            store.SetTabs(settings);
        }

        Assert.True(q.TryQueue(DesktopTabs.Pin(ann.Id, ann.TellPartner, true).Action!.Value));
        q.Drain(Apply);
        var shown = store.TabsSnapshot().Find(t => t.Id == ann.Id)!;
        Assert.Equal("Tells: " + ann.TellPartner + " (pinned)", DesktopTabs.Label(shown.Name, shown.TellPartner, shown.Pinned));
        Assert.Equal(0, TellTabs.EndSession(settings)); // pinned from the desktop window: stays at logout

        Assert.True(q.TryQueue(DesktopTabs.Close(ann.Id, ann.TellPartner).Action!.Value));
        q.Drain(Apply);
        Assert.DoesNotContain(store.TabsSnapshot(), t => t.Id == ann.Id);

        store.Add(Msg(ChatChannel.TellIncoming, "Ann Lee", "second", world: "Northwind")); // back at the next tell
        TakeMade(store, settings);
        var back = store.TabsSnapshot().Find(t => t.TellPartner != null)!;
        var lines = new List<ChatMessage>();
        long v = -1;
        store.CopyFeed(back.Id, lines, ref v);
        Assert.Equal(new[] { "first", "second" }, lines.Select(m => m.PlainText));
    }
}
