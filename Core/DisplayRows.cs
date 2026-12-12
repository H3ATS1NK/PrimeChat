// Pure. See docs/dev/DESIGN.md §4.7.
using System;
using System.Buffers;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>Kinds of noisy lines the player can show, fold into a counter, or hide.</summary>
public enum SpamCategory : byte
{
    None = 0,
    /// <summary>"You obtain …", LootNotice, item gain lines (also SystemMessage lines matching ChatSettings.LootKeywords).</summary>
    Loot,
    /// <summary>LootRoll: Need/Greed/Pass rolls.</summary>
    LootRolls,
    /// <summary>Damage..LoseDebuff (41..49).</summary>
    Combat,
    Crafting,
    Gathering,
    /// <summary>Progress: EXP, level, achievements progress.</summary>
    Progress,
    /// <summary>StandardEmote (not custom /em text).</summary>
    Emotes,
    /// <summary>NPCDialogue / NPCDialogueAnnouncements.</summary>
    Npc,
    /// <summary>FC / PvP team login-logout lines.</summary>
    LoginLogout,
    /// <summary>PeriodicRecruitmentNotification.</summary>
    Recruitment,
}

public enum SpamMode : byte { Show, Fold, Hide }

public static class SpamClassifier
{
    /// <summary>Category of a message (channel first; SystemMessage text checked against lootKeywords, case-insensitive). Never throws.</summary>
    public static SpamCategory Classify(ChatMessage m, IReadOnlyList<string>? lootKeywords)
    {
        if (m == null) return SpamCategory.None;
        var c = m.Channel;
        if (Channels.IsCombat(c)) return SpamCategory.Combat;
        switch (c)
        {
            case ChatChannel.LootNotice:
            case ChatChannel.LootGil: return SpamCategory.Loot;
            case ChatChannel.LootRoll: return SpamCategory.LootRolls;
            case ChatChannel.Crafting: return SpamCategory.Crafting;
            case ChatChannel.Gathering:
            case ChatChannel.GatheringSystemMessage: return SpamCategory.Gathering;
            case ChatChannel.Progress: return SpamCategory.Progress;
            case ChatChannel.StandardEmote: return SpamCategory.Emotes;
            case ChatChannel.NPCDialogue:
            case ChatChannel.NPCDialogueAnnouncements: return SpamCategory.Npc;
            case ChatChannel.FreeCompanyLoginLogout:
            case ChatChannel.PvpTeamLoginLogout: return SpamCategory.LoginLogout;
            case ChatChannel.PeriodicRecruitmentNotification: return SpamCategory.Recruitment;
            case ChatChannel.SystemMessage:
                if (lootKeywords != null && lootKeywords.Count > 0)
                {
                    var text = m.PlainText ?? "";
                    foreach (var k in lootKeywords)
                        if (!string.IsNullOrWhiteSpace(k) && text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)
                            return SpamCategory.Loot;
                }
                return SpamCategory.None;
            default: return SpamCategory.None;
        }
    }

    /// <summary>Plural label for fold rows: "loot messages", "loot rolls", "combat lines"...</summary>
    public static string Describe(SpamCategory c, int count)
    {
        var one = count == 1;
        return c switch
        {
            SpamCategory.Loot => one ? "loot message" : "loot messages",
            SpamCategory.LootRolls => one ? "loot roll" : "loot rolls",
            SpamCategory.Combat => one ? "combat line" : "combat lines",
            SpamCategory.Crafting => one ? "crafting line" : "crafting lines",
            SpamCategory.Gathering => one ? "gathering line" : "gathering lines",
            SpamCategory.Progress => one ? "progress line" : "progress lines",
            SpamCategory.Emotes => one ? "emote" : "emotes",
            SpamCategory.Npc => one ? "NPC line" : "NPC lines",
            SpamCategory.LoginLogout => one ? "login/logout" : "logins/logouts",
            SpamCategory.Recruitment => one ? "recruitment notice" : "recruitment notices",
            _ => one ? "message" : "messages",
        };
    }

    /// <summary>Human name of a category (settings).</summary>
    public static string Name(SpamCategory c) => c switch
    {
        SpamCategory.Loot => "Loot (\"You obtain...\")",
        SpamCategory.LootRolls => "Loot rolls",
        SpamCategory.Combat => "Combat (damage, buffs...)",
        SpamCategory.Npc => "NPC dialogue",
        SpamCategory.LoginLogout => "FC / PvP login & logout",
        SpamCategory.Recruitment => "Recruitment notices",
        _ => c.ToString(),
    };
}

/// <summary>Inputs of RowBuilder, derived from ChatSettings + the tab (TabDefinition.FoldSpam) by the UI.</summary>
public sealed class DisplayOptions
{
    public bool GroupConsecutive { get; init; } = true;
    /// <summary>Two messages group only if the gap is at most this.</summary>
    public TimeSpan GroupWindow { get; init; } = TimeSpan.FromSeconds(ChatSettings.DefaultGroupWindowSeconds);
    /// <summary>Per-category mode; missing categories = Show. Ignored when ApplySpam is false.</summary>
    public IReadOnlyDictionary<SpamCategory, SpamMode> Spam { get; init; } = new Dictionary<SpamCategory, SpamMode>();
    public bool ApplySpam { get; init; } = true;
    public IReadOnlyList<string> LootKeywords { get; init; } = Array.Empty<string>();
    /// <summary>A fold summary row appears only for runs of at least this many consecutive same-category lines (shorter runs are shown).</summary>
    public int FoldMinRun { get; init; } = 2;
    public bool DayDividers { get; init; } = true;
    /// <summary>Time zone for day dividers (the UI passes TimeZoneInfo.Local).</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Utc;
}

public enum RowKind : byte
{
    /// <summary>A message. ShowHeader=false means "continuation": same sender, same channel, within GroupWindow, nothing in between.</summary>
    Message,
    /// <summary>
    /// Count messages of Category folded into one line ("12 loot messages"). Index = first folded message, Count =
    /// number of folded messages. They are the first Count messages from Index on whose category is Category
    /// (hidden messages of other categories may sit between them; RowBuilder.FoldMembers lists them).
    /// </summary>
    FoldSummary,
    /// <summary>Date line before the first message of a new local day (Day set). Index = that message.</summary>
    DayDivider,
    /// <summary>"New messages" marker before the message with Id == firstUnreadId. Index = that message.</summary>
    UnreadMarker,
}

/// <summary>One logical row of a feed. Index/Count point into the message list given to RowBuilder.Build. Day = local day of the message at Index.</summary>
public readonly record struct DisplayRow(RowKind Kind, int Index, int Count, bool ShowHeader, SpamCategory Category, DateOnly Day);

public static class RowBuilder
{
    /// <summary>
    /// Builds rows for a feed (oldest first). Order of concerns (A implements, tests cover):
    ///  1. Messages of a Hide category are skipped entirely; they are invisible, so grouping continues across them.
    ///  2. Fold runs: consecutive (after hiding) messages of a Fold category, length >= FoldMinRun -> one FoldSummary,
    ///     unless the run's first message Id is in expandedFolds (then its messages are emitted normally).
    ///     A run also ends at a local day change (when DayDividers) and at the first unread message, so the
    ///     "new" marker and day lines always sit between rows.
    ///  3. Grouping: ShowHeader=false when previous emitted Message row has same Channel, same SenderName (non-empty,
    ///     case-insensitive) and same SenderWorldId, and Time gap &lt;= GroupWindow, and no divider/marker/fold between.
    ///  4. DayDivider before the first row of each new local day (and before the very first row).
    ///  5. UnreadMarker before the message whose Id == firstUnreadId (if visible; if it is hidden/folded, before the next visible row).
    ///     (Ids grow with list order, so "the first message with Id >= firstUnreadId" is used; trimmed ids still work.)
    /// Clears 'into' first. O(n). Never throws.
    /// </summary>
    public static void Build(IReadOnlyList<ChatMessage> messages, DisplayOptions options, long firstUnreadId,
                             IReadOnlySet<long> expandedFolds, List<DisplayRow> into)
    {
        if (into == null) return;
        into.Clear();
        if (messages == null || messages.Count == 0) return;
        options ??= new DisplayOptions();
        var n = messages.Count;
        var cats = ArrayPool<byte>.Shared.Rent(n);
        try
        {
            BuildCore(messages, options, firstUnreadId, expandedFolds, into, cats);
        }
        catch (Exception)
        {
            Fallback(messages, into);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(cats);
        }
    }

    /// <summary>Every message, with headers. Never throw into the draw.</summary>
    internal static void Fallback(IReadOnlyList<ChatMessage> messages, List<DisplayRow> into)
    {
        into.Clear();
        for (var i = 0; i < messages.Count; i++)
            if (messages[i] != null) into.Add(new DisplayRow(RowKind.Message, i, 1, true, SpamCategory.None, default));
    }

    private const byte HiddenFlag = 0x80;
    private const byte FoldFlag = 0x40;
    private const byte CatMask = 0x3F;

    private static void BuildCore(IReadOnlyList<ChatMessage> messages, DisplayOptions o, long firstUnreadId,
                                  IReadOnlySet<long>? expanded, List<DisplayRow> into, byte[] cats)
    {
        var n = messages.Count;
        var tz = o.TimeZone ?? TimeZoneInfo.Utc;
        var spam = o.Spam;
        var minRun = Math.Max(2, o.FoldMinRun);

        // Pass 1: category + mode per message.
        for (var i = 0; i < n; i++)
        {
            var m = messages[i];
            if (m == null) { cats[i] = HiddenFlag; continue; }
            var cat = SpamClassifier.Classify(m, o.LootKeywords);
            var mode = SpamMode.Show;
            if (o.ApplySpam && cat != SpamCategory.None && spam != null && spam.TryGetValue(cat, out var md)) mode = md;
            cats[i] = (byte)((byte)cat | (mode == SpamMode.Hide ? HiddenFlag : mode == SpamMode.Fold ? FoldFlag : 0));
        }

        DateOnly? lastDay = null;
        var unreadPlaced = firstUnreadId == 0;
        ChatMessage? prev = null;   // last emitted Message row's message, null when grouping is broken
        var forceShowUntil = -1;     // messages up to this index are shown normally (short or expanded fold run)

        var i2 = 0;
        while (i2 < n)
        {
            var i = i2;
            var m = messages[i];
            var flags = cats[i];
            if ((flags & HiddenFlag) != 0)
            {
                i2++;
                continue;
            }
            var cat = (SpamCategory)(flags & CatMask);
            var day = DayOf(m, tz);
            var isUnreadStart = !unreadPlaced && m.Id >= firstUnreadId;

            if ((flags & FoldFlag) != 0 && i > forceShowUntil)
            {
                // Scan the run: same category, skipping hidden, stop at a day change or the first unread message.
                var count = 1;
                var last = i;
                for (var k = i + 1; k < n; k++)
                {
                    var fk = cats[k];
                    if ((fk & HiddenFlag) != 0) continue;
                    if ((fk & FoldFlag) == 0 || (SpamCategory)(fk & CatMask) != cat) break;
                    var mk = messages[k];
                    if (o.DayDividers && DayOf(mk, tz) != day) break;
                    if (!unreadPlaced && !isUnreadStart && mk.Id >= firstUnreadId) break;
                    count++;
                    last = k;
                }

                if (count >= minRun && (expanded == null || !expanded.Contains(m.Id)))
                {
                    EmitDividers(into, i, day, ref lastDay, o.DayDividers, ref prev);
                    if (isUnreadStart)
                    {
                        into.Add(new DisplayRow(RowKind.UnreadMarker, i, 0, false, SpamCategory.None, day));
                        unreadPlaced = true;
                    }
                    into.Add(new DisplayRow(RowKind.FoldSummary, i, count, false, cat, day));
                    prev = null;
                    i2 = last + 1;
                    continue;
                }
                forceShowUntil = last;
            }

            EmitDividers(into, i, day, ref lastDay, o.DayDividers, ref prev);
            if (isUnreadStart)
            {
                into.Add(new DisplayRow(RowKind.UnreadMarker, i, 0, false, SpamCategory.None, day));
                unreadPlaced = true;
                prev = null;
            }
            var header = !(o.GroupConsecutive && prev != null && SameGroup(prev, m, o.GroupWindow));
            into.Add(new DisplayRow(RowKind.Message, i, 1, header, cat, day));
            prev = m;
            i2++;
        }
    }

    private static void EmitDividers(List<DisplayRow> into, int index, DateOnly day, ref DateOnly? lastDay, bool dividers, ref ChatMessage? prev)
    {
        if (lastDay == day) return;
        lastDay = day;
        if (!dividers) return;
        into.Add(new DisplayRow(RowKind.DayDivider, index, 0, false, SpamCategory.None, day));
        prev = null;
    }

    internal static bool SameGroup(ChatMessage a, ChatMessage b, TimeSpan window)
    {
        if (a.Channel != b.Channel) return false;
        // an emote reads "Name text" and an action line is the emote itself: neither folds into a group
        if (IsEmoteLike(a) || IsEmoteLike(b)) return false;
        if (b.SenderName.Length == 0 || !string.Equals(a.SenderName, b.SenderName, StringComparison.OrdinalIgnoreCase)) return false;
        if (a.SenderWorldId != b.SenderWorldId) return false;
        if (!string.Equals(a.SenderWorld, b.SenderWorld, StringComparison.OrdinalIgnoreCase)) return false;
        var gap = b.Time - a.Time;
        return gap >= TimeSpan.Zero && gap <= window;
    }

    private static bool IsEmoteLike(ChatMessage m) =>
        m.Channel is ChatChannel.CustomEmote or ChatChannel.StandardEmote || m.IsActionLine;

    internal static DateOnly DayOf(ChatMessage m, TimeZoneInfo tz)
    {
        try { return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(m.Time, tz).DateTime); }
        catch (Exception) { return DateOnly.FromDateTime(m.Time.UtcDateTime); }
    }

    /// <summary>
    /// The message indexes folded into a FoldSummary row (for the tooltip and "expand"). Clears 'into'. Never throws.
    /// Pass the same messages/options that built the row.
    /// </summary>
    public static void FoldMembers(IReadOnlyList<ChatMessage> messages, DisplayOptions options, DisplayRow row, List<int> into)
    {
        if (into == null) return;
        into.Clear();
        if (messages == null || row.Kind != RowKind.FoldSummary) return;
        try
        {
            for (var k = row.Index; k < messages.Count && into.Count < row.Count; k++)
            {
                var m = messages[k];
                if (m == null) continue;
                if (SpamClassifier.Classify(m, options?.LootKeywords) == row.Category) into.Add(k);
            }
        }
        catch (Exception)
        {
            // best effort
        }
    }
}

/// <summary>
/// Incremental RowBuilder for the live feed: Reset, then Append whenever messages were added at the END of the list
/// (indexes of earlier messages unchanged). Produces exactly the rows RowBuilder.Build would produce for the whole list
/// (tests compare them), but each Append costs O(new messages): an open fold run grows its summary row in place, and a
/// short run that reaches FoldMinRun replaces its rows with one summary. FirstChangedRow tells the caller which rows it
/// must re-draw (everything before it is untouched). Never throws (Append returns false; the caller then uses Build).
/// </summary>
public sealed class RowStream
{
    private enum RunMode : byte { Pending, Folded, Expanded }

    private DisplayOptions o = new();
    private TimeZoneInfo tz = TimeZoneInfo.Utc;
    private long firstUnreadId;
    private IReadOnlySet<long>? expanded;
    private List<DisplayRow> rows = new();
    private int minRun = 2;

    private int processed;
    private DateOnly? lastDay;
    private bool unreadPlaced;
    private ChatMessage? prev;

    // the open fold run (consecutive visible messages of one Fold category)
    private bool runOpen;
    private RunMode runMode;
    private SpamCategory runCat;
    private DateOnly runDay;
    private int runStart;
    private int runCount;
    private int runRowStart;
    private int runSummaryRow;
    private bool runStartIsUnread;
    private bool runBreaksAtUnread;
    private DateOnly? snapLastDay;
    private ChatMessage? snapPrev;
    private bool snapUnreadPlaced;

    /// <summary>Messages consumed so far (the next Append starts here).</summary>
    public int Processed => processed;

    /// <summary>Lowest row index added, changed or removed by the last Append (rows.Count when nothing changed).</summary>
    public int FirstChangedRow { get; private set; }

    /// <summary>Starts over: clears 'into' and remembers the inputs (same meaning as RowBuilder.Build's).</summary>
    public void Reset(DisplayOptions options, long firstUnreadId, IReadOnlySet<long>? expandedFolds, List<DisplayRow> into)
    {
        o = options ?? new DisplayOptions();
        tz = o.TimeZone ?? TimeZoneInfo.Utc;
        minRun = Math.Max(2, o.FoldMinRun);
        this.firstUnreadId = firstUnreadId;
        expanded = expandedFolds;
        rows = into ?? new List<DisplayRow>();
        rows.Clear();
        processed = 0;
        lastDay = null;
        unreadPlaced = firstUnreadId == 0;
        prev = null;
        runOpen = false;
        FirstChangedRow = 0;
    }

    /// <summary>Processes messages[Processed..]. False if something failed (rows are then incomplete: rebuild).</summary>
    public bool Append(IReadOnlyList<ChatMessage> messages)
    {
        FirstChangedRow = rows.Count;
        if (messages == null) return true;
        try
        {
            if (messages.Count < processed) return false; // not an append
            for (var i = processed; i < messages.Count; i++) Step(i, messages[i]);
            processed = messages.Count;
            return true;
        }
        catch (Exception)
        {
            FirstChangedRow = 0;
            return false;
        }
    }

    private void Mark(int row)
    {
        if (row < FirstChangedRow) FirstChangedRow = row;
    }

    private void Step(int i, ChatMessage? m)
    {
        if (m == null) return;
        var cat = SpamClassifier.Classify(m, o.LootKeywords);
        var mode = SpamMode.Show;
        if (o.ApplySpam && cat != SpamCategory.None && o.Spam != null && o.Spam.TryGetValue(cat, out var md)) mode = md;
        if (mode == SpamMode.Hide) return; // invisible: grouping and fold runs continue across it
        var fold = mode == SpamMode.Fold;
        var day = RowBuilder.DayOf(m, tz);
        var isUnreadStart = !unreadPlaced && m.Id >= firstUnreadId;

        if (runOpen)
        {
            var continues = fold && cat == runCat
                            && !(o.DayDividers && day != runDay)
                            && !(runBreaksAtUnread && m.Id >= firstUnreadId);
            if (continues)
            {
                runCount++;
                switch (runMode)
                {
                    case RunMode.Folded:
                        rows[runSummaryRow] = rows[runSummaryRow] with { Count = runCount };
                        Mark(runSummaryRow);
                        return;
                    case RunMode.Pending when runCount >= minRun:
                        // The run is long enough now: its shown rows become one summary row (as Build would emit it).
                        Mark(runRowStart);
                        rows.RemoveRange(runRowStart, rows.Count - runRowStart);
                        lastDay = snapLastDay;
                        prev = snapPrev;
                        unreadPlaced = snapUnreadPlaced;
                        EmitDividers(runStart, runDay);
                        if (runStartIsUnread)
                        {
                            rows.Add(new DisplayRow(RowKind.UnreadMarker, runStart, 0, false, SpamCategory.None, runDay));
                            unreadPlaced = true;
                        }
                        runSummaryRow = rows.Count;
                        rows.Add(new DisplayRow(RowKind.FoldSummary, runStart, runCount, false, runCat, runDay));
                        prev = null;
                        runMode = RunMode.Folded;
                        return;
                    default:
                        EmitMessage(i, m, cat, day, isUnreadStart);
                        return;
                }
            }
            runOpen = false;
        }

        if (fold)
        {
            runOpen = true;
            runCat = cat;
            runDay = day;
            runStart = i;
            runCount = 1;
            runRowStart = rows.Count;
            snapLastDay = lastDay;
            snapPrev = prev;
            snapUnreadPlaced = unreadPlaced;
            runStartIsUnread = isUnreadStart;
            runBreaksAtUnread = !unreadPlaced && !isUnreadStart;
            runMode = expanded != null && expanded.Contains(m.Id) ? RunMode.Expanded : RunMode.Pending;
        }
        EmitMessage(i, m, cat, day, isUnreadStart);
    }

    private void EmitMessage(int i, ChatMessage m, SpamCategory cat, DateOnly day, bool isUnreadStart)
    {
        EmitDividers(i, day);
        if (isUnreadStart)
        {
            rows.Add(new DisplayRow(RowKind.UnreadMarker, i, 0, false, SpamCategory.None, day));
            unreadPlaced = true;
            prev = null;
        }
        var header = !(o.GroupConsecutive && prev != null && RowBuilder.SameGroup(prev, m, o.GroupWindow));
        rows.Add(new DisplayRow(RowKind.Message, i, 1, header, cat, day));
        prev = m;
    }

    private void EmitDividers(int index, DateOnly day)
    {
        if (lastDay == day) return;
        lastDay = day;
        if (!o.DayDividers) return;
        rows.Add(new DisplayRow(RowKind.DayDivider, index, 0, false, SpamCategory.None, day));
        prev = null;
    }
}
