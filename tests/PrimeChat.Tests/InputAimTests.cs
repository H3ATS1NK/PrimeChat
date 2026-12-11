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
        Assert.False(InputAim.FollowsTab(bo.Id, shown, "private reply for Bo"), how);
        Assert.True(InputAim.FollowsTab(bo.Id, shown, ""), how); // an empty box follows the tab on screen
    }

    [Fact]
    public void The_players_own_pick_of_a_tab_still_moves_the_box()
    {
        var bo = TabPresets.TellTab("Bo Ray@Northwind");
        var shown = new List<TabDefinition> { Tab("gen", ChatChannel.Say), bo };
        Assert.True(InputAim.FollowsTab(bo.Id, shown, "hello")); // Bo's tab is still there: the player picked General
        Assert.True(InputAim.FollowsTab(null, shown, "hello"));
    }

    [Fact]
    public void The_chat_window_and_input_box_apply_the_rule()
    {
        var window = TestSource.Read("UI", "ChatWindow.cs");
        var follow = window.IndexOf("var follow = InputAim.FollowsTab(shownTabId, settings.Tabs, ui.Input.Draft);", StringComparison.Ordinal);
        Assert.True(follow > 0);
        Assert.True(follow < window.IndexOf("shownTabId = tab.Id;", follow, StringComparison.Ordinal)); // asked before the new tab is noted
        Assert.Contains("ui.Input.LoadTab(tab, follow);", window);
        Assert.Equal(1, Count(window, ".LoadTab("));
        var load = TestSource.Body(TestSource.Read("UI", "InputBar.cs"), "public void LoadTab(TabDefinition tab, bool follow = true)");
        Assert.True(load.IndexOf("if (!follow) return;", StringComparison.Ordinal) < load.IndexOf("channel =", StringComparison.Ordinal));
        var close = TestSource.Body(TestSource.Read("UI", "ChatUi.cs"), "internal void CloseTellTab(");
        Assert.Contains("TellTabs.Hide(s.Tabs, s.HiddenTellTabs, tabId)", close);
    }

}
