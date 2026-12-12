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

public class PadButtonTests
{
    [Fact]
    public void Auto_hides_the_button_until_a_controller_is_used_and_keeps_it_after()
    {
        var p = new PadPresence();
        Assert.False(PadPresence.ShowButton(PadButtonMode.Auto, p.Seen, padModeOn: false));
        Assert.False(p.Note(false, System.Numerics.Vector2.Zero, System.Numerics.Vector2.Zero));
        Assert.False(p.Note(false, new System.Numerics.Vector2(1f, -1f), new System.Numerics.Vector2(15f, 20f))); // drift
        Assert.True(p.Note(true, System.Numerics.Vector2.Zero, System.Numerics.Vector2.Zero)); // a button
        Assert.True(PadPresence.ShowButton(PadButtonMode.Auto, p.Seen, false));
        Assert.True(p.Note(false, System.Numerics.Vector2.Zero, System.Numerics.Vector2.Zero)); // stays for the session
    }

    [Theory] // Dalamud's raw readings (Core.PadStick): growing pushes count from half way on, never a reading of 1 or 2
    [InlineData(0f, 0f, false)]
    [InlineData(1f, 0f, false)]
    [InlineData(0f, -1f, false)]
    [InlineData(-1f, 1f, false)]
    [InlineData(2f, 0f, false)]
    [InlineData(49f, 0f, false)]
    [InlineData(50f, 0f, true)]
    [InlineData(0f, -60f, true)]
    [InlineData(99f, 99f, true)]
    [InlineData(float.NaN, 80f, false)]
    [InlineData(float.PositiveInfinity, 0f, false)]
    public void A_stick_counts_once_pushed_past_half_way(float x, float y, bool seen)
    {
        Assert.Equal(seen, new PadPresence().Note(false, new System.Numerics.Vector2(x, y), System.Numerics.Vector2.Zero));
        Assert.Equal(seen, new PadPresence().Note(false, System.Numerics.Vector2.Zero, new System.Numerics.Vector2(x, y)));
    }

    [Fact]
    public void The_stick_range_is_raw_and_grows_with_the_push()
    {
        Assert.Equal(new System.Numerics.Vector2(0.01f, -0.5f), PadStick.Unit(new System.Numerics.Vector2(1f, -50f)));
        Assert.Equal(new System.Numerics.Vector2(1f, -1f), PadStick.Unit(new System.Numerics.Vector2(150f, -300f)));
        Assert.Equal(System.Numerics.Vector2.Zero, PadStick.Unit(new System.Numerics.Vector2(float.NaN, 10f)));
        var last = -1f;
        for (var r = 0; r <= 100; r++) // never a jump back down as the stick moves out
        {
            var p = PadStick.Push(new System.Numerics.Vector2(r, 0f));
            Assert.True(p >= last);
            last = p;
        }
        // the three stick readers all go through it
        Assert.Contains("PadStick.Unit(pad.RightStick).Y", TestSource.Read("UI", "PadNav.cs"));
        Assert.DoesNotContain("1.5f", TestSource.Read("UI", "PadNav.cs"));
        Assert.DoesNotContain("1.5f", TestSource.Read("Core", "PadKeyboard.cs"));
        Assert.DoesNotContain("1.5f", TestSource.Read("Core", "PadPresence.cs"));
    }

    [Fact]
    public void Always_and_Never_ignore_the_pad_and_Auto_shows_it_while_controller_mode_is_on()
    {
        Assert.True(PadPresence.ShowButton(PadButtonMode.Always, false, false));
        Assert.False(PadPresence.ShowButton(PadButtonMode.Never, true, true));
        Assert.True(PadPresence.ShowButton(PadButtonMode.Auto, false, padModeOn: true)); // switched on from Settings: the way out is there
        Assert.True(PadPresence.ShowButton((PadButtonMode)9, true, false)); // an unknown value acts as Auto
    }

    [Fact]
    public void Auto_is_the_default_and_survives_a_save()
    {
        Assert.Equal(PadButtonMode.Auto, new ChatSettings().PadButton);
        Assert.Equal(PadButtonMode.Auto, JsonConvert.DeserializeObject<ChatSettings>("{}")!.PadButton);
        Assert.Equal(PadButtonMode.Auto, JsonConvert.DeserializeObject<ChatSettings>("{\"PadButton\":200}")!.PadButton);
        var back = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(new ChatSettings { PadButton = PadButtonMode.Never }))!;
        Assert.Equal(PadButtonMode.Never, back.PadButton);
    }

    [Fact]
    public void Both_places_of_the_button_follow_the_setting_and_controller_mode_stays_in_Settings()
    {
        var win = TestSource.Read("UI", "ChatWindow.cs");
        Assert.Contains("UpdatePadButton(s);", TestSource.Body(win, "public override void PreDraw()"));
        var update = TestSource.Body(win, "private void UpdatePadButton(ChatSettings s)");
        Assert.Contains("padPresence.Note(pad.Held != 0, pad.LeftStick, pad.RightStick);", update);
        Assert.Contains("PadPresence.ShowButton(s.PadButton, padPresence.Seen, pad.PadMode)", update);
        // the title bar list is swapped only when the choice changes: no list per frame
        Assert.Contains("if (show == PadButtonShown) return;", TestSource.Body(win, "private void ShowPadButton(bool show)"));
        var bar = TestSource.Read("UI", "TabBar.cs");
        var trailing = TestSource.Body(bar, "private void TrailingButtons(ChatSettings settings)");
        Assert.True(trailing.IndexOf("if (ui.Main.PadButtonShown)", StringComparison.Ordinal) < trailing.IndexOf("##pc_tpad", StringComparison.Ordinal));
        Assert.Contains("TrailingWidth(settings, gap, ui.Main.PadButtonShown)", bar);
        var settings = TestSource.Read("UI", "SettingsWindow.cs");
        var controller = TestSource.Body(settings, "private void InputAndController()");
        Assert.Contains("ui.Pad.Toggle()", controller); // the settings button is not tied to the window's button
        Assert.Contains("s.PadButton", controller);
    }
}

public class NoBorderTests
{
    [Fact]
    public void Off_by_default_and_survives_a_save()
    {
        Assert.False(new ChatSettings().NoBorder);
        Assert.False(JsonConvert.DeserializeObject<ChatSettings>("{}")!.NoBorder);
        Assert.True(JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(new ChatSettings { NoBorder = true }))!.NoBorder);
    }

    [Fact]
    public void The_border_style_is_pushed_after_the_theme_and_popped_before_it()
    {
        var win = TestSource.Read("UI", "ChatWindow.cs");
        var pre = TestSource.Body(win, "public override void PreDraw()");
        Assert.Contains("if (s.NoBorder)", pre);
        Assert.Contains("ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);", pre);
        // after the theme (so it wins over the theme's 1 px) ...
        Assert.True(pre.IndexOf("PrimeTheme.PushWindow(", StringComparison.Ordinal) < pre.IndexOf("WindowBorderSize, 0f", StringComparison.Ordinal));
        // ... and popped in PostDraw (which Dalamud also calls for a collapsed window) before the theme: the stack stays balanced
        var post = TestSource.Body(win, "public override void PostDraw()");
        Assert.True(post.IndexOf("PopBorder();", StringComparison.Ordinal) < post.IndexOf("PrimeTheme.PopWindow();", StringComparison.Ordinal));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(win, @"PopBorder\(\);"));
        Assert.Contains("if (!borderPushed) return;", TestSource.Body(win, "private void PopBorder()"));
        Assert.Contains("s.NoBorder", TestSource.Read("UI", "SettingsWindow.cs"));
    }
}
