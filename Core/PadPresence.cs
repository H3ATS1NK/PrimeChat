// 2026-12-12 tester request: the controller-mode button only for players who use a controller. Pure (tested); UI/ChatWindow
// feeds it the pad state the bridge reads each tick (Game/InputFocus.UpdatePad, from Dalamud's raw gamepad state).
using System;
using System.Numerics;

namespace PrimeChat.Core;

/// <summary>When the controller-mode button is in the title bar (and in the tab row without a title bar).</summary>
public enum PadButtonMode : byte
{
    /// <summary>From the first controller press or stick push of the session on (default); hidden for mouse-and-keyboard play.</summary>
    Auto = 0,
    /// <summary>Always shown.</summary>
    Always = 1,
    /// <summary>Never shown. Controller mode stays in Settings and on /pchat pad.</summary>
    Never = 2,
}

/// <summary>
/// Has a controller been used this session? Set by the first button held or stick pushed past half way (a resting stick's
/// drift of a few raw steps stays far below that: <see cref="PadStick"/>), and kept until the plugin unloads: the button never comes and goes while the player plays.
/// Not saved, so a player who stops using a controller does not keep the button.
/// </summary>
public sealed class PadPresence
{
    /// <summary>How far a stick must be pushed (0..1) to count as use.</summary>
    public const float StickThreshold = 0.5f;

    public bool Seen { get; private set; }

    /// <summary>Notes one frame of pad state, sticks as Dalamud's raw readings (<see cref="PadStick"/>). True once seen.</summary>
    public bool Note(bool anyButtonHeld, Vector2 leftStick, Vector2 rightStick)
    {
        if (!Seen && (anyButtonHeld || Pushed(leftStick) || Pushed(rightStick))) Seen = true;
        return Seen;
    }

    /// <summary>Whether the button shows. Auto also shows it while controller mode is on (switched on from Settings or
    /// /pchat pad), so the way out is where the way in was.</summary>
    public static bool ShowButton(PadButtonMode mode, bool seen, bool padModeOn) => mode switch
    {
        PadButtonMode.Always => true,
        PadButtonMode.Never => false,
        _ => seen || padModeOn,
    };

    private static bool Pushed(Vector2 raw) => PadStick.Push(raw) >= StickThreshold;
}
