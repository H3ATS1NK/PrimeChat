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
///    input). Turned off by Start (except while the on-screen keyboard is open: there Start sends), window close, combat (setting), logout and unload. Single presses only.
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
    // The game's "Send Tell" (Friend List, party list, target, nameplate, member lists ...) is followed on three paths, so
    // any entry point reaches PrimeChat's input: (1) a hook on RaptureShellModule.SetContextTellTarget, (2) a hook on
    // RaptureShellModule.ChangeChatChannel when it switches to a channel with a target (a tell), (3) each tick, the game's
    // own tell target (RaptureShellModule.TellName/TellWorldId, AgentChatLog.TellPlayerName/TellWorldId) changing.
    // Both hooks run the game's call first, unchanged, and only note the target. Nothing is sent. The hooks keep the name
    // in memory only (the tab then remembers its last tell target like any tell you start in PrimeChat). Diag shows counts
    // per path, never names. bool is passed as byte (1-byte native bool).
    private delegate byte SetContextTellTargetFn(RaptureShellModule* self, Utf8String* playerName, Utf8String* worldName,
        ushort worldId, ulong accountId, ulong contentId, ushort reason, byte setChatType);
    private delegate byte ChangeChatChannelFn(RaptureShellModule* self, int channel, uint linkshellIndex, Utf8String* target, byte setChatType);

    private Hook<SetContextTellTargetFn>? tellHook; // never set back to null: a call racing the unload still finds the original
    private Hook<ChangeChatChannelFn>? channelHook;
    private bool tellHookDisposed;
    private (string Name, ushort WorldId)? gameTell;
    private bool gameTellFromHook = true; // from SetContextTellTarget (a menu click): no quiet periods apply
    private string lastShellTell = "", lastAgentTell = "";
    private bool pollKnown;
    private long loginSeenAt, ownSendAt, incomingId = long.MinValue, incomingAt;
    private const long LoginQuietMs = 5000, OwnSendQuietMs = 1500;

    /// <summary>Counts for diag.txt (no names): each path, and how many tells reached PrimeChat's input.</summary>
    public int ContextTellCalls { get; private set; }
    public int GameSendTells { get; private set; }
    public int ChannelCalls { get; private set; }
    public int ChannelTellCalls { get; private set; }
    public int LastChannel { get; private set; } = -1;
    public int PollShellHits { get; private set; }
    public int PollAgentHits { get; private set; }
    public int GameSendTellsTaken { get; private set; }
    public bool TellHookOn => tellHook != null && !tellHookDisposed;
    public bool ChannelHookOn => channelHook != null && !tellHookDisposed;

    public void StartTellHook()
    {
        if (tellHook != null || channelHook != null) return;
        tellHook = TryHook<SetContextTellTargetFn>((nint)RaptureShellModule.MemberFunctionPointers.SetContextTellTarget, OnSetContextTellTarget, "SetContextTellTarget");
        channelHook = TryHook<ChangeChatChannelFn>((nint)RaptureShellModule.MemberFunctionPointers.ChangeChatChannel, OnChangeChatChannel, "ChangeChatChannel");
    }

    private static Hook<T>? TryHook<T>(nint address, T detour, string what) where T : Delegate
    {
        Hook<T>? h = null;
        try
        {
            if (address == 0) { BridgeLog.Info("game Send Tell: " + what + " not found, not hooked"); return null; }
            h = Svc.Interop.HookFromAddress(address, detour);
            h.Enable();
            return h;
        }
        catch (Exception ex)
        {
            try { h?.Dispose(); } catch { /* best effort */ }
            BridgeLog.Warn(ex, "hook " + what + " (PrimeChat won't follow it)");
            return null;
        }
    }

    /// <summary>Unload: framework thread (ChatHost runs it there), so no "Send Tell" is in flight.</summary>
    public void DisposeTellHook()
    {
        if (tellHookDisposed) return;
        tellHookDisposed = true;
        try { tellHook?.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "unhook SetContextTellTarget"); }
        try { channelHook?.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "unhook ChangeChatChannel"); }
        gameTell = null;
    }

    /// <summary>Logout: the next login gets a few quiet seconds (the game restores its channel then, that's no "Send Tell").</summary>
    public void OnLogout() { loginSeenAt = 0; pollKnown = false; gameTell = null; }

    /// <summary>PrimeChat just handed a line to the game: a "/t Name" in it may change the game's tell target; not a Send Tell.</summary>
    public void NoteOwnSend() => ownSendAt = Environment.TickCount64;

    private byte OnSetContextTellTarget(RaptureShellModule* self, Utf8String* playerName, Utf8String* worldName,
        ushort worldId, ulong accountId, ulong contentId, ushort reason, byte setChatType)
    {
        byte r = 0;
        try
        {
            r = tellHook!.OriginalDisposeSafe(self, playerName, worldName, worldId, accountId, contentId, reason, setChatType);
            if (tellHookDisposed) return r;
            ContextTellCalls++;
            // only a call that switches the game's chat to this tell (what "Send Tell" does)
            if (setChatType != 0 && playerName != null)
            {
                var name = playerName->ToString().Trim();
                if (name.Length > 0) { gameTell = (name, worldId); gameTellFromHook = true; GameSendTells++; }
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "the game's Send Tell"); }
        return r;
    }

    private byte OnChangeChatChannel(RaptureShellModule* self, int channel, uint linkshellIndex, Utf8String* target, byte setChatType)
    {
        byte r = 0;
        try
        {
            r = channelHook!.OriginalDisposeSafe(self, channel, linkshellIndex, target, setChatType);
            if (tellHookDisposed) return r;
            ChannelCalls++;
            LastChannel = channel;
            // a channel change with a person attached is a tell: the person is the one passed in (never a stale field);
            // the world comes from the game's tell target only when that is the same person
            var who = target != null ? target->ToString().Trim() : "";
            if (who.Length > 0 && self != null)
            {
                ChannelTellCalls++;
                ushort wid = 0;
                var at = who.IndexOf('@');
                if (at < 0 && string.Equals(self->TellName.ToString().Trim(), who, StringComparison.OrdinalIgnoreCase)) wid = self->TellWorldId;
                gameTell = (who, wid);
                gameTellFromHook = false; // gets the same quiet periods as the poll (our own "/t" sends, incoming tells)
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "the game's chat channel change"); }
        return r;
    }

    /// <summary>Framework thread, each tick: the game just did "Send Tell" -> PrimeChat's input switches to that tell,
    /// focused and in front. Only while PrimeChat replaces the game's chat (native chat hidden, "Enter opens PrimeChat"
    /// on); the redirect that follows takes the focus off the hidden game box. Nothing is sent here.</summary>
    public void UpdateGameTell(bool nativeHidden, ChatSettings s, IChatUi? ui, uint localWorldId, Func<uint, string> worldName, long lastIncomingTellId)
    {
        var now = Environment.TickCount64;
        // quiet while loading in or changing zones (the game restores its channel then), and a few seconds after
        bool settling;
        try { settling = !Svc.PlayerState.IsLoaded || Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51]; }
        catch { settling = true; }
        if (settling || loginSeenAt == 0) loginSeenAt = now;
        if (lastIncomingTellId != incomingId) { incomingId = lastIncomingTellId; incomingAt = now; } // a tell came in: it may set the reply target
        PollTellTarget(now);
        if (gameTell is not { } t) return;
        var fromContextMenu = gameTellFromHook;
        gameTell = null;
        gameTellFromHook = true;
        if (now - loginSeenAt < LoginQuietMs) return;
        if (!fromContextMenu && (now - ownSendAt < OwnSendQuietMs || now - incomingAt < OwnSendQuietMs)) return;
        if (ui == null || !nativeHidden || !s.RedirectGameChatKey) return;
        var world = t.WorldId != 0 && t.WorldId != localWorldId ? worldName(t.WorldId) : "";
        var target = TellTarget.Format(t.Name, world);
        if (!TellTarget.TryParse(target, out _, out _)) return;
        GameSendTellsTaken++;
        lastNativeTell = target; // the Enter redirect that follows sees no "new" tell and only focuses
        nativeTellKnown = true;
        ui.StartTellFromGame(target);
    }

    /// <summary>The game's own tell target, read each tick: a change that PrimeChat did not cause is a "Send Tell" from a
    /// path the hooks don't see. Never right after login or after PrimeChat sent a line (a typed "/t Name" changes it too).</summary>
    private void PollTellTarget(long now)
    {
        string shell = "", agent = "";
        var tellChannel = false; // the game's chat is on Tell (ClientStructs ChatChannel 0): a target change elsewhere is no Send Tell
        (string, ushort) shellT = ("", 0), agentT = ("", 0);
        try
        {
            var sm = RaptureShellModule.Instance();
            if (sm != null) { shellT = (sm->TellName.ToString().Trim(), sm->TellWorldId); shell = shellT.Item1 + "|" + shellT.Item2; }
            var ag = AgentChatLog.Instance();
            if (ag != null) { agentT = (ag->TellPlayerName.ToString().Trim(), ag->TellWorldId); agent = agentT.Item1 + "|" + agentT.Item2; tellChannel = (int)ag->CurrentChannel == 0; }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "read the game's tell target"); return; }
        var quiet = !pollKnown || now - loginSeenAt < LoginQuietMs || now - ownSendAt < OwnSendQuietMs || now - incomingAt < OwnSendQuietMs;
        if (!quiet && tellChannel && gameTell == null)
        {
            if (shell != lastShellTell && shellT.Item1.Length > 0) { PollShellHits++; gameTell = shellT; gameTellFromHook = false; }
            else if (agent != lastAgentTell && agentT.Item1.Length > 0) { PollAgentHits++; gameTell = agentT; gameTellFromHook = false; }
        }
        lastShellTell = shell;
        lastAgentTell = agent;
        pollKnown = true;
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
        try { WatchStraySlash(nativeHidden, ui); } catch (Exception ex) { BridgeLog.Warn(ex, "the game's chat box after a '/'"); }
        var tell = NativeTellTarget(localWorldId, worldName);
        var throttled = false;
        try
        {
            if (ui == null || !nativeHidden || !s.RedirectGameChatKey) return;
            var m = RaptureAtkModule.Instance();
            if (m == null || !m->IsTextInputActive()) return;
            var p = Svc.GameGui.GetAddonByName(NativeChatHider.ChatLogAddon);
            if (p.IsNull || !m->IsAddonFocused(p.Id)) return;
            // The game's "Send Tell" (Friend List ...) may put "/tell First Last@World " into its own (hidden) chat box
            // and focus it. Take that target before the focus moves and empty the hidden box immediately so a later
            // Enter does not find it again. Only the target is used; nothing is sent.
            var chat = (AddonChatLog*)p.Address;
            var boxTell = TakeTellFromNativeBox(chat, out var boxSlash);
            var tellChanged = tell.Length > 0 && (!nativeTellKnown || !string.Equals(tell, lastNativeTell, StringComparison.OrdinalIgnoreCase));
            m->ClearFocus();
            ClearFocusCalls++;
            if ((boxTell.Length > 0 || boxSlash) && chat != null)
            {
                try { if (chat->TextInput != null) chat->TextInput->SetText(""); }
                catch (Exception ex) { BridgeLog.Warn(ex, "empty the game's chat box"); }
            }
            var now = Environment.TickCount64;
            if (boxSlash)
            {
                // The key was '/': the game opened its (hidden) box with a '/' in it. The '/' moves to PrimeChat's input
                // (the game's box is left empty), so what is typed next stays a command, never plain text on a channel.
                lastRedirect = now;
                Redirects++;
                LastRedirectAt = now;
                BoxSlashTaken++;
                ui.FocusInputForCommand();
                return;
            }
            if (boxTell.Length == 0 && !tellChanged && now - lastRedirect < RedirectThrottleMs)
            {
                throttled = true;
                return;
            }
            lastRedirect = now;
            Redirects++;
            LastRedirectAt = now;
            // A tell target the game set just now ("Send Tell" from the party list, a nameplate, the friend list, or
            // the Reply key): carry it over instead of dropping it. Only the target and channel; nothing is sent.
            if (boxTell.Length > 0)
            {
                BoxTells++;
                ui.StartTellFromGame(boxTell);
            }
            else if (tellChanged)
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
            if (!throttled)
            {
                lastNativeTell = tell;
                nativeTellKnown = true;
            }
        }
    }

    /// <summary>Counts for diag.txt (no text, no names): what the hidden game chat box held when it got the focus.</summary>
    public int BoxTexts { get; private set; }
    public int BoxSlashCommands { get; private set; }
    public int BoxTells { get; private set; }
    public int BoxSlashTaken { get; private set; } // the box held only the '/' of the '/' key: moved to PrimeChat's input
    public int StraySlashes { get; private set; } // a '/' that reached the game's box just after PrimeChat took the key: emptied

    private const long StraySlashMs = 800;

    /// <summary>
    /// The '/' key may reach the game's own chat box a moment after PrimeChat took it (a late character after the
    /// redirect, or the game's '/' key while PrimeChat had the keyboard with the native chat shown). For a short time
    /// after either, a game box holding nothing but "/" is emptied and loses the focus; after a redirect, PrimeChat's
    /// input gets the '/' instead. Only exactly "/": a command typed in the game's own box is never touched.
    /// </summary>
    private void WatchStraySlash(bool nativeHidden, IChatUi? ui)
    {
        var now = Environment.TickCount64;
        var afterRedirect = nativeHidden && now - lastRedirect <= StraySlashMs;
        if (!afterRedirect && now - UI.ChatUi.SlashTakenAt > StraySlashMs) return;
        var p = Svc.GameGui.GetAddonByName(NativeChatHider.ChatLogAddon);
        if (p.IsNull) return;
        var chat = (AddonChatLog*)p.Address;
        if (chat == null || chat->TextInput == null) return;
        if (chat->TextInput->AtkComponentInputBase.RawString.ToString().Trim() != "/") return;
        chat->TextInput->SetText("");
        var m = RaptureAtkModule.Instance();
        if (m != null && m->IsTextInputActive() && m->IsAddonFocused(p.Id)) { m->ClearFocus(); ClearFocusCalls++; }
        StraySlashes++;
        if (afterRedirect) ui?.FocusInputForCommand();
    }
    public int LabelTellish { get; private set; } // the hidden box's channel label looked like a tell ("Tell" or "@" in it)

    /// <summary>
    /// "First Last" / "First Last@World" when the hidden game chat box holds a tell command ("/tell ..." or "/t ...",
    /// what the game's "Send Tell" may write there). "" otherwise (the box is left alone).
    /// </summary>
    private string TakeTellFromNativeBox(AddonChatLog* chat, out bool slashOnly)
    {
        slashOnly = false;
        try
        {
            if (chat == null) return "";
            var label = chat->CurrentChannelTextNode != null ? chat->CurrentChannelTextNode->NodeText.ToString() : "";
            if (label.Contains('@') || label.Contains("Tell", StringComparison.OrdinalIgnoreCase)) LabelTellish++;
            if (chat->TextInput == null) return "";
            var raw = chat->TextInput->AtkComponentInputBase.RawString.ToString().Trim();
            if (raw.Length == 0) return "";
            BoxTexts++;
            if (!raw.StartsWith('/')) return "";
            BoxSlashCommands++;
            if (raw == "/") { slashOnly = true; return ""; } // the '/' key opened it: the caller moves the '/' to PrimeChat
            var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3) return ""; // exactly what the game writes: "/tell First Last[@World]" (never text after it)
            var cmd = parts[0].ToLowerInvariant();
            if (cmd != "/tell" && cmd != "/t") return "";
            var target = parts[1] + " " + parts[2]; // First Last[@World]; anything after it is not part of the name
            return TellTarget.TryParse(target, out _, out _) ? target : "";
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "read the game's chat box");
            return "";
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
        var leave = ((pressed & GamepadButtons.Start) != 0 && !(ui?.PadKeyboardOpen ?? false)) // safety net: always a way back to the game (on the keyboard Start sends)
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
