using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class DeliverySafetyTests
{
    private static readonly GroupFacts Party = new(true, DutyKind.OneParty, true, false, false);

    [Theory]
    [InlineData(41)]
    [InlineData(48)]
    [InlineData(52)]
    [InlineData(53)]
    [InlineData(61)]
    public void ForayInputIsNativeEvenIfDutyShapeIsAmbiguous(uint intendedUse)
    {
        var ctx = new DeliveryContext(1, Party, DeliveryContext.NeedsNativeTells(intendedUse, Party.Duty));
        Assert.True(ctx.KeepNative(false, ""));
        foreach (var command in new[] { "/tell", "/T", "/reply", "/R" })
            Assert.Equal(DeliveryContext.NativeTell, ctx.Refusal(command + " Test Sender@Lich hello"));
        Assert.Null(ctx.Refusal("/p hello"));
        Assert.Null(ctx.Refusal("/dice p 20"));
        Assert.Null((ctx with { Group = Party with { InAlliance = true } }).Refusal("/dice al 20"));
    }

    [Fact]
    public void DungeonDefersNativeTargetsWithoutTakingOverNormalChat()
    {
        var ctx = new DeliveryContext(1, Party, false);
        Assert.True(ctx.KeepNative(true, ""));
        Assert.True(ctx.KeepNative(false, "/tell Test Sender@Lich"));
        Assert.True(ctx.KeepNative(false, "/r hello"));
        Assert.False(ctx.KeepNative(false, "/p hello"));
        Assert.False(ctx.KeepNative(false, "/readycheck"));
        Assert.True(default(DeliveryContext).KeepNative(false, ""));
        Assert.NotNull(default(DeliveryContext).Refusal("/p hello"));
        Assert.True(DeliveryContext.NeedsNativeTells(0, DutyKind.Field));
    }

    [Theory]
    [InlineData("/p hello")]
    [InlineData("/party hello")]
    [InlineData("/alliance hello")]
    [InlineData("/dice p 20")]
    [InlineData("/dice al 20")]
    [InlineData("/fc hello")]
    [InlineData("/dice fc 20")]
    public void NeverRedirectToPublicChatAfterDisband(string line)
    {
        var ctx = new DeliveryContext(1, Party with { InParty = false }, false);
        Assert.NotNull(ctx.Refusal(line));
        Assert.Null(ctx.Refusal("/s public"));
    }

    [Fact]
    public void CorruptChannelCannotFallThroughToSay()
    {
        var line = OutgoingBuilder.Build("private", (SendChannel)250, null, null);
        Assert.Equal(SendRejectReason.InvalidChannel, line.Reject);
        Assert.Empty(line.Parts);
    }

    [Fact]
    public void RequireFullFreshIntervalAfterLoadingEvenForAnOwedChange()
    {
        var a = new AutoChannel();
        var s = new ChatSettings { AutoChannel = true, AutoChannelParty = SendChannel.Party };
        a.Observe(Placement.Outside, 0, s);
        a.Observe(Placement.Outside, 1500, s);
        a.Observe(Placement.Party, 2000, s);
        a.Observe(Placement.Unknown, 3000, s);
        a.Observe(Placement.Party, 9000, s);
        Assert.Null(a.Deliver(false, s));
        a.Observe(Placement.Party, 10500, s);
        Assert.True(a.HasPending);
        a.Observe(Placement.Unknown, 11000, s);
        a.Observe(Placement.Party, 30000, s);
        Assert.Null(a.Deliver(false, s));
        a.Observe(Placement.Party, 31500, s);
        Assert.Null(a.Deliver(true, s));
        Assert.Equal(SendChannel.Party, a.Deliver(false, s)?.Target);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartyOverrideCannotSelectAnUnconfirmedFreeCompany(bool deferFcCheck)
    {
        var d = new AutoChannelDriver();
        var s = new ChatSettings { AutoChannel = true, AutoChannelParty = SendChannel.FreeCompany };
        var tab = TabPresets.Create(TabPresets.General);
        tab.LastSendChannel = SendChannel.Ls1;
        var group = Party with { DeferFcCheck = deferFcCheck };
        Assert.Equal(deferFcCheck, group.CanUse(SendChannel.FreeCompany));
        d.Observe(true, 1, group with { Duty = DutyKind.None }, 0, s);
        d.Observe(true, 1, group with { Duty = DutyKind.None }, 1600, s);
        d.Observe(true, 1, group, 2000, s);
        d.Observe(true, 1, group, 4000, s);
        d.Deliver(false, s, [tab], tab);
        Assert.Equal(SendChannel.Ls1, tab.LastSendChannel);
    }

    [Fact]
    public void DeferringFcMembershipOnlyRelaxesTheMissingFcTagCheck()
    {
        var visit = new DeliveryContext(1, Party with { InParty = false, DeferFcCheck = true }, false);
        Assert.Null(visit.Refusal("/fc hello"));
        Assert.NotNull(visit.Refusal("/p hello"));
        Assert.NotNull(visit.Refusal("/dice al 20"));
        Assert.NotNull((visit with { Revision = 0 }).Refusal("/fc hello"));
        var loading = visit with { Group = visit.Group with { Ready = false } };
        Assert.False(loading.Group.CanUse(SendChannel.FreeCompany));
        Assert.NotNull(loading.Refusal("/fc hello"));
        Assert.True((Party with { HasFreeCompany = true }).CanAutoSelect(SendChannel.FreeCompany));
    }

    [Fact]
    public void DesktopSeesNewChannelEvenWhenTabListDidNotChange()
    {
        var tab = new TabDefinition { Channels = [ChatChannel.Say, ChatChannel.CrossParty], LastSendChannel = SendChannel.Say };
        var store = new ChatStore(1000, [tab]);
        var picker = new DesktopTabPicker(tab.Id);
        picker.Read(store.TabsSnapshot(), 0, false);
        tab.LastSendChannel = SendChannel.Party;
        store.SyncSendChannels([tab]);
        Assert.False(picker.Read(store.TabsSnapshot(), 2000, false));
        var t = picker.Shown!;
        Assert.Equal(SendChannel.Party, DesktopChannels.ForTab(t.Channels, t.TellPartner, t.LastSendChannel)?.Channel);
    }

    [Fact]
    public void ChooseAmbiguousLabelsByIdentityOnly()
    {
        var index = new CompletionIndex([new(71, 0, "One", "A"), new(2, 20, "One", "B")]);
        var chosen = new PendingAutoTranslate(CompletionIndex.FormatToken("One"), 71, 0, "One");
        Assert.Null(index.Find("One"));
        Assert.True(index.Contains(chosen));
        Assert.False(index.Contains(chosen with { Group = 2 }));
        Assert.False(index.Contains(chosen with { DisplayText = "Two" }));
        Assert.False(index.Contains(chosen with { Token = "One" }));
        Assert.False(CompletionIndex.Empty.Contains(chosen));
        var line = OutgoingBuilder.Build(chosen.Token, SendChannel.Party, null, null, [chosen, chosen with { Group = 2, Key = 20 }]);
        Assert.Equal(SendRejectReason.AmbiguousLink, line.Reject);
    }

    [Fact]
    public void HistoryKeepsTheChosenPhraseItemAndDraft()
    {
        var item = new PendingItemLink("[item]", 42, true, "Item");
        var phrase = new PendingAutoTranslate(CompletionIndex.FormatToken("One"), 2, 20, "One");
        var h = new InputHistory();
        var sent = "/t Test Sender@Lich " + phrase.Token;
        h.Add(sent, null, [phrase]);
        Assert.Equal(sent, h.Older(item.Token, [item]));
        var items = new List<PendingItemLink>();
        var phrases = new List<PendingAutoTranslate>();
        h.RestoreLinks(items, phrases);
        Assert.Equal(phrase, Assert.Single(phrases));
        Assert.Empty(items);
        Assert.Equal(item.Token, h.Newer());
        h.RestoreLinks(items, phrases);
        Assert.Equal(item, Assert.Single(items));
        Assert.Empty(phrases);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(500001, false, false)]
    [InlineData(1000001, true, false)]
    [InlineData(2000001, true, false)]
    [InlineData(7, true, true)]
    [InlineData(7, false, true)]
    [InlineData(7, true, false)]
    public void NonexistentVariantsFail(uint id, bool hq, bool collect) =>
        Assert.Null(PendingItemLink.FromRow(id, "Item", hq, collect, false, false, false));

    [Fact]
    public void AlwaysCollectibleRequiresCollectibleAndEventItemsRequireOrdinary()
    {
        Assert.Null(PendingItemLink.FromRow(7, "Item", false, false, false, false, true));
        Assert.True(PendingItemLink.FromRow(7, "Item", false, true, false, false, true)?.Collectible);
        Assert.NotNull(PendingItemLink.FromRow(2000001, "Event", false, false, false, false, false));
        Assert.Null(PendingItemLink.FromRow(7, "", false, false, false, false, false));
    }

    [Fact]
    public void BothPartsKeepTheirOriginalTellEvenWhenTheSecondLooksLikeACommand()
    {
        var body = new string('a', 478) + " /shout " + new string('b', 140);
        const string address = "Test Sender@Lich";
        var post = AddressedPost.Split(body, SendChannel.Tell, address, [], []);
        Assert.NotNull(post);
        Assert.StartsWith("/t " + address + " ", post.First);
        Assert.StartsWith("/t " + address + " ", post.Next);
        Assert.Contains("/shout", post.Next);
        Assert.Null(AddressedPost.Split(body, SendChannel.Tell, "Test Sender", [], []));
        Assert.Null(AddressedPost.Split("/t " + address + " " + body, SendChannel.Party, "", [], []));
        Assert.Null(AddressedPost.Split(body + " [item]", SendChannel.Party, "", [new("[item]", 1, false, "item")], []));
    }

    [Fact]
    public void OnlyTheDisposableOverlayAdapterOwnsAWindowPair()
    {
        foreach (var folder in new[] { "UI", "Shared" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(TestSource.Root(), folder), "*.cs", SearchOption.AllDirectories))
        {
            var source = File.ReadAllText(file);
            if (Path.GetFileName(file) == "OverlayWindow.cs")
            {
                Assert.Contains("public void Dispose() => ImGui.End();", source);
                Assert.Contains("Visible = ImGui.Begin(name, flags)", source);
            }
            else Assert.DoesNotMatch(@"ImGui\.(Begin|End|Push|Pop)[A-Za-z]*\(", source);
        }
    }
}
