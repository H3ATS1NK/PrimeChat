// docs/dev/DESIGN.md §4.8 / §4.11 SearchTests.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class SearchTests
{
    private static readonly List<ChatMessage> Data = new()
    {
        // newest first, as callers pass them
        At(50, ChatChannel.Party, "Alice Doe", "Pull in 5"),
        At(40, ChatChannel.FreeCompany, "Bob Doe", "anyone for MAPS?"),
        At(30, ChatChannel.Say, "Carl Doe", "maps maps maps"),
        Msg(ChatChannel.TellIncoming, "Alice Doe", "hey you", T0.AddSeconds(20), world: "Phoenix"),
        At(10, ChatChannel.SystemMessage, "", "You obtain a map."),
    };

    private static List<SearchHit> Run(SearchQuery q, IEnumerable<ChatMessage>? src = null) =>
        SearchEngine.Run(src ?? Data, q, CancellationToken.None);

    [Fact]
    public void CaseInsensitiveByDefault_WithMatchPosition()
    {
        var hits = Run(new SearchQuery { Text = "maps" });
        Assert.Equal(new[] { "anyone for MAPS?", "maps maps maps" }, hits.Select(h => h.Message.PlainText));
        Assert.Equal(11, hits[0].MatchStart);
        Assert.Equal(4, hits[0].MatchLength);
    }

    [Fact]
    public void MatchCase()
    {
        var hits = Run(new SearchQuery { Text = "MAPS", MatchCase = true });
        Assert.Single(hits);
        Assert.Equal("Bob Doe", hits[0].Message.SenderName);
    }

    [Fact]
    public void Regex_AndInvalidRegex()
    {
        var hits = Run(new SearchQuery { Text = @"^maps\b", UseRegex = true });
        Assert.Single(hits);
        Assert.Equal(0, hits[0].MatchStart);
        Assert.Equal(4, hits[0].MatchLength);

        var bad = new SearchQuery { Text = "(maps", UseRegex = true };
        Assert.False(SearchEngine.Validate(bad, out var err));
        Assert.False(string.IsNullOrEmpty(err));
        Assert.Empty(Run(bad));
        Assert.True(SearchEngine.Validate(new SearchQuery { Text = "maps" }, out var none));
        Assert.Null(none);
    }

    [Fact]
    public void SenderTooAndSenderOnlyHits()
    {
        var hits = Run(new SearchQuery { Text = "alice" });
        Assert.Equal(2, hits.Count);
        Assert.All(hits, h => Assert.Equal(-1, h.MatchStart));
        Assert.Empty(Run(new SearchQuery { Text = "alice", SearchSenderToo = false }));
    }

    [Fact]
    public void ChannelSenderDateFilters()
    {
        Assert.Equal(new[] { "maps maps maps" },
            Run(new SearchQuery { Text = "maps", Channels = new HashSet<ChatChannel> { ChatChannel.Say } }).Select(h => h.Message.PlainText));
        Assert.Equal(2, Run(new SearchQuery { Sender = "alice" }).Count);
        Assert.Single(Run(new SearchQuery { Sender = "@phoenix" }));
        var ranged = Run(new SearchQuery { From = T0.AddSeconds(20), To = T0.AddSeconds(40) });
        Assert.Equal(new[] { 40, 30, 20 }, ranged.Select(h => (int)(h.Message.Time - T0).TotalSeconds));
        Assert.Equal(5, Run(new SearchQuery { Channels = new HashSet<ChatChannel>() }).Count); // empty set = all
    }

    [Fact]
    public void StopsAtMaxResults_InSourceOrder()
    {
        var hits = Run(new SearchQuery { MaxResults = 2 });
        Assert.Equal(new[] { "Pull in 5", "anyone for MAPS?" }, hits.Select(h => h.Message.PlainText));
    }

    [Fact]
    public void StopsEnumeratingAtMax()
    {
        var pulled = 0;
        IEnumerable<ChatMessage> Endless()
        {
            for (var i = 0; ; i++) { pulled++; yield return At(-i, ChatChannel.Say, "A B", "line " + i); }
        }
        var hits = Run(new SearchQuery { Text = "line", MaxResults = 10 }, Endless());
        Assert.Equal(10, hits.Count);
        Assert.Equal(10, pulled);
    }

    [Fact]
    public void DedupesSessionAndHistoryCopies()
    {
        var session = At(30, ChatChannel.Say, "Carl Doe", "maps maps maps");
        var fromHistory = HistoryCodec.Decode(HistoryCodec.Encode(session))!;
        var hits = Run(new SearchQuery { Text = "maps" }, new[] { session, fromHistory });
        Assert.Single(hits);
        Assert.Same(session, hits[0].Message);
    }

    [Fact]
    public void CancellationThrows()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SearchEngine.Run(Data, new SearchQuery { Text = "x" }, cts.Token));

        using var cts2 = new CancellationTokenSource();
        IEnumerable<ChatMessage> CancelMidway()
        {
            yield return Data[0];
            cts2.Cancel();
            yield return Data[1];
        }
        Assert.Throws<OperationCanceledException>(() => SearchEngine.Run(CancelMidway(), new SearchQuery(), cts2.Token));
    }

    [Fact]
    public void FailingSource_ReturnsWhatWasFound()
    {
        IEnumerable<ChatMessage> Broken()
        {
            yield return Data[0];
            throw new IOException("disk gone");
        }
        Assert.Single(Run(new SearchQuery(), Broken()));
    }
}
