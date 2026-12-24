// Pure: no Dalamud / game types in this folder. See docs/dev/DESIGN.md §4.
// 2026-12-10 auto channel: the input box's default channel follows where the player is (Party in a one-party duty,
// Alliance in an alliance, Free Company outside duties). It only sets Prime Chat's own default: nothing is sent and the
// game's own chat mode is not touched (every line Prime Chat sends carries its own /p, /fc ... prefix).
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>What kind of place a territory is, from the game's own sheets (TerritoryType.ContentFinderCondition ->
/// ContentFinderCondition.ContentType and .ContentMemberType).</summary>
public enum DutyKind : byte
{
    /// <summary>No duty: cities, field zones, housing, inns (TerritoryType.ContentFinderCondition is 0).</summary>
    None,
    /// <summary>One party of 2 to 8: dungeons, trials, normal/savage/ultimate raids, guildhests, deep dungeons, treasure
    /// dungeons, variant/criterion dungeons, seasonal duties.</summary>
    OneParty,
    /// <summary>2 to 6 parties of up to 8: alliance raids, Delubrum Reginae (and Savage), chaotic alliance raids. (The
    /// Forked Tower's own duty row is 6 parties, but it runs inside an Occult Crescent territory, a field operation.)</summary>
    Alliance,
    /// <summary>Field operations with many parties (Eureka, Bozja, Zadnor, Occult Crescent, the Diadem).</summary>
    Field,
    /// <summary>One player: quest battles, the Masked Carnivale, Hall of the Novice exercises.</summary>
    Solo,
    /// <summary>PvP (Frontline, Crystalline Conflict, Rival Wings).</summary>
    PvP,
    /// <summary>Gold Saucer games, Ocean Fishing, other duties with no party chat of their own.</summary>
    Other,
}

/// <summary>Where the player is, as far as the input box's default channel cares.</summary>
public enum Placement : byte
{
    /// <summary>Cannot tell now (loading screen, logging in, character not loaded). Never a change.</summary>
    Unknown,
    /// <summary>Outside duties, in a Free Company.</summary>
    Outside,
    /// <summary>Outside duties, no confirmed Free Company for automatic channel selection.</summary>
    OutsideNoFc,
    /// <summary>In a duty, in a party of real players, no alliance.</summary>
    Party,
    /// <summary>In a duty, in an alliance (three or more parties joined together).</summary>
    Alliance,
    /// <summary>In a duty where Prime Chat leaves the channel alone: solo, no party (Trust, Duty Support, Explorer
    /// mode, unsynced alone), PvP, Gold Saucer, Ocean Fishing.</summary>
    Hold,
}

/// <summary>The game facts one frame reads (game thread only), turned into a <see cref="Placement"/> by <see cref="AutoChannel.Place"/>.</summary>
public readonly record struct GroupFacts(bool Ready, DutyKind Duty, bool InParty, bool InAlliance, bool HasFreeCompany,
    bool DeferFcCheck = false)
{
    // A hidden tag can make membership uncertain. Only a player-confirmed FC line can use the native check.
    public bool CanUse(SendChannel channel) => Ready && channel switch
    {
        SendChannel.FreeCompany => HasFreeCompany || DeferFcCheck,
        SendChannel.Party => InParty,
        SendChannel.Alliance => InAlliance,
        _ => true,
    };

    public bool CanAutoSelect(SendChannel channel) =>
        channel == SendChannel.FreeCompany ? Ready && HasFreeCompany : CanUse(channel);
}

/// <summary>A change the input box should make now. <paramref name="Keep"/>: tabs where the player picked a channel by
/// hand after this change began (they keep that pick; every other tab still gets the change).</summary>
public sealed record AutoChannelChange(Placement From, Placement To, SendChannel? Target, string Reason,
    IReadOnlySet<string>? Keep = null);

/// <summary>
/// Decides when the input box's default channel follows the player's situation. Design rules (brief 21):
/// 1. It changes only when the situation changes (debounced so a party list filling in on a loading screen counts
///    once), never on a timer, never while the box holds text (the change waits until the box is empty).
/// 2. A channel picked by hand afterwards stays until the situation next changes (a hand pick also drops a waiting change).
/// 3. It sets Prime Chat's own default only; it never sends.
/// 4. A setting switches it off; each situation has its own channel; one quiet line says why it changed.
/// 5. Never a channel that does not exist: Party only with a party, Alliance only with an alliance, FC only with an FC.
/// The first situation seen after loading or logging in is the starting point, not a change.
/// </summary>
public sealed class AutoChannel
{
    /// <summary>A new situation must hold this long before it counts (the party and alliance lists fill in over a few
    /// frames after a loading screen; Unknown frames do not reset it).</summary>
    public const long StableMs = 1500;

    private Placement baseline = Placement.Unknown;
    private Placement candidate = Placement.Unknown;
    private long candidateSince;
    private bool stable;
    private Placement? owedFrom; // a change is owed since this situation (decided when delivered, never replayed)
    private readonly HashSet<string> kept = new(); // tabs picked by hand while a change was forming or waiting

    /// <summary>The situation that counts now (Unknown until the first one held for <see cref="StableMs"/>).</summary>
    public Placement Current => baseline;
    public bool Stable => stable;
    /// <summary>A change waits for a settled situation and an empty draft.</summary>
    public bool HasPending => owedFrom != null;

    /// <summary>Classifies a duty from its sheet facts. cfcId 0 = no duty. contentType: ContentFinderCondition.ContentType;
    /// membersPerParty and partyCount: its ContentMemberType row.</summary>
    public static DutyKind Classify(uint cfcId, uint contentType, int membersPerParty, int partyCount)
    {
        if (cfcId == 0) return DutyKind.None;
        switch (contentType)
        {
            case ContentTypePvP: return DutyKind.PvP;
            case ContentTypeDisciplesOfTheLand: // Ocean Fishing (3 x 8 but no alliance chat use), the Diadem (gatherers)
            case ContentTypeGoldSaucer:
            case ContentTypeMaskedCarnivale:
                return DutyKind.Other;
        }
        if (membersPerParty <= 1 || partyCount <= 0) return DutyKind.Solo;
        if (partyCount == 1) return DutyKind.OneParty;
        if (partyCount <= 6) return DutyKind.Alliance;
        return DutyKind.Field;
    }

    /// <summary>ContentType row ids (the game's ContentType sheet).</summary>
    public const uint ContentTypePvP = 6, ContentTypeDisciplesOfTheLand = 16, ContentTypeGoldSaucer = 19, ContentTypeMaskedCarnivale = 27;

    /// <summary>The placement for one frame's facts.</summary>
    public static Placement Place(GroupFacts f)
    {
        if (!f.Ready) return Placement.Unknown;
        switch (f.Duty)
        {
            case DutyKind.None:
                return f.HasFreeCompany ? Placement.Outside : Placement.OutsideNoFc;
            case DutyKind.OneParty:
            case DutyKind.Field:
                return f.InParty ? Placement.Party : Placement.Hold;
            case DutyKind.Alliance:
                // Duty size alone cannot establish that the alliance channel is available.
                return f.InAlliance ? Placement.Alliance : f.InParty ? Placement.Party : Placement.Hold;
            default:
                return Placement.Hold;
        }
    }

    /// <summary>
    /// The facts from the raw reads of one frame (GroupWatch reads them on the game thread and passes them here as they
    /// are). Not ready while logged out, before the character is loaded, on a loading screen or without the local
    /// player. A party needs 2 or more members (a party list of one is just you). The game's PvP flag wins over the duty.
    /// </summary>
    public static GroupFacts Facts(bool loggedIn, bool playerLoaded, bool betweenAreas, bool hasLocalPlayer,
        DutyKind duty, bool isPvP, int partyLength, bool isAlliance, bool freeCompanyTag, bool deferFcCheck = false)
    {
        if (!loggedIn || !playerLoaded || betweenAreas || !hasLocalPlayer) return default;
        return new GroupFacts(true, isPvP ? DutyKind.PvP : duty, partyLength >= 2, isAlliance, freeCompanyTag, deferFcCheck);
    }

    /// <summary>
    /// Which duty the player is in. The game's live duty id (GameMain.CurrentContentFinderConditionId) counts when that
    /// duty row names the territory the player stands in (so a stale id after leaving can never make a city a duty).
    /// Otherwise the territory's own duty link, and when the territory has none (Heaven-on-High: TerritoryType 770-775
    /// and 782-785 link to no duty although ContentFinderCondition 540-549 name them), the duty rows that name this
    /// territory (<paramref name="namedByDuty"/>: their kinds agreed, else Other). None only when nothing names it.
    /// </summary>
    public static DutyKind ResolveKind(uint territory, uint liveCfc, uint liveCfcTerritory, DutyKind liveKind,
        DutyKind territoryLinkKind, DutyKind? namedByDuty)
    {
        if (liveCfc != 0 && liveCfcTerritory == territory) return liveKind;
        if (territoryLinkKind != DutyKind.None) return territoryLinkKind;
        return namedByDuty ?? DutyKind.None;
    }

    /// <summary>The kind of a territory named by several duty rows: one kind when they all agree, else Other (leave alone).</summary>
    public static DutyKind? Agree(IEnumerable<DutyKind> kinds)
    {
        DutyKind? k = null;
        foreach (var x in kinds)
        {
            if (k == null) k = x;
            else if (k != x) return DutyKind.Other;
        }
        return k;
    }

    /// <summary>The channel a placement asks for with these settings; null = leave the channel alone
    /// (OutsideNoFc: put back the channel the tab had before the duty, when Prime Chat changed it then).</summary>
    public static SendChannel? TargetFor(Placement p, ChatSettings s)
    {
        SendChannel want;
        switch (p)
        {
            case Placement.Outside: want = s.AutoChannelOutside; break;
            case Placement.OutsideNoFc:
                if (s.AutoChannelOutside == SendChannel.FreeCompany) return null;
                want = s.AutoChannelOutside;
                break;
            case Placement.Party: want = s.AutoChannelParty; break;
            case Placement.Alliance: want = s.AutoChannelAlliance; break;
            default: return null;
        }
        if (!Choosable(want)) return null;
        // rule 5: the alliance channel only where an alliance exists (a hand-edited setting cannot aim it elsewhere)
        if (want == SendChannel.Alliance && p != Placement.Alliance) return null;
        return want;
    }

    /// <summary>Channels the settings offer per situation: not Tell (it needs a person), Emote or Echo (not chat to anyone).</summary>
    public static bool Choosable(SendChannel c) =>
        Enum.IsDefined(typeof(SendChannel), c) && c is not (SendChannel.Tell or SendChannel.Emote or SendChannel.Echo);

    /// <summary>Logged out: the next situation seen is a starting point again, and a waiting change is dropped.</summary>
    public void Reset()
    {
        baseline = Placement.Unknown;
        candidate = Placement.Unknown;
        owedFrom = null;
        kept.Clear();
    }

    /// <summary>
    /// The player picked a channel by hand in tab <paramref name="tabId"/> (picker, Ctrl+Up/Down, a tell). When a change
    /// is forming (the new situation is not yet held long enough) or waiting (for the box), that tab keeps the pick; the
    /// change still reaches every other tab. With nothing forming or waiting the pick simply stays until the next change.
    /// </summary>
    public void HandChoice(string? tabId = null)
    {
        if (tabId != null && (owedFrom != null || candidate != baseline)) kept.Add(tabId);
    }

    /// <summary>
    /// One frame. Returns the change to make now, or null. <paramref name="boxHasText"/>: the input box holds text
    /// (then a change waits). With the setting off the situation is still followed (so switching it on later does not
    /// act on an old change), but nothing is returned.
    /// </summary>
    public AutoChannelChange? Update(Placement now, long nowMs, bool boxHasText, ChatSettings s)
    {
        Observe(now, nowMs, s);
        return Deliver(boxHasText, s);
    }

    /// <summary>Follows the situation (the plugin's framework tick, whether or not the window is drawn).</summary>
    public void Observe(Placement now, long nowMs, ChatSettings s)
    {
        if (now != candidate)
        {
            candidate = now;
            candidateSince = nowMs;
        }
        stable = now != Placement.Unknown && nowMs - candidateSince >= StableMs;
        if (stable && candidate != baseline)
        {
            var from = baseline;
            baseline = candidate;
            if (from != Placement.Unknown && s.AutoChannel) owedFrom ??= from;
        }
        if (!s.AutoChannel) owedFrom = null;
        // nothing forming or waiting: a hand pick from before belongs to no change
        if (owedFrom == null && candidate == baseline) kept.Clear();
    }

    /// <summary>Hands over an owed change when the box is free and the situation settled (the input box's draw).</summary>
    public AutoChannelChange? Deliver(bool boxHasText, ChatSettings s)
    {
        if (!s.AutoChannel) { owedFrom = null; return null; }
        if (owedFrom == null || boxHasText) return null;
        // deliver only in a settled situation: not on a loading screen, not while a new situation is still being held
        if (!stable) return null;
        var due = owedFrom == baseline ? null : Make(owedFrom.Value, baseline, s); // back where it started: nothing owed
        if (due != null && kept.Count > 0) due = due with { Keep = new HashSet<string>(kept) };
        owedFrom = null;
        kept.Clear();
        return due;
    }

    private static AutoChannelChange? Make(Placement from, Placement to, ChatSettings s)
    {
        if (to == Placement.Hold) return null;
        var target = TargetFor(to, s);
        var restore = to == Placement.OutsideNoFc && target == null;
        if (target == null && !restore) return null;
        var reason = to switch
        {
            Placement.Outside => "you are outside duties",
            Placement.OutsideNoFc when restore => "restored your channel from before the duty",
            Placement.OutsideNoFc => "you are outside duties",
            Placement.Party => from == Placement.Alliance ? "the alliance ended; you are in a party in this duty" : "you are in a duty with your party",
            Placement.Alliance => "you are in an alliance",
            _ => "",
        };
        return new AutoChannelChange(from, to, target, reason);
    }

    /// <summary>True when leaving this placement should remember each tab's channel (to put it back when the player
    /// comes out of the duty without a Free Company).</summary>
    public static bool IsOutside(Placement p) => p is Placement.Outside or Placement.OutsideNoFc;

    /// <summary>
    /// Applies a change to the tabs. A tab follows only when it shows the target channel (an LS-only tab keeps its LS:
    /// you never type into a channel you cannot read in that tab); per-person tell tabs never follow. At the first change
    /// inside a duty each following tab's channel from before is remembered in <paramref name="before"/>; coming back
    /// outside puts it back in every tab that does not show the outside channel (and in all of them for a restore, Target
    /// null: no Free Company), then forgets it.
    /// Returns the tabs that changed.
    /// </summary>
    public static List<TabDefinition> ApplyToTabs(IEnumerable<TabDefinition> tabs, AutoChannelChange change, IDictionary<string, SendChannel> before,
        bool allianceExists = false)
    {
        var changed = new List<TabDefinition>();
        var arrivedOutside = IsOutside(change.To);
        foreach (var t in tabs)
        {
            if (t == null || t.TellPartner != null) continue;
            if (change.Keep != null && change.Keep.Contains(t.Id)) continue;
            SendChannel want;
            if (change.Target is { } target && Shows(t, target))
            {
                want = target;
                if (!arrivedOutside && !before.ContainsKey(t.Id)) before[t.Id] = t.LastSendChannel;
            }
            else if (change.Target is null || arrivedOutside)
            {
                // a restore, or back outside in a tab that cannot show the outside channel (a Raid or Party tab while
                // the outside choice is Free Company): the channel from before the duty, never a duty channel left behind
                // with no channel from before (loaded, logged in or reconnected inside the duty) the tab's own channel,
                // and never Alliance where there is no alliance
                if (!before.TryGetValue(t.Id, out want)) want = t.LastSendChannel;
                want = NoAllianceFallback(t, want, allianceExists);
            }
            else continue;
            if (t.LastSendChannel == want) continue;
            t.LastSendChannel = want;
            changed.Add(t);
        }
        // back outside: every remembered channel is used up or stale (tabs that did not follow, deleted tabs too), so
        // nothing stored here can be applied in some later, unrelated situation
        if (arrivedOutside) before.Clear();
        return changed;
    }

    /// <summary>
    /// Alliance is allowed exactly when the game says an alliance exists (its alliance flag, the one /a needs; the place
    /// table only chooses the default). Without one, a tab that shows party lines is never left on Alliance: it gets the
    /// nearest channel it has, Party (the Raid and Party tabs' own channel). A tab that shows no party lines (the Alliance
    /// tab) keeps what it has.
    /// </summary>
    public static SendChannel NoAllianceFallback(TabDefinition t, SendChannel want, bool allianceExists) =>
        want == SendChannel.Alliance && !allianceExists && Shows(t, SendChannel.Party) ? SendChannel.Party : want;

    /// <summary>
    /// The state check (a starting point after a plugin load, login or reconnect; every new place or alliance state; the
    /// switch turned back on): each tab is checked against where the player is now. Only a channel that cannot be right
    /// here is changed (Alliance where the game says there is no alliance, in a tab that shows party lines). Adds the
    /// tabs that changed to <paramref name="changed"/> (no allocation).
    /// </summary>
    public static void SettleTabs(IEnumerable<TabDefinition> tabs, Placement place, bool allianceExists, List<TabDefinition> changed)
    {
        if (place == Placement.Unknown) return;
        foreach (var t in tabs)
        {
            if (t == null || t.TellPartner != null) continue;
            var want = NoAllianceFallback(t, t.LastSendChannel, allianceExists);
            if (want == t.LastSendChannel) continue;
            t.LastSendChannel = want;
            if (!changed.Contains(t)) changed.Add(t);
        }
    }

    /// <summary>The tab shows lines of this send channel (Party also counts cross-world party).</summary>
    public static bool Shows(TabDefinition t, SendChannel c)
    {
        if (t.Channels == null) return false;
        var cc = SendChannels.ToChatChannel(c);
        if (t.Channels.Contains(cc)) return true;
        return c == SendChannel.Party && t.Channels.Contains(ChatChannel.CrossParty);
    }

    /// <summary>The quiet line in the window.</summary>
    public static string StatusLine(SendChannel channel, string reason) =>
        "Channel: " + SendChannels.Label(channel) + " (" + reason + "). Auto channel can be changed or turned off in Settings.";
}

/// <summary>What one draw of the input box should do: TabsChanged = save the config; CurrentChannel set = the tab on
/// screen changed (put it in the box and show Line).</summary>
public readonly record struct AutoChannelStep(bool TabsChanged, SendChannel? CurrentChannel, string? Line);

/// <summary>
/// The input box's side of the auto channel, kept here (pure) so it is tested without the game: InputBar calls
/// <see cref="BoxBusy"/> and <see cref="Step"/> once per draw and only copies the result into its fields and the status line.
/// </summary>
public sealed class AutoChannelDriver
{
    private readonly AutoChannel decider = new();
    private readonly Dictionary<string, SendChannel> before = new();
    private ulong character; // the logged-in character the situation belongs to (0 = none)
    // the game's alliance flag, held StableMs like the place (null until it has held once since login)
    private GroupFacts latest;
    private bool allianceCandidate;
    private long allianceSince = long.MinValue;
    private bool? alliance;
    // the tabs must be checked against the state (set at login or load, on every new place or alliance state, while the
    // switch is off; cleared only when the check has run)
    private bool checkDue = true;
    private Placement lastPlace = Placement.Unknown;
    private readonly List<TabDefinition> changedTabs = new(); // reused: the draw path allocates nothing

    public AutoChannel Decider => decider;
    public bool Settled => character != 0 && decider.Stable && alliance == latest.InAlliance;
    /// <summary>Each tab's channel from before the current duty (for the no-Free-Company return).</summary>
    public IReadOnlyDictionary<string, SendChannel> Before => before;
    /// <summary>The game's alliance flag as held (null: not yet known since login).</summary>
    public bool? AllianceNow => alliance;

    /// <summary>The player picked a channel by hand in this tab (the tab on screen).</summary>
    public void HandChoice(string? tabId) => decider.HandChoice(tabId);

    /// <summary>
    /// The box counts as busy (a change waits) while it holds text, an item link, or text about to be put in, while
    /// it has the keyboard (the player is about to type, IME composition included), and while focus is on its way
    /// (the game's chat key or '/' was just redirected to it).
    /// </summary>
    public static bool BoxBusy(int textLength, int itemLinks, bool textQueued, bool focused, bool focusComing) =>
        textLength > 0 || itemLinks > 0 || textQueued || focused || focusComing;

    /// <summary>
    /// The plugin's framework tick (every frame, logged in or not, window drawn or not): follows the situation. Logged
    /// out, or a different character (a switch without a logout frame seen): everything is forgotten, so the first
    /// situation after a login is a starting point. A login applies nothing; each tab keeps the channel it had (the
    /// player's last choice) until the first real change.
    /// </summary>
    public void Observe(bool loggedIn, ulong characterId, GroupFacts facts, long nowMs, ChatSettings s)
    {
        var who = loggedIn ? characterId : 0UL;
        if (who != character)
        {
            character = who;
            decider.Reset();
            before.Clear();
            alliance = null;
            allianceSince = long.MinValue;
            lastPlace = Placement.Unknown;
            checkDue = true;
        }
        latest = facts;
        if (who == 0) return;
        if (!facts.Ready) allianceSince = long.MinValue;
        decider.Observe(AutoChannel.Place(facts), nowMs, s);
        if (facts.Ready)
        {
            var allow = facts.InAlliance;
            if (allianceSince == long.MinValue || allow != allianceCandidate)
            {
                allianceCandidate = allow;
                allianceSince = nowMs;
            }
            if (nowMs - allianceSince >= AutoChannel.StableMs && alliance != allianceCandidate)
            {
                alliance = allianceCandidate;
                checkDue = true;
            }
        }
        if (decider.Current != lastPlace) { lastPlace = decider.Current; checkDue = true; }
        if (!s.AutoChannel) checkDue = true; // switched back on later: check again
        // outside with nothing waiting: no channel from before a duty can still be owed to anyone
        if (AutoChannel.IsOutside(decider.Current) && !decider.HasPending) before.Clear();
    }

    /// <summary>The input box's draw: applies an owed change when the box is free. Nothing while logged out.</summary>
    public AutoChannelStep Deliver(bool boxBusy, ChatSettings s, IEnumerable<TabDefinition> tabs, TabDefinition? current)
    {
        if (!Settled) return default;
        var changed = changedTabs;
        changed.Clear();
        string? reason = null;
        var change = decider.Deliver(boxBusy, s);
        if (change?.Target is { } target && !latest.CanAutoSelect(target)) change = null;
        if (change != null)
        {
            changed.AddRange(AutoChannel.ApplyToTabs(tabs, change, before, alliance == true));
            reason = change.Reason;
        }
        // the state check: after a change is applied, and whenever the place or the alliance flag differs from what the
        // tabs were last checked for (starting point, alliance formed or gone, switch turned back on)
        var place = decider.Current;
        if (checkDue && !boxBusy && s.AutoChannel && place != Placement.Unknown && alliance is { } a && !decider.HasPending)
        {
            checkDue = false;
            var n = changed.Count;
            AutoChannel.SettleTabs(tabs, place, a, changed);
            if (changed.Count > n && reason == null) reason = "there is no alliance here";
        }
        if (changed.Count == 0) return default;
        if (current == null || !changed.Contains(current)) return new AutoChannelStep(true, null, null);
        return new AutoChannelStep(true, current.LastSendChannel, AutoChannel.StatusLine(current.LastSendChannel, reason ?? ""));
    }

    /// <summary>Observe then Deliver in one call, for one character (tests).</summary>
    public AutoChannelStep Step(bool loggedIn, GroupFacts facts, long nowMs, bool boxBusy, ChatSettings s,
        IEnumerable<TabDefinition> tabs, TabDefinition? current)
    {
        Observe(loggedIn, 1, facts, nowMs, s);
        return Deliver(boxBusy, s, tabs, current);
    }
}
