// docs/dev/DESIGN.md §4.3 / §4.11 SegmentBuilderTests (link parsing on text-only models).
using PrimeChat.Core;
using Xunit;

public class SegmentBuilderTests
{
    private static readonly string ItemArrow = ((char)0xE0BB).ToString();
    private static readonly string HqGlyph = ((char)0xE03C).ToString();

    [Fact]
    public void ColourStack()
    {
        var b = new SegmentBuilder();
        b.Text("a");
        b.PushColor(0xFF0000FF);
        b.Text("b");
        b.PushColor(0x00FF00FF);
        b.Text("c");
        b.PopColor();
        b.Text("d");
        b.PopColor();
        b.PopColor(); // extra pop ignored
        b.Text("e");
        var s = b.Build();
        Assert.Equal(new[] { "a", "b", "c", "d", "e" }, s.Select(x => x.Text));
        Assert.Equal(new uint?[] { null, 0xFF0000FF, 0x00FF00FF, 0xFF0000FF, null }, s.Select(x => x.Color));
    }

    [Fact]
    public void ItemLinkSpan_OneLinkInfoAcrossSegments()
    {
        // the game's shape: link start, colour, glyph+name (+HQ), colour off, terminator
        var b = new SegmentBuilder();
        b.Text("WTS ");
        var item = LinkInfo.ForItem(5057, hq: true);
        b.BeginLink(item);
        b.PushColor(0xFFDE73FF);
        b.Text(ItemArrow);
        b.Text("Iron Ingot");
        b.Text(" " + HqGlyph);
        b.PopColor();
        b.Text("]"); // uncoloured text still inside the link
        b.EndLink();
        b.Text(" cheap");
        var s = b.Build();
        Assert.Equal(new[] { "WTS ", ItemArrow + "Iron Ingot " + HqGlyph, "]", " cheap" }, s.Select(x => x.Text));
        Assert.Null(s[0].Link);
        Assert.Same(item, s[1].Link);
        Assert.Same(item, s[2].Link);
        Assert.Null(s[3].Link);
        Assert.Equal(0xFFDE73FFu, s[1].Color);
        Assert.Null(s[2].Color);
        Assert.Equal("WTS " + ItemArrow + "Iron Ingot " + HqGlyph + "] cheap", new ChatMessage { Segments = s }.PlainText);
    }

    [Fact]
    public void PlayerLink()
    {
        var b = new SegmentBuilder();
        var p = LinkInfo.ForPlayer("Alice Doe", 56, "Phoenix");
        b.BeginLink(p);
        b.Text("Alice Doe");
        b.EndLink();
        b.Text(" waves.");
        var s = b.Build();
        Assert.Equal(2, s.Count);
        Assert.Same(p, s[0].Link);
        Assert.Equal(LinkKind.Player, s[0].Link!.Kind);
    }

    [Fact]
    public void UnterminatedLinkEndsAtBuild_AndBuilderResets()
    {
        var b = new SegmentBuilder();
        var item = LinkInfo.ForItem(1, false);
        b.BeginLink(item);
        b.Text("Potion");
        var s = b.Build();
        Assert.Single(s);
        Assert.Same(item, s[0].Link);
        // after Build the builder is clean: no link, no colour
        b.Text("plain");
        var s2 = b.Build();
        Assert.Null(s2[0].Link);
        Assert.Null(s2[0].Color);
    }

    [Fact]
    public void EndLinkWithoutLinkIgnored_BeginLinkClosesPrevious_EmptyLinkDropped()
    {
        var b = new SegmentBuilder();
        b.EndLink();
        b.Text("a");
        var first = LinkInfo.ForItem(1, false);
        var second = LinkInfo.ForItem(2, false);
        b.BeginLink(LinkInfo.ForItem(99, false)); // no text at all: no segment
        b.BeginLink(first);
        b.Text("one");
        b.BeginLink(second);
        b.Text("two");
        b.EndLink();
        var s = b.Build();
        Assert.Equal(new[] { "a", "one", "two" }, s.Select(x => x.Text));
        Assert.Same(first, s[1].Link);
        Assert.Same(second, s[2].Link);
    }

    [Fact]
    public void NoneKindLink_IsPlainText()
    {
        var b = new SegmentBuilder();
        b.BeginLink(new LinkInfo { Kind = LinkKind.None });
        b.Text("[other plugin link]");
        b.EndLink();
        Assert.Null(b.Build()[0].Link);
    }

    [Fact]
    public void Italic_IconDropped_NewLine()
    {
        var b = new SegmentBuilder();
        b.Text("a");
        b.Italic(true);
        b.Text("b");
        b.Italic(false);
        b.Icon(12);
        b.Text("c");
        b.NewLine();
        b.Text("d");
        var s = b.Build();
        Assert.Equal(new[] { "a", "b", "c\nd" }, s.Select(x => x.Text));
        Assert.True(s[1].Italic);
        Assert.False(s[2].Italic);
    }

    [Fact]
    public void NoEmptyRuns_IdenticalAdjacentRunsMerged()
    {
        var b = new SegmentBuilder();
        b.Text("");
        b.Text(null!);
        b.Text("he");
        b.PushColor(0x112233FF);
        b.PopColor(); // style back to the same: merged
        b.Text("llo");
        b.PushColor(0x112233FF);
        b.Text(" x");
        b.PopColor();
        b.PushColor(0x112233FF);
        b.Text("y");
        b.PopColor();
        var s = b.Build();
        Assert.Equal(new[] { "hello", " xy" }, s.Select(x => x.Text));
        Assert.All(s, x => Assert.NotEqual("", x.Text));
        Assert.Empty(new SegmentBuilder().Build());
    }

    [Fact]
    public void UrlDetection_InPlainText()
    {
        var b = new SegmentBuilder();
        b.PushColor(0xAABBCCFF);
        b.Text("see https://example.com/a?b=c, and www.lodestone.eu.");
        var s = b.Build();
        Assert.Equal(new[] { "see ", "https://example.com/a?b=c", ", and ", "www.lodestone.eu", "." }, s.Select(x => x.Text));
        Assert.Equal(LinkKind.Url, s[1].Link!.Kind);
        Assert.Equal("https://example.com/a?b=c", s[1].Link!.Url);
        Assert.Equal("https://www.lodestone.eu", s[3].Link!.Url);
        Assert.All(s, x => Assert.Equal(0xAABBCCFFu, x.Color)); // style kept on URL runs
        Assert.NotSame(s[1].Link, s[3].Link);
    }

    [Fact]
    public void UrlInsideItemLink_NotDetected()
    {
        var b = new SegmentBuilder();
        var item = LinkInfo.ForItem(1, false);
        b.BeginLink(item);
        b.Text("www.notalink.com");
        b.EndLink();
        var s = b.Build();
        Assert.Single(s);
        Assert.Same(item, s[0].Link);
    }

    [Fact]
    public void UrlDetector_Cases()
    {
        static string[] Urls(string t) => UrlDetector.Find(t).Select(m => m.Url).ToArray();
        Assert.Equal(new[] { "http://a.com" }, Urls("(http://a.com)"));
        Assert.Equal(new[] { "https://en.wikipedia.org/wiki/Foo_(bar)" }, Urls("https://en.wikipedia.org/wiki/Foo_(bar)!"));
        Assert.Equal(new[] { "https://x.org/p" }, Urls("\"https://x.org/p\""));
        Assert.Equal(new[] { "HTTPS://X.ORG" }, Urls("HTTPS://X.ORG"));
        Assert.Empty(Urls("ftp://a.com file:///c:/x javascript:alert(1)"));
        Assert.Empty(Urls("awww.com"));
        Assert.Empty(Urls("http:// nothing"));
        Assert.Empty(Urls(""));
        Assert.Empty(Urls(null!));
        Assert.Equal(new[] { "https://a.com", "https://b.com" }, Urls("https://a.com https://b.com"));
        var m = UrlDetector.Find("go to www.a.com!")[0];
        Assert.Equal(6, m.Start);
        Assert.Equal(9, m.Length);
        // the game's private-use glyphs end a URL
        Assert.Equal(new[] { "https://a.com" }, Urls("https://a.com" + ((char)0xE03C)));
    }

    [Fact]
    public void UrlDetector_CjkPunctuationAndBrackets()
    {
        static string[] Urls(string t) => UrlDetector.Find(t).Select(m => m.Url).ToArray();
        Assert.Equal(new[] { "https://example.com/a" }, Urls("【https://example.com/a】"));
        Assert.Equal(new[] { "https://example.com/b" }, Urls("「https://example.com/b」"));
        Assert.Equal(new[] { "https://example.com/c" }, Urls("（https://example.com/c）"));
        Assert.Equal(new[] { "https://example.com/（bar）" }, Urls("https://example.com/（bar）！"));
        Assert.Equal(new[] { "https://example.com" }, Urls("https://example.com。、！？"));
        Assert.Equal(new[] { "https://example.com" }, Urls("「https://example.com。」"));
        Assert.Equal(new[] { "https://example.com/a(b)" }, Urls("https://example.com/a(b)。"));
        Assert.Equal(new[] { "https://ja.wikipedia.org/wiki/ファイナルファンタジー" }, Urls("【https://ja.wikipedia.org/wiki/ファイナルファンタジー】"));
    }
}
