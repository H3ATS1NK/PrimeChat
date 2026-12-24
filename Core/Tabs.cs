// Pure. See docs/dev/DESIGN.md §4.5.
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PrimeChat.Core;

public enum RuleField : byte { Text, Sender }
public enum RuleMode : byte { Include, Exclude }

/// <summary>A keyword/sender rule on a tab. Persisted in the plugin config (Newtonsoft), so: public settable members only.</summary>
public sealed class FilterRule
{
    public bool Enabled { get; set; } = true;
    public RuleField Field { get; set; } = RuleField.Text;
    public RuleMode Mode { get; set; } = RuleMode.Include;
    /// <summary>Substring (case-insensitive unless CaseSensitive) or a .NET regex when IsRegex. Empty pattern = rule ignored.</summary>
    public string Pattern { get; set; } = "";
    public bool IsRegex { get; set; }
    public bool CaseSensitive { get; set; }

    public FilterRule Clone() => (FilterRule)MemberwiseClone();
}

/// <summary>
/// One tab. Persisted in the plugin config. The UI edits these; the ChatStore routes with compiled copies (TabMatcher).
/// Matching (A implements): channel in Channels (for tell tabs: Channels must contain the tell channel AND the
/// message partner equals TellPartner, case-insensitive, world required for a qualified tab) -> then any enabled
/// Exclude rule that matches rejects -> then if any enabled Include rules exist, at least one must match.
/// Invalid regex rules never match (and TabMatcher reports them). Rules with an empty pattern are ignored.
/// </summary>
public sealed class TabDefinition
{
    /// <summary>Stable id (Guid "N" string). Unread state, last-channel and window state key off this.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Tab";
    public HashSet<ChatChannel> Channels { get; set; } = new();
    /// <summary>Optional sender relation filter (Local, Party, Alliance, Other...); empty means all sources.</summary>
    public HashSet<RelationKind> AllowedSources { get; set; } = new();
    public List<FilterRule> Rules { get; set; } = new();

    /// <summary>Per-person tell tab: "Name@World" (or "Name" for same world). Null for normal tabs.</summary>
    public string? TellPartner { get; set; }
    /// <summary>A per-person tell tab the player pinned: it stays open after the game session ends (see TellTabs).
    /// Unpinned tell tabs hide at logout and come back as they were, with their lines, at the next tell.</summary>
    public bool Pinned { get; set; }
    /// <summary>A per-person tell tab that is hidden (closed, or the session ended): it is kept, with everything above, in
    /// ChatSettings.HiddenTellTabs and shown again at the next tell with that person (see TellTabs; TellTabs.IsShown).</summary>
    public bool Hidden { get; set; }
    /// <summary>A hidden tab's place in the row when it was hidden (-1 when shown): it comes back there.</summary>
    public int HiddenAt { get; set; } = -1;

    /// <summary>Count unread for this tab (badge). Combat/system tabs default to false.</summary>
    public bool CountUnread { get; set; } = true;
    /// <summary>Apply the global spam fold/hide settings in this tab (a "System/Loot" tab usually turns this off to see everything).</summary>
    public bool FoldSpam { get; set; } = true;
    /// <summary>Draw the short channel tag before each message (useful in mixed tabs).</summary>
    public bool ShowChannelTag { get; set; } = true;
    /// <summary>Optional font size override in px (0 = follow global FontSizePx, 12..40 = tab-specific size).</summary>
    public float FontSizePx { get; set; }

    /// <summary>Channel the input uses when this tab is active; updated by the UI after each send (remember last channel per tab).</summary>
    public SendChannel LastSendChannel { get; set; } = SendChannel.Say;
    /// <summary>Last tell target used from this tab ("Name@World"), for SendChannel.Tell.</summary>
    public string? LastTellTarget { get; set; }

    /// <summary>Which preset created it (for "reset to preset"), or null for custom.</summary>
    public string? PresetKey { get; set; }

    /// <summary>True when both tabs route the same messages (channels, rules, tell partner); names, colours and display flags do not count.</summary>
    public bool SameRouting(TabDefinition? other)
    {
        if (other == null) return false;
        if (!string.Equals(TellPartner, other.TellPartner, StringComparison.Ordinal)) return false;
        if (!Channels.SetEquals(other.Channels)) return false;
        var aSrc = AllowedSources ?? new HashSet<RelationKind>();
        var bSrc = other.AllowedSources ?? new HashSet<RelationKind>();
        if (!aSrc.SetEquals(bSrc)) return false;
        if (Rules.Count != other.Rules.Count) return false;
        for (var i = 0; i < Rules.Count; i++)
        {
            var a = Rules[i]; var b = other.Rules[i];
            if (a == null || b == null) { if (a != b) return false; continue; }
            if (a.Enabled != b.Enabled || a.Field != b.Field || a.Mode != b.Mode || a.IsRegex != b.IsRegex
                || a.CaseSensitive != b.CaseSensitive || !string.Equals(a.Pattern, b.Pattern, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    public TabDefinition Clone()
    {
        var t = (TabDefinition)MemberwiseClone();
        t.Channels = Channels == null ? new HashSet<ChatChannel>() : new HashSet<ChatChannel>(Channels);
        t.AllowedSources = AllowedSources == null ? new HashSet<RelationKind>() : new HashSet<RelationKind>(AllowedSources);
        t.Rules = Rules == null ? new List<FilterRule>() : Rules.ConvertAll(r => r?.Clone() ?? new FilterRule { Enabled = false });
        return t;
    }
}

/// <summary>Compiled, immutable matcher for one tab (regexes compiled once with a timeout). Thread-safe after construction.</summary>
public sealed class TabMatcher
{
    /// <summary>Regex match timeout for tab rules; a timeout counts as "no match".</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(50);

    private sealed class Compiled
    {
        public RuleField Field;
        public string Pattern = "";
        public StringComparison Comparison;
        public Regex? Regex;
        public bool Invalid;

        public bool IsMatch(string value)
        {
            if (Invalid) return false;
            if (Regex != null)
            {
                try { return Regex.IsMatch(value); }
                catch (RegexMatchTimeoutException) { return false; }
            }
            return value.IndexOf(Pattern, Comparison) >= 0;
        }
    }

    private readonly HashSet<ChatChannel> channels;
    private readonly HashSet<RelationKind>? allowedSources;
    private readonly Compiled[] includes;
    private readonly Compiled[] excludes;
    private readonly int[] invalid;
    private readonly string? partnerName;
    private readonly string partnerWorld = "";

    public TabMatcher(TabDefinition tab)
    {
        TabId = tab?.Id ?? "";
        channels = tab?.Channels != null ? new HashSet<ChatChannel>(tab.Channels) : new HashSet<ChatChannel>();
        allowedSources = tab?.AllowedSources is { Count: > 0 } ? new HashSet<RelationKind>(tab.AllowedSources) : null;

        if (!string.IsNullOrWhiteSpace(tab?.TellPartner))
        {
            var p = tab!.TellPartner!.Trim();
            var at = p.IndexOf('@');
            partnerName = (at < 0 ? p : p.Substring(0, at)).Trim();
            partnerWorld = at < 0 ? "" : p.Substring(at + 1).Trim();
        }

        var inc = new List<Compiled>();
        var exc = new List<Compiled>();
        var bad = new List<int>();
        var rules = tab?.Rules;
        if (rules != null)
        {
            for (var i = 0; i < rules.Count; i++)
            {
                var r = rules[i];
                if (r == null || !r.Enabled || string.IsNullOrEmpty(r.Pattern)) continue;
                var c = new Compiled
                {
                    Field = r.Field,
                    Pattern = r.Pattern,
                    Comparison = r.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase,
                };
                if (r.IsRegex)
                {
                    try
                    {
                        var opts = RegexOptions.CultureInvariant | (r.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                        c.Regex = new Regex(r.Pattern, opts, RegexTimeout);
                    }
                    catch (Exception)
                    {
                        c.Invalid = true;
                        bad.Add(i);
                    }
                }
                (r.Mode == RuleMode.Exclude ? exc : inc).Add(c);
            }
        }
        includes = inc.ToArray();
        excludes = exc.ToArray();
        invalid = bad.ToArray();
    }

    public string TabId { get; }

    /// <summary>Rules whose regex failed to compile (index into tab.Rules), for the settings window to flag.</summary>
    public IReadOnlyList<int> InvalidRules => invalid;

    /// <summary>True when the message belongs in this tab. Never throws.</summary>
    public bool Matches(ChatMessage m)
    {
        if (m == null) return false;
        try
        {
            if (!channels.Contains(m.Channel)) return false;
            if (allowedSources != null && !allowedSources.Contains(m.Source)) return false;
            if (partnerName != null)
            {
                if (!Channels.IsTell(m.Channel)) return false;
                if (!string.Equals(m.SenderName, partnerName, StringComparison.OrdinalIgnoreCase)) return false;
                if (partnerWorld.Length == 0 && m.SenderWorld.Length > 0) return false;
                if (partnerWorld.Length > 0
                    && !string.Equals(m.SenderTellWorld, partnerWorld, StringComparison.OrdinalIgnoreCase)) return false;
            }
            foreach (var r in excludes)
                if (RuleMatches(r, m)) return false;
            if (includes.Length == 0) return true;
            foreach (var r in includes)
                if (RuleMatches(r, m)) return true;
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool RuleMatches(Compiled r, ChatMessage m)
    {
        if (r.Field == RuleField.Sender)
        {
            var name = m.SenderName ?? "";
            if (name.Length == 0) return false;
            var display = m.SenderDisplay;
            return r.IsMatch(display) || (display.Length != name.Length && r.IsMatch(name));
        }
        return r.IsMatch(m.PlainText ?? "");
    }
}

/// <summary>Helpers for Sender rules made from a player's menu ("Hide this player" / "Show only this player").</summary>
public static class SenderRules
{
    /// <summary>
    /// Regex (use with IsRegex = true) that matches exactly this player's name, with or without "@World", never a longer
    /// name containing it ("Ann Lee" does not match "Joann Leeroy"). A "Name@World" input uses only the name.
    /// </summary>
    public static string ExactNamePattern(string name)
    {
        name = (name ?? "").Trim();
        var at = name.IndexOf('@');
        if (at >= 0) name = name.Substring(0, at).Trim();
        return "^" + Regex.Escape(name) + "(@.*)?$";
    }
}

/// <summary>One-click presets. Keys are stable strings stored in TabDefinition.PresetKey.</summary>
public static class TabPresets
{
    public const string General = "general", Party = "party", Alliance = "alliance", Raid = "raid", FreeCompany = "fc",
        Linkshells = "ls", Tells = "tells", Roleplay = "roleplay", SystemLoot = "system", Combat = "combat";

    /// <summary>(key, display name) in the order shown on the "Add tab" buttons.</summary>
    public static IReadOnlyList<(string Key, string Name)> All { get; } = new[]
    {
        (General, "General"), (Party, "Party"), (Alliance, "Alliance"), (Raid, "Raid"), (FreeCompany, "Free Company"),
        (Linkshells, "Linkshells / CWLS"),
        (Tells, "Tells"), (SystemLoot, "System / Loot"), (Combat, "Combat"), (Roleplay, "Roleplay"),
    };

    private static readonly ChatChannel[] LsAndCwls =
    {
        ChatChannel.Ls1, ChatChannel.Ls2, ChatChannel.Ls3, ChatChannel.Ls4,
        ChatChannel.Ls5, ChatChannel.Ls6, ChatChannel.Ls7, ChatChannel.Ls8,
        ChatChannel.CrossLinkShell1, ChatChannel.CrossLinkShell2, ChatChannel.CrossLinkShell3, ChatChannel.CrossLinkShell4,
        ChatChannel.CrossLinkShell5, ChatChannel.CrossLinkShell6, ChatChannel.CrossLinkShell7, ChatChannel.CrossLinkShell8,
    };

    private static readonly ChatChannel[] TellChannels = { ChatChannel.TellIncoming, ChatChannel.TellOutgoing, ChatChannel.GmTell };

    /// <summary>The channel set of a preset (a new set each call); empty for unknown keys.</summary>
    public static HashSet<ChatChannel> ChannelsOf(string key)
    {
        var s = new HashSet<ChatChannel>();
        switch (key)
        {
            case General:
                s.UnionWith(new[]
                {
                    ChatChannel.Say, ChatChannel.Shout, ChatChannel.Yell,
                    ChatChannel.TellIncoming, ChatChannel.TellOutgoing, ChatChannel.GmTell,
                    ChatChannel.Party, ChatChannel.CrossParty, ChatChannel.Alliance, ChatChannel.FreeCompany,
                    ChatChannel.NoviceNetwork, ChatChannel.CustomEmote, ChatChannel.StandardEmote, ChatChannel.Echo,
                    ChatChannel.SystemMessage, ChatChannel.SystemError, ChatChannel.ErrorMessage, ChatChannel.Urgent,
                    ChatChannel.Notice, ChatChannel.LootNotice, ChatChannel.LootGil, ChatChannel.RetainerSale,
                    ChatChannel.FreeCompanyAnnouncement, ChatChannel.PvPTeam, ChatChannel.NPCDialogueAnnouncements,
                    ChatChannel.RandomNumber,
                });
                s.UnionWith(LsAndCwls);
                break;
            // Party and Alliance are kept apart; Raid shows both in one time line. Dice (/random, /dice) are rolled for the
            // group, so they stay in Party and Raid; they are not alliance chat, so the Alliance tab stays alliance chat only.
            // Ready checks, countdowns and loot rolls are system lines: they stay in General and System / Loot.
            case Party:
                s.UnionWith(new[] { ChatChannel.Party, ChatChannel.CrossParty, ChatChannel.RandomNumber });
                break;
            case Alliance:
                s.Add(ChatChannel.Alliance);
                break;
            case Raid:
                s.UnionWith(new[] { ChatChannel.Party, ChatChannel.CrossParty, ChatChannel.Alliance, ChatChannel.RandomNumber });
                break;
            case FreeCompany:
                s.UnionWith(new[] { ChatChannel.FreeCompany, ChatChannel.FreeCompanyAnnouncement, ChatChannel.FreeCompanyLoginLogout });
                break;
            case Linkshells:
                s.UnionWith(LsAndCwls);
                break;
            case Tells:
                s.UnionWith(TellChannels);
                break;
            case Roleplay:
                s.UnionWith(new[]
                {
                    ChatChannel.Say, ChatChannel.CustomEmote, ChatChannel.Yell,
                    ChatChannel.Party, ChatChannel.CrossParty,
                    ChatChannel.TellIncoming, ChatChannel.TellOutgoing, ChatChannel.GmTell,
                    ChatChannel.RandomNumber,
                });
                break;
            case SystemLoot:
                s.UnionWith(new[]
                {
                    ChatChannel.SystemMessage, ChatChannel.SystemError, ChatChannel.ErrorMessage, ChatChannel.Urgent,
                    ChatChannel.Notice, ChatChannel.LootNotice, ChatChannel.LootGil, ChatChannel.LootRoll, ChatChannel.Progress,
                    ChatChannel.Crafting, ChatChannel.Gathering, ChatChannel.GatheringSystemMessage, ChatChannel.RetainerSale,
                    ChatChannel.Echo, ChatChannel.Alarm, ChatChannel.PeriodicRecruitmentNotification,
                    ChatChannel.RandomNumber, ChatChannel.Sign, ChatChannel.GlamourNotifications, ChatChannel.NoviceNetworkSystem,
                    ChatChannel.PvpTeamAnnouncement, ChatChannel.PvpTeamLoginLogout, ChatChannel.Orchestrion, ChatChannel.MessageBook,
                });
                break;
            case Combat:
                for (ushort v = 41; v <= 49; v++) s.Add((ChatChannel)v);
                break;
        }
        return s;
    }

    /// <summary>
    /// 2026-12-11 (the owner): the name a new preset tab gets on the strip: "General", "Party", "FC", "LS", "Tell", "Sys".
    /// Short plain names, so every default tab is shown with its whole name. The "Add tab" buttons keep the long names
    /// of <see cref="All"/>. Null for an unknown key.
    /// </summary>
    public static string? TabNameOf(string? key) => key switch
    {
        FreeCompany => "FC",
        Linkshells => "LS",
        Tells => "Tell",
        SystemLoot => "Sys",
        _ => NameOf(key),
    };

    /// <summary>
    /// Config v5: a preset tab whose name is still the default it was made with before 0.2.1 ("Free Company",
    /// "Linkshells / CWLS", "Tells", "System / Loot") gets the new default name. A name the player chose is kept, and so is
    /// any tab without a preset key or with a tell partner. Returns how many tabs were renamed.
    /// </summary>
    public static int RenameOldDefaults(IEnumerable<TabDefinition?>? tabs)
    {
        if (tabs == null) return 0;
        var n = 0;
        foreach (var t in tabs)
        {
            if (t == null || t.TellPartner != null || t.PresetKey == null) continue;
            var oldName = NameOf(t.PresetKey);
            var newName = TabNameOf(t.PresetKey);
            if (oldName == null || newName == null || oldName == newName) continue;
            if (!string.Equals(t.Name, oldName, StringComparison.Ordinal)) continue;
            t.Name = newName;
            n++;
        }
        return n;
    }

    /// <summary>A fresh tab for a preset key (new Id). Unknown key -> an empty "Tab".</summary>
    public static TabDefinition Create(string key)
    {
        var name = TabNameOf(key);
        if (name == null) return new TabDefinition { Name = "Tab" };
        var t = new TabDefinition { Name = name, PresetKey = key, Channels = ChannelsOf(key) };
        switch (key)
        {
            case Party: t.LastSendChannel = SendChannel.Party; break;
            case Alliance:
                t.LastSendChannel = SendChannel.Alliance;
                t.ShowChannelTag = false; // one channel: a tag on every line says nothing
                break;
            case Raid: t.LastSendChannel = SendChannel.Party; break; // [P] / [A] tags stay on: they tell the two apart
            case FreeCompany: t.LastSendChannel = SendChannel.FreeCompany; break;
            case Linkshells: t.LastSendChannel = SendChannel.Ls1; break;
            case Tells: t.LastSendChannel = SendChannel.Tell; break;
            case Roleplay:
                t.LastSendChannel = SendChannel.Emote;
                t.ShowChannelTag = false;
                t.FoldSpam = true;
                break;
            case SystemLoot:
                t.FoldSpam = false;
                t.CountUnread = false;
                break;
            case Combat:
                t.FoldSpam = false;
                t.CountUnread = false;
                t.ShowChannelTag = false;
                break;
        }
        return t;
    }

    /// <summary>
    /// A saved Party tab from before Party and Alliance were split: it still shows alliance lines. It is left as it is
    /// (a saved choice never changes by itself); Settings shows one line under it saying how to split it.
    /// </summary>
    public static bool IsOldCombinedParty(TabDefinition? t) =>
        t != null && t.PresetKey == Party && t.TellPartner == null && t.Channels != null && t.Channels.Contains(ChatChannel.Alliance);

    /// <summary>Display name of a preset key, null if unknown.</summary>
    public static string? NameOf(string? key)
    {
        foreach (var (k, n) in All)
            if (k == key) return n;
        return null;
    }

    /// <summary>The first-run tab set: General, Party, FC, LS, Tell, Sys.</summary>
    public static List<TabDefinition> Defaults() => new()
    {
        Create(General), Create(Party), Create(FreeCompany), Create(Linkshells), Create(Tells), Create(SystemLoot),
    };

    /// <summary>
    /// A per-person tell tab: both tell channels (+ GM tell), TellPartner set, LastSendChannel = Tell,
    /// LastTellTarget = partner. The tab name is the partner's name without the world.
    /// </summary>
    public static TabDefinition TellTab(string partner)
    {
        partner = (partner ?? "").Trim();
        var at = partner.IndexOf('@');
        var name = at < 0 ? partner : partner.Substring(0, at);
        return new TabDefinition
        {
            Name = name.Length > 0 ? name : "Tell",
            Channels = new HashSet<ChatChannel>(TellChannels),
            TellPartner = partner,
            LastSendChannel = SendChannel.Tell,
            LastTellTarget = partner,
            ShowChannelTag = false,
        };
    }
}
