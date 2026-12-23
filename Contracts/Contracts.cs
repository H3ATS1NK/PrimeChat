// SHARED CONTRACT between B (game bridge, implements IChatHost) and C (UI, implements IChatUi).
// Frozen: changing anything here needs agreement of B and C (and A if a Core type is involved). See DESIGN.md §5.
// May use Core types, System.*, and Dalamud's ImGui/gamepad value types; never FFXIVClientStructs or Svc.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.GamePad;
using PrimeChat.Core;

namespace PrimeChat.Contracts;

public enum FontRole : byte
{
    /// <summary>Message text.</summary>
    Regular,
    /// <summary>Sender names (and headers).</summary>
    Bold,
    /// <summary>Timestamps, channel tags, badges (about 80% of Regular).</summary>
    Small,
}

/// <summary>Item facts for the hover tooltip (Lumina Item / EventItem sheet). Strings are plain text.</summary>
public sealed record ItemTooltip(
    uint ItemId, bool Hq, string Name, uint IconId, int ItemLevel, int EquipLevel,
    string Category, byte Rarity, string Description, bool Untradable, bool Unique,
    bool CanEquip = false, bool UsedInRecipe = false);

/// <summary>Status effect facts for hover tooltips (Lumina Status sheet).</summary>
public sealed record StatusTooltip(uint StatusId, string Name, uint IconId, string Description);

/// <summary>Achievement facts for hover tooltips (Lumina Achievement sheet).</summary>
public sealed record AchievementTooltip(uint AchievementId, string Name, uint IconId, string Description, int Points);

/// <summary>One frame of controller input as seen by PrimeChat. Pressed = went down this frame.</summary>
public readonly record struct PadFrame(bool PadMode, GamepadButtons Pressed, GamepadButtons Held, Vector2 LeftStick, Vector2 RightStick);

public enum SendStatus : byte
{
    /// <summary>Queued; the game will process it on the next framework tick.</summary>
    Queued,
    /// <summary>OutgoingLine was not Ok (see Reason).</summary>
    Rejected,
    /// <summary>More than 5 sends in 3 seconds, or one already queued this frame.</summary>
    RateLimited,
    NotLoggedIn,
    /// <summary>The game refused it before processing (e.g. the sanitiser would change the text). Message explains.</summary>
    Refused,
}

public readonly record struct SendResult(SendStatus Status, SendRejectReason Reason, string Message)
{
    public bool Ok => Status == SendStatus.Queued;
}

/// <summary>
/// Everything the UI needs from the game side. Implemented by B (Game/ChatHost.cs).
/// Threading: all members are called from the UI draw (game main thread). None of them throws: failures return
/// false/null/a SendResult and are logged by B (without chat content).
/// </summary>
public interface IChatHost
{
    // ---- model ----
    ChatStore Store { get; }
    IHistoryStore History { get; }
    /// <summary>Deletes every history file and the write queue on the background history worker (never in the draw).</summary>
    void DeleteAllHistory();
    /// <summary>True from DeleteAllHistory until the background worker has finished deleting.</summary>
    bool HistoryDeletePending { get; }
    /// <summary>The live settings object (part of B's Configuration). The UI edits it in place, then calls SettingsChanged.</summary>
    ChatSettings Settings { get; }
    /// <summary>
    /// Persist (debounced ~1 s) and apply: font rebuild if family/size changed, Store.SetTabs when tabsChanged,
    /// history options, native-chat hide state, focus key.
    /// </summary>
    void SettingsChanged(bool tabsChanged = false);

    // ---- identity (local only, never logged or sent anywhere) ----
    bool IsLoggedIn { get; }
    /// <summary>2026-12-10 auto channel: where the player is (duty kind, party, alliance, Free Company), read on the game
    /// thread once per framework update. Ready false = cannot tell now.</summary>
    GroupFacts GroupFacts => default;
    /// <summary>2026-12-10 auto channel: the state the host follows every framework tick; the input box delivers from it.</summary>
    AutoChannelDriver AutoChannel { get; }
    /// <summary>"First Last", "" when logged out.</summary>
    string LocalPlayerName { get; }
    string LocalWorldName { get; }
    /// <summary>2026-12-06 tell world: the home world PrimeChat last saw this "First Last" on (chat, links), or null.</summary>
    string? KnownWorld(string playerName) => null;
    /// <summary>2026-12-06 pop out: the game's ScreenMode (0 windowed, 1 full screen, 2 borderless windowed), -1 unknown.</summary>
    int GameScreenMode => -1;
    /// <summary>Game's LogNameType setting (0=Full, 1=Last initial, 2=First initial, 3=Initials).</summary>
    int GameLogNameType => 0;
    /// <summary>Real name of Linkshell 1-8 or CWLS 1-8 if joined, else null.</summary>
    string? SendChannelName(SendChannel channel) => null;
    /// <summary>The player's own keys for the game's chat keybinds, as last read from the game (empty when not read:
    /// the default letters apply). Core/GameChatKeys.cs.</summary>
    IReadOnlyList<GameChatKey> GameChatKeys => Array.Empty<GameChatKey>();

    // ---- companion window (DESIGN.md §10) ----
    /// <summary>The companion app is connected right now.</summary>
    bool CompanionConnected => false;
    /// <summary>The desktop window (an OS window inside the plugin) is open.</summary>
    bool DesktopWindowOpen => false;
    /// <summary>Opens the desktop window on that tab, or closes it.</summary>
    void ToggleDesktopWindow(string? tabId) { }
    void ToggleWpfSpike() { }
    /// <summary>The companion app has run on this PC before (so OpenCompanion can start it).</summary>
    bool CompanionAppFound => false;
    /// <summary>Starts the companion app the player installed. False when it is not found or could not start.</summary>
    bool OpenCompanion() => false;

    // ---- sending: called ONLY by the input box when the player presses Enter ----
    /// <summary>Re-checks line.Ok, rate-limits, and queues it for the game's own chat processing on the framework thread.</summary>
    SendResult Send(OutgoingLine line);

    // ---- links ----
    ItemTooltip? GetItemTooltip(uint itemId, bool hq);
    /// <summary>2026-12-12 item link hover: the draw hovers (or controller-focuses) an item link at linkRect (game-window
    /// coordinates), every frame it does. True: the game's own item tooltip shows the item (or is about to), so Prime Chat
    /// draws no card; false: Prime Chat draws its own (the setting, a window outside the game, or the game's tooltip did not
    /// show). The bridge closes the game's tooltip once no item link is hovered (Core/GameItemTip.cs).</summary>
    bool HoverItemInGame(LinkInfo item, HudRect linkRect, bool fromPad) => false;
    /// <summary>Status effect details for LinkKind.Status tooltips; null if unknown.</summary>
    StatusTooltip? GetStatusTooltip(uint statusId) => null;
    /// <summary>Achievement details for LinkKind.Achievement tooltips; null if unknown.</summary>
    AchievementTooltip? GetAchievementTooltip(uint achievementId) => null;
    /// <summary>Quest or Status name for LinkKind.Quest/Status tooltips; null if unknown.</summary>
    string? GetRowName(LinkKind kind, uint rowId);
    /// <summary>2026-12-12 party tags: every job's short name, role and icon from the game's ClassJob sheet (empty until read).</summary>
    JobTable Jobs => JobTable.Empty;
    /// <summary>Game icon texture (cached by Dalamud). False while loading or unknown.</summary>
    bool TryGetIcon(uint iconId, bool hq, out ImTextureID texture, out Vector2 size);
    /// <summary>Loads an embedded PrimeChat icon-pack sprite atlas (cached by Dalamud). False while loading or unavailable.</summary>
    bool TryGetIconPackAtlas(ChatIconPack pack, out ImTextureID texture, out Vector2 size)
    {
        texture = default;
        size = default;
        return false;
    }
    bool FontIconsReady => false;
    float FontIconAspect(uint iconId) => 0f;
    bool TryGetFontIcon(uint iconId, out ImTextureID texture, out Vector2 uv0, out Vector2 uv1, out float aspect)
    {
        texture = default; uv0 = default; uv1 = default; aspect = 0f; return false;
    }
    /// <summary>Opens the game map at the link's flag (IGameGui.OpenMapWithMapLink). False if the game refused.</summary>
    bool OpenMap(LinkInfo map);
    /// <summary>Puts the player's map flag at the link's place (AgentMap.SetFlagMapMarker), without opening the map, so a
    /// "&lt;flag&gt;" sent next carries this place. False if the game refused.</summary>
    bool SetMapFlag(LinkInfo map) => false;
    bool TryOnItem(uint itemId) => false;
    bool CompareItem(uint itemId) => false;
    bool SearchForItem(uint itemId) => false;
    bool SearchRecipesUsing(uint itemId) => false;
    bool OpenQuestJournal(uint questId) => false;
    bool OpenAchievement(uint achievementId) => false;
    /// <summary>Opens the game's Emotes window on this emote (an emote link in chat). False if the game refused.</summary>
    bool OpenEmote(uint emoteId) => false;
    bool ExaminePlayer(string name, uint worldId, DateTimeOffset seenAt) => false;
    bool OpenAdventurerPlate(string name, uint worldId, DateTimeOffset seenAt) => false;
    bool TargetPlayer(string name, uint worldId, DateTimeOffset seenAt) => false;
    bool ViewSearchInfo(string name, uint worldId, DateTimeOffset seenAt) => false;
    bool MutePlayer(string name, uint worldId, DateTimeOffset seenAt) => false;
    bool CanKickFromParty(string name, uint worldId, DateTimeOffset seenAt) => false;
    bool KickFromParty(string name, uint worldId, DateTimeOffset seenAt) => false;
    /// <summary>Hands another plugin's link (LinkKind.Plugin) to the plugin that made it, through Dalamud's link handlers, as the
    /// game's chat does on a click. Only on the player's click. NotTaken when no handler took it, Failed when it threw.</summary>
    PluginLinkResult RunPluginLink(LinkInfo link, string text) => PluginLinkResult.NotTaken;
    /// <summary>Opens a Party Finder listing in the game's Party Finder (AgentLookingForGroup.OpenListing, as the game's chat
    /// does on a click). Only from PartyFinderLinks.Click, on the player's click. "" when the game was asked, else why not.</summary>
    string OpenPartyFinderListing(ulong listingId) => "Not available.";
    /// <summary>The game's own party invite for this player (what its player menu does), run after the player clicked
    /// "Invite to party". False when it could not be asked (logged out, yourself, no name).</summary>
    bool InviteToParty(string name, uint worldId, DateTimeOffset seenAt) => false;
    /// <summary>True when exactly one nearby player matches (name and home world; Add Friend may also match a unique name when the line had no world).</summary>
    bool PlayerNearby(string name, uint worldId, DateTimeOffset seenAt, bool blacklist = false) => false;
    /// <summary>The player's click on "Add to Friend List" / "Add to Blacklist": targets them briefly, runs the game's own
    /// /friendlist add &lt;t&gt; or /blacklist add &lt;t&gt;, then puts your previous target back. "" when asked, else why not.</summary>
    string AddPlayerToList(string name, uint worldId, DateTimeOffset seenAt, bool blacklist) => "Not available.";
    /// <summary>Opens an http(s) URL in the default browser. The UI MUST have shown its confirm popup first; B re-checks UrlDetector.IsSafeToOpen.</summary>
    void OpenUrl(string url);
    /// <summary>Builds the token + data for "Link in chat" ("[Iron Ingot]" plus the HQ glyph when hq).</summary>
    PendingItemLink MakeItemLink(uint itemId, bool hq);
    /// <summary>Searches auto-translate phrases matching query into <paramref name="into"/>, in every category or only in <paramref name="group"/>.</summary>
    void SearchCompletions(string query, System.Collections.Generic.List<CompletionEntry> into, int max = 20, uint? group = null) { into.Clear(); }
    /// <summary>The auto-translate phrase with exactly this text, or null (also while the phrases are still loading).</summary>
    CompletionEntry? FindCompletion(string text) => null;
    /// <summary>Auto-translate categories in game sheet order.</summary>
    IReadOnlyList<(uint Group, string Title, int Count)> CompletionGroups => Array.Empty<(uint, string, int)>();
    /// <summary>Lists auto-translate phrases in one category.</summary>
    void CompletionsInGroup(uint group, System.Collections.Generic.List<CompletionEntry> into, int max = 200) { into.Clear(); }
    /// <summary>Searches slash commands (game + plugins) matching query into <paramref name="into"/>.</summary>
    void SearchCommands(string query, System.Collections.Generic.List<CommandEntry> into, int max = 20) { into.Clear(); }
    /// <summary>Opens the history folder in Windows Explorer (local only).</summary>
    void OpenHistoryFolder();
    /// <summary>Saves an exported RP scene transcript locally under {ConfigDir}/scenes/ (local only, never opens external processes).</summary>
    string? SaveSceneLog(string content, string extension) => null;

    // ---- native chat ----
    /// <summary>True while B is currently keeping the game's chat log hidden.</summary>
    bool NativeChatHidden { get; }

    // ---- history pause (session only; not saved) ----
    /// <summary>While true, new lines are not written to the history files (they stay in the window). Off at every start.</summary>
    bool HistoryPaused { get; set; }

    // ---- sounds ----
    /// <summary>Plays the game's chat sound effect &lt;se.N&gt; (1-16) once: the settings window's "Test" button.</summary>
    void PreviewSound(int seId);

    // ---- fonts & colours ----
    /// <summary>Pushes the font for a role; dispose to pop. Never throws; returns a no-op when fonts are not ready.</summary>
    IDisposable PushFont(FontRole role);
    bool FontsReady { get; }
    /// <summary>Changes whenever fonts were rebuilt: the UI drops its text layout cache.</summary>
    int FontGeneration { get; }
    /// <summary>Colour for a channel: player override, else game colour (if UseGameColours), else Channels.DefaultColor. Alpha 1.</summary>
    Vector4 ChannelColour(ChatChannel channel);
    /// <summary>The colour the game's own Log Window settings use for this channel (for "reset to game colour").</summary>
    Vector4 GameChannelColour(ChatChannel channel);

    // ---- controller ----
    PadFrame Pad { get; }
    /// <summary>Controller mode on: gamepad drives PrimeChat (ImGui gamepad nav, game gets no pad input). Off: back to the game.</summary>
    void SetPadMode(bool on);
}

/// <summary>
/// The UI as seen by B. Implemented by C (UI/ChatUi.cs), constructed by Plugin as new ChatUi(host, windowSystem).
/// Threading: FocusInput/OfferItemLink may be called from the framework thread or a context-menu callback; the
/// implementation only enqueues (thread-safe) and acts in the next Draw.
/// </summary>
public interface IChatUi : IDisposable
{
    /// <summary>The main chat window is open (and not collapsed). B hides the native chat only while this is true.</summary>
    bool IsOpen { get; }
    /// <summary>Controller mode's on-screen keyboard is open: Start sends the line there instead of leaving controller mode.</summary>
    bool PadKeyboardOpen => false;
    /// <summary>PrimeChat's settled rectangle in game-client coordinates when drawn inside the game window; null when closed, collapsed or popped out.</summary>
    HudRect? InGameHudRect { get; }
    /// <summary>Populates <paramref name="into"/> with rectangles of open extra chat windows inside the game viewport.</summary>
    void CollectExtraHudRects(List<HudRect> into) { }
    void Toggle();
    void Open();
    void OpenSettings();
    void OpenSetupWizard() { }
    bool ToggleRpMode() => false;
    /// <summary>Open the window if needed and put the keyboard cursor in the input. prefill (e.g. "/tell Name@World ") replaces an EMPTY input only.</summary>
    void FocusInput(string? prefill = null);
    /// <summary>
    /// The game's own "open chat" key was redirected to PrimeChat (native chat hidden). Like FocusInput, but if the key was
    /// '/', the input starts with '/' (so a command is not sent as plain text).
    /// </summary>
    void FocusInputFromGameKey();
    /// <summary>
    /// The game's '/' key was redirected to PrimeChat (the game put a '/' in its own hidden chat box, which the bridge
    /// emptied): focus the input with '/' in front of what is typed, so the line stays a command.
    /// </summary>
    void FocusInputForCommand() => FocusInputFromGameKey();
    /// <summary>
    /// One of the game's chat channel keys (Alt+S, Alt+F, the player's own binds) was pressed in the game and redirected
    /// to PrimeChat: switch the input to that channel and focus it. always: the game changed its chat mode for good;
    /// otherwise for one message, as the game's "Temporarily Switch Chat Mode" keys do. Nothing is sent.
    /// </summary>
    void SwitchChannelFromGame(SendChannel channel, bool always) => FocusInputFromGameKey();
    /// <summary>
    /// The game opened its chat input with a tell target (party list "Send Tell", the Reply key...) while the native chat
    /// is hidden: switch PrimeChat's input to a tell to target ("First Last" or "First Last@World") and focus it. Nothing is sent.
    /// </summary>
    void StartTellFromGame(string target);
    /// <summary>Insert an item link token into the input, then focus it. Ignored unless ItemLinkPolicy.Allowed(source): only an explicit "Link in chat".</summary>
    void OfferItemLink(PendingItemLink link, ItemLinkSource source);
    /// <summary>
    /// The bridge took what the game wrote into its own chat box (Core/GameBox.cs): add it to the end of the input. Each
    /// item placeholder in it becomes <paramref name="item"/>'s link (ItemLinkSource.GameChatLink); other text stays as it
    /// is. focus: put the cursor there (the game's Link opened its box), else the text only waits there. Nothing is sent.
    /// </summary>
    void TakeFromGameBox(string text, PendingItemLink? item, IReadOnlyList<string> itemPlaceholders, bool focus, bool isLink = true) { }
    /// <summary>A line was dropped before the game took it (e.g. logout right after Enter): show why, never "sent".</summary>
    void ReportNotSent(string message) { }
    /// <summary>Good news from the framework thread (e.g. the game took a friend request): show it as info.</summary>
    void ReportInfo(string message) { }
    /// <summary>Close a per-person tell tab: the desktop window's ×, menu and Ctrl+W, on the framework thread. The same
    /// path as the chat window's close controls.</summary>
    void CloseTellTab(string tabId) { }
    /// <summary>Pin or unpin a per-person tell tab: the desktop window's menu, on the framework thread. The same path as
    /// the chat window's pin item.</summary>
    void SetPinned(string tabId, bool pinned) { }
}
