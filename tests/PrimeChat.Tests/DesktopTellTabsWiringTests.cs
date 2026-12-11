// The desktop window's close and pin for tell tabs, wiring (WinForms and the game side are not unit-testable). Plain
// text only, so this file also compiles on a tree without the feature and fails there.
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

    [Fact]
    public void The_framework_thread_does_the_windows_asks_through_ChatUi()
    {
        var host = Src("Game/DesktopWindowHost.cs");
        var tick = Between(host, "public void Tick(ChatHost host)", "public void Dispose()");
        Assert.Contains("TabActions.Drain(", tick);
        Assert.Contains("if (a.Kind == DesktopTabActionKind.Close) ui.CloseTellTab(a.TabId);", tick);
        Assert.Contains("else ui.SetPinned(a.TabId, a.Kind == DesktopTabActionKind.Pin);", tick);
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
    public void The_window_has_the_close_button_Ctrl_W_and_the_pin_and_close_menu()
    {
        var host = Src("Game/DesktopWindowHost.cs");
        var form = host.Substring(host.IndexOf("internal sealed class DesktopForm", StringComparison.Ordinal));
        Assert.Contains("ToolStripMenuItem pinItem = new(TellTabs.PinItem);", form);
        Assert.Contains("ToolStripMenuItem closeItem = new(TellTabs.CloseItem) { ShortcutKeyDisplayString = DesktopTabs.CloseKey };", form);
        Assert.Contains("tabBox.ContextMenuStrip = tabMenu;", form);
        Assert.Contains("top.Controls.Add(closeTab);", form);
        Assert.Contains("closeTab.Click += (_, _) => Guard(CloseShownTellTab);", form);
        Assert.Contains("closeItem.Click += (_, _) => Guard(CloseShownTellTab);", form);
        Assert.Contains("Ask(DesktopTabs.Pin(tabs[i].Id, tabs[i].Partner, !tabs[i].Pinned));", form);
        Assert.Contains("pinItem.Checked = tabs[i].Pinned;", form);
        var keys = Between(form, "private void OnFormKeyDown(", "private int ShownIndex");
        Assert.Contains("e.KeyCode == Keys.W", keys);
        Assert.Contains("Guard(CloseShownTellTab);", keys);
        Assert.Contains("host.TabActions.TryQueue(a)", form);

        // the window never changes a tab itself: only ChatUi does, on the framework thread
        Assert.DoesNotContain("RemoveTab(", host);
        Assert.DoesNotContain("SetTabs(", host);
        Assert.DoesNotMatch(@"\.Pinned\s*=(?!=)", host); // no assignment (comparisons are fine)
    }

    [Fact]
    public void The_picker_shows_a_pin_and_reads_the_tabs_again_once_a_close_or_pin_is_done()
    {
        var host = Src("Game/DesktopWindowHost.cs");
        var refresh = Between(host, "private void RefreshTabs()", "private void ShowFeed(");
        Assert.Contains("DesktopTabs.Label(snap[i].Name, snap[i].TellPartner, snap[i].Pinned)", refresh);
        Assert.Contains("snap[i].Pinned == tabs[i].Pinned", refresh);
        Assert.Contains("UpdateTabControls();", refresh);
        var tick = Between(host, "private void OnTick()", "private void RefreshTabs()");
        Assert.Contains("var tabActionsDone = refreshTabsSoon && !host.TabActions.Busy;", tick);
    }

    [Fact]
    public void Both_windows_use_the_same_words_for_pin_and_close()
    {
        var tellTabs = Src("Core/TellTabs.cs");
        Assert.Contains("public const string PinItem = \"Pin (stays after you log out)\";", tellTabs);
        Assert.Contains("public const string CloseItem = \"Close tell tab\";", tellTabs);
        var tabBar = Src("UI/TabBar.cs");
        Assert.Contains("\"Pin (stays after you log out)\"", tabBar);
        Assert.Contains("\"Close tell tab\", \"Ctrl+W\"", tabBar);
        Assert.Contains("SetStatus(TellTabs.PinnedNote(pinned), StatusKind.Info);", Src("UI/ChatUi.cs"));
    }
}
