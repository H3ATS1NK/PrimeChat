using System.Collections.Generic;
using PrimeChat.Core;
using Xunit;

public class AutoTranslateTests
{
    [Fact]
    public void SegmentBuilder_AutoTranslate_GreenOpenAndRedClose()
    {
        var b = new SegmentBuilder();
        b.Text("Hi ");
        b.AutoTranslate("Hello!");
        b.Text(" there");
        var segs = b.Build();

        Assert.Equal(5, segs.Count);
        Assert.Equal("Hi ", segs[0].Text);
        Assert.Null(segs[0].Color);
        Assert.Equal(SegmentBuilder.AutoTranslateOpen.ToString(), segs[1].Text);
        Assert.Equal(SegmentBuilder.AutoTranslateOpenColor, segs[1].Color);
        Assert.Equal("Hello!", segs[2].Text);
        Assert.Null(segs[2].Color);
        Assert.Equal(SegmentBuilder.AutoTranslateClose.ToString(), segs[3].Text);
        Assert.Equal(SegmentBuilder.AutoTranslateCloseColor, segs[3].Color);
        Assert.Equal(" there", segs[4].Text);
        Assert.Null(segs[4].Color);
    }

    [Fact]
    public void SegmentBuilder_AutoTranslate_DoesNotDoubleBrackets()
    {
        var b = new SegmentBuilder();
        b.AutoTranslate(SegmentBuilder.AutoTranslateOpen + "Good game!" + SegmentBuilder.AutoTranslateClose);
        var segs = b.Build();

        Assert.Equal(3, segs.Count);
        Assert.Equal("Good game!", segs[1].Text);
        Assert.Equal(SegmentBuilder.AutoTranslateOpen + "Good game!" + SegmentBuilder.AutoTranslateClose, new ChatMessage { Segments = segs }.PlainText);
    }

    [Fact]
    public void CompletionIndex_RanksExactPrefixContains()
    {
        var idx = new CompletionIndex(new[]
        {
            new CompletionEntry(1, 1, "Say hello", "Greetings"),
            new CompletionEntry(1, 2, "Hello!", "Greetings"),
            new CompletionEntry(1, 3, "Hello", "Greetings"),
        });
        var results = new List<CompletionEntry>();
        idx.Search("hello", results, 10);

        Assert.Equal(new[] { "Hello", "Hello!", "Say hello" }, new[] { results[0].Text, results[1].Text, results[2].Text });
    }

    [Fact]
    public void CompletionIndex_ExtractWordBeforeCursor()
    {
        var (s1, l1, w1) = CompletionIndex.ExtractWord("hi hel", 6);
        Assert.Equal((3, 3, "hel"), (s1, l1, w1));

        var (s2, l2, w2) = CompletionIndex.ExtractWord("hi " + SegmentBuilder.AutoTranslateClose + "thx", 7);
        Assert.Equal((4, 3, "thx"), (s2, l2, w2));
    }

    [Fact]
    public void OutgoingBuilder_ClaimsAutoTranslateToken()
    {
        var token = CompletionIndex.FormatToken("Hello!");
        var at = new PendingAutoTranslate(token, 1, 10, "Hello!");
        var line = OutgoingBuilder.Build("hi " + token + " friend", SendChannel.Say, null, null, new[] { at });

        Assert.True(line.Ok);
        Assert.True(line.HasPayloads);
        Assert.False(line.HasItemLinks);
        Assert.Equal(3, line.Parts.Count);
        Assert.Equal("/s hi ", line.Parts[0].Text);
        Assert.Same(at, line.Parts[1].AutoTranslate);
        Assert.Equal(" friend", line.Parts[2].Text);
    }

    [Fact]
    public void OutgoingBuilder_AutoTranslateCountsTowardByteLimit()
    {
        var token = CompletionIndex.FormatToken("X");
        var at = new PendingAutoTranslate(token, 1, 1, "X");
        var filler = new string('a', 500 - 3 - OutgoingBuilder.AutoTranslateByteCost - 1);
        var ok = OutgoingBuilder.Build(filler + " " + token, SendChannel.Say, null, null, new[] { at });
        Assert.True(ok.Ok);
        Assert.Equal(500, OutgoingBuilder.ByteCount(ok));

        var tooLong = OutgoingBuilder.Build(filler + "a " + token, SendChannel.Say, null, null, new[] { at });
        Assert.Equal(SendRejectReason.TooLong, tooLong.Reject);
    }
}
