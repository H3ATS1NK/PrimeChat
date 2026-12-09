// 0.1.8.3 (2026-12-09): a tell always goes to the sender's home world, never to a guessed one.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class TellHomeWorldTests
{
    /// <summary>A tell as capture builds it: home = the sender's home world; shown = "" when it is the world you are on.</summary>
    private static ChatMessage Tell(string name, string home, string shown = "", uint id = 56, ChatChannel ch = ChatChannel.TellIncoming, int at = 0) => new()
    {
        Channel = ch,
        SenderName = name,
        SenderWorldId = id,
        SenderWorld = shown,
        SenderHomeWorld = home,
        Time = T0.AddSeconds(at),
        Segments = new[] { Segment.Plain("hi") },
    };

    [Fact]
    public void TellTarget_UsesTheHomeWorld_AlsoForSomeoneFromTheWorldYouAreOn()
    {
        var own = Tell("Anna Lee", "Phoenix");
        Assert.Equal("Anna Lee", own.SenderDisplay);            // shown as before
        Assert.Equal("Anna Lee@Phoenix", own.SenderTellTarget); // addressed with the world
        var other = Tell("Bob Roe", "Lich", shown: "Lich", id: 36);
        Assert.Equal("Bob Roe@Lich", other.SenderDisplay);
        Assert.Equal("Bob Roe@Lich", other.SenderTellTarget);
        Assert.Equal("Carl Poe", Msg(ChatChannel.TellIncoming, "Carl Poe", "hi").SenderTellTarget); // nothing known: unchanged
    }

    [Fact]
    public void AutoTellTab_Reply_AndRecentPartners_CarryTheHomeWorld()
    {
        var s = new ChatStore(1000, new[] { TabPresets.Create("general") }, autoTellTabs: true, maxTellTabs: 4);
        s.Add(Tell("Anna Lee", "Phoenix"));
        var tab = Assert.Single(s.TabsSnapshot(), t => t.TellPartner != null);
        Assert.Equal("Anna Lee@Phoenix", tab.TellPartner);
        Assert.Equal("Anna Lee@Phoenix", tab.LastTellTarget);
        Assert.Equal("Anna Lee", tab.Name); // the tab's name stays short
        Assert.Equal("Anna Lee@Phoenix", s.LastIncomingTell.From);
        var partners = new List<string>();
        s.CopyRecentTellPartners(partners);
        Assert.Equal(new[] { "Anna Lee@Phoenix" }, partners);
    }

    [Fact]
    public void ATellTabSavedWithoutAWorld_LearnsItFromTheNextLine_AndTheHostIsTold()
    {
        var saved = TabPresets.TellTab("Anna Lee"); // made by an older version on your home world
        var s = new ChatStore(1000, new[] { saved }, autoTellTabs: true, maxTellTabs: 4);
        var taken = new List<TabDefinition>();
        Assert.False(s.TryTakeCreatedTabs(taken));

        s.Add(Tell("Anna Lee", "Phoenix"));
        var tab = Assert.Single(s.TabsSnapshot());
        Assert.Equal(saved.Id, tab.Id);
        Assert.Equal("Anna Lee@Phoenix", tab.TellPartner);
        Assert.Equal(1, s.TellTabsCompleted);
        Assert.True(s.TryTakeCreatedTabs(taken));
        Assert.Equal("Anna Lee@Phoenix", Assert.Single(taken).TellPartner);
        Assert.Equal(saved.Id, taken[0].Id);

        // a namesake from another world no longer lands in Anna@Phoenix's tab: they get their own
        s.Add(Tell("Anna Lee", "Lich", shown: "Lich", id: 36, at: 5));
        var tabs = s.TabsSnapshot();
        Assert.Equal(2, tabs.Count);
        Assert.Contains(tabs, t => t.TellPartner == "Anna Lee@Lich");
        var feed = new List<ChatMessage>();
        long v = long.MinValue;
        s.CopyFeed(saved.Id, feed, ref v);
        Assert.Single(feed);
        Assert.Equal(1, s.TellTabsCompleted); // only once
    }

    [Fact]
    public void TellTabWithAWorld_MatchesItsPersonOnYourOwnWorld_AndNotANamesake()
    {
        var m = new TabMatcher(TabPresets.TellTab("Anna Lee@Phoenix"));
        Assert.True(m.Matches(Tell("Anna Lee", "Phoenix")));                          // own world: shown without a world
        Assert.False(m.Matches(Tell("Anna Lee", "Lich", shown: "Lich", id: 36)));     // the namesake
        Assert.True(m.Matches(Msg(ChatChannel.TellIncoming, "Anna Lee", "old line"))); // an old line without any world
    }

    [Fact]
    public void History_KeepsTheHomeWorldName_AndOldLinesStillRead()
    {
        var own = Tell("Anna Lee", "Phoenix");
        var json = HistoryCodec.Encode(own);
        Assert.Contains("\"H\":\"Phoenix\"", json);
        Assert.DoesNotContain("\"W\"", json);
        var back = HistoryCodec.Decode(json)!;
        Assert.Equal("Phoenix", back.SenderHomeWorld);
        Assert.Equal("", back.SenderWorld);
        Assert.Equal("Anna Lee@Phoenix", back.SenderTellTarget);

        // another world: one name is enough on disk ("W"), and it is the home world when read back
        var other = Tell("Bob Roe", "Lich", shown: "Lich", id: 36);
        var json2 = HistoryCodec.Encode(other);
        Assert.DoesNotContain("\"H\"", json2);
        Assert.Equal("Lich", HistoryCodec.Decode(json2)!.SenderHomeWorld);

        // a line written before 0.1.8.3 (no "H"): reads as before
        var old = HistoryCodec.Decode("{\"v\":1,\"t\":1796558400000,\"c\":13,\"n\":\"Carl Poe\",\"w\":56}")!;
        Assert.Equal("", old.SenderHomeWorld);
        Assert.Equal("Carl Poe", old.SenderTellTarget);
    }

    [Fact]
    public void KnownWorld_NeverPicksBetweenNamesakes()
    {
        string? known = null;
        known = SenderWorlds.Remember(known, "Phoenix");
        Assert.Equal("Phoenix", known);
        known = SenderWorlds.Remember(known, "phoenix");
        Assert.Equal("Phoenix", known);
        known = SenderWorlds.Remember(known, "Lich");   // a second world for the same name
        Assert.Equal("", known);
        known = SenderWorlds.Remember(known, "Phoenix"); // stays unknown for this session
        Assert.Equal("", known);
        Assert.Equal("Phoenix", SenderWorlds.Remember("Phoenix", ""));
    }

    [Fact]
    public void HomeName_IsEmptyWithoutAWorld_AndNeverThrows()
    {
        Assert.Equal("Phoenix", SenderWorlds.HomeName(56, _ => "Phoenix"));
        Assert.Equal("", SenderWorlds.HomeName(0, _ => "Phoenix"));
        Assert.Equal("", SenderWorlds.HomeName(56, _ => throw new InvalidOperationException()));
        Assert.Equal("", SenderWorlds.HomeName(56, null));
    }
}

public class TellHomeWorldReviewTests
{
    private static ChatMessage Tell(string name, string home, string shown, uint id) => new()
    {
        Channel = ChatChannel.TellIncoming, SenderName = name, SenderWorldId = id, SenderWorld = shown, SenderHomeWorld = home,
        Time = TestUtil.T0, Segments = new[] { Segment.Plain("hi") },
    };

    [Fact]
    public void ABareSavedTab_DoesNotLearnItsWorldFromANamesakeOnAnotherWorld()
    {
        var s = new ChatStore(1000, new[] { TabPresets.TellTab("Anna Lee") }, autoTellTabs: true, maxTellTabs: 4);
        s.Add(Tell("Anna Lee", "Lich", "Lich", 36));
        Assert.Equal(0, s.TellTabsCompleted);
        Assert.Contains(s.TabsSnapshot(), t => t.TellPartner == "Anna Lee");
        s.Add(Tell("Anna Lee", "Phoenix", "", 56)); // from your own world: this is the friend the tab was made for
        Assert.Equal(1, s.TellTabsCompleted);
    }

    [Fact]
    public void BothMenuEntries_UseTheHomeWorldTarget()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        var src = File.ReadAllText(Path.Combine(dir!.FullName, "UI", "LinkInteraction.cs"));
        Assert.DoesNotContain("TellTarget.Format(m.SenderName, m.SenderWorld)", src);
        Assert.Contains("m.SenderTellTarget", src);
    }
}


public class WpfSpikeStartupRaceTests
{
    [Fact]
    public void Run_ChecksDisposedBeforeCreatingTheDispatcherWorkAndBeforeShow()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        var s = File.ReadAllText(Path.Combine(dir!.FullName, "Game", "WpfSpike.cs"));
        Assert.Contains("dispatcher = d; if (disposed) return;", s);
        Assert.Contains("if (disposed) return; window = w;", s);
    }
}

public class SlowTickRecordTests
{
    [Fact]
    public void Profile_RunsAllSession_KeepsSlowTicks_AndTheDiagWritesSoonAfterOne()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        string Src(string f) => File.ReadAllText(Path.Combine(dir!.FullName, "Game", f));
        var up = Src("UpdateProfile.cs");
        Assert.Contains("on = true;", up);
        Assert.DoesNotContain("< WatchMs;", up);
        Assert.Contains("NoteSlow(total, frame)", up);
        Assert.Contains("DescribeSlow", Src("HideDiag.cs"));
        Assert.Contains("slow != slowSeen", Src("HideDiag.cs"));
        Assert.Contains("SavesOver30++", Src("ChatHost.cs"));
    }
}

public class WpfPopoutSourceTests
{
    private static string Src(params string[] p)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(p).ToArray()));
    }

    [Fact]
    public void Window_SendsOnlyFromTrySend_WhichOnlyEnterReaches_AndHasNoApplicationOrProcess()
    {
        var w = Src("Desktop", "PopoutWindow.cs");
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(w, @"link\.TrySend\(").Count);
        var sendIdx = w.IndexOf("link.TrySend(", StringComparison.Ordinal);
        Assert.True(w.LastIndexOf("private void TrySend()", sendIdx, StringComparison.Ordinal) >= 0);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(w, @"[^\w.]TrySend\(\);").Count); // only the Enter handler
        Assert.Contains("case Key.Enter when !ctrl:", w);
        Assert.Contains("if (!e.IsRepeat) TrySend();", w);
        foreach (var f in new[] { "PopoutWindow.cs", "PopoutLink.cs", "LineBlock.cs", "PopoutXaml.cs", "PopoutPlace.cs" })
        {
            var s = Src("Desktop", f);
            foreach (var banned in new[] { "Process.Start", "new Application", "Application.Current", "ImGui", "HttpClient", "WebClient", "Socket" })
                Assert.DoesNotContain(banned, s);
        }
    }

    [Fact]
    public void GameThread_NeverBuildsTheWindow()
    {
        var host = Src("Game", "WpfSpike.cs");
        // the window is constructed only inside Run (the WPF thread), never in Toggle/NoteUpdate/Dispose
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(host, @"new PopoutWindow\(").Count);
        Assert.True(host.IndexOf("new PopoutWindow(", StringComparison.Ordinal) > host.IndexOf("private void Run(", StringComparison.Ordinal));
        Assert.DoesNotContain(".Show()", host.Substring(0, host.IndexOf("private void Run(", StringComparison.Ordinal)));
        Assert.Contains("SetApartmentState(ApartmentState.STA)", host);
        Assert.Contains("Join(3000)", host);
    }

    [Fact]
    public void Layout_IsFrameworkOnlyXaml_NoCompiledXamlOrCustomTypes()
    {
        var x = Src("Desktop", "PopoutXaml.cs");
        Assert.DoesNotContain("clr-namespace", x);
        Assert.DoesNotContain("local:", x);
        Assert.DoesNotContain("StaticResource", x.Substring(x.IndexOf("public const string Layout", StringComparison.Ordinal)));
        Assert.DoesNotContain("<Application", x);
    }
}

public class WpfPopoutTeardownTests
{
    private static string Src(params string[] p)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(p).ToArray()));
    }

    [Fact]
    public void Link_IsStoppedOnEveryExit_NotOnlyWhenTheWindowCloses()
    {
        var host = Src("Game", "WpfSpike.cs");
        Assert.Contains("built?.DisposeLink();", host);                       // in Run's finally: early return, failed open, unload
        Assert.Contains("w.Close()", host.Substring(host.IndexOf("public void Dispose()", StringComparison.Ordinal))); // Dispose closes first
        var w = Src("Desktop", "PopoutWindow.cs");
        Assert.Contains("private PopoutLink link = null!;", w);               // not started by a field initializer
        Assert.True(w.IndexOf("link = new PopoutLink();", StringComparison.Ordinal) > w.IndexOf("BuildUi();", StringComparison.Ordinal));
    }
}
