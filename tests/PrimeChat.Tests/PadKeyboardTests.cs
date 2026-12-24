// Controller typing (2026-12-11): the on-screen keyboard's layout, moving, typing and its place in controller mode.
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

public sealed class PadKeyboardTests
{
    private const float Frame = 1f / 60f;

    private static PadKeyboard Opened()
    {
        var kb = new PadKeyboard();
        kb.Open();
        kb.Update(PadKbButtons.None, Frame); // the opening press let go
        return kb;
    }

    /// <summary>One press and release of a button; returns what the press did.</summary>
    private static PadKbOutput Tap(PadKeyboard kb, PadKbButtons b)
    {
        var o = kb.Update(b, Frame);
        kb.Update(PadKbButtons.None, Frame);
        return o;
    }

    private static void Go(PadKeyboard kb, string lower)
    {
        var target = PadKeyboard.IndexOf(PadKeyKind.Char, lower);
        Assert.True(target >= 0, lower);
        // walk there with the pad only: down rows, then right along the row
        for (var i = 0; i < PadKeyboard.Rows && PadKeyboard.Keys[kb.Selected].Row != PadKeyboard.Keys[target].Row; i++) Tap(kb, PadKbButtons.Down);
        for (var i = 0; i < PadKeyboard.Columns && kb.Selected != target; i++) Tap(kb, PadKbButtons.Right);
        Assert.Equal(target, kb.Selected);
    }

    private static string TypeWord(PadKeyboard kb, string word)
    {
        var text = "";
        foreach (var c in word)
        {
            if (c == ' ') { text += Tap(kb, PadKbButtons.Space).Type; continue; }
            if (char.IsUpper(c)) Tap(kb, PadKbButtons.Shift);
            Go(kb, char.ToLowerInvariant(c).ToString());
            text += Tap(kb, PadKbButtons.Confirm).Type;
        }
        return text;
    }

    [Fact]
    public void Layout_EveryRowFillsTheGrid_WithNoOverlap()
    {
        for (var r = 0; r < PadKeyboard.Rows; r++)
        {
            var used = new bool[PadKeyboard.Columns];
            foreach (var k in PadKeyboard.Keys.Where(k => k.Row == r))
                for (var c = k.Col; c < k.Col + k.Span; c++)
                {
                    Assert.False(used[c], $"row {r} column {c} twice");
                    used[c] = true;
                }
            Assert.All(used, Assert.True);
        }
    }

    [Fact]
    public void Layout_HasLettersNumbersAndTheMarks()
    {
        var chars = string.Concat(PadKeyboard.Keys.Where(k => k.Kind == PadKeyKind.Char).Select(k => k.Lower));
        foreach (var c in "abcdefghijklmnopqrstuvwxyz0123456789*\"'.,?!-/:;()_@") Assert.Contains(c, chars);
        foreach (var kind in new[] { PadKeyKind.Shift, PadKeyKind.Caps, PadKeyKind.Space, PadKeyKind.Back, PadKeyKind.Send, PadKeyKind.Close })
            Assert.Single(PadKeyboard.Keys, k => k.Kind == kind);
    }

    [Fact]
    public void Open_TheAThatOpenedItDoesNotType_UntilLetGo()
    {
        var kb = new PadKeyboard();
        kb.Open();
        var held = PadKbButtons.Confirm | PadKbButtons.Send;
        Assert.False(kb.Update(held, Frame).Any);   // A (and Start) still held from opening: nothing
        Assert.False(kb.Update(held, 1f).Any);      // still held: nothing, no repeat
        kb.Update(PadKbButtons.None, Frame);
        Assert.Equal("q", kb.Update(PadKbButtons.Confirm, Frame).Type);
    }

    [Fact]
    public void Moving_LeftRightWrapInTheRow_UpDownKeepTheColumn()
    {
        var kb = Opened();
        Assert.Equal("q", kb.SelectedKey.Lower);
        Tap(kb, PadKbButtons.Left);
        Assert.Equal("@", kb.SelectedKey.Lower);   // wrapped to the end of the row
        Tap(kb, PadKbButtons.Right);
        Assert.Equal("q", kb.SelectedKey.Lower);
        Tap(kb, PadKbButtons.Up);
        Assert.Equal("1", kb.SelectedKey.Lower);
        Tap(kb, PadKbButtons.Up);                   // wraps to the bottom row: Caps under the first column
        Assert.Equal(PadKeyKind.Caps, kb.SelectedKey.Kind);
        Tap(kb, PadKbButtons.Down);
        Assert.Equal("1", kb.SelectedKey.Lower);
    }

    [Fact]
    public void Moving_ThroughTheWideSpaceKey_ComesBackToTheSameColumn()
    {
        var kb = Opened();
        Go(kb, "i");                                       // column 7
        Tap(kb, PadKbButtons.Down); Tap(kb, PadKbButtons.Down); Tap(kb, PadKbButtons.Down);
        Assert.Equal(PadKeyKind.Space, kb.SelectedKey.Kind);
        Tap(kb, PadKbButtons.Up); Tap(kb, PadKbButtons.Up); Tap(kb, PadKbButtons.Up);
        Assert.Equal("i", kb.SelectedKey.Lower);
    }

    [Fact]
    public void HeldDirection_RepeatsAfterADelay()
    {
        var kb = Opened();
        var start = kb.Selected;
        kb.Update(PadKbButtons.Right, Frame);              // fresh press: one step
        Assert.Equal(start + 1, kb.Selected);
        kb.Update(PadKbButtons.Right, 0.2f);               // before the delay: nothing more
        Assert.Equal(start + 1, kb.Selected);
        kb.Update(PadKbButtons.Right, 0.25f);              // past the delay: one more
        Assert.Equal(start + 2, kb.Selected);
    }

    [Fact]
    public void Typing_ShiftIsOneShot_CapsStays_SpaceAndBack()
    {
        var kb = Opened();
        Assert.Equal("Hi there", TypeWord(kb, "Hi there"));
        Assert.False(kb.ShiftOn);
        kb.Press(PadKeyboard.IndexOf(PadKeyKind.Caps, ""));
        Assert.Equal("AB", TypeWord(kb, "ab"));
        Assert.True(kb.CapsOn);
        Assert.Equal(1, Tap(kb, PadKbButtons.Cancel).Backspaces);
        Assert.Equal(1, kb.Press(PadKeyboard.IndexOf(PadKeyKind.Back, "")).Backspaces);
    }

    [Fact]
    public void Typing_TheRpMarks_AreNotChangedByShift()
    {
        var kb = Opened();
        Tap(kb, PadKbButtons.Shift);
        Assert.Equal("*", kb.Press(PadKeyboard.IndexOf(PadKeyKind.Char, "*")).Type);
        Assert.True(kb.ShiftOn); // a mark does not use up Shift
        Assert.Equal("\"", kb.Press(PadKeyboard.IndexOf(PadKeyKind.Char, "\"")).Type);
    }

    [Fact]
    public void HeldB_DeletesThenRepeats()
    {
        var kb = Opened();
        Assert.Equal(1, kb.Update(PadKbButtons.Cancel, Frame).Backspaces);
        Assert.Equal(0, kb.Update(PadKbButtons.Cancel, 0.2f).Backspaces);
        Assert.Equal(1, kb.Update(PadKbButtons.Cancel, 0.25f).Backspaces);
    }

    [Fact]
    public void StartSends_CloseKeyCloses_AndAClosedKeyboardDoesNothing()
    {
        var kb = Opened();
        Assert.True(Tap(kb, PadKbButtons.Send).Send);
        Assert.True(kb.Press(PadKeyboard.IndexOf(PadKeyKind.Send, "")).Send);
        var close = kb.Press(PadKeyboard.IndexOf(PadKeyKind.Close, ""));
        Assert.True(close.Close);
        Assert.False(kb.IsOpen);
        foreach (var b in new[] { PadKbButtons.Confirm, PadKbButtons.Cancel, PadKbButtons.Send, PadKbButtons.Space, PadKbButtons.Right })
        {
            Assert.False(kb.Update(b, Frame).Any);
            Assert.False(kb.Update(PadKbButtons.None, Frame).Any);
        }
        Assert.False(kb.Press(0).Any);
    }

    [Fact]
    public void StickDir_DeadZoneOnTheRawReading()
    {
        Assert.Equal(PadKbButtons.None, PadKeyboard.StickDir(30f, 20f));
        Assert.Equal(PadKbButtons.Right, PadKeyboard.StickDir(90f, 20f));
        Assert.Equal(PadKbButtons.Up, PadKeyboard.StickDir(10f, 80f));
        Assert.Equal(PadKbButtons.Down, PadKeyboard.StickDir(10f, -90f));
        Assert.Equal(PadKbButtons.Left, PadKeyboard.StickDir(-50f, 0f));
        // a resting stick's drift of a raw 1 or 2 is no direction (it would move the cursor on its own)
        Assert.Equal(PadKbButtons.None, PadKeyboard.StickDir(1f, 0f));
        Assert.Equal(PadKbButtons.None, PadKeyboard.StickDir(-1f, 1f));
        Assert.Equal(PadKbButtons.None, PadKeyboard.StickDir(0.9f, 0.2f));
        Assert.Equal(PadKbButtons.None, PadKeyboard.StickDir(float.NaN, 90f));
    }

    [Fact]
    public void ApplyEdit_DeletesWholeCharacters_AndKeepsTheByteLimit()
    {
        Assert.Equal("ab", PadKeyboard.ApplyEdit("abc", 1, null, 100));
        Assert.Equal("a", PadKeyboard.ApplyEdit("a\U0001F600", 1, null, 100)); // a two-half character goes whole
        Assert.Equal("", PadKeyboard.ApplyEdit("ab", 5, null, 100));
        Assert.Equal("ax", PadKeyboard.ApplyEdit("ab", 1, "x", 100));
        Assert.Equal("abc", PadKeyboard.ApplyEdit("abc", 0, "d", 3));
    }

    [Fact]
    public void Place_UnderTheChat_ElseAbove_ElseAtTheBottom_NeverOffScreen()
    {
        Assert.Equal((100f, 500f), PadKeyboard.Place(100, 100, 400, 400, 300, 200, 0, 0, 1920, 1080));
        Assert.Equal((100f, 500f), PadKeyboard.Place(100, 700, 400, 300, 300, 200, 0, 0, 1920, 1080));
        Assert.Equal((100f, 880f), PadKeyboard.Place(100, 100, 400, 950, 300, 200, 0, 0, 1920, 1080));
        Assert.Equal((1620f, 500f), PadKeyboard.Place(1800, 100, 100, 400, 300, 200, 0, 0, 1920, 1080));
    }

    // ---- its place in controller mode (sources: the UI is not loaded in tests)

    private static string Src(params string[] p) => Regex.Replace(TestSource.Read(p), @"//.*?$", "", RegexOptions.Multiline);

    [Fact]
    public void Source_ClosedKeyboardTakesNoInput_OpenOneTakesThePad()
    {
        var nav = Src("UI", "PadNav.cs");
        var update = TestSource.Body(nav, "public void Update(");
        // the keyboard reads the pad only while open, and then the other bindings wait
        var open = update.IndexOf("if (ui.PadKeyboard.IsOpen)", StringComparison.Ordinal);
        Assert.True(open > 0);
        Assert.True(open < update.IndexOf("ContextPressed = Has(", StringComparison.Ordinal));
        Assert.Single(Regex.Matches(nav, @"PadKeys\.Step\("));
        // pad mode off closes it
        Assert.Contains("if (!Active) { ui.PadKeyboard.Close();", update);
        Assert.Contains("ui.PadKeyboard.Close();", TestSource.Body(nav, "public void Off()"));
        // the view draws nothing while closed
        Assert.Contains("if (!Kb.IsOpen) { shown = false; return; }", TestSource.Body(Src("UI", "PadKeyboardView.cs"), "public void Draw()"));
    }

    [Fact]
    public void Source_StartLeavesControllerMode_ExceptOnTheKeyboardWhereItSends()
    {
        Assert.Contains("((pressed & GamepadButtons.Start) != 0 && !(ui?.PadKeyboardOpen ?? false))", Src("Game", "InputFocus.cs"));
        Assert.Contains("public bool PadKeyboardOpen => PadKeyboard.IsOpen && IsOpen;", Src("UI", "ChatUi.cs"));
    }

    [Fact]
    public void Source_KeyboardSendsOnlyThroughTheInputBoxSend()
    {
        var input = Src("UI", "InputBar.cs");
        Assert.Contains("TrySend();", TestSource.Body(input, "internal void SendFromPadKeyboard()"));
        var view = Src("UI", "PadKeyboardView.cs");
        Assert.Single(Regex.Matches(view, @"SendFromPadKeyboard\("));
        Assert.DoesNotContain("Host.Send", view);
        Assert.DoesNotContain("Host.Send", Src("Core", "PadKeyboard.cs"));
    }

    [Fact]
    public void Source_KeyboardStartsNoProgram()
    {
        foreach (var f in new[] { Src("UI", "PadKeyboardView.cs"), Src("Core", "PadKeyboard.cs") })
            foreach (var banned in new[] { "Process", "osk", "TabTip", "ShellExecute", "HttpClient", "Socket" })
                Assert.DoesNotContain(banned, f);
    }

    // ---- review round (Hydra 3, F1-F4, F7)

    private static IEnumerable<(string Path, string Text)> AllSources()
    {
        var root = TestSource.Root();
        foreach (var dir in new[] { "UI", "Game", "Core", "Desktop" })
            foreach (var f in Directory.GetFiles(Path.Combine(root, dir), "*.cs"))
                yield return (dir + "/" + Path.GetFileName(f), Regex.Replace(File.ReadAllText(f), @"//.*?$", "", RegexOptions.Multiline));
        yield return ("Plugin.cs", Src("Plugin.cs"));
    }

    [Fact]
    public void Source_OnlyTheKeyboardsSendOutputCallsThePadSend()
    {
        var callers = AllSources().Where(s => s.Text.Contains("SendFromPadKeyboard(")).Select(s => s.Path).OrderBy(p => p).ToArray();
        Assert.Equal(new[] { "UI/InputBar.cs", "UI/PadKeyboardView.cs" }, callers);
        Assert.Single(Regex.Matches(Src("UI", "InputBar.cs"), @"SendFromPadKeyboard\(")); // its own declaration only
        var apply = TestSource.Body(Src("UI", "PadKeyboardView.cs"), "private void Apply(PadKbOutput o)");
        Assert.Contains("if (o.Send) ui.Input.SendFromPadKeyboard();", apply);
        Assert.Single(Regex.Matches(Src("UI", "PadKeyboardView.cs"), @"SendFromPadKeyboard\("));
    }

    [Fact]
    public void Source_OpenKeyboardBlockReturns_BeforeTheOtherBindings()
    {
        var update = TestSource.Body(Src("UI", "PadNav.cs"), "public void Update(");
        var block = TestSource.Body(update, "if (ui.PadKeyboard.IsOpen)");
        Assert.Contains("ui.PadKeys.Step(pad, deltaTime);", block);
        Assert.EndsWith("return;", block.TrimEnd().TrimEnd('}').TrimEnd()); // the block returns: no other binding runs under the keyboard
        Assert.True(update.IndexOf(block, StringComparison.Ordinal) < update.IndexOf("ContextPressed = Has(", StringComparison.Ordinal));
    }

    [Fact]
    public void Source_PadEditsKeepTheBoxsByteCap()
    {
        var edit = TestSource.Body(Src("UI", "InputBar.cs"), "internal void PadEdit(");
        Assert.Equal(2, Regex.Matches(edit, @"PadKeyboard\.ApplyEdit\([^;]*, MaxInputBytes\);").Count);
        Assert.Equal(2, Regex.Matches(edit, @"ApplyEdit\(").Count);
    }

    [Fact]
    public void Source_PadButtonsMapToTheKeyboardAsDocumented()
    {
        var step = TestSource.Body(Src("UI", "PadKeyboardView.cs"), "public void Step(PadFrame pad, float dt)");
        var map = new (string Pad, string Kb)[]
        {
            ("DpadUp", "Up"), ("DpadDown", "Down"), ("DpadLeft", "Left"), ("DpadRight", "Right"),
            ("South", "Confirm"), ("East", "Cancel"), ("North", "Space"), ("L1", "Shift"), ("Start", "Send"),
        };
        foreach (var (pad, kb) in map)
            Assert.Contains($"if ((h & GamepadButtons.{pad}) != 0) held |= PadKbButtons.{kb};", step);
        Assert.Equal(map.Length, Regex.Matches(step, @"held \|= PadKbButtons\.").Count);
        Assert.Contains("PadKeyboard.StickDir(pad.LeftStick.X, pad.LeftStick.Y)", step);
    }

    [Fact]
    public void Source_StartOnAnEmptyLineSaysWhy_AndFocusIsTakenAsItOpensOrOnAPadPress()
    {
        var send = TestSource.Body(Src("UI", "InputBar.cs"), "internal void SendFromPadKeyboard()");
        var empty = send.IndexOf("ui.SetStatus(EmptyPadSendNote", StringComparison.Ordinal);
        Assert.True(empty > 0 && empty < send.IndexOf("TrySend();", StringComparison.Ordinal));
        var draw = TestSource.Body(Src("UI", "PadKeyboardView.cs"), "public void Draw()");
        Assert.Contains("if (!shown || frame - lastFrame > 1 || (padPressed && !focused)) ImGui.SetNextWindowFocus();", draw);
        Assert.Single(Regex.Matches(draw, @"SetNextWindowFocus\("));
        // a pad press while another window has the focus (a mouse click there) takes it back (final review, item 3)
        Assert.True(draw.IndexOf("padPressed = false;", StringComparison.Ordinal) > draw.IndexOf("SetNextWindowFocus();", StringComparison.Ordinal));
        Assert.True(draw.IndexOf("focused = window.Visible && ImGui.IsWindowFocused();", StringComparison.Ordinal) > draw.IndexOf("new OverlayWindow(\"##pc_padkb\"", StringComparison.Ordinal));
        var step = TestSource.Body(Src("UI", "PadKeyboardView.cs"), "public void Step(PadFrame pad, float dt)");
        Assert.True(step.IndexOf("if (held != 0) padPressed = true;", StringComparison.Ordinal) is var p && p > 0 && p < step.IndexOf("Apply(Kb.Update(held, dt));", StringComparison.Ordinal));
    }
}
