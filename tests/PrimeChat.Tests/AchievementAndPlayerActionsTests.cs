using System;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public sealed class AchievementAndPlayerActionsTests
{
    [Fact]
    public void TryParseDecodesSmallAndPackedAchievementIds()
    {
        // Single-byte achievement id 42 (encoded as 43 = 0x2B); link type 5 (encoded as 6 = 0x06)
        byte[] smallChunk = { 0x02, 0x27, 0x05, 0x06, 0x2B, 0x01, 0x01, 0xFF, 0x03 };
        Assert.True(AchievementLinks.TryParse(smallChunk, out var smallId));
        Assert.Equal(42u, smallId);

        // Multi-byte packed uint: 0xF2 -> mask 3 (high byte << 8 | low byte) => 0x0D84 = 3460
        byte[] largeChunk = { 0x02, 0x27, 0x07, 0x06, 0xF2, 0x0D, 0x84, 0x01, 0xFF, 0x03 };
        Assert.True(AchievementLinks.TryParse(largeChunk, out var largeId));
        Assert.Equal(3460u, largeId);
    }

    [Fact]
    public void TryParseRejectsTerminatorsOtherLinkTypesAndMalformedChunks()
    {
        byte[] terminator = { 0x02, 0x27, 0x07, 0xCF, 0x01, 0x01, 0x01, 0xFF, 0x01, 0x03 };
        Assert.False(AchievementLinks.TryParse(terminator, out _));

        byte[] otherType = { 0x02, 0x27, 0x05, 0x04, 0x2B, 0x01, 0x01, 0xFF, 0x03 };
        Assert.False(AchievementLinks.TryParse(otherType, out _));

        byte[] zeroId = { 0x02, 0x27, 0x05, 0x06, 0x01, 0x01, 0x01, 0xFF, 0x03 };
        Assert.False(AchievementLinks.TryParse(zeroId, out _));

        Assert.False(AchievementLinks.TryParse(ReadOnlySpan<byte>.Empty, out _));
        Assert.False(AchievementLinks.TryParse(new byte[] { 0x02, 0x27, 0x05, 0x06 }, out _));
    }

    [Fact]
    public void HistoryRoundTripsAchievementLink()
    {
        var link = LinkInfo.ForRow(LinkKind.Achievement, 3460);
        var msg = new ChatMessage
        {
            Time = new DateTimeOffset(2026, 12, 12, 18, 0, 0, TimeSpan.Zero),
            Channel = ChatChannel.FreeCompany,
            SenderName = "Player One",
            Segments = new[]
            {
                new Segment { Text = "[Mapping the Realm: Thanalan]", Link = link },
            },
        };

        var json = HistoryCodec.Encode(msg);
        var decoded = HistoryCodec.Decode(json);
        Assert.NotNull(decoded);
        var seg = Assert.Single(decoded!.Segments);
        Assert.NotNull(seg.Link);
        Assert.Equal(LinkKind.Achievement, seg.Link!.Kind);
        Assert.Equal(3460u, seg.Link.RowId);
    }
}
