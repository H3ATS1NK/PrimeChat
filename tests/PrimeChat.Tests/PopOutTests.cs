// Pop out: why Dalamud blocks it, and where a pop-out window is placed (Core/PopOut.cs).
using System.Numerics;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class PopOutTests
{
    private static readonly Vector2 Want = new(640, 380);
    private static readonly Vector2 Min = new(360, 160);
    private const float Margin = 24;

    private static MonitorArea Mon(float x, float y, float w, float h, float taskbar = 48) =>
        new(new ScreenRect(new Vector2(x, y), new Vector2(w, h)), new ScreenRect(new Vector2(x, y), new Vector2(w, h - taskbar)));

    private static ScreenRect R(float x, float y, float w, float h) => new(new Vector2(x, y), new Vector2(w, h));

    private static bool Inside(Vector2 pos, Vector2 size, ScreenRect area) =>
        pos.X >= area.Pos.X - 0.01f && pos.Y >= area.Pos.Y - 0.01f
        && pos.X + size.X <= area.Max.X + 0.01f && pos.Y + size.Y <= area.Max.Y + 0.01f;

    // ---- why it is blocked (Dalamud InterfaceManager.RenderDalamudDraw: setting off || full screen || one monitor)

    [Fact]
    public void Why_ViewportsOn_IsNone() =>
        Assert.Equal(PopOutBlock.None, PopOut.Why(true, 1, true));

    [Fact]
    public void Why_OneMonitor_WinsOverEverythingElse()
    {
        Assert.Equal(PopOutBlock.OneMonitor, PopOut.Why(false, 1, false));
        Assert.Equal(PopOutBlock.OneMonitor, PopOut.Why(false, 1, true));
    }

    [Fact]
    public void Why_TwoMonitors_FullScreen_ThenSetting()
    {
        Assert.Equal(PopOutBlock.FullScreen, PopOut.Why(false, 2, true));
        Assert.Equal(PopOutBlock.SettingOff, PopOut.Why(false, 2, false));
        // no monitor list at all: Dalamud would allow viewports, so only the setting (or full screen) can be the cause
        Assert.Equal(PopOutBlock.SettingOff, PopOut.Why(false, 0, false));
    }

    [Fact]
    public void Describe_HasTextForEveryValue()
    {
        foreach (var b in new[] { PopOutBlock.None, PopOutBlock.OneMonitor, PopOutBlock.FullScreen, PopOutBlock.SettingOff })
            Assert.False(string.IsNullOrWhiteSpace(PopOut.Describe(b)));
        foreach (var s in new[] { PopOutSpot.Remembered, PopOutSpot.OtherMonitor, PopOutSpot.BesideGame, PopOutSpot.OverGame })
            Assert.False(string.IsNullOrWhiteSpace(PopOut.Describe(s)));
    }

    // ---- first pop out: another monitor first

    [Fact]
    public void FirstSpot_SecondMonitorToTheRight_CentredThere()
    {
        var mons = new[] { Mon(0, 0, 2560, 1440), Mon(2560, 0, 1920, 1080) };
        var game = R(13, 71, 1395, 1360);
        var (pos, size, spot) = PopOut.FirstSpot(game, Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.OtherMonitor, spot);
        Assert.Equal(Want, size);
        Assert.True(Inside(pos, size, mons[1].Work));
        Assert.Equal(mons[1].Work.Pos.X + (mons[1].Work.Size.X - size.X) / 2, pos.X, 3);
        Assert.Equal(0f, R(pos.X, pos.Y, size.X, size.Y).Overlap(game));
    }

    [Fact]
    public void FirstSpot_SecondMonitorLeftWithNegativeCoordinates()
    {
        var mons = new[] { Mon(0, 0, 1920, 1080), Mon(-1280, 200, 1280, 1024) };
        var (pos, size, spot) = PopOut.FirstSpot(R(0, 0, 1920, 1080), Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.OtherMonitor, spot);
        Assert.True(Inside(pos, size, mons[1].Work));
        Assert.True(pos.X < 0);
    }

    [Fact]
    public void FirstSpot_GameOnSecondMonitor_UsesThePrimary()
    {
        var mons = new[] { Mon(0, 0, 2560, 1440), Mon(2560, 0, 1920, 1080) };
        var (pos, size, spot) = PopOut.FirstSpot(R(2600, 30, 1800, 1000), Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.OtherMonitor, spot);
        Assert.True(Inside(pos, size, mons[0].Work));
    }

    [Fact]
    public void FirstSpot_ThreeMonitors_PicksTheBiggestOtherOne()
    {
        var mons = new[] { Mon(0, 0, 1920, 1080), Mon(1920, 0, 1280, 720), Mon(-2560, 0, 2560, 1440) };
        var (pos, size, spot) = PopOut.FirstSpot(R(0, 0, 1920, 1080), Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.OtherMonitor, spot);
        Assert.True(Inside(pos, size, mons[2].Work));
    }

    [Fact]
    public void FirstSpot_SmallOtherMonitor_ShrinksToFitButNotBelowMin()
    {
        var mons = new[] { Mon(0, 0, 2560, 1440), Mon(2560, 0, 600, 300, taskbar: 0) };
        var (pos, size, _) = PopOut.FirstSpot(R(0, 0, 2560, 1392), new Vector2(900, 700), Min, mons, Margin);
        Assert.Equal(new Vector2(600 - 2 * Margin, 300 - 2 * Margin), size);
        Assert.True(Inside(pos, size, mons[1].Work));
    }

    [Fact]
    public void FirstSpot_OtherMonitorSmallerThanMin_MinSizeTopLeftStaysOn()
    {
        var mons = new[] { Mon(0, 0, 2560, 1440), Mon(2560, 0, 300, 200, taskbar: 0) };
        var (pos, size, spot) = PopOut.FirstSpot(R(0, 0, 2560, 1392), Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.OtherMonitor, spot);
        Assert.Equal(Min, size);
        Assert.Equal(new Vector2(2560, 20), pos); // x: top left wins (too wide); y: still fits, centred
    }

    [Fact]
    public void FirstSpot_GameSpreadOverBothMonitors_GoesBesideItNotUnderIt()
    {
        // the game window reaches 600 px into the second monitor; its middle would be under the game
        var mons = new[] { Mon(0, 0, 2560, 1440), Mon(2560, 0, 1920, 1080) };
        var game = R(800, 50, 2360, 1000);
        var (pos, size, spot) = PopOut.FirstSpot(game, Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.OtherMonitor, spot);
        Assert.True(Inside(pos, size, mons[1].Work));
        Assert.Equal(0f, R(pos.X, pos.Y, size.X, size.Y).Overlap(game));
    }

    [Fact]
    public void FirstSpot_PrefersAnUntouchedMonitorOverABiggerCoveredOne()
    {
        var mons = new[] { Mon(0, 0, 1920, 1080), Mon(1920, 0, 2560, 1440), Mon(-1280, 0, 1280, 1024) };
        var game = R(100, 0, 2200, 1000); // mostly on monitor 0, partly on monitor 1
        var (pos, size, spot) = PopOut.FirstSpot(game, Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.OtherMonitor, spot);
        Assert.True(Inside(pos, size, mons[2].Work));
    }

    [Fact]
    public void Beside_GameNotOnThisWorkArea_UsesTheMiddle()
    {
        var work = R(0, 0, 1920, 1040);
        var game = R(0, 1040, 1920, 40); // only in the taskbar strip
        var b = PopOut.Beside(work, game, Want, Min, Margin);
        Assert.NotNull(b);
        Assert.True(Inside(b!.Value.Pos, b.Value.Size, work));
        Assert.Equal(work.Pos + (work.Size - Want) / 2f, b.Value.Pos);
    }

    [Fact]
    public void Beside_GameHangingOffTheMonitor_StripsStayOnIt()
    {
        var work = R(0, 0, 2560, 1392);
        var game = R(-900, -300, 2000, 1200); // the visible part is (0,0)-(1100,900)
        var b = PopOut.Beside(work, game, Want, Min, Margin);
        Assert.NotNull(b);
        Assert.True(Inside(b!.Value.Pos, b.Value.Size, work));
        Assert.Equal(0f, R(b.Value.Pos.X, b.Value.Pos.Y, b.Value.Size.X, b.Value.Size.Y).Overlap(game));
    }

    // ---- one monitor: beside the game window

    [Fact]
    public void FirstSpot_OneMonitor_WindowedGameOnTheLeft_GoesToTheRightOfIt()
    {
        // maths only: Dalamud blocks pop-out with one monitor today (see PopOut.Why); this is the player's 2026-12-06 layout
        var mons = new[] { Mon(0, 0, 2560, 1440) };
        var game = R(13, 71, 1395, 1360);
        var (pos, size, spot) = PopOut.FirstSpot(game, Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.BesideGame, spot);
        Assert.Equal(Want, size);
        Assert.Equal(game.Max.X + Margin, pos.X, 3);
        Assert.Equal(game.Pos.Y, pos.Y, 3); // level with the game's top
        Assert.True(Inside(pos, size, mons[0].Work));
        Assert.Equal(0f, R(pos.X, pos.Y, size.X, size.Y).Overlap(game));
    }

    [Fact]
    public void FirstSpot_OneMonitor_GameOnTheRight_GoesToTheLeftNextToIt()
    {
        var mons = new[] { Mon(0, 0, 2560, 1440) };
        var game = R(1200, 0, 1360, 1392);
        var (pos, size, spot) = PopOut.FirstSpot(game, Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.BesideGame, spot);
        Assert.Equal(game.Pos.X - Margin - size.X, pos.X, 3);
        Assert.Equal(0f, R(pos.X, pos.Y, size.X, size.Y).Overlap(game));
    }

    [Fact]
    public void FirstSpot_OneMonitor_WideGameAtTheTop_GoesBelow()
    {
        var mons = new[] { Mon(0, 0, 2560, 1440) };
        var game = R(0, 0, 2560, 900);
        var (pos, size, spot) = PopOut.FirstSpot(game, Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.BesideGame, spot);
        Assert.True(pos.Y >= game.Max.Y + Margin - 0.01f);
        Assert.True(Inside(pos, size, mons[0].Work));
    }

    [Fact]
    public void FirstSpot_OneMonitor_TightStrip_ShrinksWindowToFit()
    {
        var mons = new[] { Mon(0, 0, 1920, 1080, taskbar: 40) };
        var game = R(0, 0, 1450, 1040); // 470 px free on the right
        var (pos, size, spot) = PopOut.FirstSpot(game, Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.BesideGame, spot);
        Assert.Equal(470 - 2 * Margin, size.X, 3);
        Assert.Equal(Want.Y, size.Y, 3);
        Assert.Equal(0f, R(pos.X, pos.Y, size.X, size.Y).Overlap(game));
        Assert.True(Inside(pos, size, mons[0].Work));
    }

    [Fact]
    public void FirstSpot_OneMonitor_NoRoomBeside_BottomRightCornerOnScreen()
    {
        var mons = new[] { Mon(0, 0, 1920, 1080, taskbar: 40) };
        var game = R(0, 0, 1920, 1040); // fills the work area
        var (pos, size, spot) = PopOut.FirstSpot(game, Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.OverGame, spot);
        Assert.True(Inside(pos, size, mons[0].Work));
        Assert.Equal(mons[0].Work.Max - new Vector2(Margin) - size, pos);
    }

    [Fact]
    public void FirstSpot_GamePartlyOffScreen_StillOnScreen()
    {
        var mons = new[] { Mon(0, 0, 2560, 1440) };
        var game = R(-300, -50, 1600, 1200);
        var (pos, size, spot) = PopOut.FirstSpot(game, Want, Min, mons, Margin);
        Assert.Equal(PopOutSpot.BesideGame, spot);
        Assert.True(Inside(pos, size, mons[0].Work));
    }

    [Fact]
    public void FirstSpot_NoMonitorList_FallsBackToTheGameCorner()
    {
        var (pos, size, spot) = PopOut.FirstSpot(R(100, 100, 1280, 720), Want, Min, System.Array.Empty<MonitorArea>(), Margin);
        Assert.Equal(PopOutSpot.OverGame, spot);
        Assert.Equal(new Vector2(124, 124), pos);
        Assert.Equal(Want, size);
    }

    [Fact]
    public void FirstSpot_TinyWant_GrowsToMin()
    {
        var mons = new[] { Mon(0, 0, 2560, 1440), Mon(2560, 0, 1920, 1080) };
        var (_, size, _) = PopOut.FirstSpot(R(0, 0, 2560, 1392), new Vector2(10, 10), Min, mons, Margin);
        Assert.Equal(Min, size);
    }

    // ---- remembered spot

    [Fact]
    public void KeepOnScreen_OnAMonitor_Unchanged()
    {
        var mons = new[] { Mon(0, 0, 2560, 1440), Mon(2560, 0, 1920, 1080) };
        var kept = PopOut.KeepOnScreen(new Vector2(2700, 100), Want, Min, mons);
        Assert.NotNull(kept);
        Assert.Equal(new Vector2(2700, 100), kept!.Value.Pos);
        Assert.Equal(Want, kept.Value.Size);
    }

    [Fact]
    public void KeepOnScreen_HangingOffTheEdge_PulledFullyOn()
    {
        var mons = new[] { Mon(0, 0, 1920, 1080, taskbar: 40) };
        var kept = PopOut.KeepOnScreen(new Vector2(1700, 900), Want, Min, mons);
        Assert.NotNull(kept);
        Assert.True(Inside(kept!.Value.Pos, kept.Value.Size, mons[0].Work));
    }

    [Fact]
    public void KeepOnScreen_MonitorGone_IsNull()
    {
        var mons = new[] { Mon(0, 0, 1920, 1080) };
        Assert.Null(PopOut.KeepOnScreen(new Vector2(2700, 100), Want, Min, mons));
    }

    [Fact]
    public void KeepOnScreen_BiggerThanTheMonitor_Shrinks()
    {
        var mons = new[] { Mon(0, 0, 1280, 720, taskbar: 0) };
        var kept = PopOut.KeepOnScreen(new Vector2(-100, -100), new Vector2(2000, 1500), Min, mons);
        Assert.NotNull(kept);
        Assert.Equal(new Vector2(1280, 720), kept!.Value.Size);
        Assert.Equal(Vector2.Zero, kept.Value.Pos);
    }

    [Fact]
    public void Home_IsTheMonitorShowingMostOfTheGame()
    {
        var mons = new[] { Mon(0, 0, 1920, 1080), Mon(1920, 0, 1920, 1080) };
        Assert.Equal(1, PopOut.Home(R(1800, 0, 1000, 800), mons));
        Assert.Equal(0, PopOut.Home(R(1000, 0, 1000, 800), mons));
    }
}
