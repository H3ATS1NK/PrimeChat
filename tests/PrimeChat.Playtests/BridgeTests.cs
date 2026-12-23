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
            Assert.False(PlayerActions.AvailableNow());
            Svc.Condition[flag] = false;
        }
        Svc.PlayerState.IsLoaded = false;
        Assert.False(PlayerActions.AvailableNow());
        Svc.PlayerState.IsLoaded = true;
        Svc.ClientState.IsLoggedIn = false;
        Assert.False(PlayerActions.AvailableNow());
    }

    private static OutgoingLine Input(string text = "hello") => OutgoingBuilder.Build(text, SendChannel.Party, null, null);

    [Fact]
    public void DiceSendsOneExplicitCommandWithoutSwitchingNativeChat()
    {
        var sender = new ChatSender();
        var line = OutgoingBuilder.Prepare("/dice 20", SendChannel.FreeCompany, null, null, null, null);
        Assert.True(sender.Send(line, 12).Ok);
        sender.Drain();
        sender.Drain();
        Assert.Equal("/dice fc 20", Assert.Single(Fake.Calls));
    }

    [Fact]
    public void SenderRejectsSecondPressAndDoesNotRetry()
    {
        var sender = new ChatSender();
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
        var sender = new ChatSender();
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
        var sender = new ChatSender();
        Fake.AlterText = true;
        Assert.Equal(SendStatus.Refused, sender.Send(Input(), 1).Status);
        Fake.AlterText = false;
        Assert.Equal(SendRejectReason.TooLong, sender.Send(Input(new string('界', 200)), 2).Reason);
        sender.Drain();
        Assert.Empty(Fake.Calls);
    }

    [Fact]
    public void SendKeepsItemAndPhraseOrder()
    {
        var sender = new ChatSender();
        var line = OutgoingBuilder.Build("see [item] then [hello]", SendChannel.Party, null,
            [new PendingItemLink("[item]", 42, true, "Item")], [new PendingAutoTranslate("[hello]", 2, 201, "Hello")]);
        Assert.True(sender.Send(line, 1).Ok);
        sender.Drain();
        Assert.Equal("/p see [item:42:True] then [phrase:2:201]", Assert.Single(Fake.Calls));
    }
}
