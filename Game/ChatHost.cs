// See docs/dev/DESIGN.md §5 and §6.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PrimeChat.Contracts;
using PrimeChat.Core;
#if PRIMECHAT_DEV
using PrimeChat.Desktop;
#endif

namespace PrimeChat.Game;

/// <summary>
/// Facade the UI talks to (IChatHost) and the owner of the game-side services: ChatCapture, ChatSender, LinkActions,
/// ItemInfoService, NativeChatHider, FontService, ColourService, InputFocus, HistoryWriter, ItemLinkOffers.
/// Every entry point catches and logs (no chat content in logs); nothing throws into the game, the draw or the chat
/// handler. Game state is only touched on the main thread (Framework.Update and the UI draw).
/// </summary>
public sealed unsafe class ChatHost : IChatHost, IDisposable
{
    private readonly Configuration config;
    private readonly string historyDirectory;
    private readonly ChatCapture capture;
    private readonly ChatSender sender = new();
    private readonly ItemInfoService items = new();
    private readonly LinkActions links;
    private readonly NativeChatHider hider = new();
    private readonly HudScooter scooter = new();
    private readonly List<HudRect> extraHudRects = new(4);
    private readonly GameItemTooltip itemTip = new();
    private readonly FontService fonts;
    private readonly ColourService colours = new();
    private readonly GroupWatch groupWatch = new();
    private GroupFacts groupFacts;

    /// <summary>2026-12-10 auto channel: where the player is, read once per framework update (game thread).</summary>
    public GroupFacts GroupFacts => groupFacts;
    private readonly AutoChannelDriver autoChannel = new();
    /// <summary>The auto channel's state, followed in the framework tick; the input box delivers from it.</summary>
    public AutoChannelDriver AutoChannel => autoChannel;
    private readonly InputFocus focus = new();
    private readonly HistoryWriter history;
    private readonly UpdateProfile prof = new(); // diag: the first minute of OnUpdate, part by part
    /// <summary>Gaps between framework updates over 50 ms, told apart as own code, GC pause or outside (Shared/StallMonitor.cs).</summary>
    internal PrimeShared.StallMonitor? Stalls; // created in Start (its AssemblyLoad subscription must not outlive a failed constructor)
    /// <summary>Developer diagnostics are on for this load (the diag.on file existed at Start). Off for players.</summary>
    internal bool DiagnosticsOn { get; private set; }
    internal UpdateProfile Profile => prof;
    private readonly ItemLinkOffers offers;
    private readonly HideDiag diag = new();
#if PRIMECHAT_DEV
    // Dev builds only (-p:PrimeChatDev=true): the companion pipe server and exe launcher, and the WPF window. A release
    // build does not contain this code at all (PrimeChat.csproj removes CompanionServer.cs, WpfSpike.cs and Desktop\).
    private readonly CompanionServer companion = new();
    private long companionAppCheckedAt;
    private bool companionAppFound;

    internal CompanionServer Companion => companion;
#endif
    private DesktopWindowHost? desktop;
    /// <summary>The desktop window (an OS window inside the plugin). Framework thread.</summary>
    internal DesktopWindowHost Desktop => desktop ??= new DesktopWindowHost(Store);
    internal DesktopWindowHost? DesktopIfCreated => desktop;
    public bool DesktopWindowOpen => desktop?.IsOpen == true;
#if PRIMECHAT_DEV
    private WpfSpike? wpfSpike;
    internal WpfSpike? WpfSpikeIfCreated => wpfSpike;
    /// <summary>/pchat popout wpf: the measuring-only WPF window (step 1 of the WPF pop-out). Framework thread.</summary>
    public void ToggleWpfSpike()
    {
        if (!ReleaseGates.WpfWindow || !ReleaseGates.CompanionLink) return; // not in a release build
        (wpfSpike ??= new WpfSpike()).Toggle(PopoutPlaceFromSettings());
    }
    /// <summary>True while the WPF pop-out is open or opening: the local link (CompanionServer) stays up for it.</summary>
    internal bool PopoutWantsLink => wpfSpike?.WantsLink == true;

    private PopoutPlace PopoutPlaceFromSettings()
    {
        var s = Settings;
        var p = new PopoutPlace { AlwaysOnTop = s.PopoutWpfOnTop, Maximized = s.PopoutWpfMaximized, LastChannel = s.PopoutWpfChannel };
        if (s.PopoutWpfW >= 100 && s.PopoutWpfH >= 100) { p.Left = s.PopoutWpfX; p.Top = s.PopoutWpfY; p.Width = s.PopoutWpfW; p.Height = s.PopoutWpfH; }
        return p;
    }

    /// <summary>Framework thread: the closed pop-out's place goes into the settings (the window thread never touches them).</summary>
    private void KeepPopoutPlace(PopoutPlace p)
    {
        var s = Settings;
        if (double.IsFinite(p.Left) && double.IsFinite(p.Top) && p.Width >= 100 && p.Height >= 100)
        {
            s.PopoutWpfX = (float)p.Left; s.PopoutWpfY = (float)p.Top; s.PopoutWpfW = (float)p.Width; s.PopoutWpfH = (float)p.Height;
        }
        s.PopoutWpfOnTop = p.AlwaysOnTop;
        s.PopoutWpfMaximized = p.Maximized;
        s.PopoutWpfChannel = p.LastChannel;
        RequestSave();
    }
#else
    /// <summary>Release build: there is no WPF window (its code is not compiled in).</summary>
    public void ToggleWpfSpike() { }
#endif
    public void ToggleDesktopWindow(string? tabId)
    {
        Desktop.SyncFromHost(this);
        Desktop.Toggle(tabId);
    }

    // ================= IChatHost: companion window =================

#if PRIMECHAT_DEV
    public bool CompanionConnected => companion.Connected;

    public bool CompanionAppFound
    {
        get
        {
            if (!ReleaseGates.CompanionLink) return false; // release build: no companion
            // a small file read: at most every 2 s (the settings page asks every frame)
            var now = Environment.TickCount64;
            if (now - companionAppCheckedAt > 2000)
            {
                companionAppCheckedAt = now;
                companionAppFound = CompanionServer.FindApp() != null;
            }
            return companionAppFound;
        }
    }

    public bool OpenCompanion()
    {
        if (!ReleaseGates.CompanionLink) return false; // release build: never starts another program
        try { return companion.OpenApp(); }
        catch (Exception ex) { BridgeLog.Warn(ex, "open companion"); return false; }
    }
#else
    // Release build: no companion link and no launcher (their code is not compiled in).
    public bool CompanionConnected => false;
    public bool CompanionAppFound => false;
    public bool OpenCompanion() => false;
#endif
    private const long SaveDelayMs = 1000;
    /// <summary>After the game shows its UI again (cutscene, group pose, "hide UI" end), keep the native chat hidden this long
    /// while PrimeChat's window comes back, so it does not flash for a frame.</summary>
    private const long UiReturnGraceMs = 750;
    private long gameUiHiddenAt = long.MinValue / 2;
    private const long SoundGapMs = 1500;
    private long lastSoundAt = long.MinValue / 2;
    private MentionMatcher mentions = MentionMatcher.None;
    private string mentionsLocalName = "";
    private bool mentionsFirst;
    private bool mentionsLast;
    private int mentionsRevision = -1;
    private int settingsRevision; // bumped on the draw thread (SettingsChanged), read on the framework thread
    internal int SettingsRevision => System.Threading.Volatile.Read(ref settingsRevision);
    private long saveDueAt; // 0 = nothing pending; saved on the framework thread so the UI never edits mid-serialise
    private readonly List<TabDefinition> createdTabs = new();

    private bool started;
    private bool disposed;
    private bool historyOptionsDirty;
    private long frame;

    // identity cache (refreshed each tick; local only, never logged or sent)
    private string localName = "";
    private string localWorldName = "";
    private uint localWorldId;
    private DateTimeOffset worldSince = DateTimeOffset.MaxValue;
    private bool loggedIn;

    public ChatHost(Configuration config, ChatStore store, IHistoryStore history, string historyDirectory)
    {
        this.config = config;
        this.historyDirectory = historyDirectory;
        Store = store;
        this.history = new HistoryWriter(history, o => new JsonlHistoryStore(o));
        capture = new ChatCapture(this);
        links = new LinkActions(items);
        fonts = new FontService(config.Settings);
        offers = new ItemLinkOffers(this);
        store.SetSpamRules(config.Settings.Spam, config.Settings.LootKeywords);
    }

    /// <summary>The UI, attached by Plugin after construction (the UI needs the host first).</summary>
    internal IChatUi? Ui { get; private set; }

    /// <summary>Attach the UI and subscribe to game events. Called once by Plugin.</summary>
    public void Start(IChatUi ui)
    {
        if (started) return;
        started = true;
        try { DiagnosticsOn = System.IO.File.Exists(System.IO.Path.Combine(Svc.PluginInterface.ConfigDirectory.FullName, ReleaseGates.DiagnosticsSwitchFile)); }
        catch { DiagnosticsOn = false; }
        // developer diagnostics only (diag.on): the stall monitor, its GC listener and its log lines (Debug level)
        if (DiagnosticsOn) Stalls = new PrimeShared.StallMonitor(msg => { try { Svc.Log.Debug("PrimeChat: " + msg); } catch { } });
        Ui = ui;
        RefreshIdentity();
        Svc.Framework.Update += OnUpdate;
        Svc.ClientState.Login += OnLogin;
        Svc.ClientState.Logout += OnLogout;
        hider.Start();
        scooter.Start();
        itemTip.Start();
        colours.Start();
        offers.Start();
        capture.Start();
        focus.StartTellHook();
        _ = Completions; // start loading auto-translate phrases off-thread
        commands.StartLoad();
        fontIcons.StartLoad();
        items.WarmRecipes();
        System.Threading.Tasks.Task.Run(() =>
        {
            try { Store.SetTellErrors(TellErrorSheet.Build()); }
            catch (Exception ex) { BridgeLog.Warn(ex, "tell error templates"); }
        });
        history.Start(Store, Math.Max(0, Settings.RestoreOnStart));
    }

    // ================= IChatHost: model =================

    public ChatStore Store { get; }
    public IHistoryStore History => history.Current;
    public ChatSettings Settings => config.Settings;

    public void DeleteAllHistory()
    {
        try { history.RequestDeleteAll(); }
        catch (Exception ex) { BridgeLog.Warn(ex, "delete history"); }
    }

    public bool HistoryDeletePending => history.DeletePending;

    /// <summary>The startup restore from the history files is done (the companion's backlog waits for it).</summary>
    internal bool HistoryRestored => history.RestoreDone;

    /// <summary>Where the history files live (the companion searches them read-only).</summary>
    internal string HistoryFolder => historyDirectory;

    /// <summary>Capture (framework thread): queue a line for the history file (unless paused). Never blocks on file I/O.</summary>
    internal void AppendHistory(ChatMessage msg)
    {
        if (!HistoryPaused) history.Append(msg);
    }

    public bool HistoryPaused { get; set; }

    /// <summary>Capture (framework thread), after the line was stored: merge any auto tell tab, notify companion, play sound.</summary>
    internal void OnCaptured(ChatMessage msg)
    {
        try { DrainCreatedTabs(); } catch (Exception ex) { BridgeLog.Warn(ex, "capture: tell tabs"); }
#if PRIMECHAT_DEV
        try { companion.OnCaptured(msg); } catch (Exception ex) { BridgeLog.Warn(ex, "companion: line"); }
#endif
        try
        {
            var s = Settings;
            if (!s.TellSound && !s.MentionSound && (s.ChannelSoundIds == null || s.ChannelSoundIds.Count == 0)) return;
            var se = 0;
            if (s.TellSound && msg.Channel == ChatChannel.TellIncoming && !msg.FromLocalPlayer) se = s.TellSoundId;
            else if (s.MentionSound && Mentions().Matches(msg)) se = s.MentionSoundId;
            else if (!msg.FromLocalPlayer && s.ChannelSoundIds != null
                     && s.ChannelSoundIds.TryGetValue(Channels.GroupOf(msg.Channel), out var groupSe) && groupSe > 0)
                se = groupSe;
            if (se <= 0) return;
            var now = Environment.TickCount64;
            if (now - lastSoundAt < SoundGapMs) return; // a burst of tells plays one sound
            lastSoundAt = now;
            PlaySound(se);
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "chat sound"); }
    }

    private MentionMatcher Mentions()
    {
        var s = Settings;
        if (!string.Equals(localName, mentionsLocalName, StringComparison.Ordinal)
            || s.HighlightMyName != mentionsFirst
            || s.HighlightLastName != mentionsLast
            || settingsRevision != mentionsRevision)
        {
            mentionsLocalName = localName;
            mentionsFirst = s.HighlightMyName;
            mentionsLast = s.HighlightLastName;
            mentionsRevision = settingsRevision;
            mentions = MentionMatcher.For(localName, s.HighlightMyName, s.HighlightLastName, s.HighlightKeywords);
        }
        return mentions;
    }

    public void PreviewSound(int seId)
    {
        try { PlaySound(seId); }
        catch (Exception ex) { BridgeLog.Warn(ex, "sound preview"); }
    }

    /// <summary>The game's own chat sound effect &lt;se.N&gt; (1-16), the same sounds a macro can play. Game thread.</summary>
    private static void PlaySound(int seId) => UIGlobals.PlayChatSoundEffect((uint)Math.Clamp(seId, 1, 16));

    public void SettingsChanged(bool tabsChanged = false)
    {
        try
        {
            DrainCreatedTabs();
            System.Threading.Interlocked.Increment(ref settingsRevision);
            var s = Settings;
            if (tabsChanged) Store.SetTabs(s.Tabs, s.HiddenTellTabs);
            Store.SetSpamRules(s.Spam, s.LootKeywords);
            Store.AutoTellTabs = s.AutoTellTabs;
            Store.MaxTellTabs = Math.Max(0, s.MaxTellTabs);
            fonts.Request(s);
            historyOptionsDirty = true; // applied on the next framework tick
            RequestSave();
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "settings changed"); }
    }

    // ================= identity =================

    public bool IsLoggedIn => loggedIn;
    public string LocalPlayerName => localName;
    public string LocalWorldName => localWorldName;
    public string? KnownWorld(string playerName) => capture.KnownWorld(playerName);

    public int GameScreenMode
    {
        get
        {
            try { return Svc.GameConfig.TryGet(Dalamud.Game.Config.SystemConfigOption.ScreenMode, out uint v) ? (int)v : -1; }
            catch { return -1; }
        }
    }
    internal uint LocalWorldId => localWorldId;
    /// <summary>Your home world (0 while logged out): tells a player with your name from another world apart from you.</summary>
    internal uint LocalHomeWorldId => localHomeWorldId;
    private uint localHomeWorldId;

    private void RefreshIdentity()
    {
        try
        {
            loggedIn = Svc.ClientState.IsLoggedIn;
            if (!loggedIn || !Svc.PlayerState.IsLoaded)
            {
                localName = "";
                localWorldName = "";
                localWorldId = 0;
                localHomeWorldId = 0;
                return;
            }
            localName = Svc.PlayerState.CharacterName ?? "";
            localHomeWorldId = Svc.PlayerState.HomeWorld.RowId;
            var wid = Svc.PlayerState.CurrentWorld.RowId;
            if (wid != localWorldId)
            {
                localWorldId = wid;
                worldSince = DateTimeOffset.UtcNow; // a line without a world id before this was on another world
                localWorldName = wid == 0 ? "" : capture.WorldName(wid);
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "player identity"); }
    }

    // ================= sending (ONLY from the input box's Enter) =================

    /// <summary>The input bar (and the companion): a line dropped before the game took it (logout) is reported in the
    /// status line, never shown as sent.</summary>
    public SendResult Send(OutgoingLine line) => Send(line, ReportDropToInputBar);

    private void ReportDropToInputBar(bool sent, string message)
    {
        if (!sent) Ui?.ReportNotSent(message + " Press Up in the input box to get the line back.");
    }

    /// <summary>Queues a line; <paramref name="done"/> hears on the framework thread whether the game took it.</summary>
    public SendResult Send(OutgoingLine line, Action<bool, string>? done, Func<bool>? stillOk = null)
    {
        try
        {
            var r = sender.Send(line, frame, done, stillOk);
            if (r.Ok)
            {
                focus.NoteOwnSend(); // a typed "/t Name" changes the game's tell target: not a Send Tell
                if (TellErrorTemplates.ExtractTargetFromOutgoing(line.PreviewText) is { } tellTarget)
                    Store.NoteOutgoingTell(tellTarget, Environment.TickCount64);
            }
            return r;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "send");
            return new SendResult(SendStatus.Refused, SendRejectReason.None, "Something went wrong: not sent.");
        }
    }

    // ================= links =================

    public ItemTooltip? GetItemTooltip(uint itemId, bool hq) => items.GetItemTooltip(itemId, hq);
    /// <summary>2026-12-12 item link hover (Game/GameItemTooltip.cs). The game's tooltip only where it is safe and makes
    /// sense: the setting, logged in, the game's UI shown, Prime Chat drawn in the game window, a hover inside it, the draw
    /// on the game thread (measured each draw), and an item the game data knows. Otherwise Prime Chat's card.</summary>
    public bool HoverItemInGame(LinkInfo item, HudRect linkRect, bool fromPad)
    {
        try
        {
            var chat = Ui?.InGameHudRect;
            var canUse = Settings.ItemLinkHover == ItemHoverStyle.GameTooltip && loggedIn && !lastHidesUi && !lastGameUiOff
                && chat is { IsValid: true } && linkRect.IsValid && DrawThreadId == UpdateThreadId
                && item.Kind == LinkKind.Item && items.GetItemTooltip(item.ItemId, item.Hq) != null;
            return itemTip.Hover(item, linkRect, chat ?? default, fromPad, frame, canUse, screenW, screenH);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "item link hover");
            return false;
        }
    }

    /// <summary>Diagnostics: the game's item tooltip for item links.</summary>
    internal GameItemTooltip ItemTip => itemTip;

    public StatusTooltip? GetStatusTooltip(uint statusId) => items.GetStatusTooltip(statusId);
    public AchievementTooltip? GetAchievementTooltip(uint achievementId) => items.GetAchievementTooltip(achievementId);
    public string? GetRowName(LinkKind kind, uint rowId) => items.GetRowName(kind, rowId);
    public bool TryGetIcon(uint iconId, bool hq, out ImTextureID texture, out Vector2 size) => items.TryGetIcon(iconId, hq, out texture, out size);

    public bool TryGetIconPackAtlas(ChatIconPack pack, out ImTextureID texture, out Vector2 size)
    {
        texture = default;
        size = default;
        var resName = pack switch
        {
            ChatIconPack.GameDefault => "PrimeChat.Assets.Icons.icons_default.png",
            ChatIconPack.AetherGlass => "PrimeChat.Assets.Icons.icons_glass.png",
            ChatIconPack.Chronicle => "PrimeChat.Assets.Icons.icons_chronicle.png",
            ChatIconPack.TomestoneHud => "PrimeChat.Assets.Icons.icons_tomestone.png",
            ChatIconPack.Storybook => "PrimeChat.Assets.Icons.icons_storybook.png",
            _ => null,
        };
        if (resName == null) return false;
        try
        {
            var shared = Svc.Textures.GetFromManifestResource(typeof(Plugin).Assembly, resName);
            if (!shared.TryGetWrap(out var wrap, out _) || wrap == null) return false;
            texture = wrap.Handle;
            size = wrap.Size;
            return true;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "icon pack atlas lookup");
            return false;
        }
    }
    public bool FontIconsReady => fontIcons.Ready;
    public float FontIconAspect(uint iconId) => fontIcons.AspectOf(iconId);
    public bool TryGetFontIcon(uint iconId, out ImTextureID texture, out Vector2 uv0, out Vector2 uv1, out float aspect) =>
        fontIcons.TryGet(iconId, out texture, out uv0, out uv1, out aspect);
    public bool OpenMap(LinkInfo map) => links.OpenMap(map);
    public bool SetMapFlag(LinkInfo map) => links.SetMapFlag(map);
    public bool TryOnItem(uint itemId) => VanillaActions.TryOnItem(itemId);
    public bool CompareItem(uint itemId) => VanillaActions.CompareItem(itemId);
    public bool SearchForItem(uint itemId) => VanillaActions.SearchForItem(itemId);
    public bool SearchRecipesUsing(uint itemId) => VanillaActions.SearchRecipesUsing(itemId);
    public bool OpenQuestJournal(uint questId) => VanillaActions.OpenQuestJournal(questId);
    public bool OpenAchievement(uint achievementId) => VanillaActions.OpenAchievement(achievementId);
    public bool OpenEmote(uint emoteId) => VanillaActions.OpenEmote(emoteId);
    public bool ExaminePlayer(string name, uint worldId, DateTimeOffset seenAt) =>
        VanillaActions.ExaminePlayer(() => FindNearbyPlayer(name, worldId, seenAt, true, out _, out _));
    public bool OpenAdventurerPlate(string name, uint worldId, DateTimeOffset seenAt) =>
        VanillaActions.OpenAdventurerPlate(() => FindNearbyPlayer(name, worldId, seenAt, true, out _, out _));
    public bool TargetPlayer(string name, uint worldId, DateTimeOffset seenAt) =>
        VanillaActions.TargetPlayer(() => FindNearbyPlayer(name, worldId, seenAt, true, out _, out _));
    public bool ViewSearchInfo(string name, uint worldId, DateTimeOffset seenAt) =>
        VanillaActions.ViewSearchInfo(() => FindNearbyPlayer(name, worldId, seenAt, true, out _, out _));
    public bool MutePlayer(string name, uint worldId, DateTimeOffset seenAt) =>
        VanillaActions.MutePlayer(() => FindNearbyPlayer(name, worldId, seenAt, true, out _, out _), CleanStripWorld(name));
    public bool CanKickFromParty(string name, uint worldId, DateTimeOffset seenAt) =>
        PlayerAskKey(name, worldId, seenAt) is var key && TouchAsk(key, name, worldId, seenAt) && nearbyKickKey == key;
    public bool KickFromParty(string name, uint worldId, DateTimeOffset seenAt)
    {
        if (!loggedIn) return false;
        var cleanName = CleanStripWorld(name);
        if (cleanName.Length == 0) return false;
        Svc.Framework.RunOnFrameworkThread(() =>
        {
            if (disposed) return;
            try
            {
                if (!CanKickMemberNow(cleanName, worldId, seenAt))
                {
                    Ui?.ReportNotSent("Only the party leader can kick a current party member.");
                    return;
                }
                var line = OutgoingBuilder.Build("/kick " + cleanName, SendChannel.Say, null, null);
                var r = Send(line, (sent, why) =>
                {
                    if (!sent) Ui?.ReportNotSent(why);
                });
                if (!r.Ok && r.Message.Length > 0) Ui?.ReportNotSent(r.Message);
            }
            catch (Exception ex) { BridgeLog.Warn(ex, "kick from party"); }
        });
        return true;
    }
    public PluginLinkResult RunPluginLink(LinkInfo link, string text) => links.RunPluginLink(link, text);
    public string OpenPartyFinderListing(ulong listingId) => links.OpenPartyFinderListing(listingId);

    // ---- Add to Friend List / Blacklist (the user's choice: sent on the player's own click in the name menu) ----
    // No direct game call exists; the game's own commands take only <t> / party slots. So: exactly one nearby player
    // with this name and home world is targeted, the command runs through the normal send path, and the previous target
    // is put back once the game took the line (or at once when it was refused). Counts only in diag, no names.
    public int ListAdds { get; private set; }
    public int ListRefused { get; private set; }
    public int TargetsRestored { get; private set; }
    // why the menu items were available or greyed out (counts of fresh lookups, no names)
    public int ListClicks { get; private set; }
    public int NearbyFound { get; private set; }
    public int NearbyStaleLine { get; private set; }
    public int NearbyNotFound { get; private set; }
    public int NearbySeveral { get; private set; }
    public int NearbySelfOrNoWorld { get; private set; }

    // The menu asks while it is open; the object table is only read on the framework thread (OnUpdate -> UpdateNearby),
    // at most every 250 ms, and the menu shows the last answer (one frame late at most).
    private sealed record NearbyAsk(string Key, string Name, uint WorldId, DateTimeOffset SeenAt);
    private volatile NearbyAsk? nearbyAsk;
    private volatile string nearbyFriendKey = "";
    private volatile string nearbyBlacklistKey = "";
    private volatile string nearbyKickKey = "";
    private long nearbyAskedAt; // the menu asked last (ms); an ask older than 1 s is dropped (menu closed)
    private string nearbyDoneKey = "";
    private long nearbyDoneAt;
    // the last lookup (counts only): players scanned, name matches, name + world matches
    public int LastScanPlayers { get; private set; }
    public int LastScanNameMatches { get; private set; }
    public int LastScanNameWorldMatches { get; private set; }
    public int NearbyByNameOnly { get; private set; }

    private static string PlayerAskKey(string name, uint worldId, DateTimeOffset seenAt) =>
        name + "|" + worldId + "|" + seenAt.UtcTicks;

    private bool TouchAsk(string key, string name, uint worldId, DateTimeOffset seenAt)
    {
        if (nearbyAsk?.Key != key) nearbyAsk = new NearbyAsk(key, name, worldId, seenAt);
        System.Threading.Interlocked.Exchange(ref nearbyAskedAt, Environment.TickCount64);
        return true;
    }

    public bool PlayerNearby(string name, uint worldId, DateTimeOffset seenAt, bool blacklist = false)
    {
        var key = PlayerAskKey(name, worldId, seenAt);
        TouchAsk(key, name, worldId, seenAt);
        return (blacklist ? nearbyBlacklistKey : nearbyFriendKey) == key;
    }

    /// <summary>Framework thread, each tick: answers the menu's question.</summary>
    private void UpdateNearby()
    {
        var ask = nearbyAsk;
        if (ask == null) return;
        var now = Environment.TickCount64;
        if (now - System.Threading.Interlocked.Read(ref nearbyAskedAt) > 1000) { nearbyAsk = null; nearbyFriendKey = ""; nearbyBlacklistKey = ""; nearbyKickKey = ""; nearbyDoneKey = ""; return; }
        if (ask.Key == nearbyDoneKey && now - nearbyDoneAt < 250) return;
        var nearby = FindNearbyPlayer(ask.Name, ask.WorldId, ask.SeenAt, true, out var why, out var byNameOnly) != null;
        if (ask.Key != nearbyDoneKey) // once per menu opened on a player: why it is available or greyed out
        {
            if (byNameOnly) NearbyByNameOnly++;
            if (nearby) NearbyFound++;
            else if (why == 1) NearbyStaleLine++;
            else if (why == 2) NearbySelfOrNoWorld++;
            else if (why == 3) NearbySeveral++;
            else NearbyNotFound++;
        }
        nearbyDoneKey = ask.Key;
        nearbyDoneAt = now;
        nearbyFriendKey = nearby ? ask.Key : "";
        nearbyBlacklistKey = nearby && !byNameOnly ? ask.Key : "";
        nearbyKickKey = CanKickMemberNow(ask.Name, ask.WorldId, ask.SeenAt) ? ask.Key : "";
    }

    private uint ResolveMatchWorld(uint wid, DateTimeOffset at) =>
        SenderWorlds.ToMatch(wid, at, localWorldId, worldSince);

    private static string CleanStripWorld(string? name)
    {
        var s = (name ?? "").Trim();
        var at = s.IndexOf('@');
        return at > 0 ? s[..at].TrimEnd() : s;
    }

    private bool CanKickMemberNow(string name, uint worldId, DateTimeOffset seenAt)
    {
        try
        {
            name = CleanStripWorld(name);
            if (!loggedIn || name.Length == 0 || Svc.Party.Length <= 1) return false;
            var gm = FFXIVClientStructs.FFXIV.Client.Game.Group.GroupManager.Instance();
            if (gm == null) return false;
            ref var group = ref gm->MainGroup;
            if (group.MemberCount <= 1 || group.PartyLeaderIndex >= group.MemberCount) return false;
            var leader = group.PartyMembers[(int)group.PartyLeaderIndex];
            var lp = Svc.Objects.LocalPlayer;
            if (lp == null) return false;
            if (leader.EntityId != lp.EntityId && !string.Equals(leader.NameString.Trim(), localName, StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.Equals(name, localName, StringComparison.OrdinalIgnoreCase))
                return false;
            var world = ResolveMatchWorld(worldId, seenAt);
            for (var i = 0; i < group.MemberCount && i < group.PartyMembers.Length; i++)
            {
                if (i == (int)group.PartyLeaderIndex) continue;
                var member = group.PartyMembers[i];
                if (!string.Equals(member.NameString.Trim(), name, StringComparison.OrdinalIgnoreCase)) continue;
                if (world != 0 && member.HomeWorld != 0 && member.HomeWorld != world) continue;
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "check party kick");
            return false;
        }
    }

    /// <summary>Framework thread only. Exactly one nearby player with this full name and home world. A line without a
    /// world (the sender's home world was your current world when it came in) may fall back to exactly one nearby player
    /// with that full name, whatever their world.</summary>
    private Dalamud.Game.ClientState.Objects.Types.IGameObject? FindNearbyPlayer(string name, uint worldId, DateTimeOffset seenAt, bool allowNameOnly, out int why, out bool byNameOnly)
    {
        byNameOnly = false;
        why = 0; // 0 not nearby, 1 old line without a world, 2 yourself / no world, 3 several with that name
        try
        {
            name = (name ?? "").Trim();
            if (!loggedIn || name.Length == 0) { why = 2; return null; }
            if (worldId == 0 && seenAt < worldSince) { why = 1; return null; } // no world id on a line from before this world: unsure who
            var world = SenderWorlds.ToMatch(worldId, seenAt, localWorldId, worldSince);
            if (world == 0) { why = 2; return null; }
            uint home = 0;
            try { home = Svc.PlayerState.HomeWorld.RowId; } catch { /* not loaded */ }
            if ((world == home || world == localWorldId) && string.Equals(name, localName, StringComparison.OrdinalIgnoreCase)) { why = 2; return null; }
            Dalamud.Game.ClientState.Objects.Types.IGameObject? byWorld = null, byName = null;
            int players = 0, nameHits = 0, worldHits = 0;
            foreach (var o in Svc.Objects)
            {
                if (o is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc) continue;
                players++;
                if (!string.Equals(pc.Name.TextValue.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                nameHits++;
                byName = pc;
                if (pc.HomeWorld.RowId != world) continue;
                worldHits++;
                byWorld = pc;
            }
            LastScanPlayers = players;
            LastScanNameMatches = nameHits;
            LastScanNameWorldMatches = worldHits;
            if (worldHits == 1) return byWorld;
            if (worldHits > 1 || nameHits > 1) { why = 3; return null; } // more than one: never guess
            if (allowNameOnly && worldId == 0 && nameHits == 1) { byNameOnly = true; return byName; } // the line had no world: unique full name nearby
            return null;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "find a nearby player");
            return null;
        }
    }

    /// <summary>The menu click (draw thread): the work runs on the framework thread; a refusal shows in the status line.</summary>
    public string AddPlayerToList(string name, uint worldId, DateTimeOffset seenAt, bool blacklist)
    {
        ListClicks++;
        Svc.Framework.RunOnFrameworkThread(() =>
        {
            if (disposed) return;
            try
            {
                var why = AddPlayerToListNow(name, worldId, seenAt, blacklist);
                if (why.Length > 0) Ui?.ReportNotSent(why);
            }
            catch (Exception ex) { BridgeLog.Warn(ex, "friend/blacklist add"); }
        });
        return "";
    }

    private string AddPlayerToListNow(string name, uint worldId, DateTimeOffset seenAt, bool blacklist)
    {
        // Blacklist never uses the name-only fallback: it must be the right person
        var who = FindNearbyPlayer(name, worldId, seenAt, !blacklist, out _, out _);
        if (who == null && blacklist && worldId == 0) { ListRefused++; return "This line has no world, so Prime Chat can't be sure who it is: use the game's own menu on them to blacklist."; }
        if (who == null) { ListRefused++; return "They must be nearby or in your party (or use Player Search on their world)."; }
        var line = OutgoingBuilder.Build(blacklist ? "/blacklist add <t>" : "/friendlist add <t>", SendChannel.Say, null, null);
        ulong prevId = 0;
        try { prevId = Svc.Targets.Target?.GameObjectId ?? 0; } catch { /* none */ }
        var whoId = who.GameObjectId;
        try { Svc.Targets.Target = who; }
        catch (Exception ex) { BridgeLog.Warn(ex, "target for list add"); ListRefused++; return "Could not target them."; }
        // the target must really be them (not untargetable, no target lock), now and the moment before the game runs <t>
        uint whoWorld = 0;
        try { whoWorld = (who as Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter)?.HomeWorld.RowId ?? 0; } catch { /* gone */ }
        var whoText = name.Trim() + (whoWorld != 0 && capture.WorldName(whoWorld).Length > 0 ? "@" + capture.WorldName(whoWorld) : "");
        bool StillThem()
        {
            try { return (Svc.Targets.Target?.GameObjectId ?? 0) == whoId; }
            catch { return false; }
        }
        if (!StillThem()) { RestoreTarget(prevId, whoId); ListRefused++; return "Could not target them, so nothing was sent."; }
        var r = Send(line, (sent, why) =>
        {
            RestoreTarget(prevId, whoId);
            if (!sent) ListRefused++; // "asked" is counted when the game's queue took it (below)
            if (!sent) Ui?.ReportNotSent(why);
            else Ui?.ReportInfo((blacklist ? "Blacklist asked for " : "Friend request asked for ") + whoText + " (the game shows the result).");
        }, StillThem);
        if (r.Ok) { ListAdds++; return ""; }
        RestoreTarget(prevId, whoId);
        ListRefused++;
        return r.Message;
    }

    /// <summary>Puts the previous target back, only if the target is still the one we set (the player may have moved on).</summary>
    private void RestoreTarget(ulong prevId, ulong setId)
    {
        try
        {
            if ((Svc.Targets.Target?.GameObjectId ?? 0) != setId) return;
            Svc.Targets.Target = prevId != 0 ? Svc.Objects.SearchById(prevId) : null;
            TargetsRestored++;
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "restore target"); }
    }

    public bool InviteToParty(string name, uint worldId, DateTimeOffset seenAt)
    {
        name = (name ?? "").Trim();
        // no world id = "the world you were on when the line came in": only trusted for lines since you got here
        var world = SenderWorlds.ToMatch(worldId, seenAt, localWorldId, worldSince);
        if (!loggedIn || name.Length == 0 || world == 0 || world > ushort.MaxValue) return false;
        if (capture.WorldName(world).Length == 0) return false; // a world the game does not know: never passed on
        uint home = 0;
        try { home = Svc.PlayerState.HomeWorld.RowId; } catch { /* not loaded */ }
        if ((world == home || world == localWorldId) && string.Equals(name, localName, StringComparison.OrdinalIgnoreCase)) return false;
        // the game's own invite (InfoProxyPartyInvite, by name and home world), on the game thread
        Svc.Framework.RunOnFrameworkThread(() =>
        {
            if (disposed) return;
            try
            {
                var p = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyPartyInvite.Instance();
                if (p == null || !Svc.ClientState.IsLoggedIn) return;
                p->InviteToParty(0, name, (ushort)world);
            }
            catch (Exception ex) { BridgeLog.Warn(ex, "party invite"); }
        });
        return true;
    }
    private volatile CompletionIndex completions = CompletionIndex.Empty;
    private bool completionsRequested;

    private CompletionIndex Completions
    {
        get
        {
            if (!completionsRequested)
            {
                completionsRequested = true;
                System.Threading.Tasks.Task.Run(() =>
                {
                    try { completions = CompletionSheet.Build(); }
                    catch (Exception ex) { BridgeLog.Warn(ex, "completion sheet"); }
                });
            }
            return completions;
        }
    }

    private readonly CommandIndex commands = new();
    private readonly LinkshellNames linkshellNames = new();
    private readonly FontIconAtlas fontIcons = new();

    public int GameLogNameType { get; private set; }
    public string? SendChannelName(SendChannel channel) => linkshellNames.For(channel);
    private readonly GameChatKeyReader chatKeys = new();
    public IReadOnlyList<GameChatKey> GameChatKeys => chatKeys.Keys;

    public void SearchCompletions(string query, List<CompletionEntry> into, int max = 20, uint? group = null) =>
        Completions.Search(query, into, max, group);
    public CompletionEntry? FindCompletion(string text) => Completions.Find(text);
    public IReadOnlyList<(uint Group, string Title, int Count)> CompletionGroups => Completions.Groups;
    public void CompletionsInGroup(uint group, List<CompletionEntry> into, int max = 6000) =>
        Completions.InGroup(group, into, max);

    public void SearchCommands(string query, List<CommandEntry> into, int max = 20) =>
        commands.Search(query, into, max);

    public void OpenUrl(string url) => links.OpenUrl(url);
    public PendingItemLink MakeItemLink(uint itemId, bool hq) => links.MakeItemLink(itemId, hq);
    private Func<uint, bool, PendingItemLink>? makeLinkFn; // one delegate for the per-tick calls (no allocation per tick)
    public void OpenHistoryFolder() => links.OpenFolder(historyDirectory);

    public string? SaveSceneLog(string content, string extension)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        try
        {
            var baseDir = System.IO.Path.GetDirectoryName(historyDirectory) ?? historyDirectory;
            var dir = System.IO.Path.Combine(baseDir, "scenes");
            var ext = extension == "txt" ? "txt" : "md";
            var fileName = "scene-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "." + ext;
            var fullPath = System.IO.Path.Combine(dir, fileName);
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    System.IO.Directory.CreateDirectory(dir);
                    System.IO.File.WriteAllText(fullPath, content);
                }
                catch (Exception ex)
                {
                    BridgeLog.Warn(ex, "save scene log");
                }
            });
            return "scenes/" + fileName;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "save scene log");
            return null;
        }
    }

    // ================= native chat =================

    public bool NativeChatHidden => hider.Hiding;

    // ================= fonts & colours =================

    public IDisposable PushFont(FontRole role) => fonts.Push(role);
    public bool FontsReady => fonts.Ready;
    public int FontGeneration => fonts.Generation;
    public Vector4 ChannelColour(ChatChannel channel) => colours.ChannelColour(Settings, channel);
    public Vector4 GameChannelColour(ChatChannel channel) => colours.GameChannelColour(channel);

    // ================= controller =================

    public PadFrame Pad => focus.Frame;

    public void SetPadMode(bool on)
    {
        try { focus.SetPadMode(on); }
        catch (Exception ex) { BridgeLog.Warn(ex, "controller mode"); }
    }

    // ================= ticks =================

    // diag only (measure first): is the draw on the game's own thread? Several "two threads" questions depend on it.
    internal int SaveRetries { get; private set; }
    internal int DrawThreadId { get; private set; }
    internal int UpdateThreadId { get; private set; }
    internal int DrawsOnGameThread { get; private set; }
    internal int DrawsOffGameThread { get; private set; }

    /// <summary>Start of each UI draw, before the windows draw (Plugin subscribes it first): font swaps.</summary>
    public void OnDraw()
    {
        try
        {
            DrawThreadId = Environment.CurrentManagedThreadId;
            if (Svc.Framework.IsInFrameworkUpdateThread) DrawsOnGameThread++; else DrawsOffGameThread++;
        }
        catch { /* diag only */ }
        var drawA0 = PrimeShared.StallMonitor.AllocStamp();
        var t0 = UpdateProfile.Stamp();
        try { fonts.OnDraw(); }
        catch (Exception ex) { BridgeLog.Warn(ex, "draw prelude"); }
        prof.Drawn(0, t0);
        Stalls?.NoteOwn(t0);
        Stalls?.NoteOwnAlloc(drawA0);
    }

    private void OnUpdate(IFramework fw)
    {
        Stalls?.Tick(); // first, before the warm-up hold: the gap between two updates
        var ownT0 = PrimeShared.StallMonitor.Stamp();
        var ownA0 = PrimeShared.StallMonitor.AllocStamp();
        if (!Warmup.UpdateMayRun) { HeldTicks++; return; } // the update code is still being compiled off this thread (capped at 5 s); chat is captured by its event meanwhile
        frame++;
#if PRIMECHAT_DEV
        wpfSpike?.NoteUpdate(KeepPopoutPlace);
#endif
        UpdateThreadId = Environment.CurrentManagedThreadId;
        prof.Begin();
        try { RefreshIdentity(); } catch (Exception ex) { BridgeLog.Warn(ex, "update: identity"); }
        try
        {
            groupFacts = groupWatch.Read(loggedIn);
            try { DutyEntryLine(); } catch (Exception ex) { BridgeLog.Warn(ex, "update: duty entry line"); }
            // the situation is followed here, every tick, so a logout or a character switch is seen even while the
            // window is not drawn (it is not drawn while logged out); the input box only delivers
            autoChannel.Observe(loggedIn, loggedIn ? Svc.PlayerState.ContentId : 0UL, groupFacts, Environment.TickCount64, Settings);
        }
        catch (Exception ex) { groupFacts = default; BridgeLog.Warn(ex, "update: auto channel"); }
        prof.Mark(0);
        try { sender.Drain(); } catch (Exception ex) { BridgeLog.Warn(ex, "update: send"); }
        prof.Mark(1);

        var s = Settings;
        var ui = Ui;
        if (loggedIn)
        {
            // the game's Link into its own chat box, before this tick shows or hides that chat (Game/InputFocus.cs)
            try { focus.UpdateGameLinks(hider.Hiding, s, ui != null && ui.IsOpen ? ui : null, makeLinkFn ??= MakeItemLink); }
            catch (Exception ex) { BridgeLog.Warn(ex, "update: the game's links"); }
        }
        try
        {
            // While the game itself hides its UI (cutscene, UI hidden by the player) Dalamud stops drawing PrimeChat,
            // so "drawn recently" goes false. Do not "restore" the native log then: the game hides it anyway. Keep the
            // remembered windows; the normal rules apply again once the game shows its UI and PrimeChat had time to
            // draw again (UiReturnGraceMs), so the native chat does not flash in between.
            // Group pose is different: the game keeps its chat log and input there (emote commands), so the normal
            // rules apply: PrimeChat stays drawn there unless ShowInGroupPose is off, and when Dalamud does not draw it
            // in group pose, the game's chat comes back.
            var now = Environment.TickCount64;
            linkshellNames.Update(loggedIn, now);
            chatKeys.Update(loggedIn, now);
            if (loggedIn && frame % 30 == 0)
            {
                try { if (Svc.GameConfig.TryGet(Dalamud.Game.Config.UiConfigOption.LogNameType, out uint lnt)) GameLogNameType = (int)lnt; }
                catch { }
            }
            var hidesUi = GameHidesUi();
            lastHidesUi = hidesUi;
            if (hidesUi) gameUiHiddenAt = now;
            GraceActive = !hidesUi && now - gameUiHiddenAt < UiReturnGraceMs;
            NativeInputActiveNow = loggedIn && InputFocus.NativeChatInputActive();
            var gameHidesUi = s.HideNativeChat && loggedIn && hider.Hiding && (hidesUi || GraceActive);
            // Never type blind: the game's own input is in use while PrimeChat is not drawn and the redirect cannot
            // take it over (the redirect needs a PrimeChat window that is about to draw): show the game's chat.
            if (gameHidesUi && NativeInputActiveNow && !(GraceActive && s.RedirectGameChatKey)) gameHidesUi = false;
            if (!gameHidesUi)
            {
                var want = s.HideNativeChat && ui != null && ui.IsOpen && loggedIn;
                var reason = !s.HideNativeChat ? "setting off" : !loggedIn ? "logged out"
                    : ui == null || !ui.IsOpen ? (LastGpose ? "group pose" : NativeInputActiveNow ? "native input in use (PrimeChat not drawn)" : "window closed or collapsed")
                    : "";
                // Redirect off: show the native chat again while its own input is being used (never type blind).
                if (want && !s.RedirectGameChatKey && NativeInputActiveNow) { want = false; reason = "native input in use (redirect off)"; }
                LastWant = want;
                hider.Update(want, reason);
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "update: native chat"); }
        try
        {
            var chatRect = ui?.InGameHudRect;
            var canScoot = !lastHidesUi && !lastGameUiOff && chatRect is { IsValid: true };
            var wantHud = canScoot && hider.Hiding && s.ScootHudUnderChat;
            var wantTooltips = canScoot && s.ScootTooltipsUnderChat;
            extraHudRects.Clear();
            if (wantHud || wantTooltips) ui?.CollectExtraHudRects(extraHudRects);
            scooter.Update(wantHud, wantTooltips, chatRect, extraHudRects);
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "update: hud scoot"); }
        try { itemTip.Tick(frame, !scooter.ScootsTooltips); } catch (Exception ex) { BridgeLog.Warn(ex, "update: item tooltip"); }
        try { CheckChatOnScreen(ui); } catch (Exception ex) { BridgeLog.Warn(ex, "update: chat on screen"); }
        prof.Mark(2);

        if (loggedIn)
        {
            // Only into a PrimeChat window that is drawn (or about to draw again after a cutscene): never into a window
            // Dalamud hides (group pose, cutscene), where the keypress would be lost.
            var target = ui != null && (ui.IsOpen || GraceActive) ? ui : null;
            try { UpdateNearby(); } catch (Exception ex) { BridgeLog.Warn(ex, "update: nearby player"); }
            try { focus.UpdateGameTell(hider.Hiding, s, target, localWorldId, capture.WorldName, Store.LastIncomingTell.Id); } catch (Exception ex) { BridgeLog.Warn(ex, "update: game Send Tell"); }
            try { focus.UpdateRedirect(hider.Hiding, s, target, localWorldId, capture.WorldName, makeLinkFn ??= MakeItemLink); } catch (Exception ex) { BridgeLog.Warn(ex, "update: enter redirect"); }
            try { focus.UpdateFocusKey(s, ui); } catch (Exception ex) { BridgeLog.Warn(ex, "update: focus key"); }
        }
        prof.Mark(3);
        try { focus.UpdatePad(s, ui); } catch (Exception ex) { BridgeLog.Warn(ex, "update: controller"); }
        prof.Mark(4);

        try { DrainCreatedTabs(); }
        catch (Exception ex) { BridgeLog.Warn(ex, "update: tell tabs"); }
        prof.Mark(5);

        if (config.WriteFailed) { config.WriteFailed = false; SaveRetries++; RequestSave(); } // the background write failed: try again shortly
        if (saveDueAt != 0 && Environment.TickCount64 >= saveDueAt)
        {
            saveDueAt = 0;
            SaveNow();
        }
        prof.Mark(6);

        if (historyOptionsDirty)
        {
            historyOptionsDirty = false;
            try { history.ApplyOptions(s.ToHistoryOptions(historyDirectory)); }
            catch (Exception ex) { BridgeLog.Warn(ex, "update: history options"); }
        }
        prof.Mark(7);

#if PRIMECHAT_DEV
        try { companion.Tick(this); } catch (Exception ex) { BridgeLog.Warn(ex, "update: companion"); }
#endif
        try { desktop?.Tick(this); } catch (Exception ex) { BridgeLog.Warn(ex, "update: desktop window"); }
        prof.Mark(8);
        diag.Tick(this);
        prof.Mark(9);
        prof.End(frame);
        Stalls?.NoteOwn(ownT0);
        Stalls?.NoteOwnAlloc(ownA0);
    }

    // ================= party tags and the duty entry line (2026-12-12) =================

    private volatile JobTable jobs = JobTable.Empty;
    private bool jobsRequested;
    private readonly DutyEntry dutyEntry = new();

    /// <summary>Every job's short name, role and icon (Game/JobSheet), read once off the framework thread.</summary>
    public JobTable Jobs
    {
        get
        {
            if (!jobsRequested)
            {
                jobsRequested = true;
                System.Threading.Tasks.Task.Run(() =>
                {
                    try { jobs = JobSheet.Build(); }
                    catch (Exception ex) { BridgeLog.Warn(ex, "job sheet"); }
                });
            }
            return jobs;
        }
    }

    /// <summary>Framework thread, every tick after GroupWatch.Read: when the player has just entered a duty, one local
    /// "Entering &lt;duty&gt;." line (setting on). Never sent anywhere. Left to PartyIcons when it prints its own.</summary>
    private void DutyEntryLine()
    {
        var duty = dutyEntry.Observe(loggedIn, groupWatch.DutyReady, groupWatch.Territory, groupWatch.DutyId);
        if (duty == 0 || !Settings.DutyEntryLine || PartyIconsPrintsDutyLine()) return;
        var text = DutyEntry.Text(GroupWatch.DutyName(duty));
        if (text.Length == 0) return;
        var msg = new ChatMessage
        {
            Time = DateTimeOffset.UtcNow,
            Channel = ChatChannel.SystemMessage,
            Segments = new[] { Segment.Plain(text) },
        };
        Store.Add(msg);
        AppendHistory(msg);
    }

    /// <summary>PartyIcons is loaded and prints its own "Entering ..." line (its settings file says so, or has no say).
    /// Read once per duty entry: a small local file read, never written.</summary>
    private static bool PartyIconsPrintsDutyLine()
    {
        try
        {
            var loaded = false;
            foreach (var p in Svc.PluginInterface.InstalledPlugins)
                if (p.IsLoaded && string.Equals(p.InternalName, "PartyIcons", StringComparison.Ordinal)) { loaded = true; break; }
            if (!loaded) return false;
            var dir = Svc.PluginInterface.ConfigFile.Directory?.FullName;
            var path = dir == null ? null : System.IO.Path.Combine(dir, "PartyIcons.json");
            var json = path != null && System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : null;
            return DutyEntry.PartyIconsPrintsIt(json);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "duty entry: PartyIcons settings");
            return false;
        }
    }

    private bool GameHidesUi()
    {
        try
        {
            LastUiHidden = Svc.GameGui.GameUiHidden;
            LastCutscene = Svc.PluginInterface.UiBuilder.CutsceneActive;
            LastGpose = Svc.ClientState.IsGPosing;
            // Dalamud hides plugin windows in group pose unless asked not to: keep PrimeChat there when the player wants it
            var keepInGpose = Settings.ShowInGroupPose;
            if (Svc.PluginInterface.UiBuilder.DisableGposeUiHide != keepInGpose) Svc.PluginInterface.UiBuilder.DisableGposeUiHide = keepInGpose;
            // The same for cutscenes: PrimeChat stays drawn there when the player wants it
            var keepInCutscene = Settings.ShowInCutscenes;
            if (Svc.PluginInterface.UiBuilder.DisableCutsceneUiHide != keepInCutscene) Svc.PluginInterface.UiBuilder.DisableCutsceneUiHide = keepInCutscene;
            // group pose is not counted: the game keeps its chat there (see OnUpdate). A cutscene PrimeChat stays drawn in
            // is not counted either: the normal rules apply while it is on screen. The game's own UI is off there all the
            // same (lastGameUiOff): no game tooltip, no HUD scoot, no "Open chat" button.
            lastGameUiOff = ChatVisibility.GameUiOff(LastUiHidden, LastCutscene);
            return ChatVisibility.PrimeChatHiddenByGame(LastUiHidden, LastCutscene, keepInCutscene);
        }
        catch (Exception)
        {
            lastGameUiOff = false;
            return false;
        }
    }

    // ================= diag (states and counts only; see HideDiag) =================

    internal NativeChatHider Hider => hider;
    internal HudScooter Scooter => scooter;
    internal ChatCapture Capture => capture;
    internal InputFocus Focus => focus;
    internal int ConfigVersion => config.Version;
    internal bool MigratedThisLoad => config.MigratedThisLoad;
    internal bool LastWant { get; private set; }
    internal bool LastUiHidden { get; private set; }
    internal bool LastCutscene { get; private set; }
    internal bool LastGpose { get; private set; }
    internal bool GraceActive { get; private set; }
    internal bool NativeInputActiveNow { get; private set; }

    /// <summary>(exists, visible) for a native addon. Framework thread.</summary>
    // ---- "never no chat" (2026-12-06): is the game's chat log really on screen, and the way back when no chat is
    private readonly NoChatGuard noChat = new();
    private bool lastHidesUi;
    /// <summary>The game's own UI is off (hide UI key or a cutscene), also while PrimeChat stays drawn in a cutscene.</summary>
    private bool lastGameUiOff;
    private int screenW, screenH;
    private AddonLook lastChatLog, lastPanel0;
    internal NoChatGuard NoChat => noChat;
    internal (AddonLook Log, AddonLook Panel, int W, int H) DiagChatLook => (lastChatLog, lastPanel0, screenW, screenH);

    /// <summary>Framework thread, every 10th frame: a few pointer reads.</summary>
    private void CheckChatOnScreen(IChatUi? ui)
    {
        if (frame % 10 != 0) return;
        var dev = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device.Instance();
        if (dev != null) { screenW = (int)dev->Width; screenH = (int)dev->Height; }
        lastChatLog = LookAt(NativeChatHider.ChatLogAddon);
        lastPanel0 = LookAt("ChatLogPanel_0");
        var native = ChatVisibility.OnScreen(lastChatLog, screenW, screenH) || ChatVisibility.OnScreen(lastPanel0, screenW, screenH);
        if (!native)
            for (var i = 1; i <= 3 && !native; i++) native = ChatVisibility.OnScreen(LookAt("ChatLogPanel_" + i), screenW, screenH);
        noChat.Update(loggedIn, lastHidesUi || lastGameUiOff || GraceActive, ui?.IsOpen ?? false, native, Environment.TickCount64);
    }

    internal AddonLook LookAt(string name)
    {
        try
        {
            var p = Svc.GameGui.GetAddonByName(name);
            if (p.IsNull) return default;
            var a = (AtkUnitBase*)p.Address;
            if (a == null) return default;
            var root = a->RootNode;
            return new AddonLook(true, a->IsVisible, a->X, a->Y, root == null ? 0 : root->Width, root == null ? 0 : root->Height,
                a->Scale, root == null ? (byte)0 : root->Alpha_2);
        }
        catch (Exception) { return default; }
    }

    internal (bool Found, bool Visible) AddonState(string name)
    {
        try
        {
            var p = Svc.GameGui.GetAddonByName(name);
            if (p.IsNull) return (false, false);
            var a = (AtkUnitBase*)p.Address;
            return a == null ? (false, false) : (true, a->IsVisible);
        }
        catch (Exception) { return (false, false); }
    }

    private void OnLogin()
    {
        try
        {
            colours.MarkDirty();
            RefreshIdentity();
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "login"); }
    }

    private void OnLogout(int type, int code)
    {
        try
        {
            focus.PadOff();
            focus.OnLogout();
            hider.RestoreAll("logout");
            scooter.RestoreAll();
            itemTip.Reset();
            sender.Clear();
            colours.MarkDirty();
            RefreshIdentity();
            EndTellSession();
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "logout"); }
    }

    /// <summary>Logout ends the game session: unpinned per-person tell tabs are hidden (TellTabs), saved, and the store
    /// gets the new tab set. Each comes back as it was at the next tell with that person. Their lines stay in the store
    /// and the history. Framework thread (the UI draws on it too). The note waits for the next draw (StatusLine).</summary>
    private void EndTellSession()
    {
        DrainCreatedTabs(); // a tab made a moment ago is in the settings first, so it is hidden too
        var n = TellTabs.EndSession(Settings.Tabs, Settings.HiddenTellTabs);
        if (n == 0) return;
        SettingsChanged(tabsChanged: true);
        Ui?.ReportInfo(TellTabs.PutAwayNote(n));
    }

    private void DrainCreatedTabs()
    {
        // called from the framework thread (tick, capture) and from the draw thread (SettingsChanged): one at a time
        lock (createdTabs)
        {
            createdTabs.Clear();
            if (!Store.TryTakeCreatedTabs(createdTabs) || createdTabs.Count == 0) return;
            // a hidden tab moves back to its place as it was, a new one goes to the end, a saved one learns its world (Core)
            if (!TellTabs.TakeBack(Settings.Tabs, Settings.HiddenTellTabs, createdTabs)) return;
        }
        RequestSave();
    }

    // ================= saving =================

    internal void SaveDesktopState() => RequestSave();

    private void RequestSave()
    {
        saveDueAt = Environment.TickCount64 + SaveDelayMs;
    }

    /// <summary>Diag: the config save runs on the game thread; how often and how long (counts and ms only).</summary>
    public int HeldTicks; // updates skipped while the update code was being compiled (diag)
    public int SaveCount, SavesOver30;
    public double SaveSlowestMs;
    /// <summary>Slowest background file write (the part that no longer runs on the game thread).</summary>
    public double SaveWriteSlowestMs => config.WriteSlowestMs;

    private void SaveNow()
    {
        if (disposed) return;
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { config.SaveAsync(); }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "save config");
            SaveRetries++;
            if (!disposed) RequestSave(); // e.g. a list was being edited while it was written: try again shortly, never drop the change
        }
        var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        SaveCount++;
        if (ms > SaveSlowestMs) SaveSlowestMs = ms;
        if (ms > 30) SavesOver30++;
    }

    // ================= unload =================

    /// <summary>
    /// Unsubscribe -> controller mode off -> native chat restored (framework thread) -> history stopped and flushed.
    /// Fonts are disposed separately (DisposeFonts) after the UI is gone.
    /// </summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        saveDueAt = 0; // Plugin saves once more after Dispose
        try { Stalls?.Dispose(); } catch { }
        try { capture.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose capture"); }
#if PRIMECHAT_DEV
        try { companion.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose companion"); }
#endif
        try { desktop?.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose desktop window"); }
#if PRIMECHAT_DEV
        try { wpfSpike?.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose wpf spike"); }
#endif
        try { offers.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose context menu"); }
        try { colours.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose colours"); }
        if (started)
        {
            try { Svc.Framework.Update -= OnUpdate; } catch { }
            try { Svc.ClientState.Login -= OnLogin; } catch { }
            try { Svc.ClientState.Logout -= OnLogout; } catch { }
        }
        try { sender.Clear(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose send queue"); }
        RunOnFrameworkThread(() =>
        {
            try { focus.PadOff(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose controller mode"); }
            // stop re-hiding, unregister the listeners, then restore (in that order)
            try { scooter.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose hud scoot"); }
            try { itemTip.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose item tooltip"); }
            try { hider.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose native chat restore"); }
            try { diag.Write(this, final: true); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose diag"); }
            focus.DisposeTellHook(); // on the game thread: no "Send Tell" can be running in the hook right now
        });
        try { history.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose history"); }
    }

    public void DisposeFonts()
    {
        try { fonts.Dispose(); } catch (Exception ex) { BridgeLog.Warn(ex, "dispose fonts"); }
    }

    private static void RunOnFrameworkThread(Action action)
    {
        try
        {
            if (Svc.Framework.IsInFrameworkUpdateThread || Svc.Framework.IsFrameworkUnloading) action();
            else if (!Svc.Framework.RunOnFrameworkThread(action).Wait(1000))
                BridgeLog.Info("framework thread call timed out after 1 s (native chat restore may be late)");
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "framework thread call");
            try { action(); } catch { }
        }
    }
}
