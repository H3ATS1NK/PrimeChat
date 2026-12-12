// 2026-12-12 tester requests: layout options (compact channel picker, tab row position, controller button, no border).

using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

public class ChannelTrayTests
{
    [Fact]
    public void Every_send_channel_is_in_the_tray_exactly_once()
    {
        var all = Enum.GetValues<SendChannel>();
        var inTray = ChannelTray.Columns.SelectMany(c => c).ToList();
        Assert.Equal(all.Length, inTray.Count);
        Assert.Equal(all.OrderBy(c => c), inTray.OrderBy(c => c));
        Assert.Equal(ChannelTray.Columns.Count, ChannelTray.Headings.Count);
        Assert.Equal(ChannelTray.Columns.Max(c => c.Length), ChannelTray.Rows);
    }

    [Fact]
    public void The_compact_tag_is_the_feeds_line_tag_and_tells_channels_apart()
    {
        foreach (var c in Enum.GetValues<SendChannel>())
        {
            Assert.Equal(Channels.ShortTag(SendChannels.ToChatChannel(c)), ChannelTray.Tag(c));
            Assert.False(string.IsNullOrEmpty(ChannelTray.Tag(c)));
        }
        var tags = Enum.GetValues<SendChannel>().Select(ChannelTray.Tag).ToList();
        Assert.Equal(tags.Count, tags.Distinct().Count());
        Assert.Equal("S", ChannelTray.Tag(SendChannel.Say));
        Assert.Equal("FC", ChannelTray.Tag(SendChannel.FreeCompany));
        Assert.Equal("LS3", ChannelTray.Tag(SendChannel.Ls3));
        Assert.Equal("CW1", ChannelTray.Tag(SendChannel.Cwls1));
        Assert.Equal("CW8", ChannelTray.Tag(SendChannel.Cwls8));
        Assert.Equal("T", ChannelTray.Tag(SendChannel.Tell));
    }

    [Fact]
    public void Labels_are_built_once_and_keep_one_id_for_the_compact_button()
    {
        foreach (var c in Enum.GetValues<SendChannel>())
        {
            Assert.Same(ChannelTray.CompactLabel(c), ChannelTray.CompactLabel(c)); // no new string per frame
            Assert.Same(ChannelTray.TrayLabel(c), ChannelTray.TrayLabel(c));
            Assert.Same(ChannelTray.Tip(c), ChannelTray.Tip(c));
            Assert.EndsWith("###pc_chan", ChannelTray.CompactLabel(c));
            Assert.StartsWith(SendChannels.Label(c) + " (" + SendChannels.Prefix(c) + ")", ChannelTray.Tip(c));
        }
        var trayIds = Enum.GetValues<SendChannel>().Select(ChannelTray.TrayLabel).ToList();
        Assert.Equal(trayIds.Count, trayIds.Distinct().Count());
        Assert.Equal("?", ChannelTray.Tag((SendChannel)200)); // an unknown value never throws
    }

    [Fact]
    public void The_tray_opens_upward_only_when_it_fits_above()
    {
        Assert.True(ChannelTray.OpensUpward(pickerTop: 700, screenTop: 0, trayHeight: 300));
        Assert.True(ChannelTray.OpensUpward(300, 0, 300));
        Assert.False(ChannelTray.OpensUpward(120, 0, 300));
        Assert.False(ChannelTray.OpensUpward(1100, 900, 300)); // a window near the top of the screen
    }

    [Fact]
    public void Compact_is_the_default_and_survives_a_save()
    {
        Assert.Equal(ChannelPickerStyle.Compact, new ChatSettings().ChannelPicker);
        var s = new ChatSettings { ChannelPicker = ChannelPickerStyle.Full };
        var back = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(s))!;
        Assert.Equal(ChannelPickerStyle.Full, back.ChannelPicker);
        // an old config without the field, and one with a value this build does not know
        Assert.Equal(ChannelPickerStyle.Compact, JsonConvert.DeserializeObject<ChatSettings>("{}")!.ChannelPicker);
        Assert.Equal(ChannelPickerStyle.Compact, JsonConvert.DeserializeObject<ChatSettings>("{\"ChannelPicker\":9}")!.ChannelPicker);
    }

    [Fact]
    public void The_input_bar_draws_the_picker_the_setting_names_and_both_pick_the_same_way()
    {
        var src = TestSource.Read("UI", "InputBar.cs");
        var picker = TestSource.Body(src, "private void DrawChannelPicker()");
        Assert.Contains("ChannelPickerStyle.Compact) DrawChannelTag();", picker);
        Assert.Contains("else DrawChannelList();", picker);
        var tag = TestSource.Body(src, "private void DrawChannelTag()");
        Assert.Contains("ChannelTray.CompactLabel(channel)", tag);
        Assert.Contains("ImGui.OpenPopup(TrayPopup);", tag);
        var tray = TestSource.Body(src, "private void DrawTray(Vector2 min, Vector2 max)");
        Assert.Contains("ui.PadBackPressed", tray); // B closes it
        Assert.Contains("ImGui.SetItemDefaultFocus();", TestSource.Body(src, "private void TrayEntry(SendChannel c)")); // the pad starts on the current channel
        Assert.Contains("ChannelPicker", TestSource.Read("UI", "SettingsWindow.cs"));
    }
}


public class TabRowPositionTests
{
    [Fact]
    public void Top_is_the_default_so_nothing_moves_for_current_players()
    {
        Assert.Equal(TabRowPosition.Top, new ChatSettings().TabRow);
        Assert.Equal(TabRowPosition.Top, JsonConvert.DeserializeObject<ChatSettings>("{}")!.TabRow);
        Assert.Equal(TabRowPosition.Top, JsonConvert.DeserializeObject<ChatSettings>("{\"TabRow\":7}")!.TabRow);
        var back = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(new ChatSettings { TabRow = TabRowPosition.Bottom }))!;
        Assert.Equal(TabRowPosition.Bottom, back.TabRow);
    }

    [Fact]
    public void At_the_bottom_the_row_sits_right_above_the_input_and_the_lines_fill_the_rest()
    {
        // content from y=30, 400 high; tab row 28; input + status 40 under it
        var y = WindowLayout.BottomTabRowY(contentTop: 30, contentHeight: 400, tabRowHeight: 28, belowHeight: 40, minFeedHeight: 44);
        Assert.Equal(30 + 400 - 40 - 28, y);
        Assert.Equal(30 + 400, y + 28 + 40); // row and input end at the window's bottom
        // the lines go from the top (or under a search row) to the row, less ImGui's gap after them
        Assert.Equal(y - 30 - 6, WindowLayout.FeedHeightAbove(y, cursorY: 30, itemSpacingY: 6, lineHeight: 22));
        Assert.Equal(y - 64 - 6, WindowLayout.FeedHeightAbove(y, cursorY: 64, itemSpacingY: 6, lineHeight: 22));
    }

    [Fact]
    public void A_tiny_window_keeps_room_for_lines_above_the_row()
    {
        var y = WindowLayout.BottomTabRowY(30, 60, 28, 40, 44);
        Assert.Equal(30 + 44, y); // never above the top, never less than the minimum for the lines
        Assert.Equal(22, WindowLayout.FeedHeightAbove(y, cursorY: 70, itemSpacingY: 6, lineHeight: 22)); // at least one line
        Assert.Equal(30, WindowLayout.BottomTabRowY(30, 10, 28, 40, -5)); // a nonsense minimum counts as 0
    }

    [Fact]
    public void The_window_draws_the_tab_row_first_in_both_places()
    {
        var src = TestSource.Read("UI", "ChatWindow.cs");
        var draw = TestSource.Body(src, "private void DrawInner()");
        // the row is drawn before the tab on screen is read, the lines and the input: one tab per frame for all of them
        var row = draw.IndexOf("DrawTabRow();", StringComparison.Ordinal);
        Assert.True(row > 0);
        Assert.True(row < draw.IndexOf("var tab = Tabs.Current;", StringComparison.Ordinal));
        Assert.True(row < draw.IndexOf("feed.Draw(", StringComparison.Ordinal));
        Assert.True(row < draw.IndexOf("ui.Input.Draw();", StringComparison.Ordinal));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(draw, @"Tabs\.Draw\(|DrawTabRow\(\);"));
        Assert.Contains("settings.TabRow == TabRowPosition.Bottom", draw);
        Assert.Contains("TabRow", TestSource.Read("UI", "SettingsWindow.cs"));
    }
}
