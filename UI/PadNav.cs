// Controller-mode bindings on top of ImGui gamepad navigation. See docs/dev/DESIGN.md §7.8.
using System;
using System.Numerics;
using Dalamud.Game.ClientState.GamePad;
using PrimeChat.Contracts;
using PrimeChat.Core;

namespace PrimeChat.UI;

/// <summary>
/// Controller mode is optional: keyboard and mouse always work. While it is on, Dalamud's ImGui gamepad navigation
/// does D-pad / A / B / Y; this adds L1/R1 tabs, L2 next tab with unread lines, R2 close the tell tab on screen, right stick scroll, R3 newest, Select = context menu,
/// Start = leave.
/// Every binding is a single press (no double-taps, no required chords).
/// </summary>
internal sealed class PadNav
{
    public const string Hints = "Controller: D-pad move · A open (on the input: keyboard) · B back · L1/R1 tabs · L2 next unread · R2 close tell tab · R-stick scroll · R3 newest · Select menu · Start leave";
    public const string Unavailable = "Turn on plugin gamepad input in Dalamud's settings to use controller mode.";

    private readonly ChatUi ui;
    private long requestedAt;
    private bool requestedOn;

    public PadNav(ChatUi ui) => this.ui = ui;

    public bool Active { get; private set; }
    public bool ContextPressed { get; private set; }
    public bool BackPressed { get; private set; }
    /// <summary>A or Y went down in the last few frames: the input box opened by it opens the on-screen keyboard.</summary>
    public bool EditPressedRecently => editFrames > 0;
    private int editFrames;
    /// <summary>Asked for controller mode but Dalamud did not turn it on within a second.</summary>
    public bool NotAvailable { get; private set; }

    public void Toggle()
    {
        var on = !ui.Host.Pad.PadMode;
        if (on)
        {
            // ImGui gamepad nav only moves inside the focused window: give the chat window focus, from every path
            // (title-bar button, /pchat pad, the settings window's button).
            ui.Open();
            ui.Main.RequestFocus = true;
        }
        ui.Host.SetPadMode(on);
        requestedOn = on;
        requestedAt = Environment.TickCount64;
        NotAvailable = false;
    }

    public void Off()
    {
        ui.PadKeyboard.Close();
        if (ui.Host.Pad.PadMode) ui.Host.SetPadMode(false);
        requestedOn = false;
        NotAvailable = false;
    }

    /// <summary>Reads this frame's pad state and performs the bindings. Called once per frame from the main window.</summary>
    public void Update(FeedView feed, TabBar tabs, float deltaTime)
    {
        var pad = ui.Host.Pad;
        Active = pad.PadMode;
        ContextPressed = false;
        BackPressed = false;

        if (requestedOn && !Active && Environment.TickCount64 - requestedAt > 1000)
        {
            requestedOn = false;
            NotAvailable = true;
            ui.SetStatus(Unavailable, StatusKind.Warning);
        }
        if (Active) { requestedOn = false; NotAvailable = false; }
        if (!Active) { ui.PadKeyboard.Close(); editFrames = 0; return; }

        var p = pad.Pressed;
        if (editFrames > 0) editFrames--;
        if (ui.PadKeyboard.IsOpen)
        {
            // the on-screen keyboard has the pad: no tab, menu, back or leave bindings until it closes (the right stick still scrolls)
            ui.PadKeys.Step(pad, deltaTime);
            ScrollFeed(pad, feed, deltaTime);
            return;
        }
        if (Has(p, GamepadButtons.South) || Has(p, GamepadButtons.North)) editFrames = 3;
        ContextPressed = Has(p, GamepadButtons.Select);
        BackPressed = Has(p, GamepadButtons.East);
        if (Has(p, GamepadButtons.L1)) tabs.Step(-1);
        if (Has(p, GamepadButtons.R1)) tabs.Step(+1);
        if (Has(p, GamepadButtons.L2)) tabs.NextUnread();
        if (Has(p, GamepadButtons.R2)) ui.CloseCurrentTellTab(pad: true);
        if (Has(p, GamepadButtons.R3)) feed.ScrollBottom();
        if (Has(p, GamepadButtons.Start)) { Off(); ui.SetStatus("Controller mode off: the pad controls the game again.", StatusKind.Info); }

        ScrollFeed(pad, feed, deltaTime);
    }

    private void ScrollFeed(PadFrame pad, FeedView feed, float deltaTime)
    {
        // right stick scrolls the feed, speed by deflection (Dalamud reports roughly -1..1 or -99..99 depending on version)
        var y = Normalise(pad.RightStick).Y;
        if (Math.Abs(y) > 0.2f)
        {
            var speed = ui.Fonts.LineHeight * 30f; // lines per second at full deflection
            feed.ScrollBy(-y * Math.Abs(y) * speed * Math.Clamp(deltaTime, 0f, 0.1f));
        }
    }

    private static bool Has(GamepadButtons set, GamepadButtons b) => (set & b) != 0;

    private static Vector2 Normalise(Vector2 v)
    {
        var m = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
        if (m > 1.5f) v /= 100f;
        return Vector2.Clamp(v, new Vector2(-1f), new Vector2(1f));
    }
}
