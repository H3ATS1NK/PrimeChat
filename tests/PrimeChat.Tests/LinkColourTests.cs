// Text after a link keeps its line's colour. The byte shapes below are the game's own: the item link a player sends,
// as the game's saved chat log holds it (macro bytes copied, the words invented), the map and status link shapes from
// the same log, and the Party Finder and quest links as Dalamud's SeStringEvaluator expands them (Addon 371 inside the
// link, then the link's end). Replay() feeds them to SegmentBuilder the way Game/ChatCapture.Walk does.
using System.Text;
using PrimeChat.Core;
using Xunit;

public class LinkColourTests
{
    private const string Arrow = "";

    // UIColor "Dark" values the replay uses for <colortype(n)> (the real ones come from the sheet in game)
    private static readonly Dictionary<uint, uint> UiColor = new()
    {
        [500] = 0xEEE1C5FF, // link arrow
        [517] = 0xFFC0C0FF,
        [549] = 0xFFFFFFFF, // rarity 1: white
        [555] = 0xB38CFFFF, // rarity 4
    };

    // ---- the game's chunk encoding (Lumina) ----

    private static byte[] Int(uint v)
    {
        if (v < 0xCF) return new[] { (byte)(v + 1) };
        var bytes = new List<byte>();
        var mask = 0;
        for (var shift = 24; shift >= 0; shift -= 8)
        {
            var b = (byte)(v >> shift);
            if (b == 0) continue;
            mask |= 1 << (shift / 8);
            bytes.Add(b);
        }
        bytes.Insert(0, (byte)(0xF0 + mask - 1));
        return bytes.ToArray();
    }

    private static byte[] Chunk(byte type, params byte[][] body)
    {
        var all = body.SelectMany(x => x).ToArray();
        return new byte[] { 0x02, type }.Concat(Int((uint)all.Length)).Concat(all).Append((byte)0x03).ToArray();
    }

    private static byte[] T(string s) => Encoding.UTF8.GetBytes(s);
    private static byte[] Fg(uint key) => Chunk(0x48, Int(key));          // <colortype(key)>, 0 pops
    private static byte[] Edge(uint key) => Chunk(0x49, Int(key));        // <edgecolortype(key)>
    private static byte[] ColorPop() => Chunk(0x13, new byte[] { 0xEC }); // <color(stackcolor)>
    private static byte[] Color(uint argb) => Chunk(0x13, Int(argb));     // <color(0xAARRGGBB)>
    private static byte[] Link(byte kind, params uint[] args) => Chunk(0x27, new[] { Int(kind) }.Concat(args.Select(Int)).ToArray());
    private static readonly byte[] LinkEnd = { 0x02, 0x27, 0x07, 0xCF, 0x01, 0x01, 0x01, 0xFF, 0x01, 0x03 }; // Dalamud's LinkTerminator
    private static byte[] AutoTranslate(uint group, uint key) => Chunk(0x2E, Int(group), Int(key));

    private static byte[] Line(params byte[][] parts) => parts.SelectMany(x => x).ToArray();

    /// <summary>
    /// What Game/ChatCapture.Walk does with Dalamud's payloads: text, UIForeground push/pop, UIGlow ignored, a link
    /// begins, the terminator ends it, auto-translate is text, and every other chunk (Dalamud's RawPayload) goes to
    /// SegmentBuilder.Chunk. skipRaw replays the old walk, which dropped those raw chunks.
    /// </summary>
    private static IReadOnlyList<Segment> Replay(byte[] b, bool skipRaw = false)
    {
        var sb = new SegmentBuilder();
        var i = 0;
        while (i < b.Length)
        {
            if (b[i] != 0x02)
            {
                var j = i;
                while (j < b.Length && b[j] != 0x02) j++;
                sb.Text(Encoding.UTF8.GetString(b, i, j - i));
                i = j;
                continue;
            }
            var type = b[i + 1];
            Assert.True(SeColors.TryReadInt(b.AsSpan(i + 2), out var len, out var n));
            var bodyAt = i + 2 + n;
            var chunk = b.AsSpan(i, bodyAt + (int)len + 1 - i);
            Assert.Equal((byte)0x03, chunk[^1]);
            var body = b.AsSpan(bodyAt, (int)len);
            switch (type)
            {
                case 0x48:
                    SeColors.TryReadInt(body, out var key, out _);
                    if (key == 0) sb.PopColor();
                    else if (UiColor.TryGetValue(key, out var rgba)) sb.PushColor(rgba);
                    else sb.PushChannelColor();
                    break;
                case 0x49:
                    break;
                case 0x2E:
                    sb.Text("[auto]");
                    break;
                case 0x27 when body[0] == 0xCF:
                    sb.EndLink();
                    break;
                case 0x27:
                {
                    SeColors.TryReadInt(body, out var kind, out var k);
                    SeColors.TryReadInt(body[k..], out var id, out _);
                    sb.BeginLink(kind switch
                    {
                        0 => LinkInfo.ForPlayer("Alice Doe", 0, ""),
                        2 => LinkInfo.ForItem(id, false),
                        3 => LinkInfo.ForMap(id, 1, 0, 0, 10.2f, 11.5f, "Somewhere"),
                        4 => LinkInfo.ForRow(LinkKind.Quest, id),
                        8 => LinkInfo.ForRow(LinkKind.Status, id),
                        9 => PartyFinderLinks.ForListing(id),
                        _ => new LinkInfo(),
                    });
                    break;
                }
                default:
                    if (!skipRaw) sb.Chunk(chunk);
                    break;
            }
            i = bodyAt + (int)len + 1;
        }
        return sb.Build();
    }

    private static Segment After(IReadOnlyList<Segment> s, string text) => s.Single(x => x.Text.EndsWith(text, StringComparison.Ordinal));

    // ---- the colour chunk ----

    [Fact]
    public void ColourChunk_StackColorPops()
    {
        Assert.Equal(ColorChange.Pop, SeColors.Read(new byte[] { 0x02, 0x13, 0x02, 0xEC, 0x03 }, out _));
    }

    [Fact]
    public void ColourChunk_LiteralIsArgbMadeRgbaOpaque()
    {
        // <color(0xFFFF7B1A)> as the saved log holds it: 02 13 06 FE FF FF 7B 1A 03
        Assert.Equal(ColorChange.Push, SeColors.Read(new byte[] { 0x02, 0x13, 0x06, 0xFE, 0xFF, 0xFF, 0x7B, 0x1A, 0x03 }, out var rgba));
        Assert.Equal(0xFF7B1AFFu, rgba);
        // no alpha byte (packed 0x00FF7B1A): still opaque
        Assert.Equal(ColorChange.Push, SeColors.Read(Color(0x00FF7B1A), out rgba));
        Assert.Equal(0xFF7B1AFFu, rgba);
    }

    [Fact]
    public void ColourChunk_ParameterColourPushesTheChannelColour()
    {
        // <color(gnum99)>, the game's own name colour: 02 13 03 E9 64 03
        Assert.Equal(ColorChange.PushChannel, SeColors.Read(new byte[] { 0x02, 0x13, 0x03, 0xE9, 0x64, 0x03 }, out _));
    }

    [Fact]
    public void ColourChunk_ZeroRepeatsTheColourOnTop()
    {
        Assert.Equal(ColorChange.PushSame, SeColors.Read(Color(0), out _));
        var b = new SegmentBuilder();
        b.PushColor(0x112233FF);
        b.Chunk(Color(0));
        b.Text("x");
        b.Chunk(ColorPop());
        b.Text("y");
        b.PopColor();
        b.Text("z");
        Assert.Equal(new uint?[] { 0x112233FF, null }, b.Build().Select(x => x.Color));
    }

    [Fact]
    public void ColourChunk_OtherChunksAndBrokenOnesAreNotColours()
    {
        Assert.Equal(ColorChange.None, SeColors.Read(new byte[] { 0x02, 0x14, 0x02, 0xEC, 0x03 }, out _)); // edge colour
        Assert.Equal(ColorChange.None, SeColors.Read(LinkEnd, out _));
        Assert.Equal(ColorChange.None, SeColors.Read(new byte[] { 0x02, 0x13, 0x06, 0xFE, 0xFF }, out _)); // cut short
        Assert.Equal(ColorChange.None, SeColors.Read(new byte[] { 0x02, 0x13, 0x01, 0x03 }, out _));       // empty
        Assert.Equal(ColorChange.None, SeColors.Read(ReadOnlySpan<byte>.Empty, out _));
        Assert.False(new SegmentBuilder().Chunk(LinkEnd));
    }

    [Fact]
    public void IntegerEncoding_MatchesTheGame()
    {
        Assert.True(SeColors.TryReadInt(new byte[] { 0x01 }, out var v, out var n));
        Assert.Equal((0u, 1), (v, n));
        Assert.True(SeColors.TryReadInt(new byte[] { 0xF2, 0x02, 0x2B }, out v, out n));
        Assert.Equal((555u, 3), (v, n));
        Assert.True(SeColors.TryReadInt(new byte[] { 0xF2, 0x01, 0xF4 }, out v, out n));
        Assert.Equal((500u, 3), (v, n));
        Assert.False(SeColors.TryReadInt(new byte[] { 0xE9, 0x64 }, out _, out _));
        Assert.False(SeColors.TryReadInt(new byte[] { 0xF2, 0x01 }, out _, out _));
        foreach (var x in new uint[] { 0, 5, 206, 207, 500, 0x10000, 0xFF7B1A, 0xFFFF7B1A })
        {
            Assert.True(SeColors.TryReadInt(Int(x), out v, out _));
            Assert.Equal(x, v);
        }
    }

    // ---- real lines ----

    [Fact]
    public void PlayerItemLink_TextAfterKeepsTheChannelColour()
    {
        // a Free Company line from the saved log, words invented: the rarity colour opens with <colortype(555)> and
        // closes with <color(stackcolor)> after the link's end
        var line = Line(
            T("WTS "),
            new byte[] { 0x02, 0x48, 0x04, 0xF2, 0x02, 0x2B, 0x03 },
            new byte[] { 0x02, 0x49, 0x04, 0xF2, 0x02, 0x2C, 0x03 },
            Link(2, 51016, 5, 0, 0),
            new byte[] { 0x02, 0x48, 0x04, 0xF2, 0x01, 0xF4, 0x03 },
            new byte[] { 0x02, 0x49, 0x04, 0xF2, 0x01, 0xF5, 0x03 },
            T(Arrow),
            new byte[] { 0x02, 0x49, 0x02, 0x01, 0x03 },
            new byte[] { 0x02, 0x48, 0x02, 0x01, 0x03 },
            T("Some Fans"),
            LinkEnd,
            new byte[] { 0x02, 0x13, 0x02, 0xEC, 0x03 },
            T(" cheap, whisper me"));
        var s = Replay(line);
        Assert.Null(s[0].Color);
        Assert.Equal(UiColor[500], s[1].Color);
        Assert.Equal(LinkKind.Item, s[1].Link?.Kind);
        Assert.Equal(51016u, s[1].Link?.ItemId);
        Assert.Equal(UiColor[555], After(s, "Some Fans").Color);
        Assert.Null(After(s, " cheap, whisper me").Color);
        Assert.Null(After(s, " cheap, whisper me").Link);

        // the cause: the old walk dropped the <color(stackcolor)>, so the rarity colour stayed on
        Assert.Equal(UiColor[555], After(Replay(line, skipRaw: true), " cheap, whisper me").Color);
    }

    [Fact]
    public void WhiteItemLink_TextAfterIsNotWhite()
    {
        // rarity 1 pushes UIColor 549, white: the reported "white after a link"
        var s = Replay(Line(
            T("look "), Fg(549), Edge(550), Link(2, 5057, 1, 0, 0), Fg(500), Edge(501), T(Arrow), Edge(0), Fg(0),
            T("Iron Ingot"), LinkEnd, ColorPop(), T(" here")));
        Assert.Equal(UiColor[549], After(s, "Iron Ingot").Color);
        Assert.Null(After(s, " here").Color);
    }

    [Fact]
    public void SystemItemLink_ClosedWithColourTypeZero_StaysRight()
    {
        // loot notices close the rarity colour with <edgecolortype(0)><colortype(0)> after the link's end
        var s = Replay(Line(
            T("You obtain "), Fg(549), Edge(550), Link(2, 5057, 1, 0, 0), Fg(500), Edge(501), T(Arrow), Edge(0), Fg(0),
            T("Iron Ingot"), LinkEnd, Edge(0), Fg(0), T(".")));
        Assert.Equal(UiColor[549], After(s, "Iron Ingot").Color);
        Assert.Null(After(s, ".").Color);
    }

    [Fact]
    public void MapLink_TextAfterKeepsTheChannelColour()
    {
        var s = Replay(Line(
            T("meet at "), Link(3, 132, 2, 1000, 2000), Fg(500), Edge(501), T(Arrow), Edge(0), Fg(0),
            T("Somewhere ( 10.2  , 11.5 )"), LinkEnd, T(" now")));
        Assert.Equal(LinkKind.Map, After(s, "11.5 )").Link?.Kind);
        Assert.Null(After(s, "11.5 )").Color);
        Assert.Null(After(s, " now").Color);
        Assert.Null(After(s, " now").Link);
    }

    [Fact]
    public void PartyFinderLink_TextAfterKeepsTheChannelColour()
    {
        var s = Replay(Line(
            T("join "), Link(9, 4242, 0, 73), Fg(500), Edge(501), T(Arrow), Edge(0), Fg(0),
            T("Looking for Party (Alice Doe)"), LinkEnd, T(" please")));
        Assert.Equal(LinkKind.PartyFinder, After(s, "(Alice Doe)").Link?.Kind);
        Assert.Null(After(s, " please").Color);
    }

    [Fact]
    public void QuestAndStatusLinks_TextAfterKeepsTheChannelColour()
    {
        var s = Replay(Line(
            Link(4, 65564, 0, 0), Fg(500), Edge(501), T(Arrow), Edge(0), Fg(0), T("A Quest"), LinkEnd, T(" and "),
            // the status shape from the saved log: the buff mark in its own colour inside the link
            Link(8, 48, 0, 0), Fg(500), Edge(501), T(Arrow), Edge(0), Fg(0), Fg(517), T("+"), Fg(0), T("Well Fed"), LinkEnd,
            T(" done")));
        Assert.Equal(UiColor[517], After(s, "+").Color);
        Assert.Null(After(s, " and ").Color);
        Assert.Null(After(s, "Well Fed").Color);
        Assert.Null(After(s, " done").Color);
    }

    [Fact]
    public void AutoTranslate_AfterALink_KeepsTheChannelColour()
    {
        var s = Replay(Line(
            Fg(555), Edge(556), Link(2, 51016, 5, 0, 0), Fg(500), Edge(501), T(Arrow), Edge(0), Fg(0), T("Some Fans"),
            LinkEnd, ColorPop(), T(" "), AutoTranslate(1, 101), T(" ok")));
        Assert.Null(After(s, "[auto] ok").Color);
    }

    [Fact]
    public void LinkThenColouredText_EachKeepsItsOwnColour()
    {
        var s = Replay(Line(
            Fg(549), Edge(550), Link(2, 5057, 1, 0, 0), Fg(500), Edge(501), T(Arrow), Edge(0), Fg(0), T("Iron Ingot"),
            LinkEnd, ColorPop(), T(" for "), Color(0xFFFF7B1A), T("orange"), ColorPop(), T(" and "), Fg(517), T("pink"),
            Fg(0), T(" end")));
        Assert.Null(After(s, " for ").Color);
        Assert.Equal(0xFF7B1AFFu, After(s, "orange").Color);
        Assert.Null(After(s, " and ").Color);
        Assert.Equal(UiColor[517], After(s, "pink").Color);
        Assert.Null(After(s, " end").Color);
    }

    [Fact]
    public void ParameterColouredName_StaysBalanced()
    {
        // the saved log's player-name shape: <color(gnum99)> link <color(gnum100)> name <color(stackcolor)> ... end
        // <color(stackcolor)>; the game's own name colours are not read, so the name keeps the channel colour
        var gnum99 = new byte[] { 0x02, 0x13, 0x03, 0xE9, 0x64, 0x03 };
        var gnum100 = new byte[] { 0x02, 0x13, 0x03, 0xE9, 0x65, 0x03 };
        var s = Replay(Line(
            T("ask "), Fg(517), T("["), gnum99, Link(0), T("Alice"), gnum100, ColorPop(), T(" Doe"), LinkEnd, ColorPop(),
            T("]"), Fg(0), T(" later")));
        Assert.Null(After(s, " Doe").Color);
        Assert.Equal(UiColor[517], After(s, "]").Color);
        Assert.Null(After(s, " later").Color);
    }

    [Fact]
    public void UnreadableColourType_KeepsThePopBalanced()
    {
        var s = Replay(Line(T("a "), Fg(549), T("b "), Fg(9999), T("c "), Fg(0), T("d "), Fg(0), T("e")));
        Assert.Equal(new uint?[] { null, UiColor[549], null, UiColor[549], null }, s.Select(x => x.Color));
    }
}
