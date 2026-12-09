// The 2026-12-09 freeze sweep: no heavy work on the game thread when a setting changes.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class SetTabsUnchangedRoutingTests
{
    private static TabDefinition Tab(string id, params ChatChannel[] ch) =>
        new() { Id = id, Name = id, Channels = new HashSet<ChatChannel>(ch) };

    private static List<ChatMessage> Feed(ChatStore s, string tab)
    {
        var l = new List<ChatMessage>();
        long v = -1;
        s.CopyFeed(tab, l, ref v);
        return l;
    }

    [Fact]
    public void SameRouting_IgnoresNameAndDisplayFlags_ButNotChannelsRulesOrPartner()
    {
        var a = Tab("a", ChatChannel.Say);
        var b = a.Clone();
        b.Name = "Renamed"; b.ShowChannelTag = false; b.FoldSpam = false; b.CountUnread = false;
        Assert.True(a.SameRouting(b));

        var c = a.Clone(); c.Channels.Add(ChatChannel.Party);
        Assert.False(a.SameRouting(c));
        var d = a.Clone(); d.Rules.Add(new FilterRule { Pattern = "x" });
        Assert.False(a.SameRouting(d));
        var e = a.Clone(); e.TellPartner = "Al@World";
        Assert.False(a.SameRouting(e));
        var f = d.Clone(); f.Rules[0].Pattern = "y";
        Assert.False(d.SameRouting(f));
    }

    [Fact]
    public void RenamingATab_KeepsItsFeed_AndUnread()
    {
        var s = new ChatStore(1000, new[] { Tab("a", ChatChannel.Say), Tab("b", ChatChannel.Party) });
        s.Add(Msg(ChatChannel.Say, "A B", "s"));
        s.Add(Msg(ChatChannel.Party, "A B", "p"));
        var before = s.TabsSnapshot();
        var renamed = before.Select(t => t.Clone()).ToList();
        renamed[0].Name = "New name";
        s.SetTabs(renamed);
        Assert.Equal(new[] { "s" }, Feed(s, "a").Select(m => m.PlainText));
        Assert.Equal(new[] { "p" }, Feed(s, "b").Select(m => m.PlainText));
        Assert.Equal(1, s.UnreadCount("a"));
        Assert.Equal("New name", s.TabsSnapshot()[0].Name);
    }

    [Fact]
    public void AChangedTab_StillPicksUpUnroutedLines_AndOthersAreUntouched()
    {
        var s = new ChatStore(1000, new[] { Tab("a", ChatChannel.Say) });
        s.Add(Msg(ChatChannel.Party, "A B", "p")); // no tab shows it yet
        var defs = s.TabsSnapshot().Select(t => t.Clone()).ToList();
        defs.Add(Tab("c", ChatChannel.Party));
        s.SetTabs(defs);
        Assert.Equal(new[] { "p" }, Feed(s, "c").Select(m => m.PlainText));
        Assert.Empty(Feed(s, "a"));
    }
}

public class FreezeSweepSourceTests
{
    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("repo root not found");
    }

    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

    [Fact]
    public void LayoutKey_NoLongerUsesSettingsVersion_SoANonLayoutToggleCannotRemeasureTheFeed()
    {
        Assert.DoesNotContain("SettingsVersion", Src("UI/LineLayout.cs"));
        var feed = Src("UI/FeedView.cs");
        var i = feed.IndexOf("var fontKey", StringComparison.Ordinal);
        Assert.True(i > 0);
        var block = feed.Substring(i, feed.IndexOf("cache.Validate", i, StringComparison.Ordinal) - i);
        Assert.DoesNotContain("SettingsVersion", block);
        Assert.Contains("FlagsKey", block);
    }

    [Fact]
    public void ConfigSave_OnTheGameThreadOnlySerialises_TheFileWriteIsInTheBackground()
    {
        var host = Src("Game/ChatHost.cs");
        var i = host.IndexOf("private void SaveNow()", StringComparison.Ordinal);
        Assert.True(i > 0);
        var body = host.Substring(i, 600);
        Assert.Contains("config.SaveAsync()", body);
        Assert.DoesNotContain("config.Save()", body);
        var cfg = Src("Configuration.cs");
        Assert.Contains("Task.Run(() => WriteLoop", cfg);
        Assert.Contains("WarmSerializer", Src("Game/Warmup.cs"));
    }
}


public class WarmupWalkerWiringTests
{
    private static string Src(string rel)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine(dir!, rel));
    }

    [Fact]
    public void FirstUpdate_IsHeldUntilTheUpdateGraphIsCompiled_ButChatCaptureDoesNotDependOnIt()
    {
        var host = Src("Game/ChatHost.cs");
        var i = host.IndexOf("private void OnUpdate(IFramework fw)", StringComparison.Ordinal);
        Assert.True(i > 0);
        var head = host.Substring(i, 800);
        Assert.Contains("Warmup.UpdateMayRun", head);
        Assert.True(head.IndexOf("Warmup.UpdateMayRun", StringComparison.Ordinal) < head.IndexOf("frame++", StringComparison.Ordinal));
        // lines go into the store from the game's chat event itself, never through the update
        Assert.Contains("host.Store.Add(msg)", Src("Game/ChatCapture.cs"));
    }

    [Fact]
    public void Warmup_WalksUpdateThenDraw_WithBothCapped_AndOwnStaticConstructorsLeftAlone()
    {
        var w = Src("Game/Warmup.cs");
        Assert.Contains("UpdateCapMs = 5000", w);
        Assert.Contains("DrawCapMs = 8000", w);
        Assert.Contains("CompileOwnPreciseStaticConstructors = false", w);
        Assert.True(w.IndexOf("WarmupWalker.Walk(Opt(upd))", StringComparison.Ordinal) < w.IndexOf("WarmupWalker.Walk(Opt(draw))", StringComparison.Ordinal));
    }
}

public class StallMonitorWiringTests
{
    private static string Src(string rel)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine(dir!, rel));
    }

    [Fact]
    public void Tick_IsTheFirstThingInOnUpdate_AndTheMonitorReadsOnlyRuntimeCounters()
    {
        var host = Src("Game/ChatHost.cs");
        var i = host.IndexOf("private void OnUpdate(IFramework fw)", StringComparison.Ordinal);
        Assert.True(host.IndexOf("Stalls?.Tick()", i, StringComparison.Ordinal) - i < 80);
        var m = Src("Shared/StallMonitor.cs");
        foreach (var banned in new[] { "System.Diagnostics.Process", "Process.Start", "Process.Get", "GC.Collect(", "GetTotalMemory(true", "GC.WaitForPendingFinalizers", "GetAssemblies", "Dalamud", "HttpClient", "Socket", "File." })
            Assert.DoesNotContain(banned, m);
        Assert.Contains("GC.GetTotalPauseDuration", m);
    }
}

public class GcEventListenerTests
{
    private static string Src()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine(dir!, "Shared", "StallMonitor.cs"));
    }

    [Fact]
    public void TheListener_IsDisposedFirst_InTheMonitorsDispose()
    {
        var s = Src();
        var i = s.IndexOf("public void Dispose()", s.IndexOf("internal sealed class StallMonitor", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(i > 0);
        var body = s.Substring(i, 500);
        Assert.True(body.IndexOf("gcLog.Dispose()", StringComparison.Ordinal) > 0);
        Assert.True(body.IndexOf("gcLog.Dispose()", StringComparison.Ordinal) < body.IndexOf("AssemblyLoad -=", StringComparison.Ordinal));
        // and the log disposes the listener
        Assert.Contains("listener?.Dispose()", s);
    }

    [Fact]
    public void TheListener_EnablesOnlyTheGcKeywordAtInformational_AndTheHandlerBuildsNoStrings()
    {
        var s = Src();
        Assert.Contains("EventLevel.Informational, (EventKeywords)0x1", s);
        Assert.DoesNotContain("EventLevel.Verbose", s);
        Assert.DoesNotContain("EventLevel.LogAlways", s);
        var a = s.IndexOf("private void OnRuntimeEvent", StringComparison.Ordinal);
        var b = s.IndexOf("public void Drain", StringComparison.Ordinal);
        var handler = s.Substring(a, b - a);
        foreach (var banned in new[] { "ToString(", "string.Format", "$\"", "StringBuilder", "\" +" })
            Assert.DoesNotContain(banned, handler);
    }
}
