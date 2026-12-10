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
    /// <summary>2 to 6 parties of up to 8: alliance raids, Delubrum Reginae, the Forked Tower, chaotic alliance raids.</summary>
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
    /// <summary>Outside duties, no Free Company (the FC channel would only give the game's error).</summary>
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
public readonly record struct GroupFacts(bool Ready, DutyKind Duty, bool InParty, bool InAlliance, bool HasFreeCompany);

/// <summary>A change the input box should make now.</summary>
public sealed record AutoChannelChange(Placement From, Placement To, SendChannel? Target, string Reason);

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
    private AutoChannelChange? pending;

    /// <summary>The situation that counts now (Unknown until the first one held for <see cref="StableMs"/>).</summary>
    public Placement Current => baseline;
    /// <summary>A change waiting for the box to be empty.</summary>
    public AutoChannelChange? Pending => pending;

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

    /// <summary>ContentType row ids (ContentType sheet; checked against the ffxiv-datamining export).</summary>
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
                // an alliance raid entered as a single party (unsynced, or before the alliance forms) has no alliance chat
                if (f.InAlliance) return Placement.Alliance;
                return f.InParty ? Placement.Party : Placement.Hold;
            default:
                return Placement.Hold;
        }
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
        pending = null;
    }

    /// <summary>The player picked a channel by hand (picker, Ctrl+Up/Down, a tell): a change still waiting is dropped.</summary>
    public void HandChoice() => pending = null;

    /// <summary>
    /// One frame. Returns the change to make now, or null. <paramref name="boxHasText"/>: the input box holds text
    /// (then a change waits). With the setting off the situation is still followed (so switching it on later does not
    /// act on an old change), but nothing is returned.
    /// </summary>
    public AutoChannelChange? Update(Placement now, long nowMs, bool boxHasText, ChatSettings s)
    {
        if (now != Placement.Unknown)
        {
            if (now != candidate)
            {
                candidate = now;
                candidateSince = nowMs;
            }
            if (candidate != baseline && nowMs - candidateSince >= StableMs)
            {
                var from = baseline;
                baseline = candidate;
                if (from != Placement.Unknown && s.AutoChannel)
                {
                    var made = Make(from, baseline, s);
                    // a change to Hold (solo, PvP ...) asks for nothing, but still replaces an older waiting change
                    pending = made;
                }
            }
        }
        if (!s.AutoChannel) { pending = null; return null; }
        if (pending == null || boxHasText) return null;
        var due = pending;
        pending = null;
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
            Placement.OutsideNoFc => "you left the duty (no Free Company, so your channel from before the duty)",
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
    /// outside forgets it, and a restore (Target null: no Free Company) puts it back.
    /// Returns the tabs that changed.
    /// </summary>
    public static List<TabDefinition> ApplyToTabs(IEnumerable<TabDefinition> tabs, AutoChannelChange change, IDictionary<string, SendChannel> before)
    {
        var changed = new List<TabDefinition>();
        foreach (var t in tabs)
        {
            if (t == null || t.TellPartner != null) continue;
            SendChannel want;
            if (change.Target is { } target)
            {
                if (!Shows(t, target)) continue;
                want = target;
                if (!IsOutside(change.To) && !before.ContainsKey(t.Id)) before[t.Id] = t.LastSendChannel;
            }
            else
            {
                if (!before.TryGetValue(t.Id, out want)) continue;
            }
            if (IsOutside(change.To)) before.Remove(t.Id);
            if (t.LastSendChannel == want) continue;
            t.LastSendChannel = want;
            changed.Add(t);
        }
        return changed;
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
