// 2026-12-20, round 3: lines with auto-translate phrases through the one path every send takes (OutgoingBuilder.Prepare).
using System.Text;
using PrimeChat.Core;
using Xunit;

public class AutoTranslateSendTests
{
    private static readonly string Hello = CompletionIndex.FormatToken("Hello!");
    private static readonly string Pld = CompletionIndex.FormatToken("paladin");
    private static PendingAutoTranslate AtHello => new(Hello, 2, 201, "Hello!");
    private static PendingAutoTranslate AtPld => new(Pld, 50, 19, "paladin");

    private static OutgoingLine Prep(string typed, SendChannel ch, string? target = null,
        IReadOnlyList<PendingItemLink>? links = null, params PendingAutoTranslate[] ats)
        => OutgoingBuilder.Prepare(typed, ch, target, links, _ => null, "Gilgamesh", ats);

    private static string Shape(OutgoingLine line) =>
        string.Concat(line.Parts.Select(p => p.AutoTranslate != null ? $"<AT {p.AutoTranslate.Group},{p.AutoTranslate.Key}>" : p.Item != null ? $"<ITEM {p.Item.ItemId}>" : p.Text));

    [Fact]
    public void PhraseAlone_IsOnePayloadAfterTheChannel()
    {
        var line = Prep(Hello, SendChannel.Party, null, null, AtHello);
        Assert.True(line.Ok);
        Assert.Equal("/p <AT 2,201>", Shape(line));
    }

    [Fact]
    public void TheSamePhraseTwice_NeedsTwoPendingEntries()
    {
        var two = Prep(Hello + Hello, SendChannel.Say, null, null, AtHello, AtHello);
        Assert.Equal("/s <AT 2,201><AT 2,201>", Shape(two));

        // only one pending: the second stays as the text it is (the input bar reclaims it before sending)
        var one = Prep(Hello + " " + Hello, SendChannel.Say, null, null, AtHello);
        Assert.Equal(1, one.Parts.Count(p => p.AutoTranslate != null));
        var found = CompletionIndex.Reclaim(Hello + " " + Hello, new[] { AtHello }, t => t == "Hello!" ? new CompletionEntry(2, 201, "Hello!", "Greetings") : null);
        Assert.Single(found);
    }

    [Fact]
    public void PhrasesTouchingText_KeepEveryCharacter()
    {
        var line = Prep("lf" + Pld + "pls" + Hello + "!", SendChannel.Shout, null, null, AtHello, AtPld);
        Assert.Equal("/sh lf<AT 50,19>pls<AT 2,201>!", Shape(line));
    }

    [Fact]
    public void Tell_PhraseGoesAfterTheTarget()
    {
        var line = Prep(Hello + " there", SendChannel.Tell, "Some One@Gilgamesh", null, AtHello);
        Assert.True(line.Ok);
        Assert.Equal("/t Some One@Gilgamesh <AT 2,201> there", Shape(line));
    }

    [Fact]
    public void TypedCommand_KeepsThePhrase()
    {
        Assert.Equal("/p <AT 2,201>", Shape(Prep("/p " + Hello, SendChannel.Say, null, null, AtHello)));
        Assert.Equal("/fc lf <AT 50,19>", Shape(Prep("/fc lf " + Pld, SendChannel.Say, null, null, AtPld)));
        Assert.Equal("/echo <AT 2,201>", Shape(Prep("/echo " + Hello, SendChannel.Say, null, null, AtHello)));
    }

    [Fact]
    public void Me_WithAPhrase_KeepsThePhrase()
    {
        // say: the game's custom emote
        Assert.Equal("/em waves <AT 2,201>", Shape(Prep("/me waves " + Hello, SendChannel.Say, null, null, AtHello)));
        // party: an action line in that conversation
        Assert.Equal("/p *waves <AT 2,201>*", Shape(Prep("/me waves " + Hello, SendChannel.Party, null, null, AtHello)));
        Assert.Equal("/p *<AT 2,201>*", Shape(Prep("/me " + Hello, SendChannel.Party, null, null, AtHello)));
    }

    [Fact]
    public void PhraseAndItemLink_TogetherInOrder()
    {
        var item = new PendingItemLink("[Iron Ingot]", 5057, false, "Iron Ingot");
        var line = Prep("wts [Iron Ingot] " + Hello, SendChannel.Shout, null, new[] { item }, AtHello);
        Assert.Equal("/sh wts <ITEM 5057> <AT 2,201>", Shape(line));
        Assert.True(line.HasPayloads);
    }

    [Fact]
    public void LeadingAndTrailingSpaces_DoNotLoseThePhrase()
    {
        Assert.Equal("/s <AT 2,201>", Shape(Prep("   " + Hello + "   ", SendChannel.Say, null, null, AtHello)));
    }

    [Fact]
    public void AStalePendingEntry_ChangesNothing()
    {
        // the phrase was deleted from the box but its entry is still there
        var line = Prep("hello", SendChannel.Say, null, null, AtHello);
        Assert.Equal("/s hello", Shape(line));
        Assert.False(line.HasPayloads);
    }

    [Fact]
    public void ThePhraseTextInTheTellTarget_IsNotClaimed()
    {
        // tokens are only looked for in what was typed, never in the "/t Name" in front of it
        var line = Prep("hi", SendChannel.Tell, "Some One@Gilgamesh", null, new PendingAutoTranslate("Some", 2, 201, "Some"));
        Assert.Equal("/t Some One@Gilgamesh hi", Shape(line));
    }

    [Fact]
    public void ManyPhrases_CountTowardTheLimitAndAreRefusedWhenOver()
    {
        // 31 phrases at 16 bytes each + "/s " + spaces is under 500; the estimate, not the display text, is what counts
        var many = Enumerable.Range(0, 28).Select(i => new PendingAutoTranslate(CompletionIndex.FormatToken("p" + i), 2, (uint)(200 + i), "p" + i)).ToArray();
        var typed = string.Join(" ", many.Select(m => m.Token));
        var line = Prep(typed, SendChannel.Say, null, null, many);
        Assert.True(line.Ok);
        Assert.Equal(28, line.Parts.Count(p => p.AutoTranslate != null));
        Assert.Equal(3 + 28 * OutgoingBuilder.AutoTranslateByteCost + 27, OutgoingBuilder.ByteCount(line));

        var tooMany = Enumerable.Range(0, 31).Select(i => new PendingAutoTranslate(CompletionIndex.FormatToken("q" + i), 2, (uint)(200 + i), "q" + i)).ToArray();
        var over = Prep(string.Join(" ", tooMany.Select(m => m.Token)), SendChannel.Say, null, null, tooMany);
        Assert.Equal(SendRejectReason.TooLong, over.Reject);
    }

    [Fact]
    public void LongPhraseText_CostsOnlyThePayload()
    {
        // a phrase with a long display text is still one small payload: 490 bytes of text plus the phrase still fits
        var longText = new string('x', 300);
        var at = new PendingAutoTranslate(CompletionIndex.FormatToken(longText), 51, 2000, longText);
        var line = Prep(new string('a', 470) + " " + at.Token, SendChannel.Say, null, null, at);
        Assert.True(line.Ok);
    }

    [Fact]
    public void PreparedBytes_MatchesTheBuiltLine()
    {
        var typed = "lf " + Pld + " " + Hello;
        var n = OutgoingBuilder.PreparedBytes(typed, SendChannel.Party, null, null, _ => null, "Gilgamesh", new[] { AtHello, AtPld });
        Assert.Equal(OutgoingBuilder.ByteCount(Prep(typed, SendChannel.Party, null, null, AtHello, AtPld)), n);
        Assert.Equal(Encoding.UTF8.GetByteCount("/p lf  ") + 2 * OutgoingBuilder.AutoTranslateByteCost, n);
    }

    /// <summary>The real payload is at most 10 bytes (02 2E len group key 03, key up to 5 bytes), so the 16 counted is safe.</summary>
    [Fact]
    public void ByteCost_CoversTheLargestPayload()
    {
        Assert.True(OutgoingBuilder.AutoTranslateByteCost >= 10);
    }
}
