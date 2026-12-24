using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using PrimeChat.Core;
using PrimeChat.Game;
using Xunit;

namespace PrimeChat.Playtests;

public unsafe class WorldTests : IDisposable
{
    public WorldTests() => Fake.Reset();

    public void Dispose()
    {
        try { Assert.Empty(Fake.Warnings); }
        finally { Fake.Reset(); }
    }

    private static AtkUnitBase* Addon(string name, bool visible)
    {
        var ptr = Fake.New<AtkUnitBase>();
        ptr->IsVisible = visible;
        Svc.GameGui.Addons[name] = (nint)ptr;
        return ptr;
    }

    [Theory]
    [InlineData("unload")]
    [InlineData("logout")]
    [InlineData("setting off")]
    [InlineData("window closed")]
    public void OnlyRestorePanelsHiddenByPrimeChat(string reason)
    {
        var hider = new NativeChatHider();
        hider.Start();
        hider.Start();
        Assert.Equal(20, Svc.AddonLifecycle.Count);
        var names = NativeChatHider.Names;
        for (int i = 0; i < names.Length; i++) Addon(names[i], i != 2);
        hider.Update(true);
        foreach (var name in names) Assert.False(((AtkUnitBase*)Svc.GameGui.Addons[name])->IsVisible);
        if (reason == "unload") hider.Dispose();
        else if (reason == "logout") hider.RestoreAll(reason);
        else hider.Update(false, reason);
        Assert.False(hider.Hiding);
        for (int i = 0; i < names.Length; i++)
        {
            var name = names[i];
            Svc.AddonLifecycle.Raise(AddonEvent.PostUpdate, name);
            Assert.Equal(i != 2, ((AtkUnitBase*)Svc.GameGui.Addons[name])->IsVisible);
            Assert.False(hider.IsHiddenByUs(name));
        }
        hider.Dispose();
        Assert.Equal(0, Svc.AddonLifecycle.Count);
        Assert.Equal(1, hider.Restores);
        Assert.Equal(reason, hider.LastRestoreReason);
    }

    [Fact]
    public void HudRebuildForgetsOldPanelsAndRestoresNewlyShownOnes()
    {
        const string log = "ChatLog", panel = "ChatLogPanel_1";
        var hider = new NativeChatHider();
        var first = Addon(log, true);
        Addon(panel, true);
        hider.Start();
        hider.Update(true);
        foreach (var name in new[] { log, panel }) Svc.AddonLifecycle.Raise(AddonEvent.PreFinalize, name);
        var next = Addon(log, true);
        var independent = Addon(panel, false);
        foreach (var evt in new[] { AddonEvent.PostSetup, AddonEvent.PostShow, AddonEvent.PostUpdate })
        {
            next->IsVisible = true;
            Svc.AddonLifecycle.Raise(evt, log);
            Assert.False(next->IsVisible);
        }
        Assert.Equal(3, hider.Stats[log].ByEvent);
        hider.Dispose();
        Assert.False(first->IsVisible);
        Assert.True(next->IsVisible);
        Assert.False(independent->IsVisible);
    }

    [Theory]
    [InlineData(1, "hello", "/fc hello")]
    [InlineData(3, "/freecompany hello", "/freecompany hello")]
    [InlineData(3, "/dice 20", "/dice fc 20")]
    [InlineData(0, "/fc hello", "/fc hello")]
    public void MissingRaidTagDoesNotBlockOrRedirectFc(int parties, string text, string expected)
    {
        var player = Fake.New<Character>();
        Svc.Objects.LocalPlayer = new(new("Local Player"), new(56), 42, (nint)player, true);
        Svc.ClientState.TerritoryType = 200;
        Svc.Party = (8, parties > 1);
        if (parties == 0) Svc.Condition[ConditionFlag.BoundByDuty] = true; // No duty row yet.
        else
        {
            Svc.Data.GetExcelSheet<TerritoryType>().Add(new(200, new(90)));
            Svc.Data.GetExcelSheet<ContentFinderCondition>().Add(new(90, new(200), new(5), new(22), new("Test raid")));
            Svc.Data.GetExcelSheet<ContentMemberType>().Add(new(22, 8, parties));
        }

        var watch = new GroupWatch();
        var raid = watch.Read(true);
        Assert.False(raid.CanAutoSelect(SendChannel.FreeCompany));
        var checks = new DeliveryChecks((_, _, _) => null, _ => false, _ => false, [], [], () => null)
            { Context = new(1, raid, false) };
        var sender = new ChatSender(checks);
        var line = OutgoingBuilder.Prepare(text, SendChannel.FreeCompany, null, null, null, null);
        var result = sender.Send(line, 1);
        Assert.True(result.Ok, result.Message);
        sender.Drain();
        sender.Drain();
        Assert.Equal(expected, Assert.Single(Fake.Calls));

        player->Traveler = true;
        Assert.False(watch.Read(true).CanUse(SendChannel.FreeCompany));
        player->Traveler = false;
        player->Voyager = true;
        Assert.False(watch.Read(true).CanUse(SendChannel.FreeCompany));
        player->Voyager = false;
        Svc.Condition[ConditionFlag.BoundByDuty] = false;
        Svc.ClientState.TerritoryType = 100;
        Assert.False(watch.Read(true).CanUse(SendChannel.FreeCompany));
    }

    [Theory]
    [InlineData(1, Placement.Party, false)]
    [InlineData(3, Placement.Alliance, true)]
    public void ZoningIntoDutyAndLeavingWithStaleDutyId(int partyCount, Placement expected, bool alliance)
    {
        var watch = new GroupWatch();
        var gm = GameMain.Current = Fake.New<GameMain>();
        var ch = Fake.New<Character>();
        ch->FreeCompanyTag[0] = 65;
        Svc.Objects.LocalPlayer = new(new("Local Player"), new(56), 42, (nint)ch, true);
        Svc.Data.GetExcelSheet<TerritoryType>().AddRange([new(100, new(0)), new(200, new(90))]);
        Svc.Data.GetExcelSheet<ContentFinderCondition>().Add(new(90, new(200), new(2), new(22), new("Test duty")));
        Svc.Data.GetExcelSheet<ContentMemberType>().Add(new(22, 8, partyCount));
        Svc.ClientState.TerritoryType = 100;
        Assert.Equal(Placement.Outside, AutoChannel.Place(watch.Read(true)));
        Svc.Condition[ConditionFlag.BetweenAreas] = true;
        Svc.ClientState.TerritoryType = 200;
        gm->CurrentContentFinderConditionId = 90;
        Assert.Equal(Placement.Unknown, AutoChannel.Place(watch.Read(true)));
        Assert.False(watch.DutyReady);
        Assert.False(PlayerActions.AvailableNow());

        Svc.Condition[ConditionFlag.BetweenAreas] = false;
        Svc.Party = (8, alliance);
        Assert.Equal(expected, AutoChannel.Place(watch.Read(true)));
        Assert.Equal(90u, watch.DutyId);
        Assert.True(PlayerActions.AvailableNow());
        Svc.ClientState.IsPvP = true;
        Assert.Equal(Placement.Hold, AutoChannel.Place(watch.Read(true)));
        Assert.False(PlayerActions.AvailableNow());

        Svc.ClientState.IsPvP = false;
        Svc.ClientState.TerritoryType = 100;
        Assert.Equal(Placement.Outside, AutoChannel.Place(watch.Read(true)));
        Assert.Equal(0u, watch.DutyId);
        Assert.False(watch.Read(false).Ready);
    }
}
