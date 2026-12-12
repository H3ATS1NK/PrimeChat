// 2026-12-12 a player: there should be a toggle between Prime Chat's and the game's item link hover, "since vanilla offers
// more info + handles plugins, like the pricing one". Core/GameItemTip.cs.
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class ItemHoverTests
{
    // ---- the setting

    [Fact]
    public void Setting_DefaultsToTheGameTooltip_AndSurvivesSaveAndLoad()
    {
        Assert.Equal(ItemHoverStyle.GameTooltip, new ChatSettings().ItemLinkHover);
        var s = new ChatSettings { ItemLinkHover = ItemHoverStyle.PrimeChat };
        var back = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(s))!;
        Assert.Equal(ItemHoverStyle.PrimeChat, back.ItemLinkHover);
        // an old config without it gets the default
        var old = JsonConvert.DeserializeObject<ChatSettings>("{}")!;
        Assert.Equal(ItemHoverStyle.GameTooltip, old.ItemLinkHover);
    }

    [Fact]
    public void Setting_UnknownValueIsRepaired()
    {
        var s = JsonConvert.DeserializeObject<ChatSettings>("{\"ItemLinkHover\": 9}")!;
        Assert.Equal(ItemHoverStyle.GameTooltip, s.ItemLinkHover);
    }

    // ---- the game's id for a link (Dalamud ItemKind offsets)

    [Theory]
    [InlineData(5057u, false, false, 5057u)]
    [InlineData(5057u, true, false, 1_005_057u)]
    [InlineData(5057u, false, true, 505_057u)]
    [InlineData(2_000_123u, false, false, 2_000_123u)] // key item: its own id
    [InlineData(0u, true, false, 0u)]
    [InlineData(600_000u, false, false, 0u)] // not a base id: never guessed
    public void RawId_MatchesTheGamesChatId(uint id, bool hq, bool collectible, uint raw)
        => Assert.Equal(raw, GameItemTip.RawId(id, hq, collectible));

    [Fact]
    public void KeyItems_AreTheEventItemRange()
    {
        Assert.True(GameItemTip.IsKeyItem(2_000_001));
        Assert.False(GameItemTip.IsKeyItem(1_005_057));
    }

    // ---- open, keep, close

    [Fact]
    public void Hover_OpensOnce_KeepsWhileHovered_ClosesAfterTheHoverEnds()
    {
        var g = new GameItemTipGate();
        var h = g.Hover(5057, 1, canUse: true);
        Assert.Equal(TipStep.Open, h.Step);
        Assert.False(h.DrawOwn);
        Assert.Equal(TipStep.None, g.Tick(2, shown: true));
        Assert.True(g.IsShown);
        for (var f = 2; f < 20; f++)
        {
            var again = g.Hover(5057, f, true);
            Assert.Equal(TipStep.None, again.Step); // opened once, not every frame
            Assert.False(again.DrawOwn);
            Assert.Equal(TipStep.None, g.Tick(f + 1, true));
        }
        // the mouse leaves: one update later it is still open (the draw comes after the update), the next one closes it
        Assert.Equal(TipStep.None, g.Tick(20, true));
        Assert.Equal(TipStep.Close, g.Tick(21, true));
        Assert.True(g.IsIdle);
        Assert.Equal(TipStep.None, g.Tick(22, false));
    }

    [Fact]
    public void Hover_AnotherItem_OpensForIt()
    {
        var g = new GameItemTipGate();
        g.Hover(5057, 1, true);
        g.Tick(2, true);
        var h = g.Hover(1_005_058, 2, true);
        Assert.Equal(TipStep.Open, h.Step);
        Assert.Equal(1_005_058u, g.OpenId);
    }

    [Fact]
    public void PrimeChatsCard_WhenTheGameTooltipCannotBeUsed_AndAnOpenOneCloses()
    {
        var g = new GameItemTipGate();
        var off = g.Hover(5057, 1, canUse: false);
        Assert.Equal(TipStep.None, off.Step);
        Assert.True(off.DrawOwn);
        g.Hover(5057, 2, true);
        g.Tick(3, true);
        // the window moved out of the game, or the setting changed, while hovering
        var now = g.Hover(5057, 3, canUse: false);
        Assert.Equal(TipStep.Close, now.Step);
        Assert.True(now.DrawOwn);
        Assert.False(g.IsOpen);
    }

    [Fact]
    public void NoItem_IsPrimeChatsCard()
    {
        var g = new GameItemTipGate();
        var h = g.Hover(0, 1, true);
        Assert.True(h.DrawOwn);
        Assert.Equal(TipStep.None, h.Step);
    }

    // ---- measured: shown or not

    [Fact]
    public void NotShownInTime_PrimeChatsCardForThatHover()
    {
        var g = new GameItemTipGate();
        g.Hover(5057, 1, true);
        TipStep step = TipStep.None;
        var f = 1;
        while (step == TipStep.None && f < 1 + GameItemTipGate.ConfirmFrames + 2)
        {
            g.Hover(5057, f, true);
            step = g.Tick(++f, shown: false);
        }
        Assert.Equal(TipStep.Close, step); // what was asked is closed again
        Assert.Equal(1 + GameItemTipGate.ConfirmFrames, f);
        var h = g.Hover(5057, f, true);
        Assert.True(h.DrawOwn); // the rest of this hover: Prime Chat's card, no new try
        Assert.Equal(TipStep.None, h.Step);
        Assert.False(g.Broken);
        // a new hover tries the game again
        g.Tick(f + 5, false);
        Assert.Equal(TipStep.Open, g.Hover(5057, f + 6, true).Step);
    }

    [Fact]
    public void NotShownThreeTimesInARow_GivesUpForTheSession()
    {
        var g = new GameItemTipGate();
        long f = 0;
        for (var miss = 0; miss < GameItemTipGate.MaxMisses; miss++)
        {
            Assert.Equal(TipStep.Open, g.Hover(5057, ++f, true).Step);
            for (var k = 0; k < GameItemTipGate.ConfirmFrames; k++) { g.Hover(5057, f, true); g.Tick(++f, false); }
            f += 5;
            g.Tick(f, false); // hover ended
        }
        Assert.True(g.Broken);
        Assert.Equal(GameItemTipGate.MaxMisses, g.TotalMisses);
        var h = g.Hover(5057, ++f, true);
        Assert.True(h.DrawOwn);
        Assert.Equal(TipStep.None, h.Step);
    }

    [Fact]
    public void AShownTooltip_ResetsTheMissCount()
    {
        var g = new GameItemTipGate();
        long f = 0;
        for (var round = 0; round < 5; round++)
        {
            // miss, then show: never three misses in a row
            g.Hover(5057, ++f, true);
            for (var k = 0; k < GameItemTipGate.ConfirmFrames; k++) { g.Hover(5057, f, true); g.Tick(++f, false); }
            f += 5; g.Tick(f, false);
            g.Hover(5058, ++f, true);
            g.Tick(++f, true);
            f += 5; g.Tick(f, true);
        }
        Assert.False(g.Broken);
    }

    [Fact]
    public void TheGameClosesItWhileHovered_PrimeChatsCardTakesOver_NotAMiss()
    {
        var g = new GameItemTipGate();
        g.Hover(5057, 1, true);
        g.Tick(2, true);
        g.Hover(5057, 2, true);
        Assert.Equal(TipStep.Close, g.Tick(3, shown: false));
        Assert.True(g.Hover(5057, 3, true).DrawOwn);
        Assert.Equal(0, g.TotalMisses);
    }

    [Fact]
    public void AFailedGameCall_GivesUpAndClosesWhatIsOpen()
    {
        var g = new GameItemTipGate();
        g.Hover(5057, 1, true);
        Assert.Equal(TipStep.Close, g.Fail());
        Assert.True(g.Broken);
        Assert.True(g.Hover(5057, 2, true).DrawOwn);
    }

    [Fact]
    public void Reset_ClosesOnlyWhatIsOpen()
    {
        var g = new GameItemTipGate();
        Assert.Equal(TipStep.None, g.Reset());
        g.Hover(5057, 1, true);
        Assert.Equal(TipStep.Close, g.Reset());
        Assert.Equal(TipStep.None, g.Reset());
    }

    // ---- where it goes

    private static readonly HudRect Chat = new(20, 600, 700, 400); // left half of a 1920x1080 screen
    private static readonly HudRect Link = new(120, 820, 90, 20);

    [Fact]
    public void Place_ATooltipClearOfPrimeChat_StaysWhereTheGamePutIt()
    {
        var tip = new HudRect(900, 300, 360, 420);
        Assert.Null(GameItemTip.Place(tip, Chat, Link, 1920, 1080, fromPad: false));
    }

    [Fact]
    public void Place_UnderPrimeChat_GoesBesideIt_LevelWithTheLink()
    {
        var tip = new HudRect(130, 500, 360, 420);
        var at = GameItemTip.Place(tip, Chat, Link, 1920, 1080, false);
        Assert.NotNull(at);
        Assert.Equal(Chat.Right + GameItemTip.Gap, at!.Value.X);
        // level with the link, kept on screen
        Assert.Equal(1080 - GameItemTip.EdgeMargin - 420, at.Value.Y);
        Assert.False(new HudRect(at.Value.X, at.Value.Y, 360, 420).Intersects(Chat));
    }

    [Fact]
    public void Place_PrimeChatOnTheRight_GoesToItsLeft()
    {
        var chat = new HudRect(1200, 100, 700, 400);
        var link = new HudRect(1300, 150, 80, 20);
        var at = GameItemTip.Place(new HudRect(1250, 120, 360, 300), chat, link, 1920, 1080, false);
        Assert.Equal(1200 - GameItemTip.Gap - 360, at!.Value.X);
        Assert.Equal(150, at.Value.Y);
    }

    [Fact]
    public void Place_NoRoomOnThePreferredSide_UsesTheOther()
    {
        // Prime Chat reaching close to the right edge: only its left has room
        var chat = new HudRect(500, 100, 1300, 400);
        var at = GameItemTip.Place(new HudRect(600, 120, 360, 300), chat, new HudRect(600, 200, 80, 20), 1920, 1080, false);
        Assert.Equal(500 - GameItemTip.Gap - 360, at!.Value.X);
    }

    [Fact]
    public void Place_ControllerFocus_AlwaysBesideTheLink()
    {
        // the mouse is elsewhere: the game put it far away, clear of Prime Chat; the controller's link still gets it beside it
        var tip = new HudRect(1400, 50, 360, 420);
        var at = GameItemTip.Place(tip, Chat, new HudRect(120, 610, 90, 20), 1920, 1080, fromPad: true);
        Assert.Equal(Chat.Right + GameItemTip.Gap, at!.Value.X);
        Assert.Equal(610, at.Value.Y);
    }

    [Fact]
    public void Place_AlreadyThere_NoMove()
    {
        var x = Chat.Right + GameItemTip.Gap;
        var tip = new HudRect(x, 610, 360, 420);
        Assert.Null(GameItemTip.Place(tip, Chat, new HudRect(120, 610, 90, 20), 1920, 1080, true));
    }

    [Fact]
    public void Place_UnknownSizes_NoMove()
    {
        Assert.Null(GameItemTip.Place(default, Chat, Link, 1920, 1080, true));
        Assert.Null(GameItemTip.Place(new HudRect(1, 1, 10, 10), default, Link, 1920, 1080, true));
        Assert.Null(GameItemTip.Place(new HudRect(1, 1, 10, 10), Chat, Link, 0, 0, true));
    }
}
