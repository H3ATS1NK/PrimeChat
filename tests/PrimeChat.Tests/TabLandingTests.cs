// 0.2.1 review fix (refuter A, M1 and S1): ImGui lands in two steps after the tab on screen leaves the row, and only a
// recorded pick of the player re-aims a kept input line. These tests drive the window frame by frame, as ImGui 1.88 does
// it (seen headless on Dalamud's own cimgui by the reviewer). Made-up names only.
using PrimeChat.Core;
using Xunit;
using static TellTabsHideTests;

public class TabLandingTests
{
    /// <summary>
    /// The chat window's per-frame tab and aim logic, line for line: TabBar.Draw (landing.Frame after the row), the
    /// change check in ChatWindow (TakePick, InputAim.FollowsTab) and InputBar (LoadTab: keep.TabChanged; RefreshPartner:
    /// keep.ReleaseIfEmpty). AimTab is the tab whose channel and person the input box holds.
    /// </summary>
    internal sealed class Window
    {
        public readonly TabLanding Landing = new();
        public readonly AimKeep Keep = new();
        public string? ShownTabId;
        public string? AimTab;
        public string Draft = "";

        /// <summary>One frame: ImGui shows imgui (the selected tab item); row: the tabs now.</summary>
        public void Frame(string? imgui, List<TabDefinition> row)
        {
            var tab = Landing.Frame(imgui, row);
            if (tab == null) return;
            if (tab != ShownTabId)
            {
                var picked = ShownTabId == null || (tab != ShownTabId && Landing.TakePick(tab));
                var follow = InputAim.FollowsTab(picked, Draft);
                ShownTabId = tab;
                if (Keep.TabChanged(follow)) AimTab = tab;
            }
            else if (Keep.Kept && Keep.ReleaseIfEmpty(Draft)) AimTab = tab;
        }

        /// <summary>A key or menu pick: asked this frame, shown by ImGui the next.</summary>
        public void Pick(string id, List<TabDefinition> row)
        {
            Landing.Pick(id);
            Frame(ShownTabId, row);
            Frame(id, row);
        }

        /// <summary>A click: ImGui selects the tab by itself and shows it the next frame.</summary>
        public void Click(string id, List<TabDefinition> row)
        {
            Landing.Clicked(id);
            Frame(id, row);
        }
    }

    private static (List<TabDefinition> Row, TabDefinition Ann, TabDefinition Bo) Row()
    {
        var bo = TabPresets.TellTab("Bo Ray@Eastmarch");
        var ann = TabPresets.TellTab("Ann Lee@Northwind");
        return (new List<TabDefinition> { Tab("gen", ChatChannel.Say), Tab("party", ChatChannel.Party), bo, ann }, ann, bo);
    }

    [Fact]
    public void The_x_lands_in_two_ImGui_steps_and_the_line_to_Ann_stays_with_Ann()
    {
        var (row, ann, bo) = Row();
        var w = new Window();
        w.Frame("gen", row);
        w.Pick("party", row);
        w.Pick(ann.Id, row); // came to Ann's tab from Party
        w.Draft = "on my way";
        Assert.Equal(ann.Id, w.AimTab);

        var hidden = new List<TabDefinition>();
        TellTabs.Hide(row, hidden, ann.Id); // the ×
        w.Frame("party", row); // frame 1: ImGui's most recently selected tab
        Assert.Equal(bo.Id, w.Landing.Current); // the bar shows its own choice at once: the left neighbour
        Assert.Equal(bo.Id, w.Landing.Pending);
        Assert.Equal(ann.Id, w.AimTab);
        w.Frame(bo.Id, row); // frame 2: ImGui shows the tab asked for
        w.Frame(bo.Id, row);
        Assert.Null(w.Landing.Pending);
        Assert.Equal(ann.Id, w.AimTab); // the line still goes to Ann
        Assert.True(w.Keep.Kept);
    }

    [Theory]
    [InlineData("Close all tell tabs")]
    [InlineData("hidden at logout")]
    public void Close_all_and_logout_land_in_two_steps_and_the_line_never_goes_to_party(string how)
    {
        var (row, ann, _) = Row();
        row.Add(Tab("sys", ChatChannel.SystemMessage));
        var w = new Window();
        w.Frame("gen", row);
        w.Pick("party", row);
        w.Pick(ann.Id, row);
        w.Draft = "private reply";

        TellTabs.EndSession(row, new List<TabDefinition>());
        w.Frame("gen", row); // the old fallback, tabs[0]
        w.Frame("party", row); // ImGui's most recent tab
        w.Frame(w.Landing.Current, row);
        Assert.Equal(ann.Id, w.AimTab);
        Assert.True(w.Keep.Kept, how);
    }

    [Fact]
    public void Two_automatic_changes_in_a_row_keep_the_line_and_a_pick_after_them_moves_it()
    {
        var keep = new AimKeep();
        Assert.False(keep.TabChanged(InputAim.FollowsTab(false, "line")));
        Assert.False(keep.TabChanged(InputAim.FollowsTab(false, "line"))); // ImGui's second step
        Assert.True(keep.Kept);
        Assert.True(keep.TabChanged(InputAim.FollowsTab(true, "line"))); // the player's own pick of a tab
        Assert.False(keep.Kept);
    }

    [Fact]
    public void A_pick_while_kept_moves_the_line_to_the_picked_tab_by_key_or_by_click()
    {
        var (row, ann, bo) = Row();
        var w = new Window();
        w.Frame("gen", row);
        w.Pick(ann.Id, row);
        w.Draft = "line";
        TellTabs.Hide(row, new List<TabDefinition>(), ann.Id);
        w.Frame("gen", row);
        w.Frame(bo.Id, row);
        Assert.True(w.Keep.Kept);

        w.Pick("party", row); // L1, Alt+2, the "»" menu
        Assert.Equal("party", w.AimTab);
        Assert.False(w.Keep.Kept);

        // kept again, then a click
        w.Pick(bo.Id, row);
        TellTabs.Hide(row, new List<TabDefinition>(), bo.Id);
        w.Frame("gen", row);
        w.Frame(w.Landing.Current, row);
        Assert.Equal(bo.Id, w.AimTab);
        w.Click("gen", row);
        Assert.Equal("gen", w.AimTab);
    }

    [Fact]
    public void A_pick_is_used_up_by_the_change_it_made_and_a_click_on_the_tab_on_screen_never_counts_later()
    {
        var (row, ann, bo) = Row();
        var w = new Window();
        w.Frame("gen", row);
        w.Pick(ann.Id, row);
        w.Click(ann.Id, row); // a click on the tab already on screen: no change, the pick waits
        w.Draft = "line";
        TellTabs.Hide(row, new List<TabDefinition>(), ann.Id);
        w.Frame("party", row);
        w.Frame(bo.Id, row);
        Assert.Equal(ann.Id, w.AimTab); // the landing is not the clicked tab, and it used the pick up
        Assert.True(w.Keep.Kept);
        Assert.False(w.Landing.TakePick(bo.Id));
    }

    [Fact]
    public void An_empty_box_follows_every_landing_and_a_cleared_kept_box_follows_the_tab_on_screen()
    {
        var (row, ann, bo) = Row();
        var w = new Window();
        w.Frame("gen", row);
        w.Pick(ann.Id, row);
        TellTabs.Hide(row, new List<TabDefinition>(), ann.Id);
        w.Frame("party", row);
        Assert.Equal(bo.Id, w.AimTab);

        w.Pick("gen", row);
        w.Draft = "line";
        TellTabs.Hide(row, new List<TabDefinition>(), bo.Id); // not on screen: nothing moves
        w.Frame("gen", row);
        Assert.Equal("gen", w.AimTab);
        // kept, then cleared by hand: the box follows the tab on screen
        var (row2, ann2, bo2) = Row();
        var k = new Window();
        k.Frame("gen", row2);
        k.Pick(ann2.Id, row2);
        k.Draft = "line";
        TellTabs.Hide(row2, new List<TabDefinition>(), ann2.Id);
        k.Frame("party", row2);
        k.Frame(bo2.Id, row2);
        Assert.Equal(ann2.Id, k.AimTab);
        k.Draft = "";
        k.Frame(bo2.Id, row2);
        Assert.Equal(bo2.Id, k.AimTab);
        Assert.False(k.Keep.Kept);
    }

    [Fact]
    public void The_landing_is_the_nearest_tab_to_the_left_still_in_the_row_else_to_the_right()
    {
        var a = Tab("a"); var b = Tab("b"); var c = Tab("c"); var d = Tab("d");
        var row = new List<TabDefinition> { a, b, c, d };
        var l = new TabLanding();
        l.Frame("c", row);
        row.Remove(b);
        row.Remove(c);
        Assert.Equal("a", l.Frame("d", row)); // ImGui's own choice is ignored
        Assert.Equal("a", l.Pending);
        row.Insert(1, b);
        l.Pick("b");
        Assert.Equal("a", l.Frame("a", row)); // the pick waits for ImGui to show it
        Assert.Equal("b", l.Frame("b", row));
        row.Remove(a);
        row.Remove(b);
        Assert.Equal("d", l.Frame("d", row)); // nothing to the left: the right
        Assert.Null(l.Pending); // ImGui already shows it
        row.Clear();
        Assert.Null(l.Frame(null, row));
    }

    [Fact]
    public void The_tab_bar_records_every_pick_and_lands_through_Core()
    {
        var bar = TestSource.Read("UI", "TabBar.cs");
        Assert.DoesNotContain("pendingSelect", bar);
        Assert.Contains("landing.Pick(tabs[idx].Id);", TestSource.Body(bar, "public void Step(int dir)"));
        Assert.Contains("landing.Pick(tabs[index].Id);", TestSource.Body(bar, "public void SelectIndex(int index)"));
        Assert.Contains("landing.Pick(id);", TestSource.Body(bar, "public bool NextUnread()"));
        Assert.Contains("public void Select(string tabId) => landing.Pick(tabId);", bar);
        Assert.Contains("if (picked) { landing.Pick(t.Id); ImGui.CloseCurrentPopup(); }", bar); // the "»" menu
        Assert.Contains("landing.Pick(t.Id);", TestSource.Body(bar, "private void AddPreset(string key)"));
        var draw = TestSource.Body(bar, "public void Draw()");
        Assert.Contains("var flags = landing.Pending == tab.Id ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;", draw);
        Assert.Contains("if (closeId != tab.Id && ImGui.IsItemActivated()) landing.Clicked(tab.Id);", draw);
        Assert.DoesNotContain("IsItemClicked(ImGuiMouseButton.Left)", draw); // a flick ImGui never acted on is no pick
        Assert.Contains("var current = landing.Frame(shown?.Id, tabs);", draw);
        Assert.Contains("var at = ChatUi.IndexOfTab(tabs, current);", draw);
        Assert.Contains("Current = at < 0 ? null : tabs[at];", draw);
        Assert.DoesNotContain("Current = shown", draw);

        var window = TestSource.Read("UI", "ChatWindow.cs");
        Assert.Contains("var picked = shownTabId == null || (tab.Id != shownTabId && Tabs.Landing.TakePick(tab.Id));", window);
        Assert.Contains("var follow = InputAim.FollowsTab(picked, ui.Input.Draft);", window);
    }
    [Fact]
    public void While_ImGui_shows_its_own_tab_for_several_frames_the_window_stays_on_the_landing()
    {
        var (row, ann, bo) = Row();
        var w = new Window();
        w.Frame("gen", row);
        w.Pick("party", row);
        w.Pick(ann.Id, row);
        w.Draft = "line";
        TellTabs.Hide(row, new List<TabDefinition>(), ann.Id);
        for (var i = 0; i < 3; i++)
        {
            w.Frame("party", row); // ImGui slow to take the asked-for tab
            Assert.Equal(bo.Id, w.Landing.Current);
            Assert.Equal(bo.Id, w.ShownTabId);
        }
        w.Frame(bo.Id, row);
        Assert.Equal(ann.Id, w.AimTab);
    }

    [Fact]
    public void An_idle_frame_allocates_nothing()
    {
        var (row, _, _) = Row();
        var l = new TabLanding();
        l.Frame("gen", row);
        // Warm both paths measured below, including their first JIT and static initialization.
        for (var i = 0; i < 100; i++) { l.Frame("gen", row); l.TakePick("gen"); }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10_000; i++) { l.Frame("gen", row); l.TakePick("gen"); }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
    [Fact]
    public void A_pick_of_a_tab_not_in_the_row_never_counts_when_that_tab_comes_back_later()
    {
        var (row, ann, bo) = Row();
        var w = new Window();
        w.Frame("gen", row);
        w.Pick(ann.Id, row);
        w.Draft = "line for Ann";
        var hidden = new List<TabDefinition>();
        TellTabs.Hide(row, hidden, bo.Id); // Bo is hidden ...
        w.Landing.Pick(bo.Id); // ... when a pick of Bo's tab arrives
        w.Frame(ann.Id, row); // dropped: Bo is not in the row
        Assert.Null(w.Landing.Pending);
        TellTabs.Show(row, hidden, bo.Id); // Bo's tab comes back at a tell, left of Ann's
        w.Frame(ann.Id, row);
        TellTabs.Hide(row, hidden, ann.Id); // and Ann's tab closes: the landing is Bo
        w.Frame("party", row);
        w.Frame(bo.Id, row);
        Assert.Equal(bo.Id, w.Landing.Current);
        Assert.Equal(ann.Id, w.AimTab); // the stale pick did not count
        Assert.True(w.Keep.Kept);
    }
}
