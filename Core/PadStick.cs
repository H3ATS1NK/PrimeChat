// Pure. The controller sticks' range in one place (review fix 2026-12-12): the controller button, the feed scroll and the
// on-screen keyboard all read the sticks through it.
using System;
using System.Numerics;

namespace PrimeChat.Core;

/// <summary>
/// Dalamud's GamepadState gives each stick axis as the game's raw whole number: its LeftStick and RightStick getters turn
/// the int fields into floats with no scaling (read in the IL of the installed Dalamud, 12 Dec 2026). FFXIVClientStructs
/// documents the game's stick axes as scaled to -100..100 (InputData.GetAxisInput). So a reading is always raw: 1 is a
/// stick at rest with a little drift, never a full push.
/// </summary>
public static class PadStick
{
    /// <summary>A raw reading of a full push.</summary>
    public const float FullScale = 100f;

    /// <summary>A raw stick reading as -1..1 on each axis; zero when a reading is not a number.</summary>
    public static Vector2 Unit(Vector2 raw)
    {
        if (!float.IsFinite(raw.X) || !float.IsFinite(raw.Y)) return Vector2.Zero;
        return Vector2.Clamp(raw / FullScale, new Vector2(-1f), new Vector2(1f));
    }

    /// <summary>How far the stick is pushed along its larger axis, 0..1.</summary>
    public static float Push(Vector2 raw)
    {
        var u = Unit(raw);
        return Math.Max(Math.Abs(u.X), Math.Abs(u.Y));
    }
}
