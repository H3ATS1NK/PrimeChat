using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PrimeChat.Contracts;
using PrimeChat.Core;
using PrimeChat.Game;
using Xunit;

namespace PrimeChat.Playtests;

public unsafe class BridgeTests : IDisposable
{
    private readonly PlayerActionTarget target = new("Test Sender", 56);
    private readonly IPartyList party = [];
    private readonly IPlayerCharacter original = new(new("Other Player"), new(56), 90, 0, true);
    public BridgeTests()
    {
        Fake.Reset();
        Svc.Targets.Target = original; // One setup write. Count even temporary target changes after this.
        AgentHUD.Current = Fake.New<AgentHUD>();
    }

    public void Dispose()
    {
        Fake.Reset();
        Assert.Equal(0, Utf8String.Alive);
    }

    private IPlayerCharacter Nearby(uint world = 56, bool targetable = true, ulong content = 321)
    {
        var actor = Fake.New<Character>();
        actor->ContentId = content;
        var player = new IPlayerCharacter(new(target.Name), new(world), 123, (nint)actor, targetable);
        Svc.Objects.Add(player);
        return player;
    }

    [Theory]
    [InlineData(PlayerAction.Examine)]
    [InlineData(PlayerAction.Plate)]
    [InlineData(PlayerAction.Menu)]
    [InlineData(PlayerAction.Target)]
    [InlineData(PlayerAction.SearchInfo)]
    [InlineData(PlayerAction.Invite)]
    public void ClickDispatchesExactlyOneActionForRightWorld(PlayerAction action)
    {
        Nearby(world: 36, content: 222);
        var right = Nearby();
        Assert.Null(PlayerActions.Run(action, target, party));
        Assert.Same(action == PlayerAction.Target ? right : original, Svc.Targets.Target);
        Assert.Equal(action == PlayerAction.Target ? 2 : 1, Svc.Targets.TargetWrites);
        if (action == PlayerAction.Target) Assert.Empty(Fake.Calls);
        else Assert.Equal(action switch
        {
            PlayerAction.Menu => $"menu:{right.Address}",
            PlayerAction.Plate => $"plate:{right.Address}",
            PlayerAction.Examine => "inspect:123",
            PlayerAction.SearchInfo => "detail:321",
            PlayerAction.Invite => "invite:0:Test Sender:56",
            _ => throw new ArgumentOutOfRangeException()
        }, Assert.Single(Fake.Calls));
    }

    [Theory]
    [InlineData("wrong world")]
    [InlineData("untargetable")]
    [InlineData("duplicate")]
    [InlineData("missing HUD")]
    [InlineData("zero address")]
    [InlineData("absent")]
    public void InvalidMenuContextProducesNoAction(string cause)
    {
        switch (cause)
        {
            case "wrong world": Nearby(36); break;
            case "untargetable": Nearby(targetable: false); break;
            case "duplicate": Nearby(); Nearby(); break;
            case "missing HUD": Nearby(); Fake.MissingAgent = true; break;
            case "zero address": Svc.Objects.Add(original with { Name = new(target.Name) }); break;
        }
        Assert.NotNull(PlayerActions.Run(PlayerAction.Menu, target, party));
        Assert.Same(original, Svc.Targets.Target);
        Assert.Equal(1, Svc.Targets.TargetWrites);
        Assert.Empty(Fake.Calls);
    }

    [Fact]
    public void SearchRequiresCharacterContentId()
    {
        Nearby(content: 0);
        Assert.NotNull(PlayerActions.Run(PlayerAction.SearchInfo, target, party));
        Assert.Empty(Fake.Calls);
    }

    [Theory]
    [InlineData(2, 20, 42, true, true)]
    [InlineData(2, 42, 42, true, false)]
    [InlineData(1, 20, 42, true, false)]
    [InlineData(2, 20, 42, false, false)]
    [InlineData(11, 20, 42, true, false)]
    [InlineData(-1, 20, 42, true, false)]
    public void DistantMemberUsesOnlyUniqueVisibleHudSlot(short count, uint first, uint second, bool visible, bool ok)
    {
        party.Add(new(new(target.Name), new(56), 42));
        party.Add(new(new(target.Name), new(36), 20));
        var addon = Fake.New<AtkUnitBase>();
        addon->IsVisible = visible;
        addon->Id = 99;
        Svc.GameGui.PartyList = (nint)addon;
        var hud = AgentHUD.Current;
        hud->PartyMemberCount = count;
        hud->PartyMembers[0].EntityId = first;
        hud->PartyMembers[1].EntityId = second;
        var error = PlayerActions.Run(PlayerAction.Menu, target, party);
        Assert.Equal(ok, error == null);
        if (ok) Assert.Equal("party:99:1", Assert.Single(Fake.Calls));
        else Assert.Empty(Fake.Calls);
        Assert.Same(original, Svc.Targets.Target);
        Assert.Equal(1, Svc.Targets.TargetWrites);
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(0xE0000000u, false)]
    [InlineData(42u, true)]
    public void RefuseAmbiguousOrInvalidPartyIdentityEvenWhenHudMatches(uint entity, bool duplicate)
    {
        party.Add(new(new(target.Name), new(56), entity));
        if (duplicate) party.Add(new(new(target.Name), new(56), 17));
        var addon = Fake.New<AtkUnitBase>();
        addon->IsVisible = true;
        addon->Id = 99;
        Svc.GameGui.PartyList = (nint)addon;
        AgentHUD.Current->PartyMemberCount = 1;
        AgentHUD.Current->PartyMembers[0].EntityId = entity;
        Assert.NotNull(PlayerActions.Run(PlayerAction.Menu, target, party));
        Assert.Empty(Fake.Calls);
        Assert.Equal(1, Svc.Targets.TargetWrites);
    }

    [Fact]
    public void AvailabilityChangesImmediatelyDuringTransitions()
    {
        Assert.True(PlayerActions.AvailableNow());
        Svc.ClientState.IsPvP = true;
        Assert.False(PlayerActions.AvailableNow());
        Svc.ClientState.IsPvP = false;
        foreach (var flag in Enum.GetValues<ConditionFlag>())
        {
            Svc.Condition[flag] = true;
            // The native menu stays available inside a duty, but not during an area transition.
            var transitioning = flag is ConditionFlag.BetweenAreas or ConditionFlag.BetweenAreas51;
            Assert.Equal(!transitioning, PlayerActions.AvailableNow());
            Svc.Condition[flag] = false;
        }
        Svc.PlayerState.IsLoaded = false;
        Assert.False(PlayerActions.AvailableNow());
        Svc.PlayerState.IsLoaded = true;
        Svc.ClientState.IsLoggedIn = false;
        Assert.False(PlayerActions.AvailableNow());
    }

    private static DeliveryChecks Checks() => new(
        (id, hq, collect) => id == 42 && hq != collect ? new PendingItemLink("[item]", id, hq, "Item", collect) : null,
        phrase => phrase == new PendingAutoTranslate("[hello]", 2, 201, "Hello"),
        world => world == "Lich", ["<item>", "<quest>"], ["<flag>"], () => null)
    {
        Context = new(1, new GroupFacts(true, DutyKind.OneParty, true, false, true), false),
    };

    private static OutgoingLine Input(string text = "hello") => OutgoingBuilder.Build(text, SendChannel.Party, null, null);

    [Theory]
    [InlineData("hello", SendChannel.FreeCompany, "/fc hello")]
    [InlineData("/fc hello", SendChannel.Party, "/fc hello")]
    [InlineData("/freecompany hello", SendChannel.Party, "/freecompany hello")]
    [InlineData("/dice 20", SendChannel.FreeCompany, "/dice fc 20")]
    public void WandererCanSendToFcAfterPartyDisbands(string text, SendChannel channel, string expected)
    {
        var player = Fake.New<Character>(); // The FC tag is blank during this World Visit.
        player->WorldVisit = true;
        Svc.Objects.LocalPlayer = new(new("Local Player"), new(56), 42, (nint)player, true);
        Svc.ClientState.TerritoryType = 100;
        var watch = new GroupWatch();
        var checks = Checks();
        var sender = new ChatSender(checks);
        Svc.Party = (2, false);
        checks.Context = new(1, watch.Read(true), false);
        Assert.True(sender.Send(Input("before disband"), 1).Ok);

        Svc.Party = default;
        var visiting = watch.Read(true);
        checks.Context = new(2, visiting, false);
        sender.Drain(); // Drop the queued party line. A second attempt must also stay private.
        Assert.Equal(SendStatus.Refused, sender.Send(Input("too late"), 2).Status);
        Assert.Empty(Fake.Calls);
        Assert.False(visiting.HasFreeCompany);
        Assert.Equal(Placement.OutsideNoFc, AutoChannel.Place(visiting));

        var line = OutgoingBuilder.Prepare(text, channel, null, null, null, null);
        var result = sender.Send(line, 3);
        Assert.True(result.Ok, result.Message);
        sender.Drain();
        sender.Drain();
        Assert.Equal(expected, Assert.Single(Fake.Calls));
    }

    [Fact]
    public void WorldVisitPermissionEndsWhenTravelChanges()
    {
        var player = Fake.New<Character>();
        player->WorldVisit = true;
        Svc.Objects.LocalPlayer = new(new("Local Player"), new(56), 42, (nint)player, true);
        Svc.ClientState.TerritoryType = 100;
        var watch = new GroupWatch();
        var checks = Checks();
        var sender = new ChatSender(checks);
        var line = OutgoingBuilder.Prepare("hello", SendChannel.FreeCompany, null, null, null, null);
        checks.Context = new(1, watch.Read(true), false);
        Assert.True(sender.Send(line, 1).Ok);
        Svc.Condition[ConditionFlag.BetweenAreas] = true;
        checks.Context = new(2, watch.Read(true), false);
        sender.Drain();
        Assert.Equal(SendStatus.Refused, sender.Send(line, 2).Status);

        Svc.Condition[ConditionFlag.BetweenAreas] = false;
        player->WorldVisit = false; // No FC tag and no World Visit, including Data Center Travel.
        checks.Context = new(3, watch.Read(true), false);
        Assert.Equal(SendStatus.Refused, sender.Send(line, 3).Status);
        sender.Drain();
        Assert.Empty(Fake.Calls);
        player->FreeCompanyTag[0] = 65;
        checks.Context = new(4, watch.Read(true), false);
        Assert.True(sender.Send(line, 4).Ok);
        sender.Drain();
        Assert.Equal("/fc hello", Assert.Single(Fake.Calls));
    }

    [Theory]
    [InlineData("/dice", "/dice fc")]
    [InlineData("/dice 20", "/dice fc 20")]
    [InlineData("/dice l1 20", "/dice l1 20")]
    public void DiceSendsOneExplicitCommandWithoutSwitchingNativeChat(string typed, string expected)
    {
        var sender = new ChatSender(Checks());
        var tab = TabPresets.Create(TabPresets.FreeCompany);
        var route = FocusedCommand.Resolve(typed, SendChannel.Ls1, null, tab, SendChannel.Ls1, SendChannel.Cwls1);
        Assert.Null(route.Error);
        var line = OutgoingBuilder.Prepare(route.Text, route.Channel, route.Target, null, null, null);
        Assert.True(sender.Send(line, 12).Ok);
        sender.Drain();
        sender.Drain();
        Assert.Equal(expected, Assert.Single(Fake.Calls));
    }

    [Fact]
    public void SenderRejectsSecondPressAndDoesNotRetry()
    {
        var sender = new ChatSender(Checks());
        var replies = new List<bool>();
        Assert.True(sender.Send(Input("Grüße 世界"), 12, (ok, _) => replies.Add(ok)).Ok);
        Assert.Empty(Fake.Calls);
        Assert.Equal(SendStatus.RateLimited, sender.Send(Input(), 13).Status);
        sender.Drain();
        Assert.Equal(SendStatus.RateLimited, sender.Send(Input(), 12).Status);
        sender.Drain();
        Assert.True(Assert.Single(replies));
        Assert.Equal("/p Grüße 世界", Assert.Single(Fake.Calls));
    }

    [Theory]
    [InlineData("logout")]
    [InlineData("unload")]
    [InlineData("no UI")]
    [InlineData("failure after handoff")]
    public void FailedSendCompletesOnceAndNeverReplays(string cause)
    {
        var sender = new ChatSender(Checks());
        var replies = new List<bool>();
        Assert.True(sender.Send(Input(), 0, (ok, _) => replies.Add(ok)).Ok);
        switch (cause)
        {
            case "logout": Svc.ClientState.IsLoggedIn = false; break;
            case "unload": sender.Clear(); break;
            case "no UI": Fake.MissingAgent = true; break;
            case "failure after handoff": Fake.FailAfterSend = true; break;
        }
        sender.Drain();
        Svc.ClientState.IsLoggedIn = true;
        Fake.MissingAgent = Fake.FailAfterSend = false;
        sender.Drain();
        Assert.False(Assert.Single(replies));
        Assert.Equal(cause == "failure after handoff" ? 1 : 0, Fake.Calls.Count);
    }

    [Fact]
    public void RejectsChangedAndOversizedInputBeforeQueueing()
    {
        var sender = new ChatSender(Checks());
        Fake.AlterText = true;
        Assert.Equal(SendStatus.Refused, sender.Send(Input(), 1).Status);
        Fake.AlterText = false;
        Assert.Equal(SendRejectReason.TooLong, sender.Send(Input(new string('界', 200)), 2).Reason);
        sender.Drain();
        Assert.Empty(Fake.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InvalidationBetweenConfirmationAndHandoffNeverReplays(bool reply)
    {
        var checks = Checks();
        var sender = new ChatSender(checks);
        var results = new List<string>();
        var draft = Input(reply ? "/reply private" : "private");
        Assert.True(sender.Send(draft, 1, (ok, message) => results.Add(message)).Ok);
        var initial = checks.Context;
        checks.Context = reply ? initial with { LastReply = 42 } : initial with { Revision = 2 };
        sender.Drain();
        checks.Context = initial;
        sender.Drain();
        Assert.Equal(DeliveryContext.Changed, Assert.Single(results));
        Assert.Empty(Fake.Calls);
    }

    [Fact]
    public void RecheckFlagEvenWhenThePartyAndTerritoryDidNotChange()
    {
        MapPin? pin = new MapPin(1, 2, 3, 4);
        var checks = new DeliveryChecks((_, _, _) => null, _ => false, _ => false, [], ["<flag>"], () => pin)
            { Context = Checks().Context };
        var sender = new ChatSender(checks);
        Assert.True(sender.Send(Input("<flag>") with { Pin = pin }, 1).Ok);
        pin = new MapPin(1, 2, 3, 5);
        sender.Drain();
        sender.Drain();
        Assert.Empty(Fake.Calls);
    }

    [Theory]
    [InlineData("/t Test Sender@Unknown private")]
    [InlineData("/dice al 20")]
    [InlineData("/a hello")]
    [InlineData("<quest>")]
    [InlineData("<item>")]
    [InlineData("<flag>")]
    public void InvalidContextNeverReachesGame(string text)
    {
        var sender = new ChatSender(Checks());
        Assert.Equal(SendStatus.Refused, sender.Send(Input(text), 1).Status);
        sender.Drain();
        Assert.Empty(Fake.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EncodableButUnverifiedPayloadIsRejected(bool item)
    {
        var line = item
            ? OutgoingBuilder.Build("[item]", SendChannel.Party, null, [new("[item]", 43, true, "Item")])
            : OutgoingBuilder.Build("[hello]", SendChannel.Party, null, null, [new("[hello]", 2, 202, "Hello")]);
        Assert.True(line.Ok);
        var sender = new ChatSender(Checks());
        Assert.Equal(SendStatus.Refused, sender.Send(line, 1).Status);
        sender.Drain();
        Assert.Empty(Fake.Calls);
    }

    [Fact]
    public void CollectibleIsNotSentAsAnOrdinaryItem()
    {
        var sender = new ChatSender(Checks());
        var line = OutgoingBuilder.Build("[item]", SendChannel.Party, null, [new("[item]", 42, false, "Item", true)]);
        Assert.True(sender.Send(line, 1).Ok);
        sender.Drain();
        Assert.Equal("/p [item:42:Collectible]", Assert.Single(Fake.Calls));
    }

    [Fact]
    public void SendKeepsItemAndPhraseOrder()
    {
        var sender = new ChatSender(Checks());
        var line = OutgoingBuilder.Build("see [item] then [hello]", SendChannel.Party, null,
            [new PendingItemLink("[item]", 42, true, "Item")], [new PendingAutoTranslate("[hello]", 2, 201, "Hello")]);
        Assert.True(sender.Send(line, 1).Ok);
        sender.Drain();
        Assert.Equal("/p see [item:42:Hq] then [phrase:2:201]", Assert.Single(Fake.Calls));
    }
}
