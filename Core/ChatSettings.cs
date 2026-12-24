// for the type; the values are edited by C (settings window) and persisted by B (Configuration).
// Pure. Persisted with Newtonsoft (Dalamud plugin config): public get/set properties, no constructors with args.
// Adding a property: give it a safe default (old configs load with it missing). See docs/dev/DESIGN.md §4.10.
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace PrimeChat.Core;

public enum FontChoice : byte
{
    /// <summary>Dalamud's default font (Noto Sans) + game symbols; bold = Noto Sans CJK Medium.</summary>
    DalamudDefault = 0,
    /// <summary>The game's Axis font (looks like the native chat); bold = synthetic bold.</summary>
    GameAxis = 1,
}

public sealed class ChatSettings
{
    // ---- appearance ----
    public FontChoice Font { get; set; } = FontChoice.DalamudDefault;
    /// <summary>Font size in pixels before global scale. Clamped 12..40 by the UI.</summary>
    public float FontSizePx { get; set; } = 16f;
    public bool ShowTimestamps { get; set; } = true;
    public TimestampClock TimestampClock { get; set; } = TimestampClock.Local;
    public bool Use24HourClock { get; set; } = true;
    public bool ShowSeconds { get; set; }
    public NameDisplayMode NameDisplay { get; set; } = NameDisplayMode.Full;
    public bool BoldSenders { get; set; } = true;
    /// <summary>2026-12-11: Discord's text marks (*bold*, _italic_, "speech"...) are drawn as styling (<see cref="Core.TextMarks"/>).
    /// Display only: the message and what is sent keep the marks.</summary>
    public bool TextMarks { get; set; } = true;
    /// <summary>Same-sender grouping: lines from one sender in one channel, close in time with no other line between, show
    /// the name once; the later lines keep their time and tag and start their text under the first line's text.</summary>
    public bool GroupConsecutive { get; set; } = true;
    /// <summary>The longest pause inside a group (seconds). 60 (2026-12-12, was 180): with the clock in minutes, a group's
    /// lines are at most a minute apart, so a group reads as one moment; after a longer pause the name comes back, which
    /// is when a reader has lost the thread.</summary>
    public int GroupWindowSeconds { get; set; } = DefaultGroupWindowSeconds;
    public const int DefaultGroupWindowSeconds = 60;
    public bool DayDividers { get; set; } = true;
    /// <summary>Window background opacity 0.2..1.</summary>
    public float WindowOpacity { get; set; } = 0.86f;
    public bool DimWhenIdle { get; set; }
    public int IdleSeconds { get; set; } = 30;
    /// <summary>Opacity multiplier while idle (no hover, no focus, no new message for IdleSeconds).</summary>
    public float IdleOpacity { get; set; } = 0.50f;
    /// <summary>Use the colours from the game's Log Window settings when the player has not overridden a channel.</summary>
    public bool UseGameColours { get; set; } = true;
    /// <summary>Per-channel colour overrides, 0xRRGGBBAA.</summary>
    public Dictionary<ChatChannel, uint> ColourOverrides { get; set; } = new();

    /// <summary>2026-12-11: your colour for your own say and tell lines (0xRRGGBBAA; null = the channel colours). This PC only.</summary>
    public uint? MyColour { get; set; }
    /// <summary>Apart from <see cref="MyColour"/>: a tell partner's tells in a colour of your choice, partner name (no world) ->
    /// 0xRRGGBBAA. This PC only.</summary>
    public Dictionary<string, uint> TellPartnerColours { get; set; } = new();

    /// <summary>The colours above as one immutable value (for drawing and the desktop window).</summary>
    public OwnColours OwnColoursSnapshot() => MyColour == null && (TellPartnerColours == null || TellPartnerColours.Count == 0)
        ? OwnColours.None
        : new OwnColours(MyColour, TellPartnerColours);

    // ---- spam ----
    public Dictionary<SpamCategory, SpamMode> Spam { get; set; } = new()
    {
        [SpamCategory.Loot] = SpamMode.Fold,
        [SpamCategory.LootRolls] = SpamMode.Fold,
        [SpamCategory.Combat] = SpamMode.Hide,
        [SpamCategory.Crafting] = SpamMode.Fold,
        [SpamCategory.Gathering] = SpamMode.Fold,
        [SpamCategory.Progress] = SpamMode.Show,
        [SpamCategory.Emotes] = SpamMode.Show,
        [SpamCategory.Npc] = SpamMode.Show,
        [SpamCategory.LoginLogout] = SpamMode.Fold,
        [SpamCategory.Recruitment] = SpamMode.Hide,
    };
    /// <summary>SystemMessage lines containing one of these (case-insensitive) count as Loot (English client wording; editable).</summary>
    public List<string> LootKeywords { get; set; } = new() { "You obtain", " obtains " };
    public int FoldMinRun { get; set; } = 2;

    // ---- tabs ----
    public List<TabDefinition> Tabs { get; set; } = new();
    /// <summary>Tell tabs that are hidden (closed, or put away when the session ended), kept whole so each comes back as
    /// it was at the next tell with that person (TellTabs). Never shown in the tab row.</summary>
    public List<TabDefinition> HiddenTellTabs { get; set; } = new();
    public bool AutoTellTabs { get; set; } = true;
    public int MaxTellTabs { get; set; } = 8;

    // ---- behaviour ----
    public int MaxMessagesInMemory { get; set; } = 5000;
    /// <summary>
    /// Hide the game's chat log while PrimeChat is open (always restored on close/unload). On by default since config
    /// version 2 (<see cref="ConfigMigration"/> switches it on once for older configs; turning it off afterwards sticks).
    /// </summary>
    public bool HideNativeChat { get; set; } = true;
    /// <summary>When the native chat is hidden, the game's "open chat" (Enter, '/', controller chat key) focuses PrimeChat's input instead.</summary>
    public bool RedirectGameChatKey { get; set; } = true;
    /// <summary>Keep PrimeChat on screen in group pose (Dalamud hides plugin windows there by default, and the game's chat
    /// came back in its place). The player's "hide UI" key still hides it; cutscenes have their own setting (<see cref="ShowInCutscenes"/>).</summary>
    public bool ShowInGroupPose { get; set; } = true;
    /// <summary>Keep PrimeChat on screen during cutscenes (Dalamud hides plugin windows there by default). On by default.
    /// The player's "hide UI" key still hides it.</summary>
    public bool ShowInCutscenes { get; set; } = true;
    /// <summary>When native chat is hidden and PrimeChat sits over HUD widgets/notices, scoot them to the other side of the screen.
    /// Off by default since 0.2.0 (config version 4 turns it off once for older configs; turning it on afterwards sticks).</summary>
    public bool ScootHudUnderChat { get; set; }
    /// <summary>Move hover tooltip cards (items, skills/actions, text tooltips) out from under Prime Chat to the other side of the screen. On by default.</summary>
    public bool ScootTooltipsUnderChat { get; set; } = true;
    /// <summary>2026-12-06: the inventory right-click entry "Link in chat (Prime Chat)". Off by default: picked by accident (controller), it
    /// appended an item link to whatever the player was typing, and Enter sent it.</summary>
    public bool InventoryLinkMenu { get; set; }
    /// <summary>2026-12-12: the game's own "Link" (an item, the map flag, a quest, a status, a Party Finder listing) goes into
    /// Prime Chat's input while Prime Chat is open, also while the game's chat window is shown and its box is not in use.
    /// While Prime Chat owns the input (the game's chat hidden, its chat key opening Prime Chat) everything the game puts
    /// into its box moves to Prime Chat whatever this says, so nothing sits unseen in a hidden box.</summary>
    public bool GameLinksToPrimeChat { get; set; } = true;
    /// <summary>Optional extra focus key (Windows virtual-key code, 0 = none) with modifiers.</summary>
    public int FocusKey { get; set; }
    public bool FocusKeyCtrl { get; set; }
    public bool FocusKeyShift { get; set; }
    public bool FocusKeyAlt { get; set; }
    public int InputHistorySize { get; set; } = 100;
    /// <summary>Keep the cursor in the input after a line was sent (off: leave the box like the game's chat does).</summary>
    public bool StayInInputAfterSend { get; set; }
    /// <summary>2026-12-12: a channel command alone ("/p", "/s", "/sh", "/l1", "/fc", "/t First Last@World") switches
    /// Prime Chat's channel and sends nothing, as in the game (Core/ChannelCommand.cs). Off: it goes to the game as typed.</summary>
    public bool ChannelCommandSwitches { get; set; } = true;
    /// <summary>Vanilla Alt+key channel shortcuts (Alt+S/P/A/Y/H/G/L/R) in the chat window.</summary>
    public bool ChannelHotkeys { get; set; } = true;
    /// <summary>A channel key switches the channel for one message, then goes back, as the game's keys do. Off: the switch stays.</summary>
    public bool ChannelKeysOneMessage { get; set; } = true;
    /// <summary>The chat window was open when the game/plugin last stopped: it opens again at load.</summary>
    public bool WindowOpen { get; set; } = true;
    /// <summary>Leave controller mode automatically when combat starts.</summary>
    public bool PadModeExitOnCombat { get; set; } = true;
    /// <summary>Mentions of the local player's first name are highlighted.</summary>
    public bool HighlightMyName { get; set; } = true;
    /// <summary>Also highlight mentions of the local player's last name.</summary>
    public bool HighlightLastName { get; set; }
    /// <summary>More words that count as a mention (nicknames, an FC tag...): whole word, case-insensitive.</summary>
    public List<string> HighlightKeywords { get; set; } = new();
    /// <summary>Play a game sound effect (&lt;se.N&gt;, 1-16) when a line mentions you. Off by default.</summary>
    public bool MentionSound { get; set; }
    public int MentionSoundId { get; set; } = 2;
    /// <summary>Show a steady "Tell from X" notice in the status line until the tell has been seen.</summary>
    public bool TellNotice { get; set; } = true;
    /// <summary>Play a game sound effect (&lt;se.N&gt;, 1-16) when a tell arrives. Off by default.</summary>
    public bool TellSound { get; set; }
    public int TellSoundId { get; set; } = 1;
    /// <summary>Optional per-channel-group sound effects (1-16, 0 = off).</summary>
    public Dictionary<ChannelGroup, int> ChannelSoundIds { get; set; } = new();
    /// <summary>Lock chat window position and size.</summary>
    public bool LockWindow { get; set; }
    /// <summary>Ignore mouse clicks on the chat window (click-through).</summary>
    public bool ClickThrough { get; set; }
    /// <summary>Secondary floating chat windows opened by the user (up to 4).</summary>
    public List<ExtraWindowConfig> ExtraWindows { get; set; } = new();
    /// <summary>2026-12-10: the input box's default channel follows where you are (see <see cref="Core.AutoChannel"/>).
    /// It changes only when the situation changes and never sends anything.</summary>
    public bool AutoChannel { get; set; } = true;
    /// <summary>Channel outside duties (Free Company; with no Free Company the channel from before the duty comes back).</summary>
    public SendChannel AutoChannelOutside { get; set; } = SendChannel.FreeCompany;
    /// <summary>Channel in a duty with one party (dungeons, trials, 8-player raids) or in a field operation with a party.</summary>
    public SendChannel AutoChannelParty { get; set; } = SendChannel.Party;
    /// <summary>Channel in an alliance (alliance raids and other duties of several parties).</summary>
    public SendChannel AutoChannelAlliance { get; set; } = SendChannel.Alliance;

    // ---- look ----
    /// <summary>Dim the window whenever the mouse is not over it (new messages do not wake it up).</summary>
    public bool DimWhenNotHovered { get; set; }
    /// <summary>Tighter padding and line gap (the game's dense chat look).</summary>
    public bool CompactMode { get; set; }
    /// <summary>Emote lines are drawn a little dimmer so conversation stands out.</summary>
    public bool DimEmotes { get; set; } = true;
    /// <summary>Draw FFXIV bitmap icons (job/role/mentor/button icons) as inline graphics when available.</summary>
    public bool InlineGameIcons { get; set; } = true;
    /// <summary>No title bar (like the game's chat); search, controller and settings move to the tab row.</summary>
    public bool HideTitleBar { get; set; }
    /// <summary>The game's own font (Axis) for the tab row, its menus and the headings in PrimeChat's windows. The chat text uses <see cref="Font"/>.</summary>
    public bool GameFontForUi { get; set; } = true;

    // ---- visual style, recolour & custom icons ----
    /// <summary>Opt in to the chat palette in configuration windows. Off inherits the Dalamud style.</summary>
    public bool StyleSettingsLikeChat { get; set; }
    /// <summary>Chat window layout and visual aesthetic.</summary>
    public ChatAesthetic Aesthetic { get; set; } = ChatAesthetic.AetherGlass;
    /// <summary>Primary accent colour (0xRRGGBBAA) used by the active aesthetic.</summary>
    public uint AccentColor { get; set; } = 0x56CCF2FF;
    /// <summary>Base window surface tint (0xRRGGBBAA) used to derive cards, borders, and auto light/dark contrast.</summary>
    public uint SurfaceColor { get; set; } = 0x0B1220FF;
    /// <summary>Use style-matched custom icons instead of the game's default glyphs.</summary>
    public bool UseCustomIcons { get; set; } = true;
    /// <summary>Icon pack selection (FollowStyle picks the pack matching Aesthetic).</summary>
    public ChatIconPack IconPack { get; set; } = ChatIconPack.FollowStyle;
    public bool ShowTabIcons { get; set; } = true;
    public bool ShowInlineIcons { get; set; } = true;
    public bool ShowPlayerBadges { get; set; } = true;
    public bool HoverQuickActions { get; set; } = true;
    /// <summary>First-run style &amp; icon setup wizard completed.</summary>
    public bool SetupCompleted { get; set; }

    // ---- roleplay (Storybook) ----
    /// <summary>Highlight spoken "dialogue quotes" inside RP narration in bright crisp ink.</summary>
    public bool RpHighlightQuotes { get; set; } = true;
    /// <summary>Softly dim (( OOC )) / [[ OOC ]] / [OOC] notes so out-of-character talk never breaks immersion.</summary>
    public bool RpDimOoc { get; set; } = true;
    /// <summary>Hide timestamps in the feed in Storybook mode (right-click "Copy with time" still includes them).</summary>
    public bool RpHideTimestamps { get; set; } = true;
    /// <summary>Hide combat/gameplay badges (Mentor, Sprout, Party Lead), [S]/[Em] tags, @World labels, and non-RP header buttons in Storybook mode.</summary>
    public bool RpHideNonRpIcons { get; set; } = true;
    /// <summary>Give each speaker a subtle consistent literary name colour so crowded scenes stay readable.</summary>
    public bool RpColorSpeakerNames { get; set; } = true;
    /// <summary>Extra breathing room between RP lines in Storybook mode.</summary>
    public bool RpParagraphSpacing { get; set; } = true;
    /// <summary>Show compact 1-click RP channel pills (Say | Emote | Party | Tell | (( OOC ))) above the composer.</summary>
    public bool RpQuickChannelBar { get; set; } = true;
    /// <summary>Always show the live UTF-8 byte counter &amp; progress bar while composing in Storybook mode.</summary>
    public bool RpAlwaysShowByteMeter { get; set; } = true;

    // Saved style snapshots for instant 1-click "RP" toggle back and forth
    public RpStyle RpStyle { get; set; } = RpStyle.Casual;
    public ChatAesthetic LastNonRpAesthetic { get; set; } = ChatAesthetic.AetherGlass;
    public uint LastNonRpAccentColor { get; set; } = 0x56CCF2FF;
    public uint LastNonRpSurfaceColor { get; set; } = 0x0B1220FF;
    public float LastNonRpWindowOpacity { get; set; } = 0.86f;
    public uint RpAccentColor { get; set; } = 0xF4A261FF;
    public uint RpSurfaceColor { get; set; } = 0x191412FF;
    public float RpWindowOpacity { get; set; } = 0.88f;

    // ---- layout (2026-12-12 tester requests) ----
    /// <summary>The input bar's channel picker: the short tag with a tray of every channel (default), or the full name in a list.</summary>
    public ChannelPickerStyle ChannelPicker { get; set; } = ChannelPickerStyle.Compact;
    /// <summary>The tab row above the chat lines (default, as before) or under them, right above the input box.</summary>
    public TabRowPosition TabRow { get; set; } = TabRowPosition.Top;
    /// <summary>The controller-mode button: once a controller is used this session (default), always, or never.</summary>
    public PadButtonMode PadButton { get; set; } = PadButtonMode.Auto;
    /// <summary>No line around the chat window (a minimal look). Its menus and tooltips keep theirs.</summary>
    public bool NoBorder { get; set; }
    /// <summary>2026-12-12: party and alliance members' names in their role colour, with the job's short name (default),
    /// the job icon, or nothing more (Core.PartyTags).</summary>
    public PartyTagMode PartyTags { get; set; } = PartyTagMode.ColourAndJob;
    /// <summary>2026-12-12: one local "Entering &lt;duty&gt;." line when you enter a duty (Core.DutyEntry). Shown here only.</summary>
    public bool DutyEntryLine { get; set; } = true;
    /// <summary>2026-12-12: hovering an item link shows the game's own item tooltip (default), with what other plugins add to
    /// it, or Prime Chat's own card (Core.GameItemTip). Where the game's tooltip cannot be shown, Prime Chat's card is.</summary>
    public ItemHoverStyle ItemLinkHover { get; set; } = ItemHoverStyle.GameTooltip;
    /// <summary>2026-12-12: alliance chat lines show the sender's alliance ("(B)") when the game's group list says it
    /// (Core.AllianceLetters).</summary>
    public bool AllianceTags { get; set; } = true;

    // ---- companion window (a separate desktop app; see docs/dev/DESIGN.md §10) ----
    /// <summary>Lets the PrimeChat Companion app connect (a private named pipe for this Windows user). Off by default.</summary>
    public bool CompanionEnabled { get; set; }

    // ---- pop out (own OS window; needs Dalamud's multi-monitor windows) ----
    /// <summary>The chat window has its own OS window outside the game (needs Dalamud's multi-monitor windows).</summary>
    public bool PoppedOut { get; set; }
    /// <summary>Last position and size while popped out (desktop coordinates, so the monitor is part of it). Width 0 = unknown.</summary>
    public float PopOutX { get; set; }
    public float PopOutY { get; set; }
    public float PopOutW { get; set; }
    public float PopOutH { get; set; }
    /// <summary>Last position and size inside the game window. Width 0 = unknown.</summary>
    public float InGameX { get; set; }
    public float InGameY { get; set; }
    public float InGameW { get; set; }
    public float InGameH { get; set; }

    /// <summary>Last position, size and always-on-top state of the desktop window. Width 0 = default size/position.</summary>
    public float DesktopX { get; set; }
    public float DesktopY { get; set; }
    public float DesktopW { get; set; }
    public float DesktopH { get; set; }
    public bool DesktopOnTop { get; set; }

    /// <summary>The WPF pop-out (/pchat popout wpf): place, size, on top, maximised, last channel. Width 0 = default.</summary>
    public float PopoutWpfX { get; set; }
    public float PopoutWpfY { get; set; }
    public float PopoutWpfW { get; set; }
    public float PopoutWpfH { get; set; }
    public bool PopoutWpfOnTop { get; set; }
    public bool PopoutWpfMaximized { get; set; }
    public int PopoutWpfChannel { get; set; }

    // ---- history ----
    public bool HistoryEnabled { get; set; } = true;
    public int HistoryRetentionDays { get; set; } = 60;
    public int HistoryMaxTotalMb { get; set; } = 256;
    public int HistoryMaxFileMb { get; set; } = 4;
    public HashSet<ChatChannel> HistoryExcludedChannels { get; set; } = new()
    {
        ChatChannel.Damage, ChatChannel.Miss, ChatChannel.Action, ChatChannel.Item, ChatChannel.Healing,
        ChatChannel.GainBuff, ChatChannel.GainDebuff, ChatChannel.LoseBuff, ChatChannel.LoseDebuff,
    };
    /// <summary>How many stored messages are put back in the feed at startup.</summary>
    public int RestoreOnStart { get; set; } = 1000;

    /// <summary>Builds the RowBuilder options for a tab (pure helper so UI and tests agree). Never throws.</summary>
    public DisplayOptions ToDisplayOptions(TabDefinition tab, TimeZoneInfo tz) => new()
    {
        GroupConsecutive = GroupConsecutive,
        GroupWindow = TimeSpan.FromSeconds(Math.Clamp(GroupWindowSeconds, 0, 3600)),
        Spam = Spam ?? new Dictionary<SpamCategory, SpamMode>(),
        ApplySpam = tab?.FoldSpam ?? true,
        LootKeywords = LootKeywords ?? new List<string>(),
        FoldMinRun = Math.Max(2, FoldMinRun),
        DayDividers = DayDividers,
        TimeZone = tz ?? TimeZoneInfo.Utc,
    };

    /// <summary>History options for the store (B passes the folder).</summary>
    public HistoryOptions ToHistoryOptions(string directory) => new()
    {
        Directory = directory ?? "",
        Enabled = HistoryEnabled,
        RetentionDays = Math.Max(0, HistoryRetentionDays),
        MaxTotalBytes = Math.Clamp(HistoryMaxTotalMb, 8, 4096) * 1024L * 1024L,
        MaxFileBytes = Math.Clamp(HistoryMaxFileMb, 1, 64) * 1024L * 1024L,
        ExcludedChannels = HistoryExcludedChannels != null ? new HashSet<ChatChannel>(HistoryExcludedChannels) : new HashSet<ChatChannel>(),
    };

    /// <summary>The spam mode of a category (Show when missing).</summary>
    public SpamMode SpamModeOf(SpamCategory c) => Spam != null && Spam.TryGetValue(c, out var m) ? m : SpamMode.Show;

    /// <summary>
    /// Newtonsoft (Dalamud's config loader) fills existing collections instead of replacing them, which would add the
    /// saved values on top of these defaults on every load (loot keywords duplicated each load, excluded channels
    /// that can never be removed). Clearing the default-filled lists/sets first makes the saved values replace them.
    /// Dictionaries need nothing (saved keys overwrite).
    /// </summary>
    [OnDeserializing]
    internal void OnDeserializingClearDefaults(StreamingContext context)
    {
        LootKeywords?.Clear();
        HistoryExcludedChannels?.Clear();
    }

    /// <summary>Repairs nulls a hand-edited config may contain.</summary>
    [OnDeserialized]
    internal void OnDeserializedRepair(StreamingContext context)
    {
        ColourOverrides ??= new();
        Spam ??= new();
        LootKeywords ??= new();
        Tabs ??= new();
        HiddenTellTabs ??= new();
        HistoryExcludedChannels ??= new();
        HighlightKeywords ??= new();
        TellPartnerColours ??= new();
        ChannelSoundIds ??= new();
        ExtraWindows ??= new();
        ExtraWindows.RemoveAll(w => w == null || string.IsNullOrWhiteSpace(w.TabId));
        Tabs.RemoveAll(t => t == null);
        foreach (var t in Tabs)
        {
            t.Channels ??= new();
            t.AllowedSources ??= new();
            t.Rules ??= new();
        }
        HiddenTellTabs.RemoveAll(t => t == null);
        RepairLayout();
    }

    /// <summary>A hand-edited or newer config may hold a layout value this build does not know: it gets the default.</summary>
    public void RepairLayout()
    {
        if (!Enum.IsDefined(ChannelPicker)) ChannelPicker = ChannelPickerStyle.Compact;
        if (!Enum.IsDefined(TabRow)) TabRow = TabRowPosition.Top;
        if (!Enum.IsDefined(PadButton)) PadButton = PadButtonMode.Auto;
        if (!Enum.IsDefined(PartyTags)) PartyTags = PartyTagMode.ColourAndJob;
        if (!Enum.IsDefined(ItemLinkHover)) ItemLinkHover = ItemHoverStyle.GameTooltip;
        if (!Enum.IsDefined(TimestampClock)) TimestampClock = TimestampClock.Local;
        if (!Enum.IsDefined(NameDisplay)) NameDisplay = NameDisplayMode.Full;
        if (!Enum.IsDefined(Aesthetic)) Aesthetic = ChatAesthetic.AetherGlass;
        if (!Enum.IsDefined(RpStyle)) RpStyle = RpStyle.Casual;
        if (!Enum.IsDefined(IconPack)) IconPack = ChatIconPack.FollowStyle;
        if ((AccentColor & 0xFF) == 0) AccentColor = ChatThemes.DefaultPreset(Aesthetic, RpStyle).AccentRgba;
        if ((SurfaceColor & 0xFF) == 0) SurfaceColor = ChatThemes.DefaultPreset(Aesthetic, RpStyle).SurfaceRgba;
    }
}

/// <summary>Persisted state of one secondary detached chat window.</summary>
public sealed class ExtraWindowConfig
{
    public string Id { get; set; } = "";
    public string TabId { get; set; } = "";
    public bool LockWindow { get; set; }
    public bool ClickThrough { get; set; }
}

/// <summary>
/// One-time changes to old configs. Pure (the bridge's Configuration calls it after loading; the tests call it
/// directly). Each step runs once, when the stored version is below it; the player's later choices are kept.
/// </summary>
public static class ConfigMigration
{
    /// <summary>The config version this build writes.</summary>
    public const int CurrentVersion = 8;

    /// <summary>The group window's default before config v6.</summary>
    internal const int OldGroupWindowSeconds = 180;

    /// <summary>Applies every step newer than version and raises version to CurrentVersion. True when anything ran.</summary>
    public static bool Apply(ref int version, ChatSettings? s)
    {
        if (s == null || version >= CurrentVersion) return false;
        if (version < 2)
        {
            // v2: hiding the game's own chat window is the default (PrimeChat replaces it).
            s.HideNativeChat = true;
        }
        if (version < 3)
        {
            // v3 (2026-12-06): until now Dalamud's controller B / Circle closed a focused PrimeChat window and that was saved
            // as the player's choice, so the chat stayed gone after every reload. Open it once; closes now only count when
            // the player chose them (CloseGate).
            s.WindowOpen = true;
        }
        if (version < 4)
        {
            // v4 (0.2.0, first release with it): moving the game's own HUD parts (and tooltips) is opt-in. It was on by default
            // in the 0.1.8 test builds; turn it off once, the player can switch it back on.
            s.ScootHudUnderChat = false;
        }
        if (version < 5)
        {
            // v5 (0.2.1, the owner 2026-12-11): the default tabs are named "General", "Party", "FC", "LS", "Tell", "Sys". A tab
            // still carrying its old default name gets the new one; a name the player chose stays.
            TabPresets.RenameOldDefaults(s.Tabs);
        }
        if (version < 6)
        {
            // v6 (2026-12-12, same-sender grouping): the group window's default is 60 s. A window still at the old default
            // (180 s) gets the new one; any other value is the player's and stays.
            if (s.GroupWindowSeconds == OldGroupWindowSeconds) s.GroupWindowSeconds = ChatSettings.DefaultGroupWindowSeconds;
        }
        if (version < 7)
        {
            // v7 (2026-12-12, loot notices split): gil is its own channel (ChatChannel.LootGil). A tab that showed loot notices
            // shows gil too, and history that skipped loot notices skips gil too: nothing changes until the player chooses.
            LootKinds.AddGilWhereLoot(s);
        }
        if (version < 8)
        {
            // v8: introduce the 3 new aesthetics, custom icon packs & Storybook RP styles, greeting existing players once with Setup Wizard.
            s.SetupCompleted = false;
        }
        version = CurrentVersion;
        return true;
    }
}

/// <summary>Colour helpers shared by B and C. Core colours are 0xRRGGBBAA.</summary>
public static class Rgba
{
    public static uint FromBytes(byte r, byte g, byte b, byte a = 255) => (uint)(r << 24 | g << 16 | b << 8 | a);
    public static (float R, float G, float B, float A) ToFloats(uint rgba) =>
        (((rgba >> 24) & 0xFF) / 255f, ((rgba >> 16) & 0xFF) / 255f, ((rgba >> 8) & 0xFF) / 255f, (rgba & 0xFF) / 255f);
}
