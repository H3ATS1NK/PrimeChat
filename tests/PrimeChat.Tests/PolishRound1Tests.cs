// Polish round 1 (2026-12-09): defects found by the review round, each pinned here.
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public sealed class PolishRound1Tests : IDisposable
{
    private readonly string dir = TempDir();
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    private static string Source(params string[] path)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "PrimeChat.csproj"))) d = d.Parent;
        Assert.NotNull(d);
        var text = File.ReadAllText(Path.Combine(new[] { d!.FullName }.Concat(path).ToArray()));
        return Regex.Replace(text, @"//.*?$", "", RegexOptions.Multiline); // comments do not count
    }

    [Fact]
    public void Source_InGameInput_SendsOnlyOnAFreshEnterPress_NeverOnKeyRepeat()
    {
        var code = Source("UI", "InputBar.cs");
        // ImGui's IsKeyPressed(key) repeats while the key is held: every Enter check must pass repeat: false
        Assert.Empty(Regex.Matches(code, @"IsKeyPressed\(ImGuiKey\.(Keypad)?Enter\)"));
        Assert.Contains("if (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)) TrySend();", code);
        // the two places that send: that Enter, and the on-screen keyboard's Send / Start (controller mode)
        Assert.Equal(2, Regex.Matches(code, @"\bTrySend\(\);").Count);
        Assert.Contains("TrySend();", TestSource.Body(code, "internal void SendFromPadKeyboard()"));
    }

    [Fact]
    public void Source_DesktopWindow_EnterInTheTellNameBox_DoesNotSendWhenHeld()
    {
        var code = Source("Game", "DesktopWindowHost.cs");
        Assert.Contains("input.Focus(); enterDown = true;", code);
        Assert.Contains("if (enterDown) return;", code);
    }

    [Fact]
    public void Source_RestoreAtStart_RoutesOverACopyOfTheTabs()
    {
        var code = Source("Core", "ChatStore.cs");
        Assert.Contains("tabSnap = new List<TabState>(tabs);", code);
        Assert.DoesNotContain("tabSnap = tabs;", code);
    }

    [Fact]
    public void RestoreAtStart_StillWorks_WhenATellTabAppearsRightAfter()
    {
        var s = new ChatStore(1000, new[] { TabPresets.Create("general") }, autoTellTabs: true, maxTellTabs: 4);
        var restored = new[] { Msg(ChatChannel.Say, "Alice Doe", "old line", T0.AddMinutes(-5)) };
        s.Add(Msg(ChatChannel.TellIncoming, "Bob Roe", "hi", T0)); // makes a tell tab
        s.AddHistory(restored);
        var all = new List<ChatMessage>();
        s.CopyAll(all);
        Assert.Contains(all, m => m.PlainText == "old line");
        Assert.Contains(all, m => m.PlainText == "hi");
        Assert.Contains(s.TabsSnapshot(), t => t.TellPartner != null);
    }

    [Fact]
    public void Source_History_FlushesEachLineBeforeItCountsAsWritten()
    {
        var code = Source("Core", "History.cs");
        var write = code.IndexOf("fs.Write(bytes, 0, bytes.Length);", StringComparison.Ordinal);
        var flush = code.IndexOf("fs.Flush();", write, StringComparison.Ordinal);
        var counted = code.IndexOf("lastWrittenSeq = seq;", write, StringComparison.Ordinal);
        Assert.True(write > 0 && flush > write && counted > flush);
    }

    [Fact]
    public void History_LinesAreOnDiskAfterFlush_AndReadableByASecondStore()
    {
        var options = new HistoryOptions { Directory = dir };
        using var a = new JsonlHistoryStore(options, () => T0);
        for (var i = 0; i < 50; i++) a.Append(At(i, ChatChannel.Say, "Alice Doe", "line " + i));
        Assert.Equal(50, a.Flush());
        Assert.Null(a.LastError);
        using var b = new JsonlHistoryStore(options, () => T0); // while the first is still open
        Assert.Equal(50, b.ReadRecent(100).Count);
    }

    [Fact]
    public void Source_ConfigSave_IsTriedAgainAfterAFailure()
    {
        var code = Source("Game", "ChatHost.cs");
        Assert.Matches(new Regex(@"catch \(Exception ex\)\s*\{\s*BridgeLog\.Warn\(ex, ""save config""\);\s*SaveRetries\+\+;\s*if \(!disposed\) RequestSave\(\);"), code);
    }

    [Fact]
    public void Source_SearchKeys_DoNotActWhileAnotherFieldOrWindowHasTheKeyboard()
    {
        // Esc closes the search from its own box, but not while another field (the tell-name box) has the keyboard
        Assert.Contains("ui.Search.IsOpen && !ui.Input.Active && (!ImGui.GetIO().WantTextInput || ui.Search.Typing)", Source("UI", "ChatWindow.cs"));
        Assert.Contains("!ImGui.GetIO().WantTextInput && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)", Source("UI", "SearchPanel.cs"));
    }
}
