// 0.2.1 chat format, part 2: Discord's text marks shown as styling (display only). Invented names only.
using System.Text;
using PrimeChat.Core;
using Xunit;

public class TextMarksTests
{
    /// <summary>The visible text with each styled stretch wrapped in tags: B bold, I italic, U underline, S strike, C code.</summary>
    private static string Show(string text)
    {
        var sb = new StringBuilder();
        foreach (var (s, l, st) in TextMarks.Parse(text))
        {
            var tag = (st.HasFlag(MarkStyle.Bold) ? "B" : "") + (st.HasFlag(MarkStyle.Italic) ? "I" : "") +
                      (st.HasFlag(MarkStyle.Underline) ? "U" : "") + (st.HasFlag(MarkStyle.Strike) ? "S" : "") +
                      (st.HasFlag(MarkStyle.Code) ? "C" : "");
            var piece = text.Substring(s, l);
            sb.Append(tag.Length == 0 ? piece : "<" + tag + ">" + piece + "</" + tag + ">");
        }
        return sb.ToString();
    }

    [Theory]
    // plain and the basic marks
    [InlineData("hello there", "hello there")]
    [InlineData("*She would walk away*", "<B>She would walk away</B>")]
    [InlineData("*She would walk away *", "<B>She would walk away </B>")] // a line that is one star span may end in " *"
    [InlineData("**She would walk away **", "<B>She would walk away </B>")]
    [InlineData("2 * 3 *", "2 * 3 *")]                                // no star at the start: nothing opens
    [InlineData("*a* b *", "<B>a</B> b *")]                            // the start star is already closed
    [InlineData("see *you *", "see *you *")]                          // the line does not start with a star
    [InlineData("*a *b c*", "*a <B>b c</B>")]                         // only a star that ends the line closes after a space
    [InlineData("**bold**", "<B>bold</B>")]
    [InlineData("***bold***", "<B>bold</B>")]
    [InlineData("_lean_", "<I>lean</I>")]
    [InlineData("__under__", "<U>under</U>")]
    [InlineData("~~gone~~", "<S>gone</S>")]
    [InlineData("`*not bold*`", "<C>`*not bold*`</C>")] // code keeps its backticks; nothing inside is styled
    [InlineData("``a ` b``", "<C>``a ` b``</C>")]
    // other players' kaomoji, shrugs and backticks typed as apostrophes keep every character (they never meant marks)
    [InlineData("¯\\_(ツ)_/¯", "¯\\_(ツ)_/¯")]
    [InlineData(">_< hello >_<", ">_< hello >_<")]
    [InlineData("^_^ hi ^_^", "^_^ hi ^_^")]
    [InlineData("-_- ok -_-", "-_- ok -_-")]
    [InlineData(";_; why ;_;", ";_; why ;_;")]
    [InlineData("._. hm ._.", "._. hm ._.")]
    [InlineData("omg *_*", "omg *_*")]
    [InlineData("\\\\(^o^)//", "\\\\(^o^)//")]
    [InlineData("don`t worry, it`s fine", "don<C>`t worry, it`</C>s fine")]
    [InlineData("\\_lean\\_", "_lean_")]
    [InlineData("_really!_", "<I>really!</I>")]
    [InlineData("_**both**_", "<BI>both</BI>")]
    // speech
    [InlineData("\"Meet me here.\"", "<I>\"Meet me here.\"</I>")]
    [InlineData("She says “Hello” and waves", "She says <I>“Hello”</I> and waves")]
    [InlineData("*nods* \"Fine.\"", "<B>nods</B> <I>\"Fine.\"</I>")]
    [InlineData("\"*whispers* go\"", "<I>\"</I><BI>whispers</BI><I> go\"</I>")]
    // nesting
    [InlineData("**_both_**", "<BI>both</BI>")]
    [InlineData("__~~two~~__", "<US>two</US>")]
    [InlineData("*a _b* c_", "<B>a _b</B> c_")]
    // hostile: lone and unmatched marks stay as typed
    [InlineData("2 * 3", "2 * 3")]
    [InlineData("2 * 3 * 4", "2 * 3 * 4")]
    [InlineData("a * b*", "a * b*")]
    [InlineData("snake_case_ x", "snake_case_ x")]
    [InlineData("*", "*")]
    [InlineData("**", "**")]
    [InlineData("****", "****")]
    [InlineData("*****x*****", "*****x*****")]
    [InlineData("*open only", "*open only")]
    [InlineData("close only*", "close only*")]
    [InlineData("**x*", "**x*")]
    [InlineData("* spaced *", "* spaced *")]
    [InlineData("snake_case_name", "snake_case_name")]
    [InlineData("~single~", "~single~")]
    [InlineData("___three___", "___three___")]
    [InlineData("\"unclosed quote", "\"unclosed quote")]
    [InlineData("it's 5\" tall", "it's 5\" tall")]
    [InlineData("`unclosed code", "`unclosed code")]
    [InlineData("\\*escaped\\*", "*escaped*")]
    [InlineData("a\\b", "a\\b")]
    [InlineData("**a** and **b**", "<B>a</B> and <B>b</B>")]
    [InlineData(":) :* <3", ":) :* <3")]
    [InlineData("x*y*z", "x<B>y</B>z")]
    [InlineData("", "")]
    public void ParserTable(string input, string expected) => Assert.Equal(expected, Show(input));

    [Fact]
    public void LinksAreNeverStyledNorPaired()
    {
        var item = LinkInfo.ForItem(4, false);
        var segs = new[]
        {
            Segment.Plain("look *at "),
            new Segment { Text = "*Star_Shard*", Link = item },
            Segment.Plain(" this* now"),
        };
        var pieces = TextMarks.Apply(segs);
        // the link is one unstyled piece with every star of its name
        var link = Assert.Single(pieces, p => p.Seg.Link != null);
        Assert.Equal("*Star_Shard*", link.Text);
        Assert.Equal(MarkStyle.None, link.Style);
        // the stars on both sides of the link do not pair across it: all printed as typed
        Assert.Equal("look *at *Star_Shard* this* now", string.Concat(pieces.Select(p => p.Text)));
        Assert.All(pieces, p => Assert.Equal(MarkStyle.None, p.Style));
    }

    [Fact]
    public void ColourChangesInsideAStretchDoNotStopAMark()
    {
        var segs = new[] { Segment.Plain("*red "), new Segment { Text = "blue*", Color = 0x3366FFFF } };
        var pieces = TextMarks.Apply(segs);
        Assert.Equal(new[] { "red ", "blue" }, pieces.Select(p => p.Text));
        Assert.All(pieces, p => Assert.Equal(MarkStyle.Bold, p.Style));
        Assert.Equal(0x3366FFFFu, pieces[1].Seg.Color);
    }

    [Fact]
    public void PiecesPointAtTheirRawOffsets()
    {
        var m = TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "**hi** you");
        var pieces = TextMarks.Apply(m.Segments);
        foreach (var p in pieces) Assert.Equal(p.Text, m.PlainText.Substring(p.RawStart, p.Text.Length));
        Assert.Equal("**hi** you", m.PlainText); // the message keeps the marks: search, copy and history see what was typed
    }

    [Theory]
    [InlineData("*She would walk away*")]
    [InlineData("**loud** _soft_ __under__ ~~gone~~ `code` \"speech\" \\*esc\\*")]
    [InlineData("2 * 3")]
    public void SentTextIsByteIdenticalToWhatWasTyped(string typed)
    {
        foreach (var ch in new[] { SendChannel.Say, SendChannel.Party, SendChannel.FreeCompany })
        {
            var line = OutgoingBuilder.Prepare(typed, ch, null, null, null, null);
            Assert.Equal(SendRejectReason.None, line.Reject);
            var sent = string.Concat(line.Parts.Select(p => p.Text));
            Assert.Equal(System.Text.Encoding.UTF8.GetBytes(SendChannels.Prefix(ch) + " " + typed), System.Text.Encoding.UTF8.GetBytes(sent));
        }
        var tell = OutgoingBuilder.Prepare(typed, SendChannel.Tell, "Ann Fenwick@Brightmoor", null, null, null);
        Assert.EndsWith(" " + typed, string.Concat(tell.Parts.Select(p => p.Text)));
    }

    [Fact]
    public void DesktopFeedShowsMarksAsRtfStylingAndCanBeSwitchedOff()
    {
        var m = TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "*waves* and ~~leaves~~");
        m.Id = 1;
        var msgs = new List<ChatMessage> { m };
        var rows = new List<DisplayRow>();
        RowBuilder.Build(msgs, new DisplayOptions(), 0, new HashSet<long>(), rows);
        var on = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle());
        Assert.Contains(@"\b waves", on);
        Assert.Contains(@"\strike leaves", on);
        Assert.DoesNotContain("*waves*", on);
        var off = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { TextMarks = false });
        Assert.Contains("*waves* and ~~leaves~~", off);
    }

    [Fact]
    public void LongHostileInputStaysFast()
    {
        var s = string.Concat(Enumerable.Repeat("*_~`\"", 4000));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        TextMarks.Parse(s);
        Assert.True(sw.ElapsedMilliseconds < 2000);
    }
}
