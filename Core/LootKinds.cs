// Pure. Loot notices split in two (2026-12-12): gil and item loot, each with its own tab filter and colour.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>One piece of a LogMessage sheet text: literal text, or a macro (a number, a choice, a name...) as a gap.</summary>
public readonly struct GilPart
{
    private GilPart(string literal, bool gap, bool number)
    {
        Literal = literal;
        IsGap = gap;
        IsNumber = number;
    }

    /// <summary>The text of a literal piece ("" for a gap).</summary>
    public string Literal { get; }
    public bool IsGap { get; }
    /// <summary>A gap that is one number macro (kilo or num): it matches digits and digit separators only.</summary>
    public bool IsNumber { get; }

    public static GilPart Text(string s) => new(s ?? "", false, false);
    public static GilPart Gap(bool number) => new("", true, number);
}

/// <summary>
/// The game's gil notices in the client's language, as templates read from the LogMessage sheet (the bridge builds them,
/// Game/GilSheet.cs): a line matches when it is the template's literal text in order, with each gap filled by anything
/// (a number gap: by a number). Immutable; thread-safe.
/// </summary>
public sealed class GilTemplates
{
    private readonly GilPart[][] templates;

    private GilTemplates(GilPart[][] templates) => this.templates = templates;

    public int Count => templates.Length;

    /// <summary>Templates from sheet rows (each a list of parts). Neighbouring literals join; neighbouring gaps join into
    /// one gap that is a number gap only when it is one number macro. A row with no literal text is dropped.</summary>
    public static GilTemplates From(IEnumerable<IReadOnlyList<GilPart>>? rows)
    {
        var list = new List<GilPart[]>();
        if (rows != null)
        {
            foreach (var row in rows)
            {
                var t = Normalise(row);
                if (t.Length > 0) list.Add(t);
            }
        }
        return new GilTemplates(list.ToArray());
    }

    private static GilPart[] Normalise(IReadOnlyList<GilPart>? row)
    {
        var parts = new List<GilPart>();
        var hasText = false;
        if (row == null) return Array.Empty<GilPart>();
        foreach (var p in row)
        {
            var last = parts.Count - 1;
            if (p.IsGap)
            {
                if (last >= 0 && parts[last].IsGap) parts[last] = GilPart.Gap(false); // two macros in a row: any text
                else parts.Add(p);
            }
            else
            {
                if (p.Literal.Length == 0) continue;
                hasText = true;
                if (last >= 0 && !parts[last].IsGap) parts[last] = GilPart.Text(parts[last].Literal + p.Literal);
                else parts.Add(p);
            }
        }
        return hasText ? parts.ToArray() : Array.Empty<GilPart>();
    }

    /// <summary>True when the text is one of the gil notices. Never throws.</summary>
    public bool Matches(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try
        {
            foreach (var t in templates)
                if (Match(t, 0, text, 0)) return true;
        }
        catch (Exception)
        {
            // never break the capture
        }
        return false;
    }

    private static bool Match(GilPart[] t, int pi, string s, int si)
    {
        if (pi == t.Length) return si == s.Length;
        var p = t[pi];
        if (!p.IsGap)
        {
            var lit = p.Literal;
            return s.Length - si >= lit.Length && string.CompareOrdinal(s, si, lit, 0, lit.Length) == 0 && Match(t, pi + 1, s, si + lit.Length);
        }
        if (pi + 1 == t.Length) return GapFits(p, s, si, s.Length);
        var next = t[pi + 1].Literal; // gaps are joined, so a literal follows a gap
        for (var at = s.IndexOf(next, si, StringComparison.Ordinal); at >= 0; at = s.IndexOf(next, at + 1, StringComparison.Ordinal))
            if (GapFits(p, s, si, at) && Match(t, pi + 1, s, at)) return true;
        return false;
    }

    private static bool GapFits(GilPart gap, string s, int from, int to)
    {
        if (!gap.IsNumber) return true;
        var digit = false;
        for (var i = from; i < to; i++)
        {
            var c = s[i];
            if (c is >= '0' and <= '9') digit = true;
            else if (c is not (',' or '.' or '\'' or ' ' or ' ' or ' ')) return false;
        }
        return digit;
    }
}

/// <summary>
/// Which loot notices are gil. Game facts (read 2026-12-12 from the client's sheets with Lumina, all four languages):
/// the gil notices are LogMessage rows of LogKind 62 (1257, 1258, 1417, 1605, 2163, 2244, 2246); their amount is a
/// number macro and the word is Item row 1's name ("gil", "Gil", "gil"/"gils", "ギル"), not an item link. Item loot rows
/// name the item through an Item macro instead. The same rule picks the same seven rows in English, German, French and
/// Japanese. Second source: Dalamud's XivChatType gives 62 as LootNotice, 60 as ErrorMessage and 71 as RetainerSale,
/// which agrees with the LogKind of every matching sheet row. Item 1 is gil in the Item sheet.
/// </summary>
public static class LootKinds
{
    /// <summary>The Item sheet row of gil.</summary>
    public const uint GilItemId = 1;

    /// <summary>The LogKind (chat type) of the game's loot notices.</summary>
    public const ushort LootNoticeKind = (ushort)ChatChannel.LootNotice;

    /// <summary>
    /// A LogMessage row is a gil notice when it is a loot notice and its literal text names gil (one of Item 1's names in
    /// the client's language: Name, Singular, Plural). Case-insensitive.
    /// </summary>
    public static bool IsGilRow(uint logKind, IEnumerable<string>? literals, IReadOnlyList<string>? gilWords)
    {
        if (logKind != LootNoticeKind || literals == null || gilWords == null) return false;
        foreach (var lit in literals)
        {
            if (string.IsNullOrEmpty(lit)) continue;
            foreach (var w in gilWords)
                if (!string.IsNullOrWhiteSpace(w) && lit.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }

    /// <summary>
    /// The channel a captured line is kept in: a loot notice that is gil becomes <see cref="ChatChannel.LootGil"/>, every
    /// other line keeps its channel. A line with an item link to gil is gil; a line with a link to any other item is item
    /// loot; otherwise the templates decide (null templates: only the links). Never throws.
    /// </summary>
    public static ChatChannel Classify(ChatChannel channel, IReadOnlyList<Segment>? segments, GilTemplates? templates)
    {
        if (channel != ChatChannel.LootNotice || segments == null || segments.Count == 0) return channel;
        try
        {
            var gilLink = false;
            foreach (var s in segments)
            {
                if (s?.Link is not { Kind: LinkKind.Item } l) continue;
                if (l.ItemId != GilItemId) return channel;
                gilLink = true;
            }
            if (gilLink) return ChatChannel.LootGil;
            if (templates == null || templates.Count == 0) return channel;
            return templates.Matches(PlainOf(segments)) ? ChatChannel.LootGil : channel;
        }
        catch (Exception)
        {
            return channel;
        }
    }

    private static string PlainOf(IReadOnlyList<Segment> segments)
    {
        if (segments.Count == 1) return segments[0]?.Text ?? "";
        var sb = new System.Text.StringBuilder();
        foreach (var s in segments) sb.Append(s?.Text);
        return sb.ToString();
    }

    /// <summary>
    /// Config v7: a tab that shows item loot shows gil too, a hidden tell tab the same, and history that skips item loot
    /// skips gil too, so nothing changes until the player chooses. Returns how many sets gained gil.
    /// </summary>
    public static int AddGilWhereLoot(ChatSettings? s)
    {
        if (s == null) return 0;
        var n = 0;
        foreach (var list in new[] { s.Tabs, s.HiddenTellTabs })
        {
            if (list == null) continue;
            foreach (var t in list)
                if (t?.Channels != null && t.Channels.Contains(ChatChannel.LootNotice) && t.Channels.Add(ChatChannel.LootGil)) n++;
        }
        if (s.HistoryExcludedChannels != null && s.HistoryExcludedChannels.Contains(ChatChannel.LootNotice)
            && s.HistoryExcludedChannels.Add(ChatChannel.LootGil)) n++;
        return n;
    }
}
