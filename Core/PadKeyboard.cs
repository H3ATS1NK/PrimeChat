// The on-screen keyboard for controller mode: key layout, moving between keys, typing. Pure (no ImGui, no Dalamud);
// UI/PadKeyboardView.cs only draws it and hands it the pad's held buttons each frame.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

public enum PadKeyKind { Char, Shift, Caps, Space, Back, Send, Close }

/// <summary>One key: where it sits on the grid (Row, Col, Span columns wide) and what it types.</summary>
public sealed record PadKey(PadKeyKind Kind, string Lower, string Upper, int Row, int Col, int Span)
{
    public string Label(bool upper) => Kind switch
    {
        PadKeyKind.Char => upper ? Upper : Lower,
        PadKeyKind.Shift => "Shift",
        PadKeyKind.Caps => "Caps",
        PadKeyKind.Space => "Space",
        PadKeyKind.Back => "Back",
        PadKeyKind.Send => "Send",
        _ => "Close",
    };
}

/// <summary>The buttons the keyboard listens to, as held this frame. The view maps the pad onto these.</summary>
[Flags]
public enum PadKbButtons
{
    None = 0,
    Up = 1, Down = 2, Left = 4, Right = 8,
    Confirm = 16,   // A / Cross: press the selected key
    Cancel = 32,    // B / Circle: delete the last character (repeats while held)
    Space = 64,     // Y / Triangle
    Shift = 128,    // L1
    Send = 256,     // Start
    All = Up | Down | Left | Right | Confirm | Cancel | Space | Shift | Send,
}

/// <summary>What one frame asks of the input box: delete Backspaces characters, then add Type, then send.</summary>
public struct PadKbOutput
{
    public int Backspaces;
    public string? Type;
    public bool Send;
    public bool Close;

    public readonly bool Any => Backspaces > 0 || Type != null || Send || Close;
}

/// <summary>Fires on a fresh press, then after Delay every Interval seconds while still held.</summary>
public sealed class PadRepeat
{
    public const float Delay = 0.40f;
    public const float Interval = 0.09f;
    private float heldFor = -1f; // -1: not held
    private float nextAt;

    public void Reset(bool heldNow) { heldFor = heldNow ? float.PositiveInfinity : -1f; nextAt = float.PositiveInfinity; }

    public bool Step(bool held, float dt)
    {
        if (!held) { heldFor = -1f; return false; }
        if (heldFor < 0f) { heldFor = 0f; nextAt = Delay; return true; }
        if (float.IsPositiveInfinity(heldFor)) return false; // held since Open/Reset: wait for a release first
        heldFor += Math.Clamp(dt, 0f, 0.25f);
        if (heldFor < nextAt) return false;
        nextAt = heldFor + Interval;
        return true;
    }
}

public sealed class PadKeyboard
{
    public const int Rows = 5;
    public const int Columns = 12;

    /// <summary>The layout. Every row fills all 12 columns. Shift and Caps change letters only.</summary>
    public static readonly IReadOnlyList<PadKey> Keys = BuildKeys();

    private static readonly int[][] RowKeys = BuildRowIndex();

    private readonly PadRepeat moveRepeat = new();
    private readonly PadRepeat backRepeat = new();
    private PadKbButtons prevHeld = PadKbButtons.All;
    private PadKbButtons heldDir;
    private int stickyCol2; // the column the player is "in", doubled (centre of a key), kept while moving up and down

    public PadKeyboard() => Select(DefaultKey);

    public bool IsOpen { get; private set; }
    public int Selected { get; private set; }
    public PadKey SelectedKey => Keys[Selected];
    public bool ShiftOn { get; private set; }
    public bool CapsOn { get; private set; }
    /// <summary>Letters come out upper case: Shift or Caps, but not both.</summary>
    public bool Upper => ShiftOn ^ CapsOn;

    /// <summary>The "q" key: where the keyboard starts.</summary>
    public static int DefaultKey => IndexOf(PadKeyKind.Char, "q");

    /// <summary>
    /// Opens on the default key. Every button counts as held until it has been let go once, so the A that opened the
    /// keyboard never also types a letter.
    /// </summary>
    public void Open()
    {
        IsOpen = true;
        ShiftOn = false;
        prevHeld = PadKbButtons.All;
        heldDir = PadKbButtons.None;
        moveRepeat.Reset(true);
        backRepeat.Reset(true);
        Select(DefaultKey);
    }

    public void Close() => IsOpen = false;

    /// <summary>One frame: the buttons held now and the frame time. Moves, types and sends from fresh presses only.</summary>
    public PadKbOutput Update(PadKbButtons held, float dt)
    {
        var o = new PadKbOutput();
        if (!IsOpen) { prevHeld = held; return o; }
        var pressed = held & ~prevHeld;
        // a button held since Open counts once it was let go: clear the "held" bits that are now up
        prevHeld = held;

        // one direction at a time (the first in Up, Down, Left, Right order); a new direction moves at once
        var dir = FirstDir(held);
        if (dir != heldDir) { heldDir = dir; if (dir != PadKbButtons.None && (pressed & dir) != 0) moveRepeat.Reset(false); }
        if (moveRepeat.Step(dir != PadKbButtons.None, dt)) Move(dir);

        if (backRepeat.Step((held & PadKbButtons.Cancel) != 0, dt)) o.Backspaces++;
        if ((pressed & PadKbButtons.Confirm) != 0) o = Merge(o, Press(Selected));
        if ((pressed & PadKbButtons.Space) != 0) o = Merge(o, Press(IndexOf(PadKeyKind.Space, " ")));
        if ((pressed & PadKbButtons.Shift) != 0) ShiftOn = !ShiftOn;
        if ((pressed & PadKbButtons.Send) != 0) o.Send = true;
        return o;
    }

    /// <summary>Presses one key (A on the selected key, or a mouse click on any key).</summary>
    public PadKbOutput Press(int index)
    {
        var o = new PadKbOutput();
        if (!IsOpen || index < 0 || index >= Keys.Count) return o;
        var k = Keys[index];
        switch (k.Kind)
        {
            case PadKeyKind.Char:
                o.Type = Upper ? k.Upper : k.Lower;
                if (ShiftOn && k.Upper != k.Lower) ShiftOn = false; // a one-shot Shift is used up by a letter
                break;
            case PadKeyKind.Space: o.Type = " "; break;
            case PadKeyKind.Back: o.Backspaces = 1; break;
            case PadKeyKind.Shift: ShiftOn = !ShiftOn; break;
            case PadKeyKind.Caps: CapsOn = !CapsOn; ShiftOn = false; break;
            case PadKeyKind.Send: o.Send = true; break;
            case PadKeyKind.Close: o.Close = true; IsOpen = false; break;
        }
        return o;
    }

    /// <summary>Moves the selection one key. Left/right wrap within the row; up/down wrap top to bottom and land on the
    /// key under the column the player was in.</summary>
    public void Move(PadKbButtons dir)
    {
        var k = SelectedKey;
        var row = RowKeys[k.Row];
        var pos = Array.IndexOf(row, Selected);
        switch (dir)
        {
            case PadKbButtons.Left: Select(row[(pos - 1 + row.Length) % row.Length]); break;
            case PadKbButtons.Right: Select(row[(pos + 1) % row.Length]); break;
            case PadKbButtons.Up: Selected = KeyAt((k.Row - 1 + Rows) % Rows, stickyCol2); break;
            case PadKbButtons.Down: Selected = KeyAt((k.Row + 1) % Rows, stickyCol2); break;
        }
    }

    public static int IndexOf(PadKeyKind kind, string lower)
    {
        for (var i = 0; i < Keys.Count; i++)
            if (Keys[i].Kind == kind && (kind != PadKeyKind.Char || Keys[i].Lower == lower)) return i;
        return -1;
    }

    /// <summary>The left stick as a direction: past half way, along its larger axis (up is positive Y). Dalamud reports
    /// -1..1 or -99..99 depending on version; both work.</summary>
    public static PadKbButtons StickDir(float x, float y)
    {
        var m = Math.Max(Math.Abs(x), Math.Abs(y));
        if (m > 1.5f) { x /= 100f; y /= 100f; m /= 100f; }
        if (m < 0.5f) return PadKbButtons.None;
        if (Math.Abs(x) > Math.Abs(y)) return x > 0 ? PadKbButtons.Right : PadKbButtons.Left;
        return y > 0 ? PadKbButtons.Up : PadKbButtons.Down;
    }

    /// <summary>
    /// The input box's text after one frame of the keyboard: the last Backspaces characters go (a character made of two
    /// UTF-16 halves goes whole), then Type is added at the end unless the text would pass maxBytes (UTF-8).
    /// </summary>
    public static string ApplyEdit(string text, int backspaces, string? type, int maxBytes)
    {
        text ??= "";
        for (var i = 0; i < backspaces && text.Length > 0; i++)
        {
            var cut = text.Length >= 2 && char.IsLowSurrogate(text[^1]) && char.IsHighSurrogate(text[^2]) ? 2 : 1;
            text = text[..^cut];
        }
        if (!string.IsNullOrEmpty(type) && System.Text.Encoding.UTF8.GetByteCount(text) + System.Text.Encoding.UTF8.GetByteCount(type) <= maxBytes)
            text += type;
        return text;
    }

    /// <summary>
    /// Where the keyboard window goes: under the chat window when it fits in the area (the screen), else above it, else
    /// at the bottom of the area. Left edges line up; it never leaves the area.
    /// </summary>
    public static (float X, float Y) Place(float chatX, float chatY, float chatW, float chatH, float kbW, float kbH,
                                           float areaX, float areaY, float areaW, float areaH)
    {
        float y;
        if (chatY + chatH + kbH <= areaY + areaH) y = chatY + chatH;
        else if (chatY - kbH >= areaY) y = chatY - kbH;
        else y = areaY + areaH - kbH;
        var x = Math.Min(chatX, areaX + areaW - kbW);
        return (Math.Max(areaX, x), Math.Max(areaY, y));
    }

    private void Select(int index)
    {
        Selected = index;
        var k = Keys[index];
        stickyCol2 = k.Col * 2 + k.Span;
    }

    private static int KeyAt(int row, int col2)
    {
        foreach (var i in RowKeys[row])
        {
            var k = Keys[i];
            if (col2 >= k.Col * 2 && col2 < (k.Col + k.Span) * 2) return i;
        }
        return RowKeys[row][^1];
    }

    private static PadKbButtons FirstDir(PadKbButtons held)
    {
        if ((held & PadKbButtons.Up) != 0) return PadKbButtons.Up;
        if ((held & PadKbButtons.Down) != 0) return PadKbButtons.Down;
        if ((held & PadKbButtons.Left) != 0) return PadKbButtons.Left;
        if ((held & PadKbButtons.Right) != 0) return PadKbButtons.Right;
        return PadKbButtons.None;
    }

    private static PadKbOutput Merge(PadKbOutput a, PadKbOutput b)
    {
        a.Backspaces += b.Backspaces;
        if (b.Type != null) a.Type = (a.Type ?? "") + b.Type;
        a.Send |= b.Send;
        a.Close |= b.Close;
        return a;
    }

    private static List<PadKey> BuildKeys()
    {
        var keys = new List<PadKey>();
        void Row(int r, string chars, int startCol)
        {
            for (var i = 0; i < chars.Length; i++)
            {
                var c = chars[i].ToString();
                keys.Add(new PadKey(PadKeyKind.Char, c, c.ToUpperInvariant(), r, startCol + i, 1));
            }
        }
        void Special(PadKeyKind kind, int r, int col, int span) => keys.Add(new PadKey(kind, "", "", r, col, span));

        Row(0, "1234567890-", 0); Special(PadKeyKind.Back, 0, 11, 1);
        Row(1, "qwertyuiop/@", 0);
        Row(2, "asdfghjkl'\"*", 0);
        Special(PadKeyKind.Shift, 3, 0, 1); Row(3, "zxcvbnm,.?!", 1);
        Special(PadKeyKind.Caps, 4, 0, 1); Row(4, ":;()_", 1);
        keys.Add(new PadKey(PadKeyKind.Space, " ", " ", 4, 6, 4));
        Special(PadKeyKind.Send, 4, 10, 1); Special(PadKeyKind.Close, 4, 11, 1);
        return keys;
    }

    private static int[][] BuildRowIndex()
    {
        var rows = new int[Rows][];
        for (var r = 0; r < Rows; r++)
        {
            var list = new List<int>();
            for (var i = 0; i < Keys.Count; i++)
                if (Keys[i].Row == r) list.Add(i);
            list.Sort((a, b) => Keys[a].Col.CompareTo(Keys[b].Col));
            rows[r] = list.ToArray();
        }
        return rows;
    }
}
