// The desktop window's close and pin for tell tabs, wiring (WinForms and the game side are not unit-testable; every
// choice is in Core's DesktopTabPicker, tested in DesktopTellTabsTests). Plain text only, so this file also compiles on
// a tree without the feature and fails there.
using Xunit;

public class DesktopTellTabsWiringTests
{
    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

    private static string Between(string text, string from, string to)
    {
        var a = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, "missing: " + from);
        var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
        Assert.True(b > a, "missing after it: " + to);
        return text.Substring(a, b - a);
    }

    private static string Form() { var h = Src("Game/DesktopWindowHost.cs"); return h.Substring(h.IndexOf("internal sealed class DesktopForm", StringComparison.Ordinal)); }

    [Fact]
    public void The_framework_thread_does_the_windows_asks_through_ChatUi()
    {
        var host = Src("Game/DesktopWindowHost.cs");
        var tick = Between(host, "public void Tick(ChatHost host)", "public void Dispose()");
        Assert.Contains("TabActions.Drain(", tick);
        Assert.Contains("if (a.Kind == DesktopTabActionKind.Close) ui.CloseTellTab(a.TabId);", tick);
        Assert.Contains("else ui.SetPinned(a.TabId, a.Kind == DesktopTabActionKind.Pin);", tick);
        Assert.Contains("(a, ex) => BridgeLog.Warn(ex, \"desktop window: tell tab \" + a.Kind)", tick);
        Assert.Contains("TabActions.Clear();", Between(host, "public void Dispose()", "internal sealed record DesktopSnapshot"));

        // ChatHost knows the UI only as IChatUi: the interface has both, and ChatUi's are public, so they implement them
        // (an internal method would leave the interface's empty default in place and the click would do nothing).
        var contracts = Src("Contracts/Contracts.cs");
        Assert.Contains("void CloseTellTab(string tabId) { }", contracts);
        Assert.Contains("void SetPinned(string tabId, bool pinned) { }", contracts);
        var ui = Src("UI/ChatUi.cs");
        Assert.Contains("public void CloseTellTab(string tabId)", ui);
        Assert.Contains("public void SetPinned(string tabId, bool pinned)", ui);
    }

    [Fact]
    public void Every_control_goes_through_the_picker()
    {
        var form = Form();
        Assert.Contains("ToolStripMenuItem pinItem = new(TellTabs.PinItem);", form);
        Assert.Contains("ToolStripMenuItem closeItem = new(TellTabs.CloseItem) { ShortcutKeyDisplayString = DesktopTabs.CloseKey };", form);
        Assert.Contains("tabBox.ContextMenuStrip = tabMenu;", form);
        Assert.Contains("top.Controls.Add(closeTab);", form);
        Assert.Contains("closeTab.Click += (_, _) => Guard(CloseByClick);", form);
        Assert.Contains("closeItem.Click += (_, _) => Guard(CloseByClick);", form);
        Assert.Contains("ShowAsked(picker.CloseClick(Environment.TickCount64, SystemInformation.DoubleClickTime));", form);
        Assert.Contains("pinItem.Click += (_, _) => Guard(() => ShowAsked(picker.TogglePin()));", form);
        Assert.Contains("if (!picker.MenuOpens(out var pinned)) { e.Cancel = true; return; }", form);
        Assert.Contains("pinItem.Checked = pinned;", form);
        Assert.Contains("var line = picker.Ask(plan, host.TabActions.TryQueue);", form);

        // Ctrl+W: the first press only; the key's release (or leaving the window) arms it again
        var keys = Between(form, "private void OnFormKeyDown(", "private void CloseByClick()");
        Assert.Contains("e.KeyCode == Keys.W", keys);
        Assert.Contains("Guard(() => ShowAsked(picker.CloseKeyDown(DesktopTabs.HasDraft(input.Text))));", keys);
        Assert.Contains("KeyUp += (_, e) => { if (e.KeyCode == Keys.W) picker.CloseKeyUp(); };", form);
        Assert.Contains("Deactivate += (_, _) => picker.CloseKeyUp();", form);

        // the window never changes a tab itself, and keeps no tab list of its own beside the picker's
        var host = Src("Game/DesktopWindowHost.cs");
        Assert.DoesNotContain("RemoveTab(", host);
        Assert.DoesNotContain("SetTabs(", host);
        Assert.DoesNotMatch(@"\.Pinned\s*=(?!=)", host);
        Assert.DoesNotContain("private string? tabId;", form);
        Assert.DoesNotContain("tabs.FindIndex(", form);
    }

    [Fact]
    public void The_window_reads_the_tabs_when_the_picker_says_and_shows_its_choice()
    {
        var form = Form();
        var tick = Between(form, "private void OnTick()", "private void RefreshTabs(");
        Assert.Contains("var actionsBusy = host.TabActions.Busy;", tick);
        Assert.Contains("if (picker.ShouldRead(now, actionsBusy)) RefreshTabs(now, actionsBusy);", tick);
        Assert.Contains("store.CopyFeed(shownId, lines, ref seenVersion)", tick);
        var refresh = Between(form, "private void RefreshTabs(", "private void ShowFeed(");
        Assert.Contains("if (picker.Read(store.TabsSnapshot(), now, actionsBusy))", refresh);
        Assert.Contains("foreach (var label in picker.Labels) tabBox.Items.Add(label);", refresh);
        Assert.Contains("var idx = picker.ShownIndex;", refresh);
        Assert.Contains("if (idx >= 0 && tabBox.SelectedIndex != idx) tabBox.SelectedIndex = idx;", refresh);
        Assert.Contains("UpdateTabControls();", refresh);
        Assert.Contains("if (picker.Select(tabBox.SelectedIndex)) { seenVersion = long.MinValue; feedShownAt = 0; }", form);
    }

    [Fact]
    public void A_typed_line_keeps_its_channel_and_person_unless_the_player_picks_a_tab()
    {
        var form = Form();
        // the picker decides before the box is touched; the window keeps no "set for" tab of its own beside the picker's
        var apply = Between(form, "private void ApplyTabChannel()", "private void UpdateCounter()");
        Assert.Contains("var aim = picker.Aim(input.Text);", apply);
        Assert.Contains("aim == DesktopAim.Keep) return;", apply);
        Assert.Contains("input.TextLength != 0", apply);
        Assert.Contains("SelectedChannel != lastFollowedChannel", apply);
        Assert.True(apply.IndexOf("picker.Aim(", StringComparison.Ordinal) < apply.IndexOf("channelBox.SelectedIndex", StringComparison.Ordinal));
        Assert.DoesNotContain("channelSetFor", form);
        // every change of the tab on screen goes through it: the picker's selection and every read of the tabs
        Assert.Contains("ApplyTabChannel();", Between(form, "tabBox.SelectedIndexChanged += ", "tabMenu.Opening += "));
        Assert.Contains("ApplyTabChannel();", Between(form, "private void RefreshTabs(", "private void ShowFeed("));
        // once the box is empty (the line was sent, which clears it, or cleared by hand), a kept box follows the tab again
        var typing = Between(form, "input.TextChanged += ", "target.TextChanged += ");
        Assert.Contains("if (picker.InputChanged(input.Text)) ApplyTabChannel();", typing);
        Assert.Contains("if (input.Text == waitingText) input.Clear();", form);
        // a channel or person set by hand ends a keep: both boxes tell the picker on every change. That is safe only
        // while the window itself sets them in these places alone: the start (before the handlers), ApplyTabChannel
        // after an aim at the tab, Ctrl+R, Ctrl+Up/Down and a channel command typed alone ("/p", which also tells the
        // picker itself). A new place must keep that true.
        Assert.Contains("target.TextChanged += (_, _) => Guard(() => { picker.ChannelPicked(); UpdateCounter(); });", form);
        // ... and the chat channel keys (a key is the player's pick too; only the way back after its one message is not)
        Assert.Contains("if (!goingBack) picker.ChannelPicked();", Between(form, "channelBox.SelectedIndexChanged += ", "KeyDown += OnFormKeyDown;"));
        Assert.Equal(7, System.Text.RegularExpressions.Regex.Matches(form, @"channelBox\.SelectedIndex\s*=(?!=)").Count);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(form, @"target\.Text\s*=(?!=)").Count);
        Assert.Contains("picker.ChannelPicked(); // the player's own pick", form);
        // W released while the tab menu had the keys arms Ctrl+W again
        Assert.Contains("tabMenu.Closed += (_, _) => picker.CloseKeyUp();", form);
        // the README says once, in the tell-tab line, that Ctrl+W needs an empty input box
        Assert.Contains("or with Ctrl+W (R2 in controller mode) while the input box is empty.", Src("README.md"));
    }

    [Fact]
    public void Both_windows_use_the_same_words_for_pin_and_close()
    {
        var tellTabs = Src("Core/TellTabs.cs");
        Assert.Contains("public const string PinItem = \"Pin (stays open after you log out)\";", tellTabs);
        Assert.Contains("public const string CloseItem = \"Close tell tab\";", tellTabs);
        var tabBar = Src("UI/TabBar.cs");
        Assert.Contains("ImGui.MenuItem(TellTabs.PinItem, \"\", ref pinned)", tabBar);
        Assert.Contains("ImGui.MenuItem(TellTabs.CloseItem, \"Ctrl+W\")", tabBar);
        Assert.Contains("s += \"\\n\" + TellTabs.TabTip(tab.Pinned);", tabBar);
        var chatUi = Src("UI/ChatUi.cs");
        Assert.Contains("SetStatus(TellTabs.PinnedNote(pinned), StatusKind.Info);", chatUi);
        Assert.Contains("SetStatus(TellTabs.NotATellTabNote(pad), StatusKind.Info);", chatUi);
        Assert.Contains("if (!TellTabs.KeyMayClose(Input.Draft)) { SetStatus(TellTabs.KeyNeedsEmptyInputNote(pad), StatusKind.Info); return; }", chatUi);
        // the desktop window's words and aim are the same sources
        var desktop = Src("Core/DesktopTabs.cs");
        Assert.Contains("NotATellTab = TellTabs.NotATellTabNote(false);", desktop);
        Assert.Contains("DraftKeepsTab = TellTabs.KeyNeedsEmptyInputNote(false);", desktop);
        Assert.Contains(": TellTabs.TabTip(pinned)", desktop);
        Assert.Contains("HasDraft(string? inputText) => !TellTabs.KeyMayClose(inputText);", desktop);
        // one aim rule: the picker runs the chat window's Core, not a copy of it
        Assert.Contains("return keep.TabChanged(InputAim.FollowsTab(picked, draft), t) ? DesktopAim.ToTab : DesktopAim.Keep;", desktop);
        Assert.Contains("var picked = landing.TakePick(t.Id) | aimedFor == null;", desktop);
        Assert.Contains("landing.Pick(tabs[index].Id);", desktop);
        Assert.Contains("ShownId = landing.Frame(ShownId, tabs);", desktop);
        Assert.Contains("if (!keep.ReleaseIfEmpty(draft)) return false;", desktop);
        Assert.Contains("public void ChannelPicked() => keep.HandPick();", desktop);
    }
}
