// Pure pop-out maths: why Dalamud keeps plugin windows inside the game, and where a pop-out goes.
using System;
using System.Collections.Generic;
using System.Numerics;

namespace PrimeChat.Core;

/// <summary>Why the pop-out cannot work right now (Dalamud keeps its multi-monitor windows off).</summary>
public enum PopOutBlock : byte { None, OneMonitor, FullScreen, SettingOff }

/// <summary>Where a placed pop-out ended up.</summary>
public enum PopOutSpot : byte { Remembered, OtherMonitor, BesideGame, OverGame }

/// <summary>A rectangle in desktop pixels (ImGui's coordinates while multi-monitor windows are on).</summary>
public readonly record struct ScreenRect(Vector2 Pos, Vector2 Size)
{
    public Vector2 Max => Pos + Size;

    public static ScreenRect FromMinMax(Vector2 min, Vector2 max) => new(min, Vector2.Max(Vector2.Zero, max - min));

    /// <summary>Area of the overlap with o (0 when they do not touch).</summary>
    public float Overlap(ScreenRect o)
    {
        var lo = Vector2.Max(Pos, o.Pos);
        var hi = Vector2.Min(Max, o.Max);
        var d = hi - lo;
        return d.X > 0 && d.Y > 0 ? d.X * d.Y : 0f;
    }
}

/// <summary>One monitor as ImGui's platform IO lists it: the whole screen and the work area (without the taskbar).</summary>
public readonly record struct MonitorArea(ScreenRect Main, ScreenRect Work);

public static class PopOut
{
    /// <summary>
    /// Dalamud (InterfaceManager.RenderDalamudDraw, read in the installed dev build on 2026-12-06) turns ImGui viewports
    /// off on every frame when its "Enable multi-monitor windows" setting is off, OR the game runs in exclusive full
    /// screen, OR ImGui knows exactly one monitor. A restart is not needed: it is checked every frame. A plugin cannot read
    /// the setting, so it is the reason left over when the other two do not apply.
    /// </summary>
    public static PopOutBlock Why(bool viewportsOn, int monitors, bool exclusiveFullScreen)
    {
        if (viewportsOn) return PopOutBlock.None;
        if (monitors == 1) return PopOutBlock.OneMonitor;
        if (exclusiveFullScreen) return PopOutBlock.FullScreen;
        return PopOutBlock.SettingOff;
    }

    /// <summary>Short name for diag.txt.</summary>
    public static string Describe(PopOutBlock b) => b switch
    {
        PopOutBlock.None => "none",
        PopOutBlock.OneMonitor => "only one monitor (Dalamud needs two or more)",
        PopOutBlock.FullScreen => "game in full screen",
        _ => "Dalamud's multi-monitor windows setting is off",
    };

    /// <summary>Plain words for the status line after a pop-out landed somewhere.</summary>
    public static string Describe(PopOutSpot s) => s switch
    {
        PopOutSpot.OtherMonitor => "on your other monitor",
        PopOutSpot.BesideGame => "beside the game window",
        PopOutSpot.OverGame => "in the corner of the screen",
        _ => "where you last had it",
    };

    /// <summary>
    /// Where a first pop-out goes, so it is plainly outside the game: the middle of another monitor the game does not
    /// touch (the biggest), else beside the game on another monitor it partly covers, else the largest free strip beside
    /// the game window on its own monitor, else the bottom right corner of that monitor. The size is
    /// <paramref name="want"/>, shrunk to fit (never below <paramref name="min"/>), and the window always stays fully
    /// inside a work area when it fits at all (when even <paramref name="min"/> is too big, its top left stays on).
    /// Note: Dalamud turns its multi-monitor windows off with one monitor, so today steps 3 and 4 run only for a game
    /// window spread over two monitors' work areas; they are kept for set-ups Dalamud may allow later.
    /// </summary>
    public static (Vector2 Pos, Vector2 Size, PopOutSpot Spot) FirstSpot(
        ScreenRect game, Vector2 want, Vector2 min, IReadOnlyList<MonitorArea> monitors, float margin)
    {
        want = Vector2.Max(want, min);
        if (monitors.Count == 0)
            return (game.Pos + new Vector2(margin), want, PopOutSpot.OverGame);

        var home = Home(game, monitors);
        var others = new List<int>();
        for (var i = 0; i < monitors.Count; i++)
            if (i != home) others.Add(i);
        others.Sort((a, b) => Area(monitors[b].Work).CompareTo(Area(monitors[a].Work))); // biggest first

        // 1) another monitor the game does not touch: its middle
        foreach (var i in others)
        {
            var work = monitors[i].Work;
            if (game.Overlap(work) > 0) continue;
            var (pos, size) = Centre(work, want, min, margin);
            return (pos, size, PopOutSpot.OtherMonitor);
        }

        // 2) another monitor the game spreads onto: beside the game there
        foreach (var i in others)
            if (Beside(monitors[i].Work, game, want, min, margin) is { } b)
                return (b.Pos, b.Size, PopOutSpot.OtherMonitor);

        // 3) a free strip beside the game window on its own monitor
        var hw = monitors[home].Work;
        if (Beside(hw, game, want, min, margin) is { } h)
            return (h.Pos, h.Size, PopOutSpot.BesideGame);

        // 4) no room beside the game: the monitor's bottom right corner, on top of the game
        var s4 = Fit(want, min, hw.Size - new Vector2(2 * margin));
        var p4 = hw.Max - new Vector2(margin) - s4;
        return (Clamp(p4, s4, hw), s4, PopOutSpot.OverGame);
    }

    private static float Area(ScreenRect r) => r.Size.X * r.Size.Y;

    private static (Vector2 Pos, Vector2 Size) Centre(ScreenRect work, Vector2 want, Vector2 min, float margin)
    {
        var size = Fit(want, min, work.Size - new Vector2(2 * margin));
        return (Clamp(work.Pos + (work.Size - size) / 2f, size, work), size);
    }

    /// <summary>
    /// The best free strip of this work area beside the game window (right, left, below, above on equal room), or the
    /// middle of the work area when the game does not touch it. Null when no strip has room for <paramref name="min"/>.
    /// </summary>
    public static (Vector2 Pos, Vector2 Size)? Beside(ScreenRect work, ScreenRect game, Vector2 want, Vector2 min, float margin)
    {
        want = Vector2.Max(want, min);
        if (game.Overlap(work) <= 0) return Centre(work, want, min, margin);
        var g = ScreenRect.FromMinMax(Vector2.Max(game.Pos, work.Pos), Vector2.Min(game.Max, work.Max)); // the part on it
        (Vector2 Pos, Vector2 Size)? best = null;
        var bestScore = 0f;
        for (var side = 0; side < 4; side++)
        {
            var strip = side switch
            {
                0 => ScreenRect.FromMinMax(new Vector2(g.Max.X, work.Pos.Y), work.Max),
                1 => ScreenRect.FromMinMax(work.Pos, new Vector2(g.Pos.X, work.Max.Y)),
                2 => ScreenRect.FromMinMax(new Vector2(work.Pos.X, g.Max.Y), work.Max),
                _ => ScreenRect.FromMinMax(work.Pos, new Vector2(work.Max.X, g.Pos.Y)),
            };
            var room = strip.Size - new Vector2(2 * margin);
            if (room.X < min.X || room.Y < min.Y) continue;
            var size = Fit(want, min, room);
            var score = size.X * size.Y;
            if (best != null && score <= bestScore) continue;
            // next to the game: level with its top for left/right, with its left edge for below/above
            var pos = side switch
            {
                0 => new Vector2(strip.Pos.X + margin, g.Pos.Y),
                1 => new Vector2(strip.Max.X - margin - size.X, g.Pos.Y),
                2 => new Vector2(g.Pos.X, strip.Pos.Y + margin),
                _ => new Vector2(g.Pos.X, strip.Max.Y - margin - size.Y),
            };
            best = (Clamp(pos, size, new ScreenRect(strip.Pos + new Vector2(margin), room)), size);
            bestScore = score;
        }
        return best;
    }

    /// <summary>
    /// A remembered pop-out spot, kept fully on the monitor it mostly sits on (shrunk when that work area is smaller).
    /// Null when it is on no monitor any more (unplugged, resolution changed): place it as a first pop-out then.
    /// </summary>
    public static (Vector2 Pos, Vector2 Size)? KeepOnScreen(Vector2 pos, Vector2 size, Vector2 min, IReadOnlyList<MonitorArea> monitors)
    {
        if (monitors.Count == 0) return (pos, size);
        var win = new ScreenRect(pos, size);
        var best = -1;
        var bestArea = 0f;
        for (var i = 0; i < monitors.Count; i++)
        {
            var a = win.Overlap(monitors[i].Work);
            if (a > bestArea) { bestArea = a; best = i; }
        }
        if (best < 0) return null;
        var work = monitors[best].Work;
        var s = Fit(size, min, work.Size);
        return (Clamp(pos, s, work), s);
    }

    /// <summary>The monitor that shows most of the game window (the first one when it is on none).</summary>
    public static int Home(ScreenRect game, IReadOnlyList<MonitorArea> monitors)
    {
        var home = 0;
        var most = -1f;
        for (var i = 0; i < monitors.Count; i++)
        {
            var a = game.Overlap(monitors[i].Main);
            if (a > most) { most = a; home = i; }
        }
        return home;
    }

    /// <summary>want, no bigger than room, no smaller than min (min wins when room is smaller still).</summary>
    public static Vector2 Fit(Vector2 want, Vector2 min, Vector2 room) =>
        Vector2.Max(min, Vector2.Min(want, room));

    /// <summary>Moves a window of this size so it lies inside area (top left wins when it is bigger than area).</summary>
    public static Vector2 Clamp(Vector2 pos, Vector2 size, ScreenRect area)
    {
        var hi = area.Max - size;
        return new Vector2(
            Math.Max(area.Pos.X, Math.Min(pos.X, hi.X)),
            Math.Max(area.Pos.Y, Math.Min(pos.Y, hi.Y)));
    }
}
