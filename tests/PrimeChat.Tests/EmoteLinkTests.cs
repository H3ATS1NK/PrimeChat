using System;
using System.IO;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

// The game's emote links (link macro 0x27, link type 0x0F, Emote sheet row), such as "Lookout" in the sightseeing
// log message. A click opens the game's Emotes window on that emote, as in the game's own chat.
public sealed class EmoteLinkTests
{
    [Fact]
    public void An_emote_link_chunk_gives_the_emote_row()
    {
        // link type 15 is written as 16 (0x10); emote 22 as 23 (0x17)
        byte[] small = { 0x02, 0x27, 0x05, 0x10, 0x17, 0x01, 0x01, 0xFF, 0x03 };
        Assert.True(EmoteLinks.TryParse(small, out var id));
        Assert.Equal(22u, id);

        byte[] large = { 0x02, 0x27, 0x07, 0x10, 0xF2, 0x01, 0x04, 0x01, 0xFF, 0x03 };
        Assert.True(EmoteLinks.TryParse(large, out var big));
        Assert.Equal(260u, big);
    }

    [Fact]
    public void Other_links_and_broken_chunks_are_not_emote_links()
    {
        byte[] achievement = { 0x02, 0x27, 0x05, 0x06, 0x2B, 0x01, 0x01, 0xFF, 0x03 };
        Assert.False(EmoteLinks.TryParse(achievement, out _));
        byte[] terminator = { 0x02, 0x27, 0x07, 0xCF, 0x01, 0x01, 0x01, 0xFF, 0x01, 0x03 };
        Assert.False(EmoteLinks.TryParse(terminator, out _));
        byte[] zero = { 0x02, 0x27, 0x05, 0x10, 0x01, 0x01, 0x01, 0xFF, 0x03 };
        Assert.False(EmoteLinks.TryParse(zero, out _));
        Assert.False(EmoteLinks.TryParse(ReadOnlySpan<byte>.Empty, out _));
        Assert.False(EmoteLinks.TryParse(new byte[] { 0x02, 0x27, 0x05, 0x10 }, out _));
        // an emote chunk is not an achievement either
        byte[] emote = { 0x02, 0x27, 0x05, 0x10, 0x17, 0x01, 0x01, 0xFF, 0x03 };
        Assert.False(AchievementLinks.TryParse(emote, out _));
    }

    [Fact]
    public void History_keeps_an_emote_link()
    {
        var msg = new ChatMessage
        {
            Time = new DateTimeOffset(2026, 12, 21, 9, 31, 0, TimeSpan.Zero),
            Channel = ChatChannel.SystemMessage,
            Segments = new[] { new Segment { Text = "Lookout", Link = LinkInfo.ForRow(LinkKind.Emote, 22) } },
        };
        var decoded = HistoryCodec.Decode(HistoryCodec.Encode(msg));
        var seg = Assert.Single(decoded!.Segments);
        Assert.Equal(LinkKind.Emote, seg.Link!.Kind);
        Assert.Equal(22u, seg.Link.RowId);
    }

    private static string Source(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!, Path.Combine(parts)));
    }

    [Fact]
    public void Capture_makes_the_link_and_a_click_opens_the_games_emote_window()
    {
        Assert.Contains("EmoteLinks.TryParse(data, out var emoteId)", Source("Game", "ChatCapture.cs"));
        Assert.Contains("agent->SearchForEmote(emoteId)", Source("Game", "VanillaActions.cs"));
        Assert.Contains("VanillaActions.OpenEmote(emoteId)", Source("Game", "ChatHost.cs"));
        var ui = Source("UI", "LinkInteraction.cs");
        Assert.Contains("case LinkKind.Emote:", ui);
        Assert.Contains("ui.Host.OpenEmote(link.RowId)", ui);
    }
}
