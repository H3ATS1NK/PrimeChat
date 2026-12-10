// The companion window link: framing, the message set and its validation, and the plugin-side
// handling of a line typed in the companion (Core/Companion.cs, OutgoingBuilder.Prepare).
using System.Buffers.Binary;
using System.Text;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class CompanionFramingTests
{
    private static byte[] Payload(byte[] framed) => framed.AsSpan(4).ToArray();

    [Fact]
    public async Task RoundTrip_SeveralFramesBackToBack()
    {
        var ms = new MemoryStream();
        ms.Write(CompanionFraming.Frame("{\"a\":1}"u8));
        ms.Write(CompanionFraming.Frame("{\"b\":2}"u8));
        ms.Position = 0;
        Assert.Equal("{\"a\":1}", Encoding.UTF8.GetString((await CompanionFraming.ReadAsync(ms, default))!));
        Assert.Equal("{\"b\":2}", Encoding.UTF8.GetString((await CompanionFraming.ReadAsync(ms, default))!));
        Assert.Null(await CompanionFraming.ReadAsync(ms, default)); // clean end
    }

    [Fact]
    public async Task OneByteAtATime_StillReadsWholeFrames()
    {
        var bytes = CompanionFraming.Frame(Encoding.UTF8.GetBytes(new string('x', 5000)));
        var s = new TrickleStream(bytes);
        var got = await CompanionFraming.ReadAsync(s, default);
        Assert.Equal(5000, got!.Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(CompanionFraming.MaxPayload + 1)]
    public async Task BadLength_IsRefused(int len)
    {
        var header = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(header, len);
        await Assert.ThrowsAsync<InvalidDataException>(() => CompanionFraming.ReadAsync(new MemoryStream(header), default));
    }

    [Fact]
    public async Task EndInsideAFrame_IsRefused()
    {
        var framed = CompanionFraming.Frame("{\"a\":1}"u8);
        await Assert.ThrowsAsync<InvalidDataException>(() => CompanionFraming.ReadAsync(new MemoryStream(framed[..2]), default));
        await Assert.ThrowsAsync<InvalidDataException>(() => CompanionFraming.ReadAsync(new MemoryStream(framed[..^1]), default));
    }

    [Fact]
    public void Frame_RefusesEmptyAndOversized()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CompanionFraming.Frame(ReadOnlySpan<byte>.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => CompanionFraming.Frame(new byte[CompanionFraming.MaxPayload + 1]));
    }

    [Fact]
    public void Frame_PrefixesTheLength()
    {
        var f = CompanionFraming.Frame("{}"u8);
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(f));
        Assert.Equal("{}", Encoding.UTF8.GetString(Payload(f)));
    }

    [Fact]
    public void PipeName_IsPerUserAndVersioned()
    {
        Assert.Equal("PrimeChat.Companion.v1.S-1-5-21-1", CompanionProtocol.PipeName("S-1-5-21-1"));
        Assert.NotEqual(CompanionProtocol.PipeName("S-1"), CompanionProtocol.PipeName("S-2"));
    }

    /// <summary>A stream that hands out one byte per read, like a slow pipe.</summary>
    private sealed class TrickleStream : MemoryStream
    {
        public TrickleStream(byte[] b) : base(b) { }
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(1, count));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], ct);
    }
}

public class CompanionClientMessageTests
{
    private static byte[] P(byte[] framed) => framed.AsSpan(4).ToArray();
    private static byte[] J(string json) => Encoding.UTF8.GetBytes(json);

    private static CompanionClientMessage Ok(byte[] payload)
    {
        Assert.True(CompanionProtocol.TryParseClient(payload, out var m, out var err), err);
        return m!;
    }

    private static void Bad(string json)
    {
        Assert.False(CompanionProtocol.TryParseClient(J(json), out var m, out var err));
        Assert.Null(m);
        Assert.NotEmpty(err);
    }

    [Fact]
    public void Hello_RoundTrip()
    {
        var m = Ok(P(CompanionProtocol.Hello("PrimeChat.Companion 1.0")));
        Assert.Equal(CompanionClientKind.Hello, m.Kind);
        Assert.Equal(CompanionProtocol.Version, m.Version);
        Assert.Equal("PrimeChat.Companion 1.0", m.App);
    }

    [Fact]
    public void Send_RoundTrip()
    {
        var m = Ok(P(CompanionProtocol.Send(7, SendChannel.Tell, "Ann Lee", "héllo ✓")));
        Assert.Equal(CompanionClientKind.Send, m.Kind);
        Assert.Equal(7, m.SendId);
        Assert.Equal(SendChannel.Tell, m.Channel);
        Assert.Equal("Ann Lee", m.Target);
        Assert.Equal("héllo ✓", m.Text);
        var noTarget = Ok(P(CompanionProtocol.Send(8, SendChannel.Party, null, "hi")));
        Assert.Null(noTarget.Target);
    }

    [Fact]
    public void Ping_RoundTrip() => Assert.Equal(CompanionClientKind.Ping, Ok(P(CompanionProtocol.Ping())).Kind);

    [Theory]
    [InlineData("{\"t\":\"send\",\"id\":1,\"ch\":99,\"text\":\"x\"}")]      // unknown channel
    [InlineData("{\"t\":\"send\",\"id\":1,\"ch\":-1,\"text\":\"x\"}")]
    [InlineData("{\"t\":\"send\",\"id\":1,\"ch\":300,\"text\":\"x\"}")]
    [InlineData("{\"t\":\"send\",\"id\":1,\"ch\":1.5,\"text\":\"x\"}")]
    [InlineData("{\"t\":\"send\",\"id\":0,\"ch\":0,\"text\":\"x\"}")]       // id must be positive
    [InlineData("{\"t\":\"send\",\"id\":-3,\"ch\":0,\"text\":\"x\"}")]
    [InlineData("{\"t\":\"send\",\"ch\":0,\"text\":\"x\"}")]                // no id
    [InlineData("{\"t\":\"send\",\"id\":1,\"ch\":0}")]                      // no text
    [InlineData("{\"t\":\"send\",\"id\":1,\"ch\":0,\"text\":5}")]           // text not a string
    [InlineData("{\"t\":\"send\",\"id\":1,\"ch\":0,\"text\":\"x\",\"to\":5}")]
    [InlineData("{\"t\":\"send\",\"id\":1,\"ch\":0,\"text\":\"x\",\"auto\":true}")] // unknown field
    [InlineData("{\"t\":\"hello\"}")]                                        // no version
    [InlineData("{\"t\":\"hello\",\"v\":1,\"extra\":1}")]
    [InlineData("{\"t\":\"ping\",\"x\":1}")]
    [InlineData("{\"t\":\"shutdown\"}")]                                     // unknown type
    [InlineData("{\"v\":1}")]                                                // no type
    [InlineData("[1,2]")]                                                    // not an object
    [InlineData("{\"t\":\"send\"")]                                          // broken JSON
    [InlineData("nonsense")]
    [InlineData("{\"t\":{\"a\":{\"b\":{\"c\":{\"d\":1}}}}}")]                // too deep
    public void Invalid_IsRefused(string json) => Bad(json);

    [Fact]
    public void FarTooLongTextOrTarget_IsRefused()
    {
        Bad("{\"t\":\"send\",\"id\":1,\"ch\":0,\"text\":\"" + new string('a', CompanionProtocol.MaxTextWire + 1) + "\"}");
        Bad("{\"t\":\"send\",\"id\":1,\"ch\":24,\"to\":\"" + new string('a', CompanionProtocol.MaxTargetWire + 1) + "\",\"text\":\"x\"}");
        Assert.True(CompanionProtocol.TryParseClient(J("{\"t\":\"send\",\"id\":1,\"ch\":0,\"text\":\"" + new string('a', CompanionProtocol.MaxTextChars) + "\"}"), out _, out _));
    }

    [Fact]
    public void LongTextOrTarget_ParsesSoItCanBeAnsweredNotDropped()
    {
        // over the send limits but within the wire limits: a valid message, which CompanionInput then refuses with an answer
        Assert.True(CompanionProtocol.TryParseClient(J("{\"t\":\"send\",\"id\":1,\"ch\":0,\"text\":\"" + new string('a', CompanionProtocol.MaxTextChars + 1) + "\"}"), out var a, out _));
        Assert.True(CompanionProtocol.TryParseClient(J("{\"t\":\"send\",\"id\":2,\"ch\":24,\"to\":\"" + new string('a', CompanionProtocol.MaxTargetChars + 1) + "\",\"text\":\"x\"}"), out var b, out _));
        var va = CompanionInput.Prepare(a, true, 0, 0, null, "Lich");
        var vb = CompanionInput.Prepare(b, true, 0, 0, null, "Lich");
        Assert.False(va.Ok); Assert.Null(va.Line); Assert.Contains("too long", va.Message);
        Assert.False(vb.Ok); Assert.Null(vb.Line); Assert.Contains("too long", vb.Message);
    }
}

public class CompanionServerMessageTests
{
    private static byte[] P(byte[] framed) => framed.AsSpan(4).ToArray();

    private static CompanionServerMessage Ok(byte[] framed)
    {
        Assert.True(CompanionProtocol.TryParseServer(P(framed), out var m, out var err), err);
        return m!;
    }

    [Fact]
    public void Welcome_Refuse_State_Sent_Pong()
    {
        var w = Ok(CompanionProtocol.Welcome("1.2.3.4"));
        Assert.Equal(CompanionServerKind.Welcome, w.Kind);
        Assert.Equal(CompanionProtocol.Version, w.Version);
        Assert.Equal("1.2.3.4", w.PluginVersion);
        Assert.Equal("Nope.", Ok(CompanionProtocol.Refuse("Nope.")).Why);
        var s = Ok(CompanionProtocol.State(true, "Ann Lee", "Lamia"));
        Assert.True(s.LoggedIn);
        Assert.Equal("Ann Lee", s.Me);
        Assert.Equal("Lamia", s.World);
        var sent = Ok(CompanionProtocol.Sent(4, false, "Slow down."));
        Assert.Equal((4, false, "Slow down."), (sent.SendId, sent.Ok, sent.Text));
        Assert.Equal(CompanionServerKind.Pong, Ok(CompanionProtocol.Pong()).Kind);
    }

    [Fact]
    public void Tabs_RoundTrip()
    {
        var tab = new TabDefinition
        {
            Id = "abc",
            Name = "Party",
            Channels = new HashSet<ChatChannel> { ChatChannel.Party, ChatChannel.Say },
            Rules = new List<FilterRule> { new() { Field = RuleField.Text, Mode = RuleMode.Exclude, Pattern = "wts", IsRegex = false } },
            FoldSpam = false,
            TellPartner = "Ann Lee@Lamia",
        };
        var spam = new Dictionary<SpamCategory, SpamMode> { [SpamCategory.None + 1] = SpamMode.Hide };
        var m = Ok(CompanionProtocol.Tabs(new[] { tab }, spam, new[] { "You obtain" }));
        var t = Assert.Single(m.Tabs);
        Assert.Equal("abc", t.Id);
        Assert.Equal("Party", t.Name);
        Assert.True(t.Channels.SetEquals(tab.Channels));
        Assert.Equal("wts", Assert.Single(t.Rules).Pattern);
        Assert.Equal(RuleMode.Exclude, t.Rules[0].Mode);
        Assert.False(t.FoldSpam);
        Assert.Equal("Ann Lee@Lamia", t.TellPartner);
        Assert.Equal(SpamMode.Hide, m.Spam[SpamCategory.None + 1]);
        Assert.Equal("You obtain", Assert.Single(m.LootKeywords));
    }

    [Fact]
    public void Tabs_BadSpamRuleOrTab_IsRefused()
    {
        Assert.False(CompanionProtocol.TryParseServer(Encoding.UTF8.GetBytes("{\"t\":\"tabs\",\"tabs\":[],\"spam\":[[250,0]]}"), out _, out _));
        Assert.False(CompanionProtocol.TryParseServer(Encoding.UTF8.GetBytes("{\"t\":\"tabs\",\"tabs\":[],\"spam\":[[1,9]]}"), out _, out _));
        Assert.False(CompanionProtocol.TryParseServer(Encoding.UTF8.GetBytes("{\"t\":\"tabs\",\"tabs\":[{\"Id\":\"\"}]}"), out _, out _));
        Assert.False(CompanionProtocol.TryParseServer(Encoding.UTF8.GetBytes("{\"t\":\"tabs\"}"), out _, out _));
    }

    [Fact]
    public void Colours_RoundTrip_AndBadEntryRefused()
    {
        var m = Ok(CompanionProtocol.Colours(new[] { (ChatChannel.Say, 0xF7F7F7FFu), (ChatChannel.Party, 0x66E5FFFFu) }));
        Assert.Equal(new[] { (ChatChannel.Say, 0xF7F7F7FFu), (ChatChannel.Party, 0x66E5FFFFu) }, m.Colours);
        Assert.False(CompanionProtocol.TryParseServer(Encoding.UTF8.GetBytes("{\"t\":\"colours\",\"c\":[[10]]}"), out _, out _));
        Assert.False(CompanionProtocol.TryParseServer(Encoding.UTF8.GetBytes("{\"t\":\"colours\",\"c\":[[10,-1]]}"), out _, out _));
    }

    [Fact]
    public void Messages_RoundTrip_KeepsIdsSegmentsAndLinks()
    {
        var a = TestUtil.Msg(ChatChannel.TellIncoming, "Ann Lee", "", world: "Lamia", worldId: 73);
        a = new ChatMessage
        {
            Time = TestUtil.T0,
            Channel = ChatChannel.TellIncoming,
            SenderName = "Ann Lee",
            SenderWorld = "Lamia",
            SenderWorldId = 73,
            Segments = new[]
            {
                Segment.Plain("look: "),
                new Segment { Text = "[Potion]", Color = 0xFF00FFFF, Link = LinkInfo.ForItem(4551, hq: true) },
                new Segment { Text = " ok", Italic = true },
            },
        };
        a.Id = 1_000_000_042;
        var b = TestUtil.Msg(ChatChannel.Say, "Bob Roe", "hi", TestUtil.T0.AddSeconds(5));
        b.Id = 999_999_000;
        var m = Ok(CompanionProtocol.Messages(new[] { a, b }, backlog: true));
        Assert.True(m.Backlog);
        Assert.Equal(2, m.Messages.Count);
        var a2 = m.Messages[0];
        Assert.Equal(1_000_000_042, a2.Id);
        Assert.Equal(ChatChannel.TellIncoming, a2.Channel);
        Assert.Equal("Ann Lee@Lamia", a2.SenderDisplay);
        Assert.Equal(TestUtil.T0, a2.Time);
        Assert.Equal("look: [Potion] ok", a2.PlainText);
        Assert.Equal(0xFF00FFFFu, a2.Segments[1].Color);
        Assert.Equal(LinkKind.Item, a2.Segments[1].Link!.Kind);
        Assert.Equal(4551u, a2.Segments[1].Link!.ItemId);
        Assert.True(a2.Segments[2].Italic);
        Assert.Equal(999_999_000, m.Messages[1].Id);
        Assert.False(Ok(CompanionProtocol.Messages(new[] { b }, backlog: false)).Backlog);
    }

    [Theory]
    [InlineData("{\"t\":\"msgs\",\"backlog\":false,\"m\":[{\"id\":1}]}")]            // no record
    [InlineData("{\"t\":\"msgs\",\"backlog\":false,\"m\":[{\"r\":{}}]}")]             // no id
    [InlineData("{\"t\":\"msgs\",\"backlog\":false,\"m\":[{\"id\":\"x\",\"r\":{}}]}")]
    [InlineData("{\"t\":\"msgs\",\"m\":[]}")]                                        // no backlog flag
    [InlineData("{\"t\":\"msgs\",\"backlog\":true}")]                                // no list
    [InlineData("{\"t\":\"state\"}")]
    [InlineData("{\"t\":\"sent\",\"id\":1}")]
    [InlineData("{\"t\":\"welcome\"}")]
    [InlineData("{\"t\":\"nope\"}")]
    [InlineData("\"just a string\"")]
    public void Invalid_IsRefused(string json) =>
        Assert.False(CompanionProtocol.TryParseServer(Encoding.UTF8.GetBytes(json), out _, out _));

    [Fact]
    public void LargeBacklogChunk_FitsInOneFrame()
    {
        var msgs = Enumerable.Range(0, CompanionProtocol.MaxBacklogChunk)
            .Select(i => TestUtil.Msg(ChatChannel.Say, "Ann Lee", new string('x', 400), TestUtil.T0.AddSeconds(i))).ToArray();
        var framed = CompanionProtocol.Messages(msgs, true);
        Assert.True(framed.Length - 4 <= CompanionFraming.MaxPayload);
        Assert.Equal(CompanionProtocol.MaxBacklogChunk, Ok(framed).Messages.Count);
    }

    private static ChatMessage[] Many(int n, int chars) => Enumerable.Range(0, n)
        .Select(i => { var m = TestUtil.Msg(ChatChannel.Say, "Ann Lee", new string('x', chars), TestUtil.T0.AddSeconds(i)); m.Id = 1000 + i; return m; }).ToArray();

    [Fact]
    public void MessageFrames_SplitByBytesAndCount_KeepOrder()
    {
        var msgs = Many(500, 900);
        var frames = CompanionProtocol.MessageFrames(msgs, true, out var skipped, maxPayload: 64 * 1024);
        Assert.Equal(0, skipped);
        Assert.True(frames.Count > 3);
        var ids = new List<long>();
        foreach (var f in frames)
        {
            Assert.True(f.Length - 4 <= 64 * 1024);
            var m = Ok(f);
            Assert.True(m.Backlog);
            Assert.True(m.Messages.Count <= CompanionProtocol.MaxBacklogChunk);
            ids.AddRange(m.Messages.Select(x => x.Id));
        }
        Assert.Equal(msgs.Select(x => x.Id), ids);
    }

    [Fact]
    public void MessageFrames_SkipALineLargerThanAFrame_NotTheRest()
    {
        var msgs = Many(3, 10);
        msgs[1] = Many(1, 5000)[0];
        msgs[1].Id = 7;
        var frames = CompanionProtocol.MessageFrames(msgs, false, out var skipped, maxPayload: 2048);
        Assert.Equal(1, skipped);
        Assert.Equal(new long[] { 1000, 1002 }, frames.SelectMany(f => Ok(f).Messages).Select(x => x.Id));
    }

    [Fact]
    public void MessageFrames_Empty_NoFrames() =>
        Assert.Empty(CompanionProtocol.MessageFrames(Array.Empty<ChatMessage>(), true, out _));

    [Fact]
    public void Msgs_AnUnreadableRecordIsSkipped_NotTheFrame()
    {
        var good = Ok(CompanionProtocol.Messages(Many(1, 5), false)).Messages[0];
        var json = "{\"t\":\"msgs\",\"backlog\":false,\"m\":[{\"id\":5,\"r\":{\"nope\":1}},{\"id\":6,\"r\":"
                   + HistoryCodec.Encode(good) + "}]}";
        Assert.True(CompanionProtocol.TryParseServer(Encoding.UTF8.GetBytes(json), out var m, out var err), err);
        Assert.Equal(1, m!.Skipped);
        Assert.Equal(6, Assert.Single(m.Messages).Id);
    }

    [Fact]
    public void State_CarriesTheHistoryFolder()
    {
        Assert.Equal(@"D:\Chat\history", Ok(CompanionProtocol.State(true, "Ann Lee", "Lich", @"D:\Chat\history")).HistoryFolder);
        Assert.Equal("", Ok(CompanionProtocol.State(true, "Ann Lee", "Lich")).HistoryFolder);
        Assert.Equal("", Ok(CompanionProtocol.State(true, "Ann Lee", "Lich", new string('a', CompanionProtocol.MaxFolderChars + 1))).HistoryFolder);
    }
}

public class CompanionInputTests
{
    private static string? Known(string name) => name == "Remy Quill" ? "Ragnarok" : null;
    private static CompanionClientMessage Send(string text, SendChannel ch = SendChannel.Say, string? to = null) =>
        new(CompanionClientKind.Send, SendId: 1, Channel: ch, Target: to, Text: text);
    private static string Text(OutgoingLine l) => string.Concat(l.Parts.Select(p => p.Text));

    [Fact]
    public void NotLoggedIn_NothingIsBuilt()
    {
        var v = CompanionInput.Prepare(Send("hi"), loggedIn: false, 0, 0, Known, "Lich");
        Assert.False(v.Ok);
        Assert.Null(v.Line);
        Assert.Contains("Not logged in", v.Message);
    }

    [Fact]
    public void WaitedTooLong_IsRefusedNotSentLate()
    {
        var v = CompanionInput.Prepare(Send("hi"), true, receivedAtMs: 1000, nowMs: 1000 + CompanionInput.MaxWaitMs + 1, Known, "Lich");
        Assert.False(v.Ok);
        Assert.Null(v.Line);
        Assert.True(CompanionInput.Prepare(Send("hi"), true, 1000, 1000 + CompanionInput.MaxWaitMs, Known, "Lich").Ok);
    }

    [Fact]
    public void NotASend_OrEmpty_IsRefused()
    {
        Assert.False(CompanionInput.Prepare(new CompanionClientMessage(CompanionClientKind.Ping), true, 0, 0, Known, "Lich").Ok);
        Assert.False(CompanionInput.Prepare(null, true, 0, 0, Known, "Lich").Ok);
        Assert.False(CompanionInput.Prepare(Send("   "), true, 0, 0, Known, "Lich").Ok);
    }

    [Fact]
    public void TellChannel_TargetGetsItsWorld()
    {
        var v = CompanionInput.Prepare(Send("hello", SendChannel.Tell, "Remy Quill"), true, 0, 0, Known, "Lich");
        Assert.True(v.Ok);
        Assert.Equal("/t Remy Quill@Ragnarok hello", Text(v.Line!));
        var own = CompanionInput.Prepare(Send("hi", SendChannel.Tell, "Ann Lee"), true, 0, 0, Known, "Lich");
        Assert.Equal("/t Ann Lee@Lich hi", Text(own.Line!));
    }

    [Fact]
    public void TypedTellCommand_GetsItsWorld()
    {
        var v = CompanionInput.Prepare(Send("/tell Remy Quill thanks"), true, 0, 0, Known, "Lich");
        Assert.Equal("/tell Remy Quill@Ragnarok thanks", Text(v.Line!));
    }

    [Fact]
    public void Rejects_UseTheBuildersReasons()
    {
        var tooLong = CompanionInput.Prepare(Send(new string('a', 501)), true, 0, 0, Known, "Lich");
        Assert.False(tooLong.Ok);
        Assert.Equal(SendRejectReason.TooLong, tooLong.Line!.Reject);
        Assert.Equal(OutgoingBuilder.Describe(SendRejectReason.TooLong), tooLong.Message);
        var newline = CompanionInput.Prepare(Send("a\nb"), true, 0, 0, Known, "Lich");
        Assert.Equal(SendRejectReason.InvalidCharacters, newline.Line!.Reject);
        var noTarget = CompanionInput.Prepare(Send("hi", SendChannel.Tell, ""), true, 0, 0, Known, "Lich");
        Assert.Equal(SendRejectReason.NoTellTarget, noTarget.Line!.Reject);
    }

    [Theory]
    [InlineData("hello", SendChannel.Party, null)]
    [InlineData("/t Remy Quill hello", SendChannel.Say, null)]
    [InlineData("hello", SendChannel.Tell, "Remy Quill")]
    [InlineData("/em waves", SendChannel.FreeCompany, null)]
    [InlineData("  spaced  ", SendChannel.Ls3, null)]
    public void SameLineAsTheInGameInput(string typed, SendChannel ch, string? to)
    {
        // what InputBar did before the shared Prepare: WithWorld, CompleteCommand, Build
        var target = ch == SendChannel.Tell ? TellTarget.WithWorld((to ?? "").Trim(), Known, "Lich") : null;
        var t = typed.TrimStart().StartsWith('/') ? TellTarget.CompleteCommand(typed, Known, "Lich") : typed;
        var old = OutgoingBuilder.Build(t, ch, target, null);
        var shared = OutgoingBuilder.Prepare(typed, ch, to, null, Known, "Lich");
        var companion = CompanionInput.Prepare(Send(typed, ch, to), true, 0, 0, Known, "Lich");
        Assert.Equal(Text(old), Text(shared));
        Assert.Equal(old.Reject, shared.Reject);
        Assert.Equal(Text(old), Text(companion.Line!));
    }
}
