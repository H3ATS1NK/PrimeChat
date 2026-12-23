// 0.2.1 review fix (tell tabs S3): a typed line never moves to another person or channel. Made-up names only.
using PrimeChat.Core;
using Xunit;
using static TellTabsHideTests;

public class InputAimTests
{

    [Theory]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData(null, true)]
    [InlineData("see you at 8", false)]
    public void Ctrl_W_and_R2_close_only_while_the_input_box_is_empty(string? draft, bool mayClose)
    {
        Assert.Equal(mayClose, TellTabs.KeyMayClose(draft));
        Assert.Equal("Ctrl+W closes a tell tab when the input box is empty.", TellTabs.KeyNeedsEmptyInputNote(pad: false));
        Assert.Equal("R2 closes a tell tab when the input box is empty.", TellTabs.KeyNeedsEmptyInputNote(pad: true));
    }

    [Fact]
    public void The_keys_check_the_typed_line_before_anything_else()
    {
        var body = TestSource.Body(TestSource.Read("UI", "ChatUi.cs"), "internal void CloseCurrentTellTab(");
        var check = body.IndexOf("if (!TellTabs.KeyMayClose(Input.Draft)) { SetStatus(TellTabs.KeyNeedsEmptyInputNote(pad), StatusKind.Info); return; }", StringComparison.Ordinal);
        Assert.True(check > 0);
        Assert.True(check < body.IndexOf("CloseTellTab(", check, StringComparison.Ordinal));
    }

    /// <summary>The row after each way the tab on screen can leave it, with Bo's tab on screen and a line typed.</summary>
    public static IEnumerable<object[]> Leaves() => new[]
    {
        new object[] { "the tab's ×" }, new object[] { "the menu's Close tell tab" }, new object[] { "the settings window's Close tell tab" },
        new object[] { "Close all tell tabs" }, new object[] { "hidden at logout" },
    };

    [Theory]
    [MemberData(nameof(Leaves))]
    public void A_typed_line_keeps_its_channel_and_person_when_the_tab_on_screen_leaves_the_row(string how)
    {
        var ann = TabPresets.TellTab("Ann Lee@Northwind");
        var bo = TabPresets.TellTab("Bo Ray@Northwind");
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say), ann, bo };
        var hidden = new List<TabDefinition>();
        if (how.StartsWith("Close all", StringComparison.Ordinal) || how.StartsWith("hidden", StringComparison.Ordinal)) TellTabs.EndSession(shown, hidden);
        else TellTabs.Hide(shown, hidden, bo.Id); // every close control calls ChatUi.CloseTellTab -> TellTabs.Hide
        // the window as it runs: Bo's tab on screen with a line typed, then the leave, then ImGui's two-step landing
        var w = new TabLandingTests.Window();
        var before = new List<TabDefinition> { Tab("gen", ChatChannel.Say), ann, bo };
        w.Frame("gen", before);
        w.Pick(bo.Id, before);
        w.Draft = "private reply for Bo";
        w.Frame("gen", shown); // ImGui's most recent tab for a frame
        w.Frame(w.Landing.Pending ?? w.Landing.Current, shown); // then the tab the bar asked for
        w.Frame(w.Landing.Current, shown);
        Assert.Equal(bo.Id, w.AimTab);
        Assert.True(w.Keep.Kept, how);
        Assert.False(InputAim.FollowsTab(false, "private reply for Bo"), how);
        Assert.True(InputAim.FollowsTab(false, ""), how); // an empty box follows the tab on screen
    }

    [Fact]
    public void The_players_own_pick_of_a_tab_still_moves_the_box()
    {
        var bo = TabPresets.TellTab("Bo Ray@Northwind");
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say), bo };
        Assert.True(InputAim.FollowsTab(true, "hello")); // a recorded pick
        var w = new TabLandingTests.Window();
        w.Frame(bo.Id, shown);
        w.Draft = "hello";
        w.Pick("gen", shown);
        Assert.Equal("gen", w.AimTab);
        Assert.False(w.Keep.Kept);
    }

    [Fact]
    public void The_chat_window_and_input_box_apply_the_rule()
    {
        var window = TestSource.Read("UI", "ChatWindow.cs");
        var follow = window.IndexOf("var follow = InputAim.FollowsTab(picked, ui.Input.Draft);", StringComparison.Ordinal);
        Assert.True(follow > 0);
        Assert.True(follow < window.IndexOf("shownTabId = tab.Id;", follow, StringComparison.Ordinal)); // asked before the new tab is noted
        Assert.Contains("ui.Input.LoadTab(tab, follow);", window);
        Assert.Equal(1, Count(window, ".LoadTab("));
        var load = TestSource.Body(TestSource.Read("UI", "InputBar.cs"), "public void LoadTab(TabDefinition tab, bool follow = true)");
        Before(load, "if (!keep.TabChanged(follow, tab)) return;", "channel =");
        var close = TestSource.Body(TestSource.Read("UI", "ChatUi.cs"), "void CloseTellTab(");
        Assert.Contains("TellTabs.Hide(s.Tabs, s.HiddenTellTabs, tabId)", close);
    }

    [Theory]
    [InlineData(false, "hello", true)]
    [InlineData(false, "", true)]
    [InlineData(true, "", true)]
    [InlineData(true, "   ", true)]
    [InlineData(true, "line for Ann", false)]
    public void A_kept_line_lets_nothing_automatic_change_its_channel_or_person(bool aimKept, string draft, bool mayFollow) =>
        Assert.Equal(mayFollow, InputAim.MayFollow(aimKept, draft));

    [Fact]
    public void A_tab_learning_its_partners_world_never_re_aims_a_kept_line()
    {
        // Ann's tab left the row while a line to Ann was typed; Bo's tab is on screen and learns Bo's world before the
        // send. The box must keep Ann: RefreshPartner asks the aim rule before it touches the person.
        var keep = new AimKeep();
        Assert.False(keep.TabChanged(InputAim.FollowsTab(false, "line for Ann")));
        Assert.True(keep.Kept);
        Assert.False(keep.MayFollow("line for Ann"));
        Assert.False(keep.ReleaseIfEmpty("line for Ann"));
        Assert.True(keep.Kept);

        var input = TestSource.Read("UI", "InputBar.cs");
        var refresh = TestSource.Body(input, "public void RefreshPartner(TabDefinition tab)");
        var rule = refresh.IndexOf("if (!keep.ReleaseIfEmpty(text)) return;", StringComparison.Ordinal);
        Assert.True(rule > 0);
        Assert.True(rule < refresh.IndexOf("tellTarget =", StringComparison.Ordinal));
        Assert.True(rule < refresh.IndexOf("LoadTab(tab)", StringComparison.Ordinal));

        // every other automatic change: a tab change goes through LoadTab's follow flag; the automatic channel only
        // while the box is empty (BoxBusy counts the typed text)
        var load = TestSource.Body(input, "public void LoadTab(TabDefinition tab, bool follow = true)");
        var gate = load.IndexOf("if (!keep.TabChanged(follow, tab)) return;", StringComparison.Ordinal);
        Assert.True(gate > 0, "LoadTab returns before it touches the channel or person when the line is kept");
        Assert.True(gate < load.IndexOf("channel =", StringComparison.Ordinal));
        Assert.True(gate < load.IndexOf("tellTarget =", StringComparison.Ordinal));
        Assert.Contains("AutoChannelDriver.BoxBusy(text.Length,", TestSource.Body(input, "private void StepAutoChannel()"));
        Assert.True(AutoChannelDriver.BoxBusy(5, 0, false, false, false));
    }

    [Fact]
    public void Clearing_a_kept_line_by_hand_ends_the_keep_so_the_next_line_goes_to_the_tab_on_screen()
    {
        // keep: Bo's tab left the row while a line to Bo was typed
        var bo = TabPresets.TellTab("Bo Ray@Northwind");
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say), bo };
        var hidden = new List<TabDefinition>();
        TellTabs.Hide(shown, hidden, bo.Id);
        var keep = new AimKeep();
        Assert.False(keep.TabChanged(InputAim.FollowsTab(false, "line for Bo")));
        // clear: the box is empty, so the keep ends once and the box takes General's channel
        Assert.True(keep.ReleaseIfEmpty(""));
        Assert.False(keep.Kept);
        Assert.False(keep.ReleaseIfEmpty(""));
        // a new line typed now is not kept: it goes where General sends, and a send re-aims nothing
        Assert.True(keep.MayFollow("new line"));
        Assert.False(keep.Sent());

        // in the box: RefreshPartner runs every frame for the tab on screen and re-aims to it when the keep ends
        var input = TestSource.Read("UI", "InputBar.cs");
        var refresh = TestSource.Body(input, "public void RefreshPartner(TabDefinition tab)");
        Before(refresh, "if (!keep.ReleaseIfEmpty(text)) return;", "LoadTab(tab);");
        Assert.Contains("else ui.Input.RefreshPartner(tab);", TestSource.Read("UI", "ChatWindow.cs"));
    }

    [Fact]
    public void A_channel_picked_by_hand_ends_the_keep_without_re_aiming()
    {
        // keep: a line to Bo is kept after Bo's tab hid; the player then picks Party by hand
        var keep = new AimKeep();
        Assert.False(keep.TabChanged(false));
        keep.HandPick();
        Assert.False(keep.Kept);
        // clearing the line afterwards leaves the pick: nothing re-aims to the tab on screen
        Assert.False(keep.ReleaseIfEmpty(""));
        Assert.False(keep.Sent());
        Assert.True(keep.MayFollow("next line")); // no longer kept: the box is the player's again

        // in the box: every hand pick calls keep.HandPick, never through LoadTab
        var input = TestSource.Read("UI", "InputBar.cs");
                Assert.Contains("keep.HandPick();", TestSource.Body(input, "public void SetChannel(SendChannel c, string? target, bool focus)")); // menus, StartTell
        Assert.Contains("keep.HandPick();", TestSource.Body(input, "public void CycleChannel(int dir)")); // Ctrl+Up / Ctrl+Down
        var picker = TestSource.Body(input, "private void PickFromPicker(SendChannel c)"); // the list and the tray
        Before(picker, "channel = c;", "keep.HandPick();");
        var person = TestSource.Body(input, "private void DrawTellTarget()");
        Assert.Contains("if (ImGui.IsItemEdited()) keep.HandPick();", person); // typing a person
        Before(person, "tellTarget = partner;", "keep.HandPick(); // the player's pick");
        // the keep is only ever changed through AimKeep
        Assert.DoesNotContain("aimKept", input);
    }

    [Fact]
    public void A_sent_kept_line_hands_the_box_back_to_the_tab_on_screen()
    {
        var keep = new AimKeep();
        keep.TabChanged(false);
        Assert.True(keep.Sent());
        Assert.False(keep.Kept);
        var send = TestSource.Body(TestSource.Read("UI", "InputBar.cs"), "private void TrySend()");
        Before(send, "if (keep.Sent())", "if (shown != null) LoadTab(shown);");
    }
    /// <summary>Both texts are in src, a first.</summary>
    private static void Before(string src, string a, string b)
    {
        var i = src.IndexOf(a, StringComparison.Ordinal);
        var j = src.IndexOf(b, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + a);
        Assert.True(j >= 0, "not found: " + b);
        Assert.True(i < j, a + " comes after " + b);
    }
}
