// docs/dev/DESIGN.md §4.9 / §4.11 HistoryStoreTests.
using System.Text;
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public sealed class HistoryStoreTests : IDisposable
{
    private readonly string dir = TempDir();
    private DateTimeOffset now = T0;

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch { /* best effort */ }
    }

    private JsonlHistoryStore Store(long maxFile = 4 << 20, long maxTotal = 256L << 20, int retentionDays = 60, params ChatChannel[] excluded) =>
        new(new HistoryOptions
        {
            Directory = dir,
            MaxFileBytes = maxFile,
            MaxTotalBytes = maxTotal,
            RetentionDays = retentionDays,
            ExcludedChannels = new HashSet<ChatChannel>(excluded),
        }, () => now);

    private string[] Files() => Directory.GetFiles(dir, "chat-*.jsonl").Select(Path.GetFileName).OrderBy(f => f).ToArray()!;

    [Fact]
    public void AppendFlushReadRecent_RoundTrip()
    {
        using var s = Store();
        for (var i = 0; i < 5; i++) s.Append(At(i, ChatChannel.Say, "Alice Doe", "line " + i));
        Assert.Equal(5, s.GetStats().Pending);
        Assert.Empty(s.ReadRecent(10)); // nothing written yet
        Assert.Equal(5, s.Flush());
        Assert.Equal(0, s.Flush());
        Assert.Equal(new[] { "chat-20261206-000.jsonl" }, Files());

        var recent = s.ReadRecent(3);
        Assert.Equal(new[] { "line 2", "line 3", "line 4" }, recent.Select(m => m.PlainText));
        Assert.Equal("Alice Doe", recent[0].SenderName);
        Assert.Equal(T0.AddSeconds(2), recent[0].Time);
        Assert.Empty(s.ReadRecent(0));
        Assert.Null(s.LastError);

        var stats = s.GetStats();
        Assert.Equal(1, stats.Files);
        Assert.True(stats.TotalBytes > 0);
        Assert.Equal(T0, stats.Oldest);
        Assert.Equal(T0.AddSeconds(4), stats.Newest);
        Assert.Equal(0, stats.Pending);
    }

    [Fact]
    public void ReadsBackAccentsAndCjk()
    {
        using var s = Store();
        s.Append(At(0, ChatChannel.Say, "Zoé Müller", "Grüße, ça va? 日本語"));
        s.Flush();
        Assert.Equal("Grüße, ça va? 日本語", s.ReadRecent(1)[0].PlainText);
        Assert.Contains("Grüße", File.ReadAllText(Path.Combine(dir, Files()[0]), Encoding.UTF8));
    }

    [Fact]
    public void RotatesBySize()
    {
        using var s = Store(maxFile: 300);
        for (var i = 0; i < 10; i++) s.Append(At(i, ChatChannel.Say, "Alice Doe", "a fairly long line number " + i));
        s.Flush();
        var files = Files();
        Assert.True(files.Length >= 3, string.Join(",", files));
        Assert.Equal("chat-20261206-000.jsonl", files[0]);
        Assert.Equal("chat-20261206-001.jsonl", files[1]);
        foreach (var f in files) Assert.True(new FileInfo(Path.Combine(dir, f)).Length <= 300);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => "a fairly long line number " + i), s.ReadRecent(100).Select(m => m.PlainText));
    }

    [Fact]
    public void RotatesByUtcDay_AndContinuesExistingFile()
    {
        var late = new DateTimeOffset(2026, 12, 5, 23, 59, 59, TimeSpan.Zero);
        using (var s = Store())
        {
            s.Append(Msg(ChatChannel.Say, "A B", "late", late));
            s.Append(Msg(ChatChannel.Say, "A B", "early", late.AddSeconds(2)));
            s.Flush();
            Assert.Equal(new[] { "chat-20261205-000.jsonl", "chat-20261206-000.jsonl" }, Files());
        }
        // a new store (next session) appends to the same day's file
        using (var s2 = Store())
        {
            s2.Append(Msg(ChatChannel.Say, "A B", "next session", late.AddSeconds(5)));
            s2.Flush();
            Assert.Equal(2, Files().Length);
            Assert.Equal(new[] { "late", "early", "next session" }, s2.ReadRecent(10).Select(m => m.PlainText));
        }
    }

    [Fact]
    public void RetentionByAge()
    {
        WriteRaw("chat-20260901-000.jsonl", At(0, ChatChannel.Say, "A B", "ancient"));
        WriteRaw("chat-20261001-000.jsonl", At(0, ChatChannel.Say, "A B", "old"));
        WriteRaw("chat-20261206-000.jsonl", At(0, ChatChannel.Say, "A B", "today"));
        using var s = Store(retentionDays: 60);
        s.ApplyRetention(T0); // cutoff = 2026-10-07
        Assert.Equal(new[] { "chat-20261206-000.jsonl" }, Files());

        WriteRaw("chat-20200101-000.jsonl", At(0, ChatChannel.Say, "A B", "keep"));
        using var forever = Store(retentionDays: 0);
        forever.ApplyRetention(T0);
        Assert.Equal(2, Files().Length);
    }

    [Fact]
    public void RetentionByTotalSize_OldestFirst_NeverTheActiveFile()
    {
        using var s = Store(maxFile: 200, maxTotal: 1);
        WriteRaw("chat-20261201-000.jsonl", At(0, ChatChannel.Say, "A B", "old 1"));
        WriteRaw("chat-20261202-000.jsonl", At(0, ChatChannel.Say, "A B", "old 2"));
        s.Append(At(0, ChatChannel.Say, "A B", "active"));
        s.Flush();
        s.ApplyRetention(T0);
        Assert.Equal(new[] { "chat-20261206-000.jsonl" }, Files()); // over the cap, but it is the file being written

        // with a larger cap only the oldest goes
        WriteRaw("chat-20261201-000.jsonl", At(0, ChatChannel.Say, "A B", "old 1"));
        WriteRaw("chat-20261202-000.jsonl", At(0, ChatChannel.Say, "A B", "old 2"));
        var sizes = Files().Sum(f => new FileInfo(Path.Combine(dir, f)).Length);
        var oldest = new FileInfo(Path.Combine(dir, "chat-20261201-000.jsonl")).Length;
        using var s2 = Store(maxTotal: sizes - oldest);
        s2.ApplyRetention(T0);
        Assert.Equal(new[] { "chat-20261202-000.jsonl", "chat-20261206-000.jsonl" }, Files());
    }

    [Fact]
    public void PreviousSaveEverythingSettingCannotPersistBattleLinesOrExportThem()
    {
        var settings = new ChatSettings();
        settings.HistoryExcludedChannels.Clear();
        using var store = new JsonlHistoryStore(settings.ToHistoryOptions(dir), () => now);
        var battle = Channels.All.Where(c => Channels.GroupOf(c) == ChannelGroup.Combat)
            .Select(c => At(0, c, "Test Sender", "battle event")).ToList();
        Assert.Contains(battle, m => m.Channel == ChatChannel.SystemError);
        Assert.Contains(battle, m => m.Channel == ChatChannel.Damage);
        foreach (var message in battle) store.Append(message);
        Assert.Equal(0, store.GetStats().Pending);
        var party = At(1, ChatChannel.Party, "Test Sender", "hello");
        store.Append(party);
        store.Append(At(2, ChatChannel.ErrorMessage, "", "error"));
        Assert.Equal(2, store.Flush());
        Assert.Equal(new[] { "hello", "error" }, store.ReadRecent(10).Select(m => m.PlainText));
        Assert.DoesNotContain("battle event", File.ReadAllText(Path.Combine(dir, Assert.Single(Files()))));

        battle.Add(party);
        foreach (var markdown in new[] { true, false })
        {
            var (text, count) = RpSceneExporter.Format(battle, new(markdown, false, true, true));
            Assert.Equal(1, count);
            Assert.Contains("hello", text);
            Assert.DoesNotContain("battle event", text);
        }
    }

    [Fact]
    public void PreviousBattleHistoryIsLeftIntact()
    {
        const string file = "chat-20261206-000.jsonl";
        WriteRaw(file, At(0, ChatChannel.Damage, "", "old battle"));
        var original = File.ReadAllBytes(Path.Combine(dir, file));
        using var store = Store();
        store.Append(At(1, ChatChannel.Damage, "", "new battle"));
        Assert.Equal(0, store.Flush());
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(dir, file)));
        Assert.Equal("old battle", Assert.Single(store.ReadRecent(10)).PlainText);
    }

    [Fact]
    public void ExcludedChannelsNotWritten_DisabledWritesNothing()
    {
        using var s = Store(excluded: ChatChannel.TellIncoming);
        s.Append(At(0, ChatChannel.TellIncoming, "Test Sender", "private"));
        s.Append(At(1, ChatChannel.Say, "A B", "kept"));
        Assert.Equal(1, s.Flush());
        Assert.Equal(new[] { "kept" }, s.ReadRecent(10).Select(m => m.PlainText));

        var off = new JsonlHistoryStore(new HistoryOptions { Directory = TempDir(), Enabled = false });
        off.Append(At(0, ChatChannel.Say, "A B", "x"));
        Assert.Equal(0, off.Flush());

        var relative = new JsonlHistoryStore(new HistoryOptions { Directory = "history" });
        relative.Append(At(0, ChatChannel.Say, "A B", "x"));
        Assert.Equal(0, relative.Flush());
        Assert.NotNull(relative.LastError);
        Assert.False(Directory.Exists("history"));
    }

    [Fact]
    public void CorruptAndTruncatedLinesSkipped_NextAppendStartsFreshLine()
    {
        var path = Path.Combine(dir, "chat-20261206-000.jsonl");
        File.WriteAllText(path,
            HistoryCodec.Encode(At(0, ChatChannel.Say, "A B", "good 1")) + "\n" +
            "this is not json\n" +
            "{\"v\":1}\n" +
            HistoryCodec.Encode(At(1, ChatChannel.Say, "A B", "good 2")) + "\n" +
            "{\"v\":1,\"t\":17650000", new UTF8Encoding(false)); // crash mid-line
        using var s = Store();
        Assert.Equal(new[] { "good 1", "good 2" }, s.ReadRecent(10).Select(m => m.PlainText));
        s.Append(At(2, ChatChannel.Say, "A B", "after crash"));
        s.Flush();
        Assert.Equal(new[] { "good 1", "good 2", "after crash" }, s.ReadRecent(10).Select(m => m.PlainText));
    }

    [Fact]
    public void EnumerateNewestFirst_AcrossFiles_IncludesUnflushed_RespectsRange()
    {
        using var s = Store(maxFile: 250);
        var d1 = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 4; i++) s.Append(Msg(ChatChannel.Say, "A B", "d1-" + i, d1.AddMinutes(i)));
        for (var i = 0; i < 4; i++) s.Append(Msg(ChatChannel.Say, "A B", "d2-" + i, d1.AddDays(1).AddMinutes(i)));
        s.Flush();
        s.Append(Msg(ChatChannel.Say, "A B", "pending", d1.AddDays(2)));

        var all = s.Enumerate(null, null, CancellationToken.None).Select(m => m.PlainText).ToList();
        Assert.Equal(new[] { "pending", "d2-3", "d2-2", "d2-1", "d2-0", "d1-3", "d1-2", "d1-1", "d1-0" }, all);

        var day2 = s.Enumerate(d1.AddDays(1), d1.AddDays(1).AddMinutes(1), CancellationToken.None).Select(m => m.PlainText);
        Assert.Equal(new[] { "d2-1", "d2-0" }, day2);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => s.Enumerate(null, null, cts.Token).ToList());
    }

    [Fact]
    public void DeleteAll_RemovesFilesAndQueue()
    {
        using var s = Store();
        s.Append(At(0, ChatChannel.Say, "A B", "x"));
        s.Flush();
        s.Append(At(1, ChatChannel.Say, "A B", "y"));
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "not ours");
        s.DeleteAll();
        Assert.Empty(Files());
        Assert.True(File.Exists(Path.Combine(dir, "notes.txt")));
        Assert.Equal(0, s.GetStats().Pending);
        Assert.Empty(s.Enumerate(null, null, CancellationToken.None));
        // still usable afterwards
        s.Append(At(2, ChatChannel.Say, "A B", "z"));
        s.Flush();
        Assert.Single(s.ReadRecent(5));
    }

    [Fact]
    public void DisposeFlushes()
    {
        var s = Store();
        s.Append(At(0, ChatChannel.Say, "A B", "bye"));
        s.Dispose();
        s.Append(At(1, ChatChannel.Say, "A B", "ignored after dispose"));
        using var s2 = Store();
        Assert.Equal(new[] { "bye" }, s2.ReadRecent(5).Select(m => m.PlainText));
    }

    [Fact]
    public void FileNameParsing()
    {
        Assert.True(JsonlHistoryStore.TryParseName("chat-20261206-000.jsonl", out var d, out var n));
        Assert.Equal(20261206, d); Assert.Equal(0, n);
        Assert.True(JsonlHistoryStore.TryParseName("chat-20261206-1234.jsonl", out _, out n));
        Assert.Equal(1234, n);
        Assert.False(JsonlHistoryStore.TryParseName("chat-20261306-000.jsonl", out _, out _));
        Assert.False(JsonlHistoryStore.TryParseName("chat-2026120-000.jsonl", out _, out _));
        Assert.False(JsonlHistoryStore.TryParseName("chat-20261206-00.jsonl", out _, out _));
        Assert.False(JsonlHistoryStore.TryParseName("other.jsonl", out _, out _));
    }

    private void WriteRaw(string name, ChatMessage m) =>
        File.AppendAllText(Path.Combine(dir, name), HistoryCodec.Encode(m) + "\n", new UTF8Encoding(false));
}

public class HistoryCodecTests
{
    [Fact]
    public void RoundTrip_EveryLinkKind_IncludingMultiSegmentLinks()
    {
        var item = LinkInfo.ForItem(5057, true, collectible: true);
        var map = LinkInfo.ForMap(129, 11, 12345, -6789, 10.5f, 11.25f, "Limsa Lominsa Lower Decks");
        var player = LinkInfo.ForPlayer("Alice Doe", 56, "Phoenix");
        var url = LinkInfo.ForUrl("https://eu.finalfantasyxiv.com/lodestone/");
        var quest = LinkInfo.ForRow(LinkKind.Quest, 65000);
        var status = LinkInfo.ForRow(LinkKind.Status, 48);
        var pf = LinkInfo.ForRow(LinkKind.PartyFinder, 123456);
        var m = new ChatMessage
        {
            Time = TestUtil.T0.AddMilliseconds(123),
            Channel = ChatChannel.CrossLinkShell3,
            Source = RelationKind.OtherPlayer,
            Target = RelationKind.LocalPlayer,
            SenderName = "Bob Doe",
            SenderWorldId = 97,
            SenderWorld = "Ragnarok",
            FromLocalPlayer = true,
            Segments = new[]
            {
                new Segment { Text = "look ", Italic = true },
                new Segment { Text = "[", Color = 0xFFDE73FF, Link = item },
                new Segment { Text = "Iron Ingot", Color = 0x112233FF, Link = item },
                new Segment { Text = "]", Link = item },
                new Segment { Text = " at " },
                new Segment { Text = "Lower Decks (10.5, 11.2)", Link = map },
                new Segment { Text = " ", },
                new Segment { Text = "Alice Doe", Link = player },
                new Segment { Text = url.Url, Link = url },
                new Segment { Text = "Quest", Link = quest },
                new Segment { Text = "Status", Link = status },
                new Segment { Text = "PF", Link = pf },
                new Segment { Text = "line\nbreak \"quoted\" é" },
            },
        };
        var line = HistoryCodec.Encode(m);
        Assert.DoesNotContain("\n", line);
        Assert.StartsWith("{\"v\":1,", line);
        var d = HistoryCodec.Decode(line)!;
        Assert.NotNull(d);
        Assert.Equal(0, d.Id);
        Assert.Equal(m.Time, d.Time);
        Assert.Equal(m.Channel, d.Channel);
        Assert.Equal(m.Source, d.Source);
        Assert.Equal(m.Target, d.Target);
        Assert.Equal(m.SenderName, d.SenderName);
        Assert.Equal(m.SenderWorldId, d.SenderWorldId);
        Assert.Equal(m.SenderWorld, d.SenderWorld);
        Assert.True(d.FromLocalPlayer);
        Assert.Equal(m.PlainText, d.PlainText);
        Assert.Equal(m.Segments.Count, d.Segments.Count);
        for (var i = 0; i < m.Segments.Count; i++)
        {
            Assert.Equal(m.Segments[i].Text, d.Segments[i].Text);
            Assert.Equal(m.Segments[i].Color, d.Segments[i].Color);
            Assert.Equal(m.Segments[i].Italic, d.Segments[i].Italic);
            Assert.Equal(m.Segments[i].Link == null, d.Segments[i].Link == null);
            if (m.Segments[i].Link != null) Assert.True(HistoryCodec.LinkEquals(m.Segments[i].Link!, d.Segments[i].Link!));
        }
        // the three item segments share one instance again
        Assert.Same(d.Segments[1].Link, d.Segments[2].Link);
        Assert.Same(d.Segments[2].Link, d.Segments[3].Link);
        Assert.NotSame(d.Segments[5].Link, d.Segments[7].Link);
        var dm = d.Segments[5].Link!;
        Assert.Equal((129u, 11u, 12345, -6789, 10.5f, 11.25f), (dm.TerritoryId, dm.MapId, dm.RawX, dm.RawY, dm.X, dm.Y));
    }

    [Fact]
    public void DefaultsOmitted_UnknownFieldsIgnored()
    {
        var line = HistoryCodec.Encode(new ChatMessage { Time = TestUtil.T0, Channel = ChatChannel.SystemMessage, Segments = new[] { Segment.Plain("hi") } });
        Assert.Equal("{\"v\":1,\"t\":" + TestUtil.T0.ToUnixTimeMilliseconds() + ",\"c\":57,\"seg\":[{\"x\":\"hi\"}]}", line);
        var d = HistoryCodec.Decode("{\"v\":2,\"future\":{\"a\":[1,2]},\"t\":0,\"c\":10,\"seg\":[{\"x\":\"x\",\"new\":1}]}");
        Assert.NotNull(d);
        Assert.Equal("x", d!.PlainText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"v\":1,\"t\":\"soon\"}")]
    [InlineData("{\"v\":1,\"t\":99999999999999999}")]
    [InlineData("{\"v\":1,\"t\":1")]
    public void BadLinesDecodeToNull(string line) => Assert.Null(HistoryCodec.Decode(line));

    [Fact]
    public void LoneSurrogateDoesNotBreakEncoding()
    {
        var bad = "a" + (char)0xD800 + "b";
        var d = HistoryCodec.Decode(HistoryCodec.Encode(TestUtil.Msg(ChatChannel.Say, "A B", bad)));
        Assert.NotNull(d);
        Assert.Equal("a" + (char)0xFFFD + "b", d!.PlainText);
    }
}
