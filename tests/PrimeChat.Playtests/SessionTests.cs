using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Playtests;

// Same scenarios run against both source and a copy of the exact installed assembly.
// Do not instantiate Plugin or touch any live configuration, history, send queue or service.
public class SessionTests
{
    [Fact]
    public void AlternatingCompanyAndLinkshellRollsAlwaysCarryTheirOwnMode()
    {
        var tab = TabPresets.Create(TabPresets.General);
        foreach (var channel in new[] { SendChannel.FreeCompany, SendChannel.Ls1, SendChannel.FreeCompany })
        {
            var route = FocusedCommand.Resolve("/dice 20", channel, null, tab, SendChannel.Ls1, SendChannel.Cwls1);
            Assert.Null(route.Error);
            var line = OutgoingBuilder.Prepare(route.Text, route.Channel, route.Target, null, null, null);
            Assert.True(line.Ok);
            Assert.Equal(channel == SendChannel.Ls1 ? "/dice l1 20" : "/dice fc 20", Assert.Single(line.Parts).Text);
        }
    }

    [Fact]
    public void DesktopDiceUsesSelectedChannelAndKeepsExplicitOverrides()
    {
        var request = new CompanionClientMessage(CompanionClientKind.Send, Channel: SendChannel.FreeCompany, Text: "/dice");
        var roll = CompanionInput.Prepare(request, true, 0, 0, null, null);
        Assert.Equal("/dice fc", roll.Line?.PreviewText);
        var other = CompanionInput.Prepare(request with { Text = "/dice l1 50" }, true, 0, 0, null, null);
        Assert.Equal("/dice l1 50", other.Line?.PreviewText);
        var blocked = CompanionInput.Prepare(request with { Channel = SendChannel.Tell }, true, 0, 0, null, null);
        Assert.False(blocked.Ok);
        Assert.Contains("/dice", blocked.Message);
    }

    internal static ChatMessage Line(ChatChannel channel, string text, string world = "Phoenix", uint id = 56) => new()
    {
        Time = DateTimeOffset.UtcNow, Channel = channel, SenderName = "Test Sender",
        SenderWorldId = id, SenderHomeWorld = world, SenderWorld = id == 56 ? "" : world,
        Segments = [Segment.Plain(text)]
    };

    [Fact]
    public void SameNameDifferentWorld_SeparateTabsAndReplyRecipients()
    {
        var store = new ChatStore(500, TabPresets.Defaults());
        foreach (var (world, id) in new[] { ("Phoenix", 56u), ("Lich", 36u), ("Phoenix", 56u) })
        {
            var line = Line(ChatChannel.TellIncoming, "from " + world, world, id);
            store.Add(line);
            var expected = "Test Sender@" + world;
            Assert.Equal(expected, store.LastIncomingTell.From);
            var outgoing = OutgoingBuilder.Build("reply", SendChannel.Tell, store.LastIncomingTell.From, null);
            Assert.Equal("/t " + expected + " reply", outgoing.PreviewText);
        }
        var tabs = store.TabsSnapshot().Where(t => t.TellPartner != null).ToList();
        Assert.Equal(2, tabs.Count);
        foreach (var tab in tabs)
        {
            long version = -1;
            var feed = new List<ChatMessage>();
            store.CopyFeed(tab.Id, feed, ref version);
            Assert.NotEmpty(feed);
            Assert.All(feed, m => Assert.Equal(tab.TellPartner, m.SenderTellTarget));
        }
    }

    [Fact]
    public void BattleStaysLive_OnlyConversationSurvivesRestartAndSceneExport()
    {
        using var temp = new Sandbox();
        var combat = TabPresets.Create(TabPresets.Combat);
        var feed = new ChatStore(500, [combat, TabPresets.Create(TabPresets.Party)]);
        using (var history = new JsonlHistoryStore(new HistoryOptions { Directory = temp.Path }))
        {
            foreach (var id in new[] { 14, 41, 42, 43, 44, 45, 46, 47, 48, 49, 58 })
            {
                var message = Line((ChatChannel)id, id == 14 ? "party marker" : "battle " + id);
                feed.Add(message);
                history.Append(message);
            }
            Assert.Equal(1, history.Flush());
        }
        var rows = new List<ChatMessage>();
        long version = -1;
        feed.CopyFeed(combat.Id, rows, ref version);
        Assert.Contains(rows, m => m.Channel == ChatChannel.Damage);
        Assert.Contains(rows, m => m.Channel == ChatChannel.Healing);
        feed.CopyAll(rows);
        Assert.Equal(11, rows.Count);
        foreach (var md in new[] { true, false })
        {
            var export = RpSceneExporter.Format(rows, new(md, false, true, true));
            Assert.Equal(1, export.LineCount);
            Assert.Contains("party marker", export.Text);
            Assert.DoesNotContain("battle", export.Text);
        }
        using var next = new JsonlHistoryStore(new HistoryOptions { Directory = temp.Path });
        Assert.Equal("party marker", Assert.Single(next.ReadRecent(50)).PlainText);
        Assert.DoesNotContain("battle", File.ReadAllText(Assert.Single(Directory.GetFiles(temp.Path, "*.jsonl"))));
    }

    [Fact]
    public void ExcludeTellsClearTabAndDeleteHistory_KeepSeparateScopes()
    {
        using var temp = new Sandbox();
        var settings = new ChatSettings();
        settings.HistoryExcludedChannels.UnionWith([ChatChannel.TellIncoming, ChatChannel.TellOutgoing, ChatChannel.GmTell]);
        var tab = TabPresets.Create(TabPresets.Party);
        var chat = new ChatStore(500, [tab]);
        using var history = new JsonlHistoryStore(settings.ToHistoryOptions(temp.Path));
        foreach (var channel in new[] { ChatChannel.TellIncoming, ChatChannel.TellOutgoing, ChatChannel.GmTell, ChatChannel.Party })
        {
            var msg = Line(channel, channel == ChatChannel.Party ? "search marker" : "private test");
            chat.Add(msg);
            history.Append(msg);
        }
        Assert.Equal(1, history.Flush());
        Assert.True(chat.ClearTab(tab.Id));
        var all = new List<ChatMessage>();
        chat.CopyAll(all);
        Assert.Equal(4, all.Count);
        var saved = history.ReadRecent(50);
        Assert.Equal("search marker", Assert.Single(saved).PlainText);
        Assert.Single(SearchEngine.Run(saved, new SearchQuery { Text = "MARKER" }, default));
        history.DeleteAll();
        Assert.Empty(history.ReadRecent(50));
        Assert.Equal(4, chat.Count);
    }

    [Fact]
    public void LinksSurviveHistoryRoundTripWithTheCorrectDestination()
    {
        LinkInfo[] links = [LinkInfo.ForItem(42, true), LinkInfo.ForMap(128, 12, 1000, 2000, 5, 6, "Test map"),
            LinkInfo.ForPlayer("Test Sender", 36, "Lich"), LinkInfo.ForRow(LinkKind.Achievement, 3460)];
        var msg = new ChatMessage { Channel = ChatChannel.Party, Time = DateTimeOffset.UtcNow,
            Segments = links.Select((link,i) => new Segment { Text = "link " + i, Link = link }).ToArray() };
        var saved = HistoryCodec.Decode(HistoryCodec.Encode(msg));
        Assert.NotNull(saved);
        Assert.Equal(links.Length, saved.Segments.Count);
        for (var i = 0; i < links.Length; i++)
            Assert.True(HistoryCodec.LinkEquals(links[i], saved.Segments[i].Link!));
    }

    [Theory]
    [InlineData("file:///C:/test")]
    [InlineData("javascript:alert(1)")]
    public void UnsafeLinksCannotOpen(string address) => Assert.False(UrlDetector.IsSafeToOpen(address));

    [Fact]
    public void ChatLinkEndsAtLineBreakAndPreviewMatchesDestination()
    {
        var match = Assert.Single(UrlDetector.Find("go to https://example.com/\n/echo"));
        Assert.Equal("https://example.com/", match.Url);
        Assert.True(UrlDetector.TryPrepare(match.Url, out var address, out var ascii, out var display));
        Assert.Equal("example.com", display);
        Assert.Equal(display, ascii);
        Assert.Equal(match.Url, address);
    }

    [Fact]
    public void DutyEntryDefersUntilDraftClearsThenReturnsToOutsideChannel()
    {
        var state = new AutoChannel();
        var settings = new ChatSettings { AutoChannel = true, AutoChannelOutside = SendChannel.FreeCompany,
            AutoChannelParty = SendChannel.Party, AutoChannelAlliance = SendChannel.Alliance };
        long t = 0;
        foreach (var (place, expected) in new[] { (Placement.Outside, (SendChannel?)null),
            (Placement.Party, SendChannel.Party), (Placement.Alliance, SendChannel.Alliance),
            (Placement.Outside, SendChannel.FreeCompany) })
        {
            Assert.Null(state.Update(place, t, true, settings));
            t += AutoChannel.StableMs + 1;
            Assert.Null(state.Update(place, t, true, settings));
            Assert.Equal(expected, state.Update(place, ++t, false, settings)?.Target);
            Assert.Null(state.Update(place, ++t, false, settings));
        }
    }

    [Fact]
    public void ControllerStartHeldForTwoSecondsOnlyRequestsOneSend()
    {
        var keyboard = new PadKeyboard();
        keyboard.Open();
        keyboard.Update(PadKbButtons.None, 1f/60);
        var presses = Enumerable.Range(0, 120).Count(_ => keyboard.Update(PadKbButtons.Send, 1f/60).Send);
        Assert.Equal(1, presses);
        keyboard.Update(PadKbButtons.None, 1f/60);
        Assert.True(keyboard.Update(PadKbButtons.Send, 1f/60).Send);
    }

    [Fact]
    public void MultiByteSplitFitsTwoSeparateMessages()
    {
        var sentence = new string('界', 110) + ".";
        Assert.True(RpPostSplitter.TrySplit(sentence + " " + sentence, 490, out var first, out var rest));
        Assert.Equal(sentence, first.Trim());
        Assert.Equal(sentence, rest.Trim());
        foreach (var piece in new[] { first, rest })
            Assert.True(OutgoingBuilder.Build(piece, SendChannel.Party, null, null).Ok);
    }
}

internal sealed class Sandbox : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("PrimeChat-playtest-");
    public string Path => dir.FullName;
    public void Dispose() => dir.Delete(true);
}
