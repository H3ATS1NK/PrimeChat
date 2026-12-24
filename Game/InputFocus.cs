// See docs/dev/DESIGN.md §6.8.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.GamePad;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.Text.SeStringHandling;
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
    private bool padCutsceneBefore;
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
    /// <summary>The game's channel changes without a person, and how many of them reached PrimeChat's input as a channel key.</summary>
    public int ChannelKeysSeen { get; private set; }
    public int ChannelKeysTaken { get; private set; }
    private readonly GameChannelKey channelKey = new();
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
            // Forward the native arguments unchanged. Only the name and world go to the composer.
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
            // A matching name on a previous shell target does not establish this target’s world.
            var who = target != null ? target->ToString().Trim() : "";
            if (who.Length > 0 && self != null)
            {
                ChannelTellCalls++;
                gameTell = (who, 0);
                gameTellFromHook = false; // gets the same quiet periods as the poll (our own "/t" sends, incoming tells)
                channelKey.Note(0, 0, false, Environment.TickCount64); // a tell: no channel key waits
            }
            else
            {
                // no person: a channel key (Alt+S, Alt+F, the player's own binds) or the game setting its channel. It
                // only counts when the game's chat box gets the focus right after (UpdateRedirect).
                ChannelKeysSeen++;
                channelKey.Note(channel, linkshellIndex, setChatType != 0, Environment.TickCount64);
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
        var target = TellTarget.FromNative(t.Name, t.WorldId, worldName);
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

    public void UpdateRedirect(bool nativeHidden, ChatSettings s, IChatUi? ui, uint localWorldId, Func<uint, string> worldName,
        Func<uint, bool, bool, PendingItemLink?> makeLink)
    {
        try { WatchStraySlash(nativeHidden, ui); } catch (Exception ex) { BridgeLog.Warn(ex, "the game's chat box after a '/'"); }
        var tell = NativeTellTarget(localWorldId, worldName);
        var throttled = false;
        try
        {
            if (ui == null || !nativeHidden || !s.RedirectGameChatKey) return;
            var p = Svc.GameGui.GetAddonByName(ChatLogName);
            if (p.IsNull) return;
            var chat = (AddonChatLog*)p.Address;
            var m = RaptureAtkModule.Instance();
            if (m == null || !m->IsTextInputActive() || !m->IsAddonFocused(p.Id))
            {
                // Prime Chat owns the input, so nothing may stay in the hidden box, focused or not (the game's Link may
                // fill it without focusing it, or a draft was there when the box was hidden): it moves to Prime Chat.
                TakeIdleBox(chat, ui, makeLink);
                return;
            }
            // The game's "Send Tell" (Friend List ...) may put "/tell First Last@World " into its own (hidden) chat box
            // and focus it. Take that target before the focus moves and empty the hidden box immediately so a later
            // Enter does not find it again. Only the target is used; nothing is sent. Anything else the game wrote there
            // (its Link: "<item>", "<flag>" ...) moves to Prime Chat's input.
            var box = ReadNativeBox(chat);
            var boxTell = box.Kind == GameBoxKind.Tell ? box.Text : "";
            var boxSlash = box.Kind == GameBoxKind.Slash;
            var tellChanged = tell.Length > 0 && (!nativeTellKnown || !string.Equals(tell, lastNativeTell, StringComparison.OrdinalIgnoreCase));
            m->ClearFocus();
            ClearFocusCalls++;
            if (box.Kind != GameBoxKind.Empty) EmptyBox(chat);
            var now = Environment.TickCount64;
            if (box.Kind == GameBoxKind.Text)
            {
                lastRedirect = now;
                Redirects++;
                LastRedirectAt = now;
                BoxTextTaken++;
                if (tellChanged) { TellPrefills++; ui.StartTellFromGame(tell); }
                HandOver(box.Text, ui, makeLink, focus: true);
                return;
            }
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
            else if (channelKey.Take(now) is { } keyChannel)
            {
                // The game's channel key opened its (hidden) box on that channel: Prime Chat's input takes the channel
                // with the keyboard, as the game's own chat would. Nothing is sent.
                ChannelKeysTaken++;
                ui.SwitchChannelFromGame(keyChannel.Channel, keyChannel.Always);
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
    /// What the hidden game chat box holds as it gets the focus (Core/GameBox.Read): a tell command the game's "Send Tell"
    /// wrote ("/tell First Last[@World]"), the '/' of the '/' key, or other text (the game's Link). Empty when unreadable.
    /// </summary>
    private GameBoxRead ReadNativeBox(AddonChatLog* chat)
    {
        try
        {
            if (chat == null) return default;
            var label = chat->CurrentChannelTextNode != null ? chat->CurrentChannelTextNode->NodeText.ToString() : "";
            if (label.Contains('@') || label.Contains("Tell", StringComparison.OrdinalIgnoreCase)) LabelTellish++;
            var box = GameBox.Read(BoxText(chat));
            if (box.Kind != GameBoxKind.Empty) BoxTexts++;
            if (box.Kind is GameBoxKind.Slash or GameBoxKind.Tell || (box.Kind == GameBoxKind.Text && box.Text.StartsWith('/'))) BoxSlashCommands++;
            return box;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "read the game's chat box");
            return default;
        }
    }

    // ---------------- what the game writes into its own chat box ----------------
    // Check before hiding, clearing or redirecting the native editor. Temporary tell context and
    // mutable agent-only links cannot be reconstructed from their text. Preserve the whole draft.
    private bool nativeDraft;

    public bool NeedsNativeInput(DeliveryContext context, IChatUi? ui, Func<uint, bool, bool, PendingItemLink?> makeLink)
    {
        if (!context.Group.Ready || context.NativeTells) return true;
        var agent = AgentChatLog.Instance();
        var tell = gameTell != null || (agent != null && (int)agent->CurrentChannel == 0);
        var addon = Svc.GameGui.GetAddonByName(ChatLogName);
        var chat = addon.IsNull ? null : (AddonChatLog*)addon.Address;
        if (chat == null || chat->TextInput == null) return true;
        if (chat->TextInput->AtkComponentInputBase.RawString.AsSpan().IsEmpty)
        {
            nativeDraft = false;
            return context.KeepNative(tell, "");
        }
        // Once deferred, a partly edited draft stays with the game through the rest of the edit.
        if (nativeDraft) return true;

        var raw = BoxText(chat).TrimStart();
        // A dynamic target such as /tell <t> needs the native parser and its current target.
        if (TellTarget.IsCommand(raw[..OutgoingBuilder.CommandEnd(raw)]) && raw.Contains('<')) return true;
        if (raw.Length == 0 || context.KeepNative(tell, raw) || GameBox.Contains(raw, GameLinkWords.AgentOnly))
            return true;
        if (GameBox.Contains(raw, GameLinkWords.Flag) && ChatEnvironment.ReadPin() == null) return true;
        if (!GameBox.Contains(raw, GameLinkWords.Item)) return false;

        // Native chat keeps a single item selection. Two placeholders cannot be attributed independently.
        var count = 0;
        foreach (var token in GameLinkWords.Item)
            for (var i = 0; (i = raw.IndexOf(token, i, StringComparison.OrdinalIgnoreCase)) >= 0; i += token.Length)
                if (++count > 1) return true;
        if (agent == null || ui?.RoomForItem != true) return true;
        var linked = GameBox.LinkedItem(agent->LinkedItem.ItemId, (byte)agent->LinkedItem.Flags);
        return linked is not { } item || makeLink(item.ItemId, item.Hq, item.Collectible) == null;
    }

    public void DeferToGame()
    {
        gameTell = null;
        nativeDraft = true;
        pollKnown = nativeTellKnown = boxWasEmpty = false;
        lastNativeTell = "";
        channelKey.Note(0, 0, false, Environment.TickCount64);
    }

    private static ReadOnlySpan<byte> ChatLogName => "ChatLog"u8;
    private bool boxWasEmpty = true;

    /// <summary>Counts for diag.txt (no text): what moved from the game's box to Prime Chat's input.</summary>
    public int BoxTextTaken { get; private set; }
    public int IdleBoxTaken { get; private set; }
    public int ShownBoxLinksTaken { get; private set; }
    public int ItemLinksTaken { get; private set; }
    public int FlagLinksTakenQuietly { get; private set; } // a map flag moved without taking the keyboard from the game

    /// <summary>
    /// Each tick, before the game's chat is shown or hidden for this tick (so a Link into a hidden box never flashes it up):
    /// the game's Link while Prime Chat does not own the input. Reads only the box's length unless it just filled.
    /// </summary>
    public void UpdateGameLinks(bool nativeHidden, ChatSettings s, IChatUi? ui, Func<uint, bool, bool, PendingItemLink?> makeLink)
    {
        var p = Svc.GameGui.GetAddonByName(ChatLogName);
        var chat = p.IsNull ? null : (AddonChatLog*)p.Address;
        if (chat == null || chat->TextInput == null) { boxWasEmpty = true; return; }
        var empty = chat->TextInput->AtkComponentInputBase.RawString.AsSpan().IsEmpty;
        var wasEmpty = boxWasEmpty;
        boxWasEmpty = empty;
        if (empty || !wasEmpty || ui == null || !s.GameLinksToPrimeChat) return;
        if (nativeHidden && s.RedirectGameChatKey) return; // Prime Chat owns the input: UpdateRedirect moves everything
        var raw = BoxText(chat);
        if (!GameBox.OnlyLinks(raw, GameLinkWords.Links)) return;
        EmptyBox(chat);
        boxWasEmpty = true;
        var m = RaptureAtkModule.Instance();
        if (m != null && m->IsTextInputActive() && m->IsAddonFocused(p.Id)) { m->ClearFocus(); ClearFocusCalls++; }
        ShownBoxLinksTaken++;
        HandOver(raw, ui, makeLink, focus: true);
    }

    /// <summary>Prime Chat owns the input and the hidden box is not focused: whatever is in it moves to Prime Chat's input
    /// (with the cursor only when it holds a link, so a moved draft never takes the keyboard from the game).</summary>
    private void TakeIdleBox(AddonChatLog* chat, IChatUi ui, Func<uint, bool, bool, PendingItemLink?> makeLink)
    {
        if (chat == null || chat->TextInput == null) return;
        if (chat->TextInput->AtkComponentInputBase.RawString.AsSpan().IsEmpty) return; // the usual case: no allocation
        var box = GameBox.Read(BoxText(chat));
        EmptyBox(chat);
        if (box.Kind is GameBoxKind.Empty or GameBoxKind.Slash) return; // blank, or a lone '/' left behind: nothing to keep
        var text = box.Kind == GameBoxKind.Tell ? "/tell " + box.Text : box.Text;
        var link = GameBox.Contains(text, GameLinkWords.Links);
        IdleBoxTaken++;
        if (link)
        {
            var now = Environment.TickCount64;
            lastRedirect = now; // the game may focus its box a tick later: that redirect only focuses
            LastRedirectAt = now;
        }
        HandOver(text, ui, makeLink, focus: link);
    }

    /// <summary>The text to Prime Chat's input; an item placeholder in it brings the game's linked item along.</summary>
    private void HandOver(string text, IChatUi ui, Func<uint, bool, bool, PendingItemLink?> makeLink, bool focus)
    {
        // 2026-12-17 (a tester: Ctrl+right-click on the map "works only after a 5th or 6th click", "chat gets focused").
        // Ctrl+right-click on the map sets the flag and writes "<flag>" into the game's box. Focusing Prime Chat's input
        // for it took the keyboard from the game (ImGui wants text input), so the game no longer saw Ctrl and the next
        // clicks on the map did not place the flag. A flag stays in Prime Chat's line without the cursor: the map keeps
        // working, and the chat key (or a click on the input) sends it as usual.
        if (focus && GameBox.OnlyLinks(text, GameLinkWords.Flag)) { focus = false; FlagLinksTakenQuietly++; }
        var isLink = GameBox.NeedsTrailingSpace(text, GameLinkWords.Links);
        PendingItemLink? item = null;
        if (GameBox.Contains(text, GameLinkWords.Item))
        {
            try
            {
                var ag = AgentChatLog.Instance();
                var linked = ag == null ? null : GameBox.LinkedItem(ag->LinkedItem.ItemId, (byte)ag->LinkedItem.Flags);
                if (linked is { } li) { item = makeLink(li.ItemId, li.Hq, li.Collectible); if (item != null) ItemLinksTaken++; }
            }
            catch (Exception ex) { BridgeLog.Warn(ex, "read the game's linked item"); } // a raw placeholder cannot pass delivery checks
        }
        ui.TakeFromGameBox(text, item, GameLinkWords.Item, focus, isLink);
    }

    /// <summary>The box's text (macros as their text, as Dalamud reads them). "" when empty or unreadable.</summary>
    private static string BoxText(AddonChatLog* chat)
    {
        try
        {
            if (chat == null || chat->TextInput == null) return "";
            var span = chat->TextInput->AtkComponentInputBase.RawString.AsSpan();
            return span.IsEmpty ? "" : SeString.Parse(span.ToArray()).TextValue;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "read the game's chat box");
            return "";
        }
    }

    private static void EmptyBox(AddonChatLog* chat)
    {
        try { if (chat != null && chat->TextInput != null) chat->TextInput->SetText(""); }
        catch (Exception ex) { BridgeLog.Warn(ex, "empty the game's chat box"); }
    }

    /// <summary>
    /// The game's chat channel when it is a tell, including its world when available; "" otherwise.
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
            var target = TellTarget.FromNative(name, wid, worldName);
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

        // A cutscene starting hands the pad back to the game (it is needed to advance or skip it), as it did when
        // PrimeChat was hidden there. Only the start: controller mode can be switched on again inside a long cutscene.
        var cutscene = false;
        try { cutscene = Svc.PluginInterface.UiBuilder.CutsceneActive; } catch { }
        var cutsceneStarted = cutscene && !padCutsceneBefore;
        padCutsceneBefore = cutscene;

        if (!padRequested) return;
        var leave = cutsceneStarted || ((pressed & GamepadButtons.Start) != 0 && !(ui?.PadKeyboardOpen ?? false)) // safety net: always a way back to the game (on the keyboard Start sends)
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
