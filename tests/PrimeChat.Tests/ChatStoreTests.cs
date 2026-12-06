// docs/dev/DESIGN.md §4.6 / §4.11 ChatStoreTests.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class ChatStoreTests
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
    public void IdsIncreaseInArrivalOrder()
    {
        var s = new ChatStore(1000, new[] { Tab("all", ChatChannel.Say) });
        var a = Msg(ChatChannel.Say, "A B", "1");
        var b = Msg(ChatChannel.Say, "A B", "2");
        s.Add(a); s.Add(b);
        Assert.True(a.Id > 0);
        Assert.True(b.Id > a.Id);
        Assert.Equal(2, s.Count);
    }

    [Fact]
    public void RoutesToSeveralTabs()
    {
        var s = new ChatStore(1000, new[] { Tab("gen", ChatChannel.Say, ChatChannel.Party), Tab("party", ChatChannel.Party), Tab("fc", ChatChannel.FreeCompany) });
        s.Add(Msg(ChatChannel.Party, "A B", "p"));
        s.Add(Msg(ChatChannel.Say, "A B", "s"));
        Assert.Equal(new[] { "p", "s" }, Feed(s, "gen").Select(m => m.PlainText));
        Assert.Equal(new[] { "p" }, Feed(s, "party").Select(m => m.PlainText));
        Assert.Empty(Feed(s, "fc"));
        Assert.Empty(Feed(s, "unknown"));
    }

    [Fact]
    public void UnreadOnlyForInactiveCountingTabs()
    {
        var quiet = Tab("sys", ChatChannel.Party);
        quiet.CountUnread = false;
        var s = new ChatStore(1000, new[] { Tab("gen", ChatChannel.Party), Tab("party", ChatChannel.Party), quiet });
        s.SetActiveTab("gen");
        s.Add(Msg(ChatChannel.Party, "A B", "1"));
        s.Add(Msg(ChatChannel.Party, "A B", "2"));
        Assert.Equal(0, s.UnreadCount("gen"));
        Assert.Equal(2, s.UnreadCount("party"));
        Assert.Equal(0, s.UnreadCount("sys"));
        // own messages never count
        s.Add(Msg(ChatChannel.Party, "Me Me", "mine", me: true));
        Assert.Equal(2, s.UnreadCount("party"));
        // window closed: everything counts
        s.SetActiveTab(null);
        s.Add(Msg(ChatChannel.Party, "A B", "3"));
        Assert.Equal(1, s.UnreadCount("gen"));
        Assert.Equal(3, s.UnreadCount("party"));
    }

    [Fact]
    public void MarkReadAndFirstUnreadId()
    {
        var s = new ChatStore(1000, new[] { Tab("party", ChatChannel.Party) });
        var a = Msg(ChatChannel.Party, "A B", "1");
        var b = Msg(ChatChannel.Party, "A B", "2");
        s.Add(a); s.Add(b);
        Assert.Equal(a.Id, s.FirstUnreadId("party"));
        s.MarkRead("party");
        Assert.Equal(0, s.UnreadCount("party"));
        Assert.Equal(0, s.FirstUnreadId("party"));
        var c = Msg(ChatChannel.Party, "A B", "3");
        s.Add(c);
        Assert.Equal(c.Id, s.FirstUnreadId("party"));
        Assert.Equal(0, s.FirstUnreadId("nope"));
        Assert.Equal(0, s.UnreadCount("nope"));
    }

    [Fact]
    public void MarkReadWhenAlreadyRead_DoesNotBumpVersion()
    {
        var s = new ChatStore(1000, new[] { Tab("party", ChatChannel.Party) });
        s.Add(Msg(ChatChannel.Party, "A B", "1"));
        s.MarkRead("party");
        var v = s.Version;
        s.MarkRead("party");
        s.SetActiveTab(null);
        Assert.Equal(v, s.Version);
        s.SetActiveTab("party");
        Assert.NotEqual(v, s.Version);
    }

    [Fact]
    public void AutoTellTab_CreatedOncePerPartner_AndCapped()
    {
        var s = new ChatStore(1000, new[] { Tab("gen", ChatChannel.TellIncoming, ChatChannel.TellOutgoing) }, autoTellTabs: true, maxTellTabs: 2);
        s.Add(Msg(ChatChannel.TellIncoming, "Alice Doe", "hi", world: "Phoenix"));
        s.Add(Msg(ChatChannel.TellOutgoing, "Alice Doe", "hey", world: "Phoenix", me: true));
        s.Add(Msg(ChatChannel.TellIncoming, "Bob Doe", "yo"));
        s.Add(Msg(ChatChannel.TellIncoming, "Carl Doe", "sup")); // over the cap
        var tabs = s.TabsSnapshot();
        Assert.Equal(new[] { "gen", "Alice Doe", "Bob Doe" }, tabs.Select(t => t.Name));
        var alice = tabs[1];
        Assert.Equal("Alice Doe@Phoenix", alice.TellPartner);
        Assert.Equal(new[] { "hi", "hey" }, Feed(s, alice.Id).Select(m => m.PlainText));
        Assert.Equal(1, s.UnreadCount(alice.Id)); // own outgoing tell is not unread

        var created = new List<TabDefinition>();
        Assert.True(s.TryTakeCreatedTabs(created));
        Assert.Equal(2, created.Count);
        Assert.False(s.TryTakeCreatedTabs(created)); // drained
        Assert.Equal(2, created.Count);
    }

    [Fact]
    public void AutoTellTabs_Off_CreatesNothing()
    {
        var s = new ChatStore(1000, Array.Empty<TabDefinition>(), autoTellTabs: false);
        s.Add(Msg(ChatChannel.TellIncoming, "Alice Doe", "hi"));
        Assert.Empty(s.TabsSnapshot());
        Assert.False(s.TryTakeCreatedTabs(new List<TabDefinition>()));
    }

    [Fact]
    public void ExistingTellTab_PreventsCreation()
    {
        var s = new ChatStore(1000, new[] { TabPresets.TellTab("Alice Doe") });
        s.Add(Msg(ChatChannel.TellIncoming, "Alice Doe", "hi"));
        Assert.Single(s.TabsSnapshot());
    }

    [Fact]
    public void SetTabs_ReRoutes_AndKeepsUnreadForSurvivingIds()
    {
        var s = new ChatStore(1000, new[] { Tab("a", ChatChannel.Say), Tab("b", ChatChannel.Party) });
        s.Add(Msg(ChatChannel.Say, "A B", "s"));
        s.Add(Msg(ChatChannel.Party, "A B", "p"));
        Assert.Equal(1, s.UnreadCount("a"));

        s.SetTabs(new[] { Tab("a", ChatChannel.Say, ChatChannel.Party), Tab("c", ChatChannel.Party) });
        Assert.Equal(new[] { "s", "p" }, Feed(s, "a").Select(m => m.PlainText));
        Assert.Equal(new[] { "p" }, Feed(s, "c").Select(m => m.PlainText));
        Assert.Equal(1, s.UnreadCount("a"));   // survived
        Assert.Equal(0, s.UnreadCount("c"));   // new tab starts read
        Assert.Equal(0, s.UnreadCount("b"));   // gone
        Assert.Equal(new[] { "a", "c" }, s.TabsSnapshot().Select(t => t.Id));
    }

    [Fact]
    public void SetTabs_ClonesInput()
    {
        var t = Tab("a", ChatChannel.Say);
        var s = new ChatStore(1000, new[] { t });
        t.Channels.Add(ChatChannel.Party); // UI edits its own copy
        s.Add(Msg(ChatChannel.Party, "A B", "p"));
        Assert.Empty(Feed(s, "a"));
    }

    [Fact]
    public void CapTrimsOldestInChunks()
    {
        var s = new ChatStore(500, new[] { Tab("a", ChatChannel.Say) });
        for (var i = 0; i < 550; i++) s.Add(Msg(ChatChannel.Say, "A B", "m" + i));
        Assert.Equal(550, s.Count); // within Capacity + 10%
        s.Add(Msg(ChatChannel.Say, "A B", "m550"));
        Assert.Equal(500, s.Count);
        var f = Feed(s, "a");
        Assert.Equal(500, f.Count);
        Assert.Equal("m51", f[0].PlainText);
        Assert.Equal("m550", f[^1].PlainText);
    }

    [Fact]
    public void CapacityIsClamped()
    {
        Assert.Equal(500, new ChatStore(1, Array.Empty<TabDefinition>()).Capacity);
        Assert.Equal(50_000, new ChatStore(int.MaxValue, Array.Empty<TabDefinition>()).Capacity);
    }

    [Fact]
    public void CopyFeed_ReturnsFalseWhenUnchanged()
    {
        var s = new ChatStore(1000, new[] { Tab("a", ChatChannel.Say) });
        s.Add(Msg(ChatChannel.Say, "A B", "1"));
        var l = new List<ChatMessage>();
        long seen = 0;
        Assert.True(s.CopyFeed("a", l, ref seen));
        Assert.Single(l);
        Assert.False(s.CopyFeed("a", l, ref seen));
        Assert.Single(l);
        s.Add(Msg(ChatChannel.Say, "A B", "2"));
        Assert.True(s.CopyFeed("a", l, ref seen));
        Assert.Equal(2, l.Count);

        long seenUnknown = 0;
        var u = new List<ChatMessage> { l[0] };
        Assert.True(s.CopyFeed("zzz", u, ref seenUnknown));
        Assert.Empty(u);
        Assert.False(s.CopyFeed("zzz", u, ref seenUnknown));
    }

    [Fact]
    public void AddHistory_GoesFirst_NoUnread_NoTabs_Deduped()
    {
        var s = new ChatStore(1000, new[] { Tab("a", ChatChannel.Say, ChatChannel.TellIncoming) });
        var live = At(100, ChatChannel.Say, "A B", "live");
        s.Add(live);
        var h1 = At(10, ChatChannel.Say, "A B", "old1");
        var h2 = At(20, ChatChannel.TellIncoming, "Zed Doe", "old tell");
        var dup = At(100, ChatChannel.Say, "A B", "live"); // already in the session
        s.AddHistory(new[] { h1, h2, dup });
        var f = Feed(s, "a");
        Assert.Equal(new[] { "old1", "old tell", "live" }, f.Select(m => m.PlainText));
        Assert.True(f[0].Id < f[1].Id && f[1].Id < f[2].Id && f[0].Id > 0);
        Assert.Equal(1, s.UnreadCount("a"));
        Assert.Single(s.TabsSnapshot());
        Assert.Equal(3, s.Count);
    }

    [Fact]
    public void Clear_DropsMessagesAndUnread()
    {
        var s = new ChatStore(1000, new[] { Tab("a", ChatChannel.Say) });
        s.Add(Msg(ChatChannel.Say, "A B", "1"));
        s.Clear();
        Assert.Equal(0, s.Count);
        Assert.Empty(Feed(s, "a"));
        Assert.Equal(0, s.UnreadCount("a"));
    }

    [Fact]
    public void InvalidRulesReportedPerTab()
    {
        var t = Tab("a", ChatChannel.Say);
        t.Rules.Add(new FilterRule { Pattern = "(", IsRegex = true });
        var s = new ChatStore(1000, new[] { t });
        Assert.Equal(new[] { 0 }, s.InvalidRules("a"));
        Assert.Empty(s.InvalidRules("b"));
    }

    [Fact]
    public void ConcurrentAddsAndReader_AreConsistent()
    {
        var s = new ChatStore(50_000, new[] { Tab("a", ChatChannel.Say), Tab("b", ChatChannel.Party) });
        const int perThread = 2000;
        var stop = false;
        Exception? readerError = null;
        var reader = new Thread(() =>
        {
            try
            {
                var l = new List<ChatMessage>();
                long seen = 0;
                while (!Volatile.Read(ref stop))
                {
                    if (s.CopyFeed("a", l, ref seen))
                        for (var i = 1; i < l.Count; i++)
                            if (l[i].Id <= l[i - 1].Id) throw new InvalidOperationException("order");
                    _ = s.UnreadCount("b");
                }
            }
            catch (Exception ex) { readerError = ex; }
        });
        reader.Start();
        var writers = Enumerable.Range(0, 4).Select(w => new Thread(() =>
        {
            for (var i = 0; i < perThread; i++)
                s.Add(Msg(i % 2 == 0 ? ChatChannel.Say : ChatChannel.Party, "W" + w + " X", "m" + i));
        })).ToList();
        writers.ForEach(t => t.Start());
        writers.ForEach(t => t.Join());
        Volatile.Write(ref stop, true);
        reader.Join();

        Assert.Null(readerError);
        Assert.Equal(4 * perThread, s.Count);
        Assert.Equal(2 * perThread, Feed(s, "a").Count);
        Assert.Equal(2 * perThread, Feed(s, "b").Count);
        Assert.Equal(2 * perThread, s.UnreadCount("b"));
        var all = new List<ChatMessage>();
        s.CopyAll(all);
        Assert.Equal(all.Count, all.Select(m => m.Id).Distinct().Count());
    }
}
