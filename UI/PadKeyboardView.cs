// The on-screen keyboard's window: draws Core.PadKeyboard and hands it the pad each frame. Layout, moving and typing
// live in Core/PadKeyboard.cs.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Game.ClientState.GamePad;
using PrimeChat.Contracts;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

/// <summary>
/// Controller mode only. Opened from the input bar (its Keyboard button, or A / Y on the box). While it is open it has
/// the window focus and the pad: D-pad / left stick move, A types the key, B deletes, Y space, L1 shift, Start sends
/// through the input box's own send (InputBar.SendFromPadKeyboard), the Close key closes it. Closed, it reads nothing.
/// </summary>
internal sealed class PadKeyboardView
{
    public const string ButtonLabel = "Keyboard";
    public const string Hints = "Keyboard: D-pad move · A type · B delete · Y space · L1 shift · Start send · Close key: back to the chat";

    private readonly ChatUi ui;
    private Vector2 lastSize = new(520f, 220f);
    private bool shown;
    private int lastFrame;
    private bool padPressed;   // the pad pressed something for the keyboard since the last draw
    private bool focused;      // the keyboard's window had the focus at its last draw

    public PadKeyboardView(ChatUi ui) => this.ui = ui;

    private PadKeyboard Kb => ui.PadKeyboard;

    /// <summary>One frame of pad input while the keyboard is open (from PadNav.Update).</summary>
    public void Step(PadFrame pad, float dt)
    {
        var held = PadKeyboard.StickDir(pad.LeftStick.X, pad.LeftStick.Y);
        var h = pad.Held;
        if ((h & GamepadButtons.DpadUp) != 0) held |= PadKbButtons.Up;
        if ((h & GamepadButtons.DpadDown) != 0) held |= PadKbButtons.Down;
        if ((h & GamepadButtons.DpadLeft) != 0) held |= PadKbButtons.Left;
        if ((h & GamepadButtons.DpadRight) != 0) held |= PadKbButtons.Right;
        if ((h & GamepadButtons.South) != 0) held |= PadKbButtons.Confirm;
        if ((h & GamepadButtons.East) != 0) held |= PadKbButtons.Cancel;
        if ((h & GamepadButtons.North) != 0) held |= PadKbButtons.Space;
        if ((h & GamepadButtons.L1) != 0) held |= PadKbButtons.Shift;
        if ((h & GamepadButtons.Start) != 0) held |= PadKbButtons.Send;
        if (held != 0) padPressed = true;
        Apply(Kb.Update(held, dt));
    }

    private void Apply(PadKbOutput o)
    {
        if (!o.Any) return;
        ui.Input.PadEdit(o.Backspaces, o.Type);
        if (o.Send) ui.Input.SendFromPadKeyboard();
        if (o.Close) ui.Main.RequestFocus = true; // the pad moves around the chat window again
    }

    /// <summary>Drawn at the end of the chat window's frame, as its own window next to it.</summary>
    public void Draw()
    {
        if (!Kb.IsOpen) { shown = false; return; }
        var chatPos = ImGui.GetWindowPos();
        var chatSize = ImGui.GetWindowSize();
        var vp = ImGui.GetWindowViewport();
        var (x, y) = PadKeyboard.Place(chatPos.X, chatPos.Y, chatSize.X, chatSize.Y, lastSize.X, lastSize.Y,
                                       vp.WorkPos.X, vp.WorkPos.Y, vp.WorkSize.X, vp.WorkSize.Y);
        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always);
        // focus as it opens: it then has the pad (ImGui's own pad navigation stays out: NoNavInputs). Also after frames it was
        // not drawn (window collapsed), and when the pad presses something while another window has the focus (a mouse click
        // there), so the D-pad never drives the chat window behind it; the mouse stays free until the next pad press.
        var frame = ImGui.GetFrameCount();
        if (!shown || frame - lastFrame > 1 || (padPressed && !focused)) ImGui.SetNextWindowFocus();
        padPressed = false;
        shown = true;
        lastFrame = frame;
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoNavInputs | ImGuiWindowFlags.NoDocking;
        using var window = new OverlayWindow("##pc_padkb", flags);
        focused = window.Visible && ImGui.IsWindowFocused();
        if (window.Visible) DrawInner();
        lastSize = ImGui.GetWindowSize();
    }

    private void DrawInner()
    {
        var style = ImGui.GetStyle();
        var cellW = 0f;
        foreach (var k in PadKeyboard.Keys)
            if (k.Span == 1) cellW = Math.Max(cellW, ImGui.CalcTextSize(k.Label(true)).X);
        cellW += style.FramePadding.X * 2;
        var cellH = ImGui.GetFrameHeight() * 1.25f;
        var gap = style.ItemSpacing.X * 0.5f;
        var gridW = cellW * PadKeyboard.Columns + gap * (PadKeyboard.Columns - 1);

        // where the line goes and what is typed so far (the end of it, when long)
        ImGui.TextColored(Theme.Muted, ui.Input.PadTarget + ":");
        using (ImRaii.TextWrapPos(ImGui.GetCursorPosX() + gridW))
        {
        var draft = ui.Input.Draft;
        if (draft.Length > 160)
        {
            var cut = draft.Length - 160;
            if (char.IsLowSurrogate(draft[cut])) cut++; // never half a character
            draft = "..." + draft[cut..];
        }
        ImGui.TextUnformatted(draft + "_");
        }
        ImGui.Spacing();

        var origin = ImGui.GetCursorPos();
        var upper = Kb.Upper;
        for (var i = 0; i < PadKeyboard.Keys.Count; i++)
        {
            var k = PadKeyboard.Keys[i];
            ImGui.SetCursorPos(new Vector2(origin.X + k.Col * (cellW + gap), origin.Y + k.Row * (cellH + gap)));
            var selected = i == Kb.Selected;
            var lit = (k.Kind == PadKeyKind.Shift && Kb.ShiftOn) || (k.Kind == PadKeyKind.Caps && Kb.CapsOn);
            using var background = ImRaii.PushColor(ImGuiCol.Button,
                selected ? PrimeColors.WithAlpha(PrimeColors.Focus, 0.55f) : PrimeColors.Primary, selected || lit);
            using var foreground = ImRaii.PushColor(ImGuiCol.Text, PrimeColors.TextBright, selected);
            var size = new Vector2(cellW * k.Span + gap * (k.Span - 1), cellH);
            using var idScope = ImRaii.PushId(i);
            var clicked = ImGui.Button(k.Label(upper), size);
            if (selected)
            {
                var min = ImGui.GetItemRectMin();
                var max = ImGui.GetItemRectMax();
                ImGui.GetWindowDrawList().AddRect(min, max, ImGui.GetColorU32(PrimeColors.GoldBright), style.FrameRounding, ImDrawFlags.None, 2f);
            }
            if (clicked) Apply(Kb.Press(i)); // the mouse works too
        }
        ImGui.SetCursorPos(new Vector2(origin.X, origin.Y + PadKeyboard.Rows * (cellH + gap)));
        using (ImRaii.TextWrapPos(origin.X + gridW))
        {
        using (ui.Host.PushFont(FontRole.Small))
            ImGui.TextColored(Theme.Accent, Hints);
        }
    }
}
