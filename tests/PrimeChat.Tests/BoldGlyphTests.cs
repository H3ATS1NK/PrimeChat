// 0.2.1 review fix (MARKS M1): bold text never loses characters. Invented names only.
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

public class BoldGlyphTests
{
    [Theory]
    [InlineData("waves slowly", true)]
    [InlineData("Ann Fenwick", true)]
    [InlineData("Ærøskøbing — “quoted” €5", true)]
    [InlineData("Привет", true)]
    [InlineData("手を振る", false)]
    [InlineData("よろしく！", false)]
    [InlineData("waves ♥", false)]
    [InlineData("ok ★", false)]
    [InlineData("hi 😀", false)]
    [InlineData("ＡＢＣ", false)]
    [InlineData("waves\u3000hello", false)] // the ideographic space a Japanese IME types: not in the bold font
    [InlineData("gg\u1680wp", false)]
    [InlineData("10\u00A0000 gil", true)] // a no-break space is in the bold font
    public void TheDefaultBoldFontCoversLatinGreekCyrillicOnly(string text, bool covered) =>
        Assert.Equal(covered, BoldGlyphs.Covers(text, BoldGlyphs.InRanges));

    [Fact]
    public void GameSymbolsAndSpacesNeverForceTheRegularFont()
    {
        Assert.True(BoldGlyphs.Covers("Ann Fenwick ", BoldGlyphs.InRanges)); // the cross-world mark is merged into every font
        Assert.True(BoldGlyphs.Covers("   ", _ => false)); // the ASCII space: the layout's word break, in every font
        Assert.False(BoldGlyphs.Covers("\u3000", _ => false)); // every other space is asked of the font
        Assert.False(BoldGlyphs.Covers("a", _ => false));
    }

    [Fact]
    public void TheBoldFontIsBuiltFromTheSameRangesTheLayoutChecks()
    {
        var fonts = TestSource.Read("Game", "FontService.cs");
        Assert.Contains("GlyphRanges = BoldGlyphs.Ranges", fonts);
        Assert.DoesNotContain("BoldRanges", fonts);
    }

    [Fact]
    public void TheChatWindowPicksTheBoldFontOnlyWhenItHasEveryCharacter()
    {
        var layout = TestSource.Read("UI", "LineLayout.cs");
        // every bold choice in the layout goes through BoldOrRegular, which asks the real bold font for each character
        var choices = Regex.Matches(layout, @"\?\s*FontRole\.Bold\s*:");
        Assert.Single(choices);
        Assert.Contains("BoldGlyphs.Covers(text, boldHas ??= BoldHas) ? FontRole.Bold : FontRole.Regular", layout);
        Assert.Contains("(piece.Style & MarkStyle.Bold) != 0 ? BoldOrRegular(text) : FontRole.Regular", layout);
        Assert.Contains("BoldGlyphs.Covers(text,", layout);
        Assert.Contains("FindGlyphNoFallback(c) != null", layout);
    }
}

/// <summary>Reads a source file of the plugin (for wiring that the offline tests cannot run).</summary>
internal static class TestSource
{
    public static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    public static string Read(params string[] parts) => File.ReadAllText(Path.Combine(Root(), Path.Combine(parts)));

    /// <summary>The body of the first member whose text starts with signature (braces matched).</summary>
    public static string Body(string src, string signature)
    {
        var i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + signature);
        var open = src.IndexOf('{', i);
        var depth = 0;
        for (var j = open; j < src.Length; j++)
        {
            if (src[j] == '{') depth++;
            else if (src[j] == '}' && --depth == 0) return src.Substring(open, j - open + 1);
        }
        return src.Substring(open);
    }
}
