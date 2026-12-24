// Regression tests for the review fixes (performance-safe feeds, history races, filters, links).
using System.Text;
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public sealed class ReviewFixTests : IDisposable
{
    private readonly string dir = TempDir();

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch { /* best effort */ }
    }

    private static TabDefinition Tab(string id, params ChatChannel[] ch) =>
        new() { Id = id, Name = id, Channels = new HashSet<ChatChannel>(ch) };

    private static List<ChatMessage> Feed(ChatStore s, string tab)
    {
        var l = new List<ChatMessage>();
        long v = -1;
        s.CopyFeed(tab, l, ref v);
        return l;
    }

    // ------------------------------------------------------------------ RowStream == RowBuilder.Build

    private static readonly ChatChannel[] Mix =
    {
        ChatChannel.Say, ChatChannel.Say, ChatChannel.Party, ChatChannel.LootNotice, ChatChannel.LootNotice, ChatChannel.LootNotice,
        ChatChannel.LootRoll, ChatChannel.LootRoll, ChatChannel.Damage, ChatChannel.Damage, ChatChannel.SystemMessage,
        ChatChannel.StandardEmote,
    };

    private static List<ChatMessage> RandomFeed(Random r, int n)
    {
        var list = new List<ChatMessage>(n);
        var t = new DateTimeOffset(2026, 12, 5, 23, 50, 0, TimeSpan.Zero);
        for (var i = 0; i < n; i++)
        {
            t = t.AddSeconds(r.Next(0, 4) == 0 ? r.Next(100, 400) : r.Next(0, 30));
            var ch = Mix[r.Next(Mix.Length)];
            var sender = r.Next(3) switch { 0 => "Alice Doe", 1 => "Bob Doe", _ => "" };
            var text = ch == ChatChannel.SystemMessage && r.Next(2) == 0 ? "You obtain a potion." : "line " + i;
            var m = Msg(ch, sender, text, t);
            m.Id = 1000 + i;
            list.Add(m);
        }
        return list;
    }

    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(2, 2, false)]
    [InlineData(3, 3, true)]
    [InlineData(4, 4, true)]
    [InlineData(5, 2, true)]
    public void RowStream_AppendInChunks_EqualsBuild(int seed, int minRun, bool dayDividers)
    {
        var r = new Random(seed);
        for (var round = 0; round < 60; round++)
        {
            var msgs = RandomFeed(r, r.Next(0, 160));
            var opts = new DisplayOptions
            {
                Spam = new Dictionary<SpamCategory, SpamMode>
                {
                    [SpamCategory.Loot] = SpamMode.Fold,
                    [SpamCategory.LootRolls] = r.Next(2) == 0 ? SpamMode.Fold : SpamMode.Show,
                    [SpamCategory.Combat] = r.Next(2) == 0 ? SpamMode.Hide : SpamMode.Fold,
                    [SpamCategory.Emotes] = SpamMode.Fold,
                },
                LootKeywords = new[] { "You obtain" },
                FoldMinRun = minRun,
                DayDividers = dayDividers,
                ApplySpam = r.Next(6) != 0,
                TimeZone = TimeZoneInfo.Utc,
            };
            var unread = msgs.Count > 0 && r.Next(2) == 0 ? msgs[r.Next(msgs.Count)].Id : 0;
            var expanded = new HashSet<long>();
            foreach (var m in msgs) if (r.Next(8) == 0) expanded.Add(m.Id);

            var expected = new List<DisplayRow>();
            RowBuilder.Build(msgs, opts, unread, expanded, expected);

            var rows = new List<DisplayRow>();
            var stream = new RowStream();
            stream.Reset(opts, unread, expanded, rows);
            var visible = new List<ChatMessage>();
            var pos = 0;
            while (pos < msgs.Count)
            {
                var take = Math.Min(msgs.Count - pos, r.Next(1, 6));
                visible.AddRange(msgs.GetRange(pos, take));
                pos += take;
                var before = rows.ToList();
                Assert.True(stream.Append(visible));
                // rows before FirstChangedRow are untouched
                for (var k = 0; k < Math.Min(stream.FirstChangedRow, before.Count); k++) Assert.Equal(before[k], rows[k]);
                Assert.True(stream.FirstChangedRow <= rows.Count);
                // and the whole thing equals a full build of the prefix
                var prefix = new List<DisplayRow>();
                RowBuilder.Build(visible, opts, unread, expanded, prefix);
                Assert.Equal(prefix, rows);
            }
            Assert.Equal(expected, rows);
        }
    }

    [Fact]
    public void RowStream_GrowingFoldRun_UpdatesOneRow()
    {
        var opts = new DisplayOptions { Spam = new Dictionary<SpamCategory, SpamMode> { [SpamCategory.Loot] = SpamMode.Fold }, TimeZone = TimeZoneInfo.Utc };
        var msgs = WithIds(Msg(ChatChannel.Say, "A B", "hi"), Msg(ChatChannel.LootNotice, "", "l1"), Msg(ChatChannel.LootNotice, "", "l2"));
        var rows = new List<DisplayRow>();
        var s = new RowStream();
        s.Reset(opts, 0, null, rows);
        Assert.True(s.Append(msgs));
        var summary = rows.FindIndex(x => x.Kind == RowKind.FoldSummary);
        Assert.Equal(2, rows[summary].Count);
        var extra = Msg(ChatChannel.LootNotice, "", "l3");
        extra.Id = 99;
        msgs.Add(extra);
        Assert.True(s.Append(msgs));
        Assert.Equal(summary, s.FirstChangedRow);
        Assert.Equal(3, rows[summary].Count);
        Assert.Equal(summary + 1, rows.Count);
    }

    // ------------------------------------------------------------------ ChatStore: per-tab versions, unrouted log, SetTabs

    [Fact]
    public void CombatSpam_DoesNotEmptyChatTabs_OnSetTabs()
    {
        var gen = TabPresets.Create(TabPresets.General);
        var s = new ChatStore(5000, new[] { gen });
        for (var i = 0; i < 200; i++) s.Add(Msg(ChatChannel.Party, "A B", "p" + i));
        for (var i = 0; i < 6000; i++) s.Add(Msg(ChatChannel.Damage, "", "hit " + i));
        Assert.Equal(200, Feed(s, gen.Id).Count);
        s.SetTabs(new[] { gen });
        Assert.Equal(200, Feed(s, gen.Id).Count);

        // session search still sees the chat lines and the newest combat lines
        var all = new List<ChatMessage>();
        s.CopyAll(all);
        Assert.Equal(200, all.Count(m => m.Channel == ChatChannel.Party));
        Assert.True(all.Count(m => m.Channel == ChatChannel.Damage) is > 0 and <= 2750);
        for (var i = 1; i < all.Count; i++) Assert.True(all[i].Id > all[i - 1].Id);
    }

    [Fact]
    public void SetTabs_KeepsOldFeed_EvenWhenTheLogDroppedIt()
    {
        var s = new ChatStore(500, new[] { Tab("a", ChatChannel.Say), Tab("b", ChatChannel.Party) });
        for (var i = 0; i < 100; i++) s.Add(Msg(ChatChannel.Say, "A B", "s" + i));
        for (var i = 0; i < 600; i++) s.Add(Msg(ChatChannel.Party, "A B", "p" + i));
        Assert.Equal(100, Feed(s, "a").Count);
        s.SetTabs(new[] { Tab("a", ChatChannel.Say), Tab("b", ChatChannel.Party) });
        Assert.Equal(100, Feed(s, "a").Count);
        Assert.Equal("s0", Feed(s, "a")[0].PlainText);

        // a tab whose rules now exclude some lines drops them
        var a2 = Tab("a", ChatChannel.Say);
        a2.Rules.Add(new FilterRule { Mode = RuleMode.Exclude, Pattern = "s1" });
        s.SetTabs(new[] { a2, Tab("b", ChatChannel.Party) });
        Assert.DoesNotContain(Feed(s, "a"), m => m.PlainText.StartsWith("s1", StringComparison.Ordinal));
    }

    [Fact]
    public void NewTab_PicksUpRecentUnroutedLines()
    {
        var s = new ChatStore(1000, new[] { Tab("a", ChatChannel.Say) });
        s.Add(Msg(ChatChannel.Damage, "", "hit"));
        s.Add(Msg(ChatChannel.Say, "A B", "hello"));
        s.SetTabs(new[] { Tab("a", ChatChannel.Say), Tab("c", ChatChannel.Damage) });
        Assert.Equal(new[] { "hit" }, Feed(s, "c").Select(m => m.PlainText));
        Assert.Equal(2, s.Count);
    }

    [Fact]
    public void SyncFeed_AppendsOnlyForItsOwnTab_AndReplacesOnTrim()
    {
        var s = new ChatStore(500, new[] { Tab("a", ChatChannel.Say), Tab("b", ChatChannel.Party) });
        var l = new List<ChatMessage>();
        long v = -1, e = -1;
        Assert.Equal(FeedSync.Replaced, s.SyncFeed("a", l, ref v, ref e));
        s.Add(Msg(ChatChannel.Say, "A B", "1"));
        Assert.Equal(FeedSync.Appended, s.SyncFeed("a", l, ref v, ref e));
        Assert.Single(l);

        var fv = s.FeedVersion("a");
        s.Add(Msg(ChatChannel.Party, "A B", "other tab"));
        s.Add(Msg(ChatChannel.Damage, "", "no tab"));
        Assert.Equal(fv, s.FeedVersion("a"));
        Assert.Equal(FeedSync.Unchanged, s.SyncFeed("a", l, ref v, ref e));

        for (var i = 0; i < 549; i++) s.Add(Msg(ChatChannel.Say, "A B", "x" + i));
        Assert.Equal(FeedSync.Appended, s.SyncFeed("a", l, ref v, ref e));
        Assert.Equal(550, l.Count);
        s.Add(Msg(ChatChannel.Say, "A B", "trim now"));
        Assert.Equal(FeedSync.Replaced, s.SyncFeed("a", l, ref v, ref e));
        Assert.Equal(500, l.Count);
        Assert.Equal("trim now", l[^1].PlainText);

        long uv = -1, ue = -1;
        var u = new List<ChatMessage> { l[0] };
        Assert.Equal(FeedSync.Replaced, s.SyncFeed("zzz", u, ref uv, ref ue));
        Assert.Empty(u);
        Assert.Equal(FeedSync.Unchanged, s.SyncFeed("zzz", u, ref uv, ref ue));
    }

    [Fact]
    public void AddHistory_RoutesOutsideLock_AndKeepsOrder()
    {
        var s = new ChatStore(1000, new[] { Tab("a", ChatChannel.Say), Tab("b", ChatChannel.Party) });
        s.Add(At(1000, ChatChannel.Say, "A B", "live"));
        var restored = new List<ChatMessage>();
        for (var i = 0; i < 300; i++)
            restored.Add(At(i, i % 3 == 0 ? ChatChannel.Party : i % 3 == 1 ? ChatChannel.Say : ChatChannel.Damage, "A B", "h" + i));
        s.AddHistory(restored);
        var a = Feed(s, "a");
        Assert.Equal(101, a.Count);
        Assert.Equal("live", a[^1].PlainText);
        Assert.Equal(100, Feed(s, "b").Count);
        Assert.Equal(0, s.UnreadCount("b"));
        var all = new List<ChatMessage>();
        s.CopyAll(all);
        Assert.Equal(301, all.Count);
        for (var i = 1; i < all.Count; i++) Assert.True(all[i].Id > all[i - 1].Id && all[i - 1].Id > 0);
    }

    // ------------------------------------------------------------------ quick player filter

    [Fact]
    public void QuickFilter_MatchesWholeNameOnly()
    {
        var t = Tab("a", ChatChannel.Say);
        t.Rules.Add(new FilterRule { Field = RuleField.Sender, Mode = RuleMode.Exclude, IsRegex = true, Pattern = SenderRules.ExactNamePattern("Ann Lee@Phoenix") });
        var m = new TabMatcher(t);
        Assert.False(m.Matches(Msg(ChatChannel.Say, "Ann Lee", "x")));
        Assert.False(m.Matches(Msg(ChatChannel.Say, "Ann Lee", "x", world: "Lich")));
        Assert.True(m.Matches(Msg(ChatChannel.Say, "Joann Leeroy", "x")));
        Assert.True(m.Matches(Msg(ChatChannel.Say, "Ann Leeroy", "x")));
        Assert.Equal("^Ann\\ Lee(@.*)?$", SenderRules.ExactNamePattern("Ann Lee"));
    }

    // ------------------------------------------------------------------ URL confirm

    [Fact]
    public void UrlPrepare_ShowsPunycodeForLookalikeHosts()
    {
        Assert.True(UrlDetector.TryPrepare("http://\u0430pple.com/login", out var open, out var ascii, out var uni));
        Assert.StartsWith("xn--", ascii);
        Assert.Equal("\u0430pple.com", uni);
        Assert.True(UrlDetector.IsInternational(ascii, uni));
        Assert.Contains("xn--", open);
        Assert.True(UrlDetector.IsSafeToOpen(open));

        Assert.True(UrlDetector.TryPrepare("https://example.com/a b", out var open2, out var ascii2, out var uni2));
        Assert.Equal("example.com", ascii2);
        Assert.False(UrlDetector.IsInternational(ascii2, uni2));
        Assert.Equal("https://example.com/a%20b", open2);

        Assert.False(UrlDetector.TryPrepare("javascript:alert(1)", out _, out _, out _));
        Assert.False(UrlDetector.TryPrepare("file:///C:/x", out _, out _, out _));
    }

    // ------------------------------------------------------------------ history: tail reads, cancellation, delete race

    private JsonlHistoryStore History(long maxFile = 64L << 20) =>
        new(new HistoryOptions { Directory = dir, MaxFileBytes = maxFile, MaxTotalBytes = 1L << 30, RetentionDays = 0 });

    [Fact]
    public void ReadRecent_ReadsTheTailAcrossChunks()
    {
        using var s = History();
        var big = new string('x', 100_000); // one line longer than a read chunk
        for (var i = 0; i < 3000; i++) s.Append(At(i, ChatChannel.Say, "Alice Doe", i == 2990 ? big : "line " + i + " é日本"));
        Assert.Equal(3000, s.Flush());
        var recent = s.ReadRecent(20);
        Assert.Equal(20, recent.Count);
        Assert.Equal(Enumerable.Range(2980, 20).Select(i => i == 2990 ? big : "line " + i + " é日本"), recent.Select(m => m.PlainText));
        Assert.Equal(3000, s.ReadRecent(100_000).Count);
        Assert.Equal("line 0 é日本", s.ReadRecent(100_000)[0].PlainText);
    }

    [Fact]
    public void ReadRecent_HonoursCancellation()
    {
        using var s = History();
        for (var i = 0; i < 10; i++) s.Append(At(i, ChatChannel.Say, "A B", "l" + i));
        s.Flush();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => s.ReadRecent(10, cts.Token));
    }

    [Fact]
    public void DeleteAll_RacingFlush_NeverBringsLinesBack()
    {
        for (var round = 0; round < 5; round++)
        {
            using var s = History();
            var phase = 0; // 0 = before delete, 1 = after
            var phaseLock = new object();
            var stop = false;
            var appender = new Thread(() =>
            {
                var i = 0;
                while (!Volatile.Read(ref stop))
                {
                    lock (phaseLock) // a "before" line is fully appended before the phase flips (and so before DeleteAll)
                    {
                        var tag = phase == 0 ? "before " : "after ";
                        s.Append(At(i % 3600, ChatChannel.Say, "A B", tag + i++));
                    }
                }
            });
            var flusher = new Thread(() => { while (!Volatile.Read(ref stop)) s.Flush(); });
            appender.Start();
            flusher.Start();
            Thread.Sleep(30);
            lock (phaseLock) phase = 1;
            s.DeleteAll();
            Thread.Sleep(30);
            Volatile.Write(ref stop, true);
            appender.Join();
            flusher.Join();
            s.Flush();
            var left = s.ReadRecent(1_000_000);
            Assert.DoesNotContain(left, m => m.PlainText.StartsWith("before ", StringComparison.Ordinal));
        }
    }

    // ------------------------------------------------------------------ tell world disambiguation & loot keywords

    [Fact]
    public void TellTarget_SamePerson_DisambiguatesDifferentWorlds()
    {
        Assert.False(TellTarget.SamePerson("Alice Doe@Phoenix", "Alice Doe@Lich"));
        Assert.True(TellTarget.SamePerson("Alice Doe@Phoenix", "alice doe@phoenix"));
        Assert.False(TellTarget.SamePerson("Alice Doe", "Alice Doe@Phoenix"));
        Assert.False(TellTarget.SamePerson("Alice Doe@Phoenix", "Alice Doe"));
        Assert.False(TellTarget.SamePerson("", "Alice Doe"));

        var s = new ChatStore(1000, new[] { TabPresets.TellTab("Alice Doe@Phoenix") }, autoTellTabs: true, maxTellTabs: 4);
        s.Add(Msg(ChatChannel.TellIncoming, "Alice Doe", "from lich", world: "Lich", worldId: 36));
        var tellTabs = s.TabsSnapshot().Where(t => t.TellPartner != null).ToList();
        Assert.Equal(2, tellTabs.Count);
        Assert.Contains(tellTabs, t => t.TellPartner == "Alice Doe@Phoenix");
        Assert.Contains(tellTabs, t => t.TellPartner == "Alice Doe@Lich");
    }

    [Fact]
    public void SpamClassifier_IgnoresWhitespaceOnlyLootKeywords_KeepsSpacedKeyword()
    {
        var msg = Msg(ChatChannel.SystemMessage, "", "Welcome to Eorzea.");
        Assert.Equal(SpamCategory.None, SpamClassifier.Classify(msg, new[] { " ", "\t", "" }));
        var loot = Msg(ChatChannel.SystemMessage, "", "Alice Doe obtains a Potion.");
        Assert.Equal(SpamCategory.Loot, SpamClassifier.Classify(loot, new[] { " ", " obtains " }));
    }
}
