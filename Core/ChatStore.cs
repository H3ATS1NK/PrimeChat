// Pure. See docs/dev/DESIGN.md §4.6.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>What <see cref="ChatStore.SyncFeed"/> did to the caller's copy of a tab feed.</summary>
public enum FeedSync : byte
{
    /// <summary>Nothing changed; the copy was left alone.</summary>
    Unchanged,
    /// <summary>Only new messages were added at the end of the copy (everything before is the same).</summary>
    Appended,
    /// <summary>The copy was replaced as a whole (trim, tab change, restore, clear, first call).</summary>
    Replaced,
}

/// <summary>
/// The in-memory session model: a capped log of messages, per-tab feeds (already filtered), unread counts and
/// auto-created tell tabs. Every public member is thread-safe (one private lock, held briefly; no I/O, no events,
/// no callbacks under the lock). Writers: the bridge's capture (game thread), the history restore (background).
/// Readers: the UI (draw thread). Readers poll versions and copy snapshots; nothing is pushed to them.
///
/// Logs: messages that at least one tab shows go to the main log (capped at Capacity). Messages that no tab shows
/// (typically combat lines when no tab has combat) go to a smaller separate log (UnroutedCapacity), so a dungeon's
/// battle spam never pushes the chat out of memory. SetTabs rebuilds a tab from its old feed plus both logs.
/// Caps: each log and each tab feed keep at most their capacity; trimming removes the oldest in chunks (when
/// Count > cap + cap/10) so it is amortised O(1). Message objects are shared, not copied.
///
/// Versions: Version changes on every change visible to readers. Each tab also has its own feed version, which changes
/// only when that tab's feed changes (a message routed to it, a trim, a restore, a tab change, Clear), so a message in
/// another channel never makes the visible tab re-read its feed.
///
/// Ids: live messages get increasing ids starting at 1,000,000,000; messages restored by AddHistory get ids below
/// that, counting down, so Id order == list order everywhere (history first) and ids always stay positive.
/// Messages sent by the local player (FromLocalPlayer) never count as unread.
/// </summary>
public sealed class ChatStore
{
    private const long FirstLiveId = 1_000_000_000L;
    private const long UnknownTab = long.MinValue;

    private sealed class TabState
    {
        public TabState(TabDefinition def) { Def = def; Matcher = new TabMatcher(def); }
        public TabState(TabDefinition def, TabMatcher matcher) { Def = def; Matcher = matcher; }
        public readonly TabDefinition Def;
        public TabMatcher Matcher; // rebuilt when a tell tab learns its partner's world
        public readonly List<ChatMessage> Feed = new();
        public int Unread;
        public long FirstUnread;
        /// <summary>Changes whenever Feed changes.</summary>
        public long Version;
        /// <summary>Changes whenever Feed changes in a way other than "appended at the end".</summary>
        public long Epoch;
    }

    private readonly object gate = new();
    private readonly List<ChatMessage> all = new();
    private readonly List<ChatMessage> unrouted = new();
    private List<TabState> tabs = new();
    private readonly List<TabDefinition> created = new();
    private readonly List<TabDefinition> hidden = new(); // hidden tell tabs (clones), shown again at the next tell with that person
    private long nextId = FirstLiveId;
    private long nextHistoryId = FirstLiveId - 1;
    private long version;
    private long stamp;
    private string? activeTab;

    // unread rules: spam the tab folds or hides does not count (null = count everything)
    private Dictionary<SpamCategory, SpamMode>? unreadSpam;
    private List<string>? unreadLoot;

    // tells: recent partners (newest first), the last incoming tell, auto tell tabs refused by the cap
    private const int MaxPartners = 20;
    private readonly List<string> partners = new();
    private long partnersVersion;
    private string lastTellFrom = "";
    private long lastTellId;
    private int tellTabsRefused;
    private int tellTabsCompleted;
    private readonly HashSet<string> refusedPartners = new(StringComparer.OrdinalIgnoreCase);
    private TellErrorTemplates tellErrors = TellErrorTemplates.Empty;
    private string lastOutgoingTellTarget = "";
    private long lastOutgoingTellAt = long.MinValue / 2;

    public ChatStore(int capacity, IEnumerable<TabDefinition> tabs, bool autoTellTabs = true, int maxTellTabs = 8,
                     IEnumerable<TabDefinition>? hiddenTellTabs = null)
    {
        Capacity = Math.Clamp(capacity, 500, 50_000);
        UnroutedCapacity = Math.Clamp(Capacity / 2, 250, 5_000);
        AutoTellTabs = autoTellTabs;
        MaxTellTabs = maxTellTabs;
        SetTabs(tabs ?? Array.Empty<TabDefinition>(), hiddenTellTabs);
    }

    public int Capacity { get; }
    /// <summary>Cap of the log of messages no tab shows (kept for search and for tabs added later).</summary>
    public int UnroutedCapacity { get; }
    /// <summary>Create a per-person tab on the first tell from/to someone who has none (until MaxTellTabs exist).</summary>
    public bool AutoTellTabs { get; set; }
    public int MaxTellTabs { get; set; }

    /// <summary>Increments on every change visible to readers (message added/trimmed, tabs replaced, unread changed).</summary>
    public long Version { get { lock (gate) return version; } }

    /// <summary>Messages in memory (both logs).</summary>
    public int Count { get { lock (gate) return all.Count + unrouted.Count; } }

    /// <summary>Changes only when this tab's feed changes (0 for an unknown tab).</summary>
    public long FeedVersion(string tabId)
    {
        lock (gate) return Find(tabId)?.Version ?? 0;
    }

    /// <summary>Updates templates used to mirror failed-tell errors into the target's Tell tab.</summary>
    public void SetTellErrors(TellErrorTemplates? templates)
    {
        lock (gate) tellErrors = templates ?? TellErrorTemplates.Empty;
    }

    /// <summary>Records a queued outgoing tell so an error line arriving within 5 s can also appear in that person's Tell tab.</summary>
    public void NoteOutgoingTell(string target, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        lock (gate)
        {
            lastOutgoingTellTarget = target.Trim();
            lastOutgoingTellAt = nowMs;
        }
    }

    /// <summary>Assigns Id, routes to matching tabs, counts unread for tabs that are not active (and CountUnread), may auto-create a tell tab.</summary>
    public void Add(ChatMessage message) => Add(message, Environment.TickCount64);

    public void Add(ChatMessage message, long nowMs)
    {
        if (message == null) return;
        lock (gate)
        {
            message.Id = nextId++;

            var routed = false;
            var routedToTellTab = false;
            var quiet = -1; // lazily: 1 = spam the tab folds/hides (no unread), 0 = counts
            var isTellErr = message.Channel == ChatChannel.ErrorMessage
                            && lastOutgoingTellTarget.Length > 0
                            && nowMs - lastOutgoingTellAt <= 5000
                            && (tellErrors.Matches(message.PlainText) || MatchesTargetName(message.PlainText, lastOutgoingTellTarget));
            foreach (var t in tabs)
            {
                var matched = t.Matcher.Matches(message);
                var extraTellErr = !matched && isTellErr && t.Def.TellPartner != null && TellTarget.SamePerson(t.Def.TellPartner, lastOutgoingTellTarget);
                if (!matched && !extraTellErr) continue;
                Route(t, message, ref quiet);
                routed = true;
                if (matched && t.Def.TellPartner != null)
                {
                    routedToTellTab = true;
                    // A legacy bare tab may learn a confirmed local-world partner from a matching line, so
                    // a later tell from that tab goes to that person and never to a namesake on another world.
                    if (t.Def.TellPartner.IndexOf('@') < 0 && message.SenderWorld.Length == 0 && message.SenderTellWorld.Length > 0)
                    {
                        t.Def.TellPartner = message.SenderTellTarget;
                        t.Def.LastTellTarget = message.SenderTellTarget;
                        t.Matcher = new TabMatcher(t.Def);
                        created.Add(t.Def.Clone()); // the host copies the partner into the saved settings
                        tellTabsCompleted++;
                    }
                }
            }

            if (!routedToTellTab && Channels.IsTell(message.Channel) && message.SenderName.Length > 0)
            {
                var partner = message.SenderTellTarget; // with the home world whenever known, also your own world
                var parked = HiddenIndexFor(partner);
                // a hidden tab comes back whether or not auto tell tabs is on; a new one only when it is on
                if ((parked >= 0 || AutoTellTabs) && !HasTellTabFor(partner))
                {
                    if (CountTellTabs() < MaxTellTabs)
                    {
                        TabDefinition def;
                        var at = tabs.Count;
                        if (parked >= 0)
                        {
                            // shown again as the player left it: id, name, options, rules, pin, place in the row
                            def = hidden[parked];
                            hidden.RemoveAt(parked);
                            if (def.HiddenAt >= 0) at = Math.Min(def.HiddenAt, tabs.Count);
                            def.Hidden = false;
                            def.HiddenAt = -1;
                            if (def.TellPartner!.IndexOf('@') < 0 && message.SenderTellWorld.Length > 0)
                            {
                                def.TellPartner = partner; // it learns the world, as a shown tab does
                                def.LastTellTarget = partner;
                            }
                        }
                        else def = TabPresets.TellTab(partner);
                        var state = NewState(def);
                        FillFromLogs(state); // a tab shown again or made again shows the earlier lines, none of them unread
                        tabs.Insert(at, state);
                        created.Add(def.Clone());
                        refusedPartners.Remove(partner);
                        if (state.Matcher.Matches(message)) { Route(state, message, ref quiet); routed = true; }
                    }
                    else if (message.Channel == ChatChannel.TellIncoming && !message.FromLocalPlayer)
                    {
                        // once per person (not per line), and only for tells they send: the notice must not repeat
                        if (refusedPartners.Count > 500) refusedPartners.Clear();
                        if (refusedPartners.Add(partner)) tellTabsRefused++;
                    }
                }
            }

            if (Channels.IsTell(message.Channel) && message.SenderName.Length > 0)
            {
                NotePartner(message.SenderTellTarget, front: true);
                if (message.Channel == ChatChannel.TellIncoming && !message.FromLocalPlayer)
                {
                    lastTellFrom = message.SenderTellTarget;
                    lastTellId = message.Id;
                }
            }

            if (routed)
            {
                all.Add(message);
                Trim(all, Capacity);
            }
            else
            {
                unrouted.Add(message);
                Trim(unrouted, UnroutedCapacity);
            }
            version++;
        }
    }

    private static bool MatchesTargetName(string? plainText, string target)
    {
        if (string.IsNullOrEmpty(plainText) || string.IsNullOrEmpty(target)) return false;
        var at = target.IndexOf('@');
        var nameOnly = (at >= 0 ? target.Substring(0, at) : target).Trim();
        return nameOnly.Length >= 2 && plainText.IndexOf(nameOnly, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private TabState NewState(TabDefinition def)
    {
        var s = new TabState(def);
        s.Version = s.Epoch = ++stamp;
        return s;
    }

    /// <summary>
    /// A new tab's feed from both logs (Id order, capped), never unread. Lines of the "no tab" log that it shows move to
    /// the main log, as in SetTabs, so later spam cannot push them out. Under the lock; O(lines in memory), once per new tab.
    /// </summary>
    private void FillFromLogs(TabState state)
    {
        var fromAll = new List<ChatMessage>();
        var fromUnrouted = new List<ChatMessage>();
        foreach (var m in all) if (state.Matcher.Matches(m)) fromAll.Add(m);
        foreach (var m in unrouted) if (state.Matcher.Matches(m)) fromUnrouted.Add(m);
        if (fromAll.Count == 0 && fromUnrouted.Count == 0) return;
        MergeById(fromAll, fromUnrouted, null, state.Feed);
        TrimTo(state.Feed, Capacity);
        state.Version = state.Epoch = ++stamp;
        if (fromUnrouted.Count == 0) return;
        var moved = new HashSet<ChatMessage>(fromUnrouted);
        unrouted.RemoveAll(moved.Contains);
        var merged = new List<ChatMessage>(all.Count + fromUnrouted.Count);
        MergeById(all, fromUnrouted, null, merged);
        all.Clear();
        all.AddRange(merged);
        TrimTo(all, Capacity);
    }

    private void Route(TabState t, ChatMessage message, ref int quiet)
    {
        t.Feed.Add(message);
        if (Trim(t.Feed, Capacity)) t.Epoch = ++stamp;
        t.Version = ++stamp;
        if (t.Def.CountUnread && !message.FromLocalPlayer && !string.Equals(t.Def.Id, activeTab, StringComparison.Ordinal))
        {
            if (t.Def.FoldSpam)
            {
                if (quiet < 0) quiet = IsQuietSpam(message) ? 1 : 0;
                if (quiet == 1) return; // folded or hidden in this tab: a badge for it would mean nothing
            }
            if (t.Unread == 0) t.FirstUnread = message.Id;
            t.Unread++;
        }
    }

    private bool IsQuietSpam(ChatMessage m)
    {
        var spam = unreadSpam;
        if (spam == null || spam.Count == 0) return false;
        var c = SpamClassifier.Classify(m, unreadLoot);
        return c != SpamCategory.None && spam.TryGetValue(c, out var mode) && mode != SpamMode.Show;
    }

    /// <summary>
    /// The spam settings, so unread counts skip lines a tab with FoldSpam folds or hides (they are counted as before
    /// in tabs that show everything, and when spam is null). Copies its arguments. Applies to lines added from now on.
    /// </summary>
    public void SetSpamRules(IReadOnlyDictionary<SpamCategory, SpamMode>? spam, IReadOnlyList<string>? lootKeywords)
    {
        var copy = spam == null ? null : new Dictionary<SpamCategory, SpamMode>(spam);
        var loot = lootKeywords == null ? null : new List<string>(lootKeywords);
        lock (gate)
        {
            unreadSpam = copy;
            unreadLoot = loot;
        }
    }

    private void NotePartner(string partner, bool front)
    {
        if (partner.Length == 0) return;
        var i = partners.FindIndex(p => string.Equals(p, partner, StringComparison.OrdinalIgnoreCase));
        if (front)
        {
            if (i == 0) return;
            if (i > 0) partners.RemoveAt(i);
            partners.Insert(0, partner);
            if (partners.Count > MaxPartners) partners.RemoveAt(partners.Count - 1);
        }
        else
        {
            if (i >= 0 || partners.Count >= MaxPartners) return;
            partners.Add(partner);
        }
        partnersVersion++;
    }

    /// <summary>Tell partners ("Name" or "Name@World"), most recent first, at most 20 (live tells, then restored history).</summary>
    public void CopyRecentTellPartners(List<string> into)
    {
        if (into == null) return;
        lock (gate)
        {
            into.Clear();
            into.AddRange(partners);
        }
    }

    /// <summary>Changes whenever the recent tell partners change.</summary>
    public long TellPartnersVersion { get { lock (gate) return partnersVersion; } }

    /// <summary>The last incoming tell: who ("Name" or "Name@World", "" if none yet) and its message Id (0 if none).</summary>
    public (string From, long Id) LastIncomingTell { get { lock (gate) return (lastTellFrom, lastTellId); } }

    /// <summary>How many people sent a tell that got no tab because MaxTellTabs tell tabs already exist (each person counts once).</summary>
    public int TellTabsRefused { get { lock (gate) return tellTabsRefused; } }
    /// <summary>How many tell tabs saved without a world learned their partner's world from a line (diag).</summary>
    public int TellTabsCompleted { get { lock (gate) return tellTabsCompleted; } }

    private bool HasTellTabFor(string partner)
    {
        foreach (var t in tabs)
            if (t.Def.TellPartner != null && TellTarget.SamePerson(t.Def.TellPartner, partner))
                return true;
        return false;
    }

    /// <summary>The cap counts shown tell tabs only (the store holds shown tabs; hidden ones wait in 'hidden').</summary>
    private int CountTellTabs()
    {
        var n = 0;
        foreach (var t in tabs) if (TellTabs.IsShown(t.Def) && TellTabs.IsPerPerson(t.Def)) n++;
        return n;
    }

    private int HiddenIndexFor(string partner)
    {
        for (var i = 0; i < hidden.Count; i++)
            if (TellTarget.SamePerson(hidden[i].TellPartner, partner)) return i;
        return -1;
    }

    /// <summary>Hidden tell tabs (clones), for tests and diagnostics.</summary>
    public List<TabDefinition> HiddenTellTabsSnapshot() { lock (gate) return hidden.ConvertAll(t => t.Clone()); }

    /// <summary>Chunked trim (amortised O(1)). True when something was removed.</summary>
    private static bool Trim(List<ChatMessage> list, int cap)
    {
        if (list.Count <= cap + cap / 10) return false;
        list.RemoveRange(0, list.Count - cap);
        return true;
    }

    /// <summary>Hard trim to at most cap (rebuilds).</summary>
    private static void TrimTo(List<ChatMessage> list, int cap)
    {
        if (list.Count > cap) list.RemoveRange(0, list.Count - cap);
    }

    /// <summary>
    /// Messages restored from history at startup (oldest first). They go BEFORE live messages, never count as unread,
    /// never create tabs. Lines already in the store (same time to the second, channel, sender and text) are skipped,
    /// so a history file that already holds this session's lines does not double them. Only the newest that fit are kept.
    /// The expensive part (duplicate check, every tab's rules over every line) runs WITHOUT the lock, so live chat and
    /// the draw never wait for it; the lock is taken only to splice the results in.
    /// </summary>
    public void AddHistory(IReadOnlyList<ChatMessage> olderOldestFirst)
    {
        if (olderOldestFirst == null || olderOldestFirst.Count == 0) return;

        // 1. Snapshot (brief lock).
        List<ChatMessage> present;
        List<TabState> tabSnap;
        lock (gate)
        {
            present = new List<ChatMessage>(all.Count + unrouted.Count);
            present.AddRange(all);
            present.AddRange(unrouted);
            tabSnap = new List<TabState>(tabs); // a copy: a new tell tab may be added on the game thread while we route below
        }

        // 2. Duplicate check and routing, no lock.
        HashSet<(long, ChatChannel, string, string)>? existing = null;
        if (present.Count > 0)
        {
            existing = new HashSet<(long, ChatChannel, string, string)>();
            foreach (var m in present) existing.Add(Key(m));
        }
        var cand = new List<ChatMessage>(olderOldestFirst.Count);
        var maxUseful = Capacity + UnroutedCapacity;
        for (var i = olderOldestFirst.Count - 1; i >= 0 && cand.Count < maxUseful; i--)
        {
            var m = olderOldestFirst[i];
            if (m == null) continue;
            if (existing != null && existing.Contains(Key(m))) continue;
            cand.Add(m);
        }
        if (cand.Count == 0) return;
        cand.Reverse(); // oldest first

        var matches = new bool[tabSnap.Count][];
        var routedFlag = new bool[cand.Count];
        for (var ti = 0; ti < tabSnap.Count; ti++)
        {
            var row = new bool[cand.Count];
            var matcher = tabSnap[ti].Matcher;
            for (var k = 0; k < cand.Count; k++)
            {
                if (!matcher.Matches(cand[k])) continue;
                row[k] = true;
                routedFlag[k] = true;
            }
            matches[ti] = row;
        }

        // 3. Splice (lock; O(restored + tabs) list work only).
        lock (gate)
        {
            var roomRouted = Math.Max(0, Capacity - all.Count);
            var roomUnrouted = Math.Max(0, UnroutedCapacity - unrouted.Count);
            var take = new bool[cand.Count];
            for (var k = cand.Count - 1; k >= 0; k--)
            {
                if (routedFlag[k]) { if (roomRouted > 0) { roomRouted--; take[k] = true; } }
                else if (roomUnrouted > 0) { roomUnrouted--; take[k] = true; }
            }

            // Ids count down from just below the live range, assigned newest-first so list order == id order.
            var any = false;
            for (var k = cand.Count - 1; k >= 0; k--)
                if (take[k]) { cand[k].Id = nextHistoryId--; any = true; }
            if (!any) return;

            var toAll = new List<ChatMessage>();
            var toUnrouted = new List<ChatMessage>();
            for (var k = 0; k < cand.Count; k++)
            {
                if (!take[k]) continue;
                (routedFlag[k] ? toAll : toUnrouted).Add(cand[k]);
            }
            all.InsertRange(0, toAll);
            unrouted.InsertRange(0, toUnrouted);
            for (var k = cand.Count - 1; k >= 0; k--)
            {
                var m = cand[k];
                if (take[k] && Channels.IsTell(m.Channel) && m.SenderName.Length > 0)
                    NotePartner(m.SenderTellTarget, front: false);
            }

            foreach (var t in tabs)
            {
                var ti = tabSnap.IndexOf(t);
                var matched = new List<ChatMessage>();
                for (var k = 0; k < cand.Count; k++)
                {
                    if (!take[k]) continue;
                    // tabs replaced since the snapshot (rare): match under the lock
                    var hit = ti >= 0 ? matches[ti][k] : t.Matcher.Matches(cand[k]);
                    if (hit) matched.Add(cand[k]);
                }
                if (matched.Count == 0) continue;
                var keep = Math.Max(0, Capacity - t.Feed.Count);
                if (matched.Count > keep) matched.RemoveRange(0, matched.Count - keep);
                if (matched.Count == 0) continue;
                t.Feed.InsertRange(0, matched);
                t.Version = t.Epoch = ++stamp;
            }
            version++;
        }
    }

    private static (long, ChatChannel, string, string) Key(ChatMessage m) =>
        (m.Time.ToUnixTimeSeconds(), m.Channel, m.SenderDisplay, m.PlainText);

    /// <summary>
    /// Replaces the tab set (clones them), recompiles matchers and re-routes. A tab that still exists keeps what it
    /// showed (its old feed, re-checked against its new rules) plus every matching message of both logs, so changing a
    /// setting never empties a tab. Unread survives for tab ids that still exist. Only shown tabs are taken
    /// (TellTabs.IsShown). hiddenTellTabs (when not null) replaces the hidden tell tabs the next tell can show again.
    /// </summary>
    public void SetTabs(IEnumerable<TabDefinition> newTabs, IEnumerable<TabDefinition>? hiddenTellTabs = null)
    {
        if (newTabs == null) return;
        lock (gate)
        {
            if (hiddenTellTabs != null)
            {
                hidden.Clear();
                foreach (var h in hiddenTellTabs)
                {
                    if (h?.TellPartner == null) continue;
                    var c = h.Clone();
                    c.Hidden = true;
                    hidden.Add(c);
                }
            }
            var old = new Dictionary<string, TabState>(StringComparer.Ordinal);
            foreach (var t in tabs) old[t.Def.Id] = t;

            var list = new List<TabState>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var scratchA = new List<ChatMessage>();
            var scratchB = new List<ChatMessage>();
            var scratchC = new List<ChatMessage>();
            var changedTabs = new List<TabState>(); // tabs whose routing is new or changed: only these are re-matched
            foreach (var def in newTabs)
            {
                if (def == null || !TellTabs.IsShown(def)) continue;
                var clone = def.Clone();
                if (string.IsNullOrEmpty(clone.Id)) clone.Id = Guid.NewGuid().ToString("N");
                if (!seen.Add(clone.Id)) continue;
                TabState state;
                old.TryGetValue(clone.Id, out var prev);
                if (prev != null && prev.Def.SameRouting(clone))
                {
                    // Nothing that decides which lines belong here changed (a rename, a colour, a display flag): keep the
                    // compiled matcher and the feed as they are instead of re-matching both logs (the common edit).
                    state = new TabState(clone, prev.Matcher) { Version = ++stamp };
                    state.Epoch = state.Version;
                    state.Feed.AddRange(prev.Feed);
                    if (clone.CountUnread) { state.Unread = prev.Unread; state.FirstUnread = prev.FirstUnread; }
                    list.Add(state);
                    continue;
                }
                state = NewState(clone);
                changedTabs.Add(state);
                var matcher = state.Matcher;

                scratchA.Clear(); scratchB.Clear(); scratchC.Clear();
                if (prev != null)
                    foreach (var m in prev.Feed) if (matcher.Matches(m)) scratchA.Add(m);
                foreach (var m in all) if (matcher.Matches(m)) scratchB.Add(m);
                foreach (var m in unrouted) if (matcher.Matches(m)) scratchC.Add(m);
                MergeById(scratchA, scratchB, scratchC, state.Feed);
                TrimTo(state.Feed, Capacity);

                if (prev != null && clone.CountUnread)
                {
                    state.Unread = prev.Unread;
                    state.FirstUnread = prev.FirstUnread;
                }
                list.Add(state);
            }
            tabs = list;

            // Lines in the "no tab" log that a tab now shows move to the main log (so later spam cannot push them out).
            if (unrouted.Count > 0 && changedTabs.Count > 0)
            {
                var moved = new List<ChatMessage>();
                unrouted.RemoveAll(m =>
                {
                    foreach (var t in changedTabs)
                        if (t.Matcher.Matches(m)) { moved.Add(m); return true; }
                    return false;
                });
                if (moved.Count > 0)
                {
                    var merged = new List<ChatMessage>(all.Count + moved.Count);
                    MergeById(all, moved, null, merged);
                    all.Clear();
                    all.AddRange(merged);
                    TrimTo(all, Capacity);
                }
            }
            version++;
        }
    }

    /// <summary>Merges up to three Id-sorted lists into 'into' (Id order, duplicates by Id dropped).</summary>
    private static void MergeById(List<ChatMessage> a, List<ChatMessage> b, List<ChatMessage>? c, List<ChatMessage> into)
    {
        int ia = 0, ib = 0, ic = 0;
        var nc = c?.Count ?? 0;
        long last = long.MinValue;
        while (ia < a.Count || ib < b.Count || ic < nc)
        {
            ChatMessage? pick = null;
            var which = 0;
            if (ia < a.Count) { pick = a[ia]; which = 1; }
            if (ib < b.Count && (pick == null || b[ib].Id < pick.Id)) { pick = b[ib]; which = 2; }
            if (ic < nc && (pick == null || c![ic].Id < pick.Id)) { pick = c![ic]; which = 3; }
            if (which == 1) ia++; else if (which == 2) ib++; else ic++;
            if (pick!.Id == last) continue;
            last = pick.Id;
            into.Add(pick);
        }
    }

    // A channel selection does not rebuild message filters. Keep the desktop snapshot current too.
    public void SyncSendChannels(IEnumerable<TabDefinition> settings)
    {
        lock (gate)
        {
            foreach (var source in settings)
            {
                if (source == null || source.TellPartner != null) continue;
                foreach (var tab in tabs)
                {
                    if (tab.Def.Id != source.Id) continue;
                    tab.Def.LastSendChannel = source.LastSendChannel;
                    break;
                }
            }
        }
    }

    /// <summary>Clones of the current tabs in order (includes auto-created tell tabs).</summary>
    public List<TabDefinition> TabsSnapshot() { lock (gate) return tabs.ConvertAll(t => t.Def.Clone()); }

    /// <summary>Tell tabs created by Add since the last call (clones). The bridge appends them to the config and saves.</summary>
    public bool TryTakeCreatedTabs(List<TabDefinition> into)
    {
        if (into == null) return false;
        lock (gate)
        {
            if (created.Count == 0) return false;
            into.AddRange(created);
            created.Clear();
            return true;
        }
    }

    /// <summary>Invalid regex rule indexes for a tab (settings window shows a warning).</summary>
    public IReadOnlyList<int> InvalidRules(string tabId)
    {
        lock (gate)
        {
            var t = Find(tabId);
            return t == null ? Array.Empty<int>() : t.Matcher.InvalidRules;
        }
    }

    /// <summary>The tab the player is looking at; null when the window is closed/collapsed (everything counts as unread then).</summary>
    public string? ActiveTabId { get { lock (gate) return activeTab; } }

    /// <summary>Does not mark anything read by itself: the UI calls MarkRead once the newest line of the tab is on screen.</summary>
    public void SetActiveTab(string? tabId)
    {
        lock (gate)
        {
            if (string.Equals(activeTab, tabId, StringComparison.Ordinal)) return;
            activeTab = tabId;
            version++;
        }
    }

    /// <summary>Unread count -> 0 and FirstUnreadId -> 0 for this tab. Cheap no-op (no Version change) when already read.</summary>
    public void MarkRead(string tabId)
    {
        lock (gate)
        {
            var t = Find(tabId);
            if (t == null || (t.Unread == 0 && t.FirstUnread == 0)) return;
            t.Unread = 0;
            t.FirstUnread = 0;
            version++;
        }
    }

    /// <summary>Every tab: unread 0, FirstUnreadId 0.</summary>
    public void MarkAllRead()
    {
        lock (gate)
        {
            var any = false;
            foreach (var t in tabs)
            {
                if (t.Unread == 0 && t.FirstUnread == 0) continue;
                t.Unread = 0;
                t.FirstUnread = 0;
                any = true;
            }
            if (any) version++;
        }
    }

    /// <summary>
    /// The next tab after fromTabId (in tab order, wrapping around, fromTabId itself last) that has unread lines; null
    /// if none. fromTabId null or unknown: the first tab with unread lines.
    /// </summary>
    public string? NextUnreadTab(string? fromTabId)
    {
        lock (gate)
        {
            var n = tabs.Count;
            if (n == 0) return null;
            var start = -1;
            for (var i = 0; i < n; i++)
                if (string.Equals(tabs[i].Def.Id, fromTabId, StringComparison.Ordinal)) { start = i; break; }
            for (var k = 1; k <= n; k++)
            {
                var t = tabs[((start < 0 ? -1 : start) + k + n) % n];
                if (t.Unread > 0) return t.Def.Id;
            }
            return null;
        }
    }

    public int UnreadCount(string tabId)
    {
        lock (gate) return Find(tabId)?.Unread ?? 0;
    }

    /// <summary>Id of the first message the player has not seen in this tab, 0 if none (the UI draws a "new" marker before it).</summary>
    public long FirstUnreadId(string tabId)
    {
        lock (gate) return Find(tabId)?.FirstUnread ?? 0;
    }

    /// <summary>
    /// If the tab's feed version != seenVersion: replaces 'into' with the tab's messages (oldest first), sets seenVersion,
    /// returns true. Unknown tab id: clears 'into', returns true once. Otherwise returns false and leaves 'into' alone.
    /// </summary>
    public bool CopyFeed(string tabId, List<ChatMessage> into, ref long seenVersion)
    {
        if (into == null) return false;
        lock (gate)
        {
            var t = Find(tabId);
            var v = t?.Version ?? UnknownTab;
            if (seenVersion == v) return false;
            into.Clear();
            if (t != null) into.AddRange(t.Feed);
            seenVersion = v;
            return true;
        }
    }

    /// <summary>
    /// Incremental CopyFeed for the live view: when only new messages were added to the tab since the caller's copy
    /// (same epoch), they are appended to 'into' (O(new)); otherwise 'into' is replaced. Pass -1/-1 to force a full copy.
    /// 'into' must not be modified by the caller between calls.
    /// </summary>
    public FeedSync SyncFeed(string tabId, List<ChatMessage> into, ref long seenVersion, ref long seenEpoch)
    {
        if (into == null) return FeedSync.Unchanged;
        lock (gate)
        {
            var t = Find(tabId);
            if (t == null)
            {
                if (seenVersion == UnknownTab && seenEpoch == UnknownTab) return FeedSync.Unchanged;
                into.Clear();
                seenVersion = seenEpoch = UnknownTab;
                return FeedSync.Replaced;
            }
            if (t.Version == seenVersion && t.Epoch == seenEpoch) return FeedSync.Unchanged;
            if (t.Epoch == seenEpoch && into.Count <= t.Feed.Count)
            {
                var before = into.Count;
                for (var i = before; i < t.Feed.Count; i++) into.Add(t.Feed[i]);
                seenVersion = t.Version;
                return into.Count == before ? FeedSync.Unchanged : FeedSync.Appended;
            }
            into.Clear();
            into.AddRange(t.Feed);
            seenVersion = t.Version;
            seenEpoch = t.Epoch;
            return FeedSync.Replaced;
        }
    }

    /// <summary>Every message in memory (both logs), oldest first (search over the session).</summary>
    public void CopyAll(List<ChatMessage> into)
    {
        if (into == null) return;
        lock (gate)
        {
            into.Clear();
            if (unrouted.Count == 0) { into.AddRange(all); return; }
            if (into.Capacity < all.Count + unrouted.Count) into.Capacity = all.Count + unrouted.Count;
            MergeById(all, unrouted, null, into);
        }
    }

    /// <summary>Drops all in-memory lines of one tab (logs and history files untouched).</summary>
    public bool ClearTab(string? tabId)
    {
        if (string.IsNullOrEmpty(tabId)) return false;
        lock (gate)
        {
            var t = Find(tabId);
            if (t == null) return false;
            t.Feed.Clear();
            t.Unread = 0;
            t.FirstUnread = 0;
            t.Version = t.Epoch = ++stamp;
            version++;
            return true;
        }
    }

    /// <summary>Drops all in-memory messages and unread counts (history files untouched).</summary>
    public void Clear()
    {
        lock (gate)
        {
            all.Clear();
            unrouted.Clear();
            foreach (var t in tabs)
            {
                t.Feed.Clear();
                t.Unread = 0;
                t.FirstUnread = 0;
                t.Version = t.Epoch = ++stamp;
            }
            version++;
        }
    }

    private TabState? Find(string? tabId)
    {
        if (tabId == null) return null;
        foreach (var t in tabs)
            if (string.Equals(t.Def.Id, tabId, StringComparison.Ordinal)) return t;
        return null;
    }
}
