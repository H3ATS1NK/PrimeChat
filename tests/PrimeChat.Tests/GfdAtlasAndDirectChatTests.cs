using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class GfdAtlasAndDirectChatTests
{
    [Fact]
    public void GfdAtlas_ParsesHeaderAndEntries()
    {
        var buf = new byte[16 + 2 * 16];
        Encoding.ASCII.GetBytes("gftd0100").CopyTo(buf, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), 2);
        // entry 0: id=82, u=120, v=80, w=20, h=20
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(16), 82);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(18), 120);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(20), 80);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(22), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(24), 20);
        // entry 1: id=151, u=220, v=200, w=20, h=20
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(32), 151);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(34), 220);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(36), 200);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(38), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(40), 20);

        var atlas = GfdAtlas.Parse(buf);
        Assert.Equal(2, atlas.Count);
        Assert.True(atlas.TryGet(151, out var whm));
        Assert.Equal(220f / 256f, whm.U0, 4);
        Assert.Equal(200f / 512f, whm.V0, 4);
        Assert.Equal(240f / 256f, whm.U1, 4);
        Assert.Equal(220f / 512f, whm.V1, 4);
        Assert.Equal(1f, whm.Aspect, 4);
    }

    [Fact]
    public void SegmentBuilder_KeepGraphicIconsPreservesButtonAndJobIconsAndHistoryRoundTrips()
    {
        var b = new SegmentBuilder { KeepGraphicIcons = true };
        b.Text("Press ");
        b.Icon(12);   // controller button: empty fallback text, keeps InlineIcon=12
        b.Text(" ");
        b.Icon(82);   // Tank: "[Tank]", keeps InlineIcon=82
        var segs = b.Build();

        Assert.Equal(4, segs.Count);
        Assert.Equal(12u, segs[1].InlineIcon);
        Assert.Equal("", segs[1].Text);
        Assert.Equal(82u, segs[3].InlineIcon);
        Assert.Equal("[Tank]", segs[3].Text);

        var pieces = TextMarks.Apply(segs);
        Assert.Contains(pieces, p => p.Seg.InlineIcon == 12);
        Assert.Contains(pieces, p => p.Seg.InlineIcon == 82);

        var msg = new ChatMessage { Time = System.DateTimeOffset.UtcNow, Channel = ChatChannel.Party, Segments = segs };
        var decoded = HistoryCodec.Decode(HistoryCodec.Encode(msg));
        Assert.NotNull(decoded);
        Assert.Equal(4, decoded!.Segments.Count);
        Assert.Equal(12u, decoded.Segments[1].InlineIcon);
        Assert.Equal(82u, decoded.Segments[3].InlineIcon);
    }

    [Fact]
    public void GameBox_NeedsTrailingSpaceOnlyForLinksNotDirectChatText()
    {
        Assert.True(GameBox.NeedsTrailingSpace("<item>", GameBox.EnglishLinks));
        Assert.True(GameBox.NeedsTrailingSpace("see <flag>", GameBox.EnglishLinks));
        Assert.False(GameBox.NeedsTrailingSpace("h", GameBox.EnglishLinks));
        Assert.False(GameBox.NeedsTrailingSpace("hello", GameBox.EnglishLinks));
    }
}
