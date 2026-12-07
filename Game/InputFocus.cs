// See docs/dev/DESIGN.md §6.8.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.GamePad;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using PrimeChat.Contracts;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Keyboard focus helpers and controller mode. Keyboard/mouse stay first-class; the controller is an extra:
///  - Enter redirect: while the native chat is hidden, the game's own "open chat" (Enter, '/', the pad's chat button)
///    activates the hidden native input; we clear that focus and put the cursor in PrimeChat's input instead.
///  - Optional focus key (single press, edge-detected; never while a game or ImGui text field has focus).
///  - Controller mode: IGamepadState.EnableGamepadNav (ImGui gamepad navigation drives PrimeChat, the game gets no pad
///    input). Turned off by Start, window close, combat (setting), logout and unload. Single presses only.
/// Framework thread only.
/// </summary>
internal sealed unsafe class InputFocus
{
    private const long RedirectThrottleMs = 250;
    private const long PadCloseGraceMs = 1500;

    private static readonly GamepadButtons[] Buttons =
    {
        GamepadButtons.DpadUp, GamepadButtons.DpadDown, GamepadButtons.DpadLeft, GamepadButtons.DpadRight,
        GamepadButtons.North, GamepadButtons.South, GamepadButtons.West, GamepadButtons.East,
        GamepadButtons.L1, GamepadButtons.L2, GamepadButtons.L3, GamepadButtons.R1, GamepadButtons.R2, GamepadButtons.R3,
        GamepadButtons.Select, GamepadButtons.Start,
    };

    private long lastRedirect;
    private bool focusKeyWasDown;
    private bool padRequested;
    private long padRequestedAt;
    private bool navBefore;
    private GamepadButtons prevHeld;

    /// <summary>Latest controller frame (built each tick).</summary>
    public PadFrame Frame { get; private set; }

    // ---- counters for diag.txt (counts and times only)
    public int Redirects { get; private set; }
    public long LastRedirectAt { get; private set; }
    public int ClearFocusCalls { get; private set; }
    public int TellPrefills { get; private set; }

    // The game's own tell target as last seen (AgentChatLog). When it changes and the game opens its chat input in the
    // same moment (party list "Send Tell", the Reply key...), the tell target is carried over to PrimeChat's input.
    private string lastNativeTell = "";
    private bool nativeTellKnown;

    // ---------------- the game's own "Send Tell" ----------------
    // Every "Send Tell" in a game menu (Friend List, party list, target, nameplate, Linkshell / FC member lists ...) goes
    // through RaptureShellModule.SetContextTellTarget. We let the game do its part unchanged, note the name and world it
    // set, and on the next framework tick put PrimeChat's input on that tell. Nothing is sent. The hook itself keeps the
    // name in memory only (the tab then remembers its last tell target like any tell you start in PrimeChat).
    // bool is passed as byte: the native function takes and returns a 1-byte bool. Not hooked: the Foray variants.
    private delegate byte SetContextTellTargetFn(RaptureShellModule* self, Utf8String* playerName, Utf8String* worldName,
        ushort worldId, ulong accountId, ulong contentId, ushort reason, byte setChatType);

    private Hook<SetContextTellTargetFn>? tellHook; // never set back to null: a call racing the unload still finds the original
    private bool tellHookDisposed;
    private (string Name, ushort WorldId)? gameTell;

    /// <summary>The game's "Send Tell" seen (calls that switch the chat to a tell) and how many reached PrimeChat's input.</summary>
    public int GameSendTells { get; private set; }
    public int GameSendTellsTaken { get; private set; }
    public bool TellHookOn => tellHook != null && !tellHookDisposed;

    public void StartTellHook()
    {
        if (tellHook != null) return;
        Hook<SetContextTellTargetFn>? h = null;
        try
        {
            var address = (nint)RaptureShellModule.MemberFunctionPointers.SetContextTellTarget;
            if (address == 0) { BridgeLog.Info("game Send Tell: function not found, not hooked"); return; }
            h = Svc.Interop.HookFromAddress<SetContextTellTargetFn>(address, OnSetContextTellTarget);
            h.Enable();
            tellHook = h;
        }
        catch (Exception ex)
        {
            try { h?.Dispose(); } catch { /* best effort */ }
            BridgeLog.Warn(ex, "hook the game's Send Tell (PrimeChat won't follow it)");
        }
    }

    /// <summary>Unload: framework thread (ChatHost runs it there), so no "Send Tell" is in flight.</summary>
    public void DisposeTellHook()
    {
        if (tellHookDisposed) return;
        tellHookDisposed = true;
        try { tellHook?.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "unhook the game's Send Tell"); }
        gameTell = null;
    }

    private byte OnSetContextTellTarget(RaptureShellModule* self, Utf8String* playerName, Utf8String* worldName,
        ushort worldId, ulong accountId, ulong contentId, ushort reason, byte setChatType)
    {
        byte r = 0;
        try
        {
            r = tellHook!.OriginalDisposeSafe(self, playerName, worldName, worldId, accountId, contentId, reason, setChatType);
            // only a call that switches the game's chat to this tell (what "Send Tell" does)
            if (!tellHookDisposed && setChatType != 0 && playerName != null)
            {
                var name = playerName->ToString().Trim();
                if (name.Length > 0) { gameTell = (name, worldId); GameSendTells++; }
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "the game's Send Tell"); }
        return r;
    }

    /// <summary>Framework thread, each tick: the game just did "Send Tell" -> PrimeChat's input switches to that tell,
    /// focused and in front. Only while PrimeChat replaces the game's chat (native chat hidden, "Enter opens PrimeChat"
    /// on); the redirect that follows takes the focus off the hidden game box. Nothing is sent here.</summary>
    public void UpdateGameTell(bool nativeHidden, ChatSettings s, IChatUi? ui, uint localWorldId, Func<uint, string> worldName)
    {
        if (gameTell is not { } t) return;
        gameTell = null;
        if (ui == null || !nativeHidden || !s.RedirectGameChatKey) return;
        var world = t.WorldId != 0 && t.WorldId != localWorldId ? worldName(t.WorldId) : "";
        var target = TellTarget.Format(t.Name, world);
        if (!TellTarget.TryParse(target, out _, out _)) return;
        GameSendTellsTaken++;
        lastNativeTell = target; // the Enter redirect that follows sees no "new" tell and only focuses
        nativeTellKnown = true;
        ui.StartTellFromGame(target);
    }

    /// <summary>True when the game's own chat text input (the hidden native box) currently has focus.</summary>
    public static bool NativeChatInputActive()
    {
        var m = RaptureAtkModule.Instance();
        if (m == null || !m->IsTextInputActive()) return false;
        var p = Svc.GameGui.GetAddonByName(NativeChatHider.ChatLogAddon);
        return !p.IsNull && m->IsAddonFocused(p.Id);
    }

    // ---------------- Enter redirect ----------------

    public void UpdateRedirect(bool nativeHidden, ChatSettings s, IChatUi? ui, uint localWorldId, Func<uint, string> worldName)
    {
        var tell = NativeTellTarget(localWorldId, worldName);
        try
        {
            if (ui == null || !nativeHidden || !s.RedirectGameChatKey) return;
            var m = RaptureAtkModule.Instance();
            if (m == null || !m->IsTextInputActive()) return;
            var p = Svc.GameGui.GetAddonByName(NativeChatHider.ChatLogAddon);
            if (p.IsNull || !m->IsAddonFocused(p.Id)) return;
            m->ClearFocus();
            ClearFocusCalls++;
            var now = Environment.TickCount64;
            if (now - lastRedirect < RedirectThrottleMs) return;
            lastRedirect = now;
            Redirects++;
            LastRedirectAt = now;
            // A tell target the game set just now ("Send Tell" from the party list, a nameplate, the friend list, or
            // the Reply key): carry it over instead of dropping it. Only the target and channel; nothing is sent.
            if (tell.Length > 0 && (!nativeTellKnown || !string.Equals(tell, lastNativeTell, StringComparison.OrdinalIgnoreCase)))
            {
                TellPrefills++;
                ui.StartTellFromGame(tell);
            }
            else
            {
                ui.FocusInputFromGameKey();
            }
        }
        finally
        {
            lastNativeTell = tell;
            nativeTellKnown = true;
        }
    }

    /// <summary>
    /// The game's chat channel when it is a tell, as "First Last" or "First Last@World" (other worlds); "" otherwise.
    /// AgentChatLog.CurrentChannel 0 = Tell (Say 1, Party 2, Alliance 3 in ClientStructs' ChatChannel).
    /// </summary>
    private static string NativeTellTarget(uint localWorldId, Func<uint, string> worldName)
    {
        try
        {
            var ag = AgentChatLog.Instance();
            if (ag == null || (int)ag->CurrentChannel != 0) return "";
            var name = ag->TellPlayerName.ToString().Trim();
            if (name.Length == 0) return "";
            uint wid = ag->TellWorldId;
            var world = wid != 0 && wid != localWorldId ? worldName(wid) : "";
            var target = TellTarget.Format(name, world);
            return TellTarget.TryParse(target, out _, out _) ? target : "";
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "read the game's tell target");
            return "";
        }
    }

    // ---------------- optional focus key ----------------

    public void UpdateFocusKey(ChatSettings s, IChatUi? ui)
    {
        var vk = s.FocusKey;
        if (ui == null || vk <= 0 || !Svc.Keys.IsVirtualKeyValid(vk))
        {
            focusKeyWasDown = false;
            return;
        }
        var down = Svc.Keys[vk]
                   && Svc.Keys[VirtualKey.CONTROL] == s.FocusKeyCtrl
                   && Svc.Keys[VirtualKey.SHIFT] == s.FocusKeyShift
                   && Svc.Keys[VirtualKey.MENU] == s.FocusKeyAlt;
        if (down && !focusKeyWasDown && !AnyTextInputActive()) ui.FocusInput();
        focusKeyWasDown = down;
    }

    private static bool AnyTextInputActive()
    {
        var m = RaptureAtkModule.Instance();
        if (m != null && m->IsTextInputActive()) return true;
        try { return ImGui.GetIO().WantTextInput; }
        catch { return false; }
    }

    // ---------------- controller mode ----------------

    public void SetPadMode(bool on)
    {
        if (!on && !padRequested) return; // never touch a setting PrimeChat did not change
        if (on && !padRequested) navBefore = ReadNav(); // restore exactly this on the way out
        padRequested = on;
        padRequestedAt = Environment.TickCount64;
        // Off: put back what was there before (another plugin may have had gamepad nav on), not a blanket "false".
        try { Svc.Gamepad.EnableGamepadNav = on || navBefore; }
        catch (Exception ex) { BridgeLog.Warn(ex, "controller mode switch"); }
        var mode = ReadNav();
        Frame = Frame with { PadMode = on && mode };
    }

    /// <summary>Each tick: build the frame, and leave controller mode on Start / close / combat / logout.</summary>
    public void UpdatePad(ChatSettings s, IChatUi? ui)
    {
        var mode = ReadNav();
        GamepadButtons held = 0;
        Vector2 ls = default, rs = default;
        try
        {
            // Raw() only: Dalamud documents Pressed/Released/Repeat as unreliable while ImGui gamepad nav is on, so
            // presses are edge-detected here from the raw held state of the previous tick.
            var g = Svc.Gamepad;
            foreach (var b in Buttons)
                if (g.Raw(b) > 0) held |= b;
            ls = g.LeftStick;
            rs = g.RightStick;
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "controller read"); }
        var pressed = held & ~prevHeld;
        prevHeld = held;
        Frame = new PadFrame(mode && padRequested, pressed, held, ls, rs);

        if (!padRequested) return;
        var leave = (pressed & GamepadButtons.Start) != 0                       // safety net: always a way back to the game
                    || !Svc.ClientState.IsLoggedIn
                    || (s.PadModeExitOnCombat && Svc.Condition[ConditionFlag.InCombat])
                    || (ui != null && !ui.IsOpen && Environment.TickCount64 - padRequestedAt > PadCloseGraceMs);
        if (leave) SetPadMode(false);
    }

    /// <summary>Turns controller mode off if PrimeChat turned it on (unload, logout).</summary>
    public void PadOff()
    {
        if (!padRequested) return;
        SetPadMode(false);
    }

    private bool ReadNav()
    {
        try { return Svc.Gamepad.EnableGamepadNav; }
        catch { return false; }
    }
}
