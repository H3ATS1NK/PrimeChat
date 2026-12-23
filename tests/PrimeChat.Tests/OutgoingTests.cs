// docs/dev/DESIGN.md §4.4 / §4.11 OutgoingTests + InputHistoryTests.
using System.Text;
using PrimeChat.Core;
using Xunit;

public class OutgoingTests
{
    private static string Text(OutgoingLine l) => string.Concat(l.Parts.Select(p => p.Text));

    [Fact]
    public void PrefixForEverySendChannel()
    {
        var expected = new Dictionary<SendChannel, string>
        {
            [SendChannel.Say] = "/s", [SendChannel.Yell] = "/y", [SendChannel.Shout] = "/sh", [SendChannel.Party] = "/p",
            [SendChannel.Alliance] = "/a", [SendChannel.FreeCompany] = "/fc", [SendChannel.NoviceNetwork] = "/n",
            [SendChannel.PvPTeam] = "/pvpteam",
            [SendChannel.Ls1] = "/l1", [SendChannel.Ls2] = "/l2", [SendChannel.Ls3] = "/l3", [SendChannel.Ls4] = "/l4",
            [SendChannel.Ls5] = "/l5", [SendChannel.Ls6] = "/l6", [SendChannel.Ls7] = "/l7", [SendChannel.Ls8] = "/l8",
            [SendChannel.Cwls1] = "/cwl1", [SendChannel.Cwls2] = "/cwl2", [SendChannel.Cwls3] = "/cwl3", [SendChannel.Cwls4] = "/cwl4",
            [SendChannel.Cwls5] = "/cwl5", [SendChannel.Cwls6] = "/cwl6", [SendChannel.Cwls7] = "/cwl7", [SendChannel.Cwls8] = "/cwl8",
            [SendChannel.Tell] = "/t", [SendChannel.Emote] = "/em", [SendChannel.Echo] = "/e",
        };
        Assert.Equal(Enum.GetValues<SendChannel>().Length, expected.Count);
        foreach (var (ch, prefix) in expected)
        {
            Assert.Equal(prefix, SendChannels.Prefix(ch));
            if (ch == SendChannel.Tell) continue;
            var line = OutgoingBuilder.Build("hello", ch, null, null);
            Assert.True(line.Ok);
            Assert.Equal(prefix + " hello", Text(line));
            Assert.Equal(prefix + " hello", line.PreviewText);
            Assert.Single(line.Parts);
        }
    }

    [Fact]
    public void ChannelMappingsRoundTrip()
    {
        foreach (var ch in SendChannels.All)
        {
            var incoming = SendChannels.ToChatChannel(ch);
            if (ch == SendChannel.Echo) { Assert.Equal(ChatChannel.Echo, incoming); Assert.Null(SendChannels.FromIncoming(incoming)); continue; }
            Assert.Equal(ch, SendChannels.FromIncoming(incoming));
            Assert.False(string.IsNullOrEmpty(SendChannels.Label(ch)));
        }
        Assert.Equal(ChatChannel.CrossLinkShell1, SendChannels.ToChatChannel(SendChannel.Cwls1));
        Assert.Equal(ChatChannel.CrossLinkShell8, SendChannels.ToChatChannel(SendChannel.Cwls8));
        Assert.Equal(ChatChannel.Ls8, SendChannels.ToChatChannel(SendChannel.Ls8));
        Assert.Equal(SendChannel.Tell, SendChannels.FromIncoming(ChatChannel.TellIncoming));
        Assert.Equal(SendChannel.Party, SendChannels.FromIncoming(ChatChannel.CrossParty));
        Assert.Null(SendChannels.FromIncoming(ChatChannel.SystemMessage));
        Assert.Null(SendChannels.FromIncoming(ChatChannel.Damage));
        Assert.Null(SendChannels.FromIncoming(ChatChannel.LootNotice));
        Assert.Equal("LS3", SendChannels.Label(SendChannel.Ls3));
        Assert.Equal("CWLS2", SendChannels.Label(SendChannel.Cwls2));
    }

    [Fact]
    public void DiceUsesTheSelectedGroupIncludingEveryLinkshellSlot()
    {
        var modes = new Dictionary<SendChannel, string>
        {
            [SendChannel.Party] = "p", [SendChannel.Alliance] = "al",
            [SendChannel.FreeCompany] = "fc", [SendChannel.PvPTeam] = "pvpteam",
        };
        for (byte i = 0; i < 8; i++)
        {
            modes[SendChannel.Ls1 + i] = $"l{i + 1}";
            modes[SendChannel.Cwls1 + i] = $"cwl{i + 1}";
        }
        foreach (var (channel, mode) in modes)
        {
            foreach (var suffix in new[] { "", " 2", " 20", " 999" })
            {
                var typed = "/dice" + suffix;
                var expected = $"/dice {mode}{suffix}";
                var line = OutgoingBuilder.Prepare(typed, channel, null, null, null, null);
                Assert.True(line.Ok);
                Assert.Equal(expected, Text(line));
                Assert.Equal(expected, line.PreviewText);
                Assert.Equal(Encoding.UTF8.GetByteCount(expected),
                    OutgoingBuilder.PreparedBytes(typed, channel, null, null, null, null));
            }
        }
    }

    [Theory]
    [InlineData("/dice l1 20", "/dice l1 20")]
    [InlineData("/dice party", "/dice party")]
    [InlineData("/dice cwl8 99", "/dice cwl8 99")]
    [InlineData("/dice  16  ", "/dice fc 16")]
    [InlineData("/DICE 20", "/dice fc 20")]
    [InlineData("/random 20", "/random 20")]
    [InlineData("/dicebag 20", "/dicebag 20")]
    [InlineData("/p /dice 20", "/p /dice 20")]
    [InlineData(" /dice", "/fc /dice")]
    [InlineData("hello", "/fc hello")]
    public void DiceDoesNotOverrideExplicitTargetsOrOtherCommands(string typed, string expected)
    {
        var line = OutgoingBuilder.Build(typed, SendChannel.FreeCompany, null, null);
        Assert.True(line.Ok);
        Assert.Equal(expected, Text(line));
    }

    [Fact]
    public void UnsupportedDiceChannelsNeverFallBackToVanillaChat()
    {
        foreach (var channel in new[] { SendChannel.Say, SendChannel.Yell, SendChannel.Shout,
                     SendChannel.Tell, SendChannel.NoviceNetwork, SendChannel.Emote, SendChannel.Echo })
        {
            var line = OutgoingBuilder.Build("/dice 20", channel, "First Last@World", null);
            Assert.False(line.Ok);
            Assert.Empty(line.Parts);
            Assert.Contains("/dice", line.RejectMessage);
            Assert.Equal("/dice fc 20", Text(OutgoingBuilder.Build("/dice fc 20", channel, null, null)));
        }
        Assert.Equal(SendRejectReason.InvalidCharacters,
            OutgoingBuilder.Build("/dice\n20", SendChannel.FreeCompany, null, null).Reject);
    }

    [Fact]
    public void SlashCommandsVerbatim()
    {
        foreach (var cmd in new[] { "/tell Alice Doe@Phoenix hi", "/p pull in 5", "/l1 hey", "/cwl2 yo", "/li", "/pchat settings", "/random" })
        {
            var l = OutgoingBuilder.Build(cmd + "  ", SendChannel.Party, "Ignored Target@World", null);
            Assert.True(l.Ok);
            Assert.Equal(cmd, Text(l));
            Assert.Equal(cmd, l.PreviewText);
        }
    }

    [Fact]
    public void LeadingSpaceBeforeSlashSendsAsPlainText()
    {
        var say = OutgoingBuilder.Build(" /dance", SendChannel.Say, null, null);
        Assert.True(say.Ok);
        Assert.Equal("/s /dance", Text(say));

        var party = OutgoingBuilder.Build("  /p pull in 5  ", SendChannel.Party, null, null);
        Assert.True(party.Ok);
        Assert.Equal("/p /p pull in 5", Text(party));

        var fc = OutgoingBuilder.Prepare(" /t Alice Doe hi", SendChannel.FreeCompany, null, null, null, "Phoenix");
        Assert.True(fc.Ok);
        Assert.Equal("/fc /t Alice Doe hi", Text(fc));

        var tell = OutgoingBuilder.Prepare(" /dance", SendChannel.Tell, "Alice Doe@Phoenix", null, null, "Phoenix");
        Assert.True(tell.Ok);
        Assert.Equal("/t Alice Doe@Phoenix /dance", Text(tell));

        var clearlog = OutgoingBuilder.Build(" /clearlog", SendChannel.Say, null, null);
        Assert.True(clearlog.Ok);
        Assert.Equal("/s /clearlog", Text(clearlog));

        Assert.Equal(" /t Remy Quill hi", TellTarget.CompleteCommand(" /t Remy Quill hi", n => n == "Remy Quill" ? "Ragnarok" : null, "Lich"));
    }

    [Fact]
    public void TellWithAndWithoutTarget()
    {
        var ok = OutgoingBuilder.Build("hi there", SendChannel.Tell, " Alice Doe@Phoenix ", null);
        Assert.True(ok.Ok);
        Assert.Equal("/t Alice Doe@Phoenix hi there", Text(ok));

        var none = OutgoingBuilder.Build("hi there", SendChannel.Tell, "  ", null);
        Assert.Equal(SendRejectReason.NoTellTarget, none.Reject);
        Assert.Empty(none.Parts);
        Assert.Equal(SendRejectReason.NoTellTarget, OutgoingBuilder.Build("hi", SendChannel.Tell, null, null).Reject);
        // a slash command does not need a target
        Assert.True(OutgoingBuilder.Build("/r hi", SendChannel.Tell, null, null).Ok);
    }

    [Fact]
    public void EmptyAndControlCharsRefused()
    {
        Assert.Equal(SendRejectReason.Empty, OutgoingBuilder.Build("   ", SendChannel.Say, null, null).Reject);
        Assert.Equal(SendRejectReason.Empty, OutgoingBuilder.Build(null!, SendChannel.Say, null, null).Reject);
        foreach (var bad in new[] { "a\nb", "a\rb", "a\tb", "a" + (char)0x7F, "a" + (char)0x1B + "[0m", "a" + (char)0x2028 + "b", "x" + (char)0x85, "a" + (char)0xD800 + "b", "trailing\n" })
        {
            var l = OutgoingBuilder.Build(bad, SendChannel.Say, null, null);
            Assert.Equal(SendRejectReason.InvalidCharacters, l.Reject);
            Assert.Empty(l.Parts);
            Assert.False(l.Ok);
        }
        Assert.Equal(SendRejectReason.InvalidCharacters, OutgoingBuilder.Build("hi", SendChannel.Tell, "Alice\tDoe", null).Reject);
        // valid surrogate pairs and accents are fine
        Assert.True(OutgoingBuilder.Build("Grüße 😀 ça", SendChannel.Say, null, null).Ok);
    }

    [Fact]
    public void ByteLimit_MultibyteAndItemCost()
    {
        // "/s " = 3 bytes; 497 ASCII -> exactly 500
        Assert.True(OutgoingBuilder.Build(new string('a', 497), SendChannel.Say, null, null).Ok);
        Assert.Equal(SendRejectReason.TooLong, OutgoingBuilder.Build(new string('a', 498), SendChannel.Say, null, null).Reject);
        // 'é' is 2 bytes: 248 * 2 + 3 = 499 ok, 249 * 2 + 3 = 501 too long
        Assert.True(OutgoingBuilder.Build(new string('é', 248), SendChannel.Say, null, null).Ok);
        Assert.Equal(SendRejectReason.TooLong, OutgoingBuilder.Build(new string('é', 249), SendChannel.Say, null, null).Reject);
        // an item link costs ItemLinkByteCost regardless of its token length
        var link = new PendingItemLink("[X]", 1, false, "X");
        var filler = new string('a', 500 - 3 - OutgoingBuilder.ItemLinkByteCost - 1); // "/s " + filler + " " + link
        var ok = OutgoingBuilder.Build(filler + " [X]", SendChannel.Say, null, new[] { link });
        Assert.True(ok.Ok);
        Assert.Equal(500, OutgoingBuilder.ByteCount(ok));
        Assert.Equal(SendRejectReason.TooLong, OutgoingBuilder.Build(filler + "a [X]", SendChannel.Say, null, new[] { link }).Reject);
        // refused, never truncated: PreviewText keeps everything
        var tooLong = OutgoingBuilder.Build(new string('b', 600), SendChannel.Say, null, null);
        Assert.Equal(603, tooLong.PreviewText.Length);
        Assert.Equal(500, Encoding.UTF8.GetByteCount("/s " + new string('a', 497)));
    }

    [Fact]
    public void ByteLimit_Japanese_CountsTheWholeLineInBytes()
    {
        // U+3042 is 3 bytes in UTF-8: the limit is the game's 500 bytes of "/fc " + text, not a number of letters
        var prefix = Encoding.UTF8.GetByteCount(SendChannels.Prefix(SendChannel.FreeCompany) + " ");
        var fits = (OutgoingBuilder.MaxBytes - prefix) / 3;
        var ok = OutgoingBuilder.Prepare(new string('あ', fits), SendChannel.FreeCompany, null, null, null, "Lamia");
        Assert.True(ok.Ok);
        Assert.Equal(prefix + fits * 3, OutgoingBuilder.ByteCount(ok));
        Assert.Equal(SendRejectReason.TooLong,
            OutgoingBuilder.Prepare(new string('あ', fits + 1), SendChannel.FreeCompany, null, null, null, "Lamia").Reject);
    }

    [Fact]
    public void PreparedBytes_MatchesWhatIsSent_AndKeepsCountingPastTheLimit()
    {
        // the live counter and the send agree, for plain text, accents, a tell (with its added @World) and item links
        var link = new PendingItemLink("[X]", 1, false, "X");
        var cases = new (string Typed, SendChannel Ch, string? Target, PendingItemLink[]? Links)[]
        {
            ("hello", SendChannel.Say, null, null),
            ("Grüße ça", SendChannel.Party, null, null),
            (new string('あ', 100), SendChannel.FreeCompany, null, null),
            ("hi there", SendChannel.Tell, "Ann Lee", null),
            ("buy [X] please", SendChannel.Say, null, new[] { link }),
        };
        foreach (var c in cases)
        {
            var line = OutgoingBuilder.Prepare(c.Typed, c.Ch, c.Target, c.Links, null, "Lamia");
            Assert.True(line.Ok, c.Typed);
            Assert.Equal(OutgoingBuilder.ByteCount(line), OutgoingBuilder.PreparedBytes(c.Typed, c.Ch, c.Target, c.Links, null, "Lamia"));
        }
        Assert.Equal(Encoding.UTF8.GetByteCount("/t Ann Lee@Lamia hi there"),
            OutgoingBuilder.PreparedBytes("hi there", SendChannel.Tell, "Ann Lee", null, null, "Lamia"));
        // over the limit: still counted (the counter shows how far over), but the send refuses it
        Assert.Equal(3 + 600, OutgoingBuilder.PreparedBytes(new string('b', 600), SendChannel.Say, null, null, null, "Lamia"));
        Assert.Equal(0, OutgoingBuilder.PreparedBytes("   ", SendChannel.Say, null, null, null, "Lamia"));
        Assert.Equal(0, OutgoingBuilder.PreparedBytes(null!, SendChannel.Say, null, null, null, null));
    }

    [Fact]
    public void ItemTokens_FirstOccurrenceConverted()
    {
        var ingot = new PendingItemLink("[Iron Ingot]", 5057, false, "Iron Ingot");
        var l = OutgoingBuilder.Build("WTS [Iron Ingot] and [Iron Ingot] [Potion]", SendChannel.Party, null, new[] { ingot });
        Assert.True(l.Ok);
        Assert.True(l.HasItemLinks);
        Assert.Equal(3, l.Parts.Count);
        Assert.Equal(new OutgoingPart("/p WTS ", null), l.Parts[0]);
        Assert.Equal("[Iron Ingot]", l.Parts[1].Text);
        Assert.Same(ingot, l.Parts[1].Item);
        Assert.Equal(" and [Iron Ingot] [Potion]", l.Parts[2].Text); // later occurrence + unknown token stay text
        Assert.Null(l.Parts[2].Item);
        Assert.Equal("/p WTS [Iron Ingot] and [Iron Ingot] [Potion]", l.PreviewText);
    }

    [Fact]
    public void ItemTokens_TwoLinksSameToken_TwoOccurrences_AndOrder()
    {
        var a = new PendingItemLink("[Potion]", 1, false, "Potion");
        var b = new PendingItemLink("[Potion]", 1, true, "Potion");
        var c = new PendingItemLink("[Ether]", 2, false, "Ether");
        var l = OutgoingBuilder.Build("[Ether] [Potion] [Potion]", SendChannel.Say, null, new[] { a, b, c });
        Assert.Equal(new[] { "/s ", "[Ether]", " ", "[Potion]", " ", "[Potion]" }, l.Parts.Select(p => p.Text));
        Assert.Same(c, l.Parts[1].Item);
        Assert.Same(a, l.Parts[3].Item);
        Assert.Same(b, l.Parts[5].Item);
    }

    [Fact]
    public void ItemTokens_NoPendingLink_StayText_AndSlashCommandsStillConvert()
    {
        var l = OutgoingBuilder.Build("[Iron Ingot]", SendChannel.Say, null, Array.Empty<PendingItemLink>());
        Assert.False(l.HasItemLinks);
        Assert.Equal("/s [Iron Ingot]", Text(l));

        var link = new PendingItemLink("[Iron Ingot]", 5057, false, "Iron Ingot");
        var cmd = OutgoingBuilder.Build("/fc look [Iron Ingot]", SendChannel.Say, null, new[] { link });
        Assert.True(cmd.HasItemLinks);
        Assert.Equal("/fc look ", cmd.Parts[0].Text);
        // a token in the tell target is never converted
        var tell = OutgoingBuilder.Build("hi", SendChannel.Tell, "Iron Ingot", new[] { new PendingItemLink("Iron", 1, false, "Iron") });
        Assert.False(tell.HasItemLinks);
    }

    [Fact]
    public void TellTargetParseAndFormat()
    {
        Assert.Equal("Alice Doe@Phoenix", TellTarget.Format("Alice Doe", "Phoenix"));
        Assert.Equal("Alice Doe", TellTarget.Format("Alice Doe", ""));
        Assert.True(TellTarget.TryParse(" Alice Doe @ Phoenix ", out var n, out var w));
        Assert.Equal(("Alice Doe", "Phoenix"), (n, w));
        Assert.True(TellTarget.TryParse("J'mhar Tia-Lin", out n, out w));
        Assert.Equal(("J'mhar Tia-Lin", ""), (n, w));
        Assert.True(TellTarget.TryParse("Zoé Müller@Lich", out _, out _));
        Assert.False(TellTarget.TryParse("Alice", out _, out _));
        Assert.False(TellTarget.TryParse("Alice B C", out _, out _));
        Assert.False(TellTarget.TryParse("Alice Doe@", out _, out _));
        Assert.False(TellTarget.TryParse("Alice Doe@Pho3nix", out _, out _));
        Assert.False(TellTarget.TryParse("Alice Doe@A@B", out _, out _));
        Assert.False(TellTarget.TryParse("Al1ce Doe", out _, out _));
        Assert.False(TellTarget.TryParse("", out _, out _));
        Assert.False(TellTarget.TryParse(null, out _, out _));
    }

    [Fact]
    public void RejectMessagesExist()
    {
        foreach (var r in Enum.GetValues<SendRejectReason>())
            Assert.Equal(r == SendRejectReason.None, OutgoingBuilder.Describe(r).Length == 0);
    }
}

public class InputHistoryTests
{
    [Fact]
    public void UpDownWithDraft()
    {
        var h = new InputHistory(10);
        h.Add("one"); h.Add("two"); h.Add("three");
        Assert.Equal("three", h.Older("draft"));
        Assert.True(h.IsBrowsing);
        Assert.Equal("two", h.Older("ignored"));
        Assert.Equal("one", h.Older("ignored"));
        Assert.Null(h.Older("ignored"));
        Assert.Equal("two", h.Newer());
        Assert.Equal("three", h.Newer());
        Assert.Equal("draft", h.Newer());
        Assert.False(h.IsBrowsing);
        Assert.Null(h.Newer());
    }

    [Fact]
    public void EmptyHistory()
    {
        var h = new InputHistory();
        Assert.Null(h.Older("x"));
        Assert.Null(h.Newer());
        Assert.Equal(0, h.Count);
    }

    [Fact]
    public void NoConsecutiveDuplicates_ButRepeatsLaterAllowed()
    {
        var h = new InputHistory();
        h.Add("a"); h.Add("a"); h.Add("b"); h.Add("a"); h.Add("  ");
        Assert.Equal(new[] { "a", "b", "a" }, h.Snapshot());
    }

    [Fact]
    public void CapacityDropsOldest()
    {
        var h = new InputHistory(3);
        foreach (var s in new[] { "1", "2", "3", "4", "5" }) h.Add(s);
        Assert.Equal(new[] { "3", "4", "5" }, h.Snapshot());
        Assert.Equal(1, new InputHistory(0).Capacity);
    }

    [Fact]
    public void AddOrResetRestartsFromNewest()
    {
        var h = new InputHistory();
        h.Add("a"); h.Add("b");
        Assert.Equal("b", h.Older(""));
        Assert.Equal("a", h.Older(""));
        h.ResetCursor();
        Assert.Equal("b", h.Older("new draft"));
        h.Add("c");
        Assert.Equal("c", h.Older(""));
    }
}

// 2026-12-06 tell world: the game refuses "/t First Last text" without @World, even to someone on your own world.
public class TellWorldTests
{
    private static string? Known(string name) => name == "Remy Quill" ? "Ragnarok" : name == "Zoe Far" ? "Phoenix" : null;

    [Theory]
    [InlineData("Remy Quill", "Remy Quill@Ragnarok")]        // seen in chat: their home world
    [InlineData("Zoe Far", "Zoe Far@Phoenix")]            // seen on another world
    [InlineData("Ann Lee", "Ann Lee@Lich")]               // never seen: your current world
    [InlineData(" Ann Lee ", "Ann Lee@Lich")]
    [InlineData("Ann Lee@Odin", "Ann Lee@Odin")]          // a world already given is kept
    [InlineData("<t>", "<t>")]                            // placeholders and non-names unchanged
    [InlineData("Ann", "Ann")]
    public void TargetGetsAWorld(string target, string expected) =>
        Assert.Equal(expected, TellTarget.WithWorld(target, Known, "Lich"));

    [Fact]
    public void NoWorldKnownLeavesTheTargetAlone()
    {
        Assert.Equal("Ann Lee", TellTarget.WithWorld("Ann Lee", null, ""));
        Assert.Equal("Ann Lee", TellTarget.WithWorld("Ann Lee", _ => throw new InvalidOperationException(), null));
        Assert.Equal("Ann Lee", TellTarget.WithWorld("Ann Lee", _ => "Not A World", ""));
    }

    [Theory]
    [InlineData("/t Remy Quill hello", "/t Remy Quill@Ragnarok hello")]
    [InlineData("/tell Remy Quill thanks a lot", "/tell Remy Quill@Ragnarok thanks a lot")]
    [InlineData("/T Ann Lee hi  there", "/T Ann Lee@Lich hi  there")]   // spacing of the message kept as typed
    [InlineData("/t Remy Quill@Ragnarok hello", "/t Remy Quill@Ragnarok hello")]
    [InlineData("/t <t> hi", "/t <t> hi")]
    [InlineData("/r hi", "/r hi")]
    [InlineData("/tp Ann Lee", "/tp Ann Lee")]                          // other commands untouched
    [InlineData("/p Ann Lee hi", "/p Ann Lee hi")]
    [InlineData("/t Ann", "/t Ann")]
    public void TypedTellCommandGetsAWorld(string typed, string expected) =>
        Assert.Equal(expected, TellTarget.CompleteCommand(typed, Known, "Lich"));

    [Fact]
    public void CompletedTellBuildsTheLineTheGameAccepts()
    {
        var line = OutgoingBuilder.Build(TellTarget.CompleteCommand("/t Remy Quill hello", Known, "Lich"), SendChannel.Say, null, null);
        Assert.True(line.Ok);
        Assert.Equal("/t Remy Quill@Ragnarok hello", string.Concat(line.Parts.Select(p => p.Text)));
        var viaChannel = OutgoingBuilder.Build("hello", SendChannel.Tell, TellTarget.WithWorld("Remy Quill", Known, "Lich"), null);
        Assert.Equal("/t Remy Quill@Ragnarok hello", string.Concat(viaChannel.Parts.Select(p => p.Text)));
    }
}
