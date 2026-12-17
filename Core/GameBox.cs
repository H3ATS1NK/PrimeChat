// Pure: no Dalamud / game types in this folder.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>What the game's own chat box held when Prime Chat looked at it.</summary>
public enum GameBoxKind : byte
{
    Empty,
    /// <summary>Only "/": the game's '/' key opened the box.</summary>
    Slash,
    /// <summary>Exactly "/tell First Last[@World]" (or "/t ..."), what the game's "Send Tell" may write there. Text is the target.</summary>
    Tell,
    /// <summary>Anything else: a link the game put there, or text. Text is the box's text, trimmed.</summary>
    Text,
}

public readonly record struct GameBoxRead(GameBoxKind Kind, string Text);

/// <summary>
/// 2026-12-12 (a player: "can't link stuff with pchat, enters the link in vanilla"). The game's "Link" (an item, the map
/// flag, a quest, a status, a Party Finder listing) writes a placeholder such as "&lt;item&gt;" into the game's own chat box
/// and the game fills it in when the line is sent (TextCommandParam rows 1096/1097 item, 1048 flag, 1042/1043 quest,
/// 1114/1115 status, 1120/1121 Party Finder; the game's source for each is AgentChatLog.LinkedItem, AgentMap's flag,
/// LinkedQuestId, ContextStatusId, LinkedPartyFinderId). While Prime Chat replaces the game's chat that box is hidden, so
/// the link sat there unseen. Now whatever the game writes into its box while Prime Chat owns the input moves to Prime
/// Chat's input: an item placeholder becomes one of Prime Chat's own item links (shown by name, several per line),
/// every other placeholder stays as typed text, which the game fills in when Prime Chat sends the line.
/// </summary>
public static class GameBox
{
    /// <summary>The English placeholders, used when the game's own sheet cannot be read.</summary>
    public static readonly string[] EnglishItem = { "<item>" };
    public static readonly string[] EnglishFlag = { "<flag>" };
    public static readonly string[] EnglishLinks = { "<item>", "<flag>", "<quest>", "<status>", "<pfinder>" };

    /// <summary>What the box holds. Never throws.</summary>
    public static GameBoxRead Read(string? raw)
    {
        var t = (raw ?? "").Trim();
        if (t.Length == 0) return new GameBoxRead(GameBoxKind.Empty, "");
        if (t == "/") return new GameBoxRead(GameBoxKind.Slash, "");
        if (t[0] == '/')
        {
            var parts = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // exactly what the game writes: "/tell First Last[@World]" (never text after it)
            if (parts.Length == 3)
            {
                var cmd = parts[0].ToLowerInvariant();
                var target = parts[1] + " " + parts[2];
                if ((cmd == "/tell" || cmd == "/t") && TellTarget.TryParse(target, out _, out _))
                    return new GameBoxRead(GameBoxKind.Tell, target);
            }
        }
        return new GameBoxRead(GameBoxKind.Text, t);
    }

    /// <summary>
    /// True when the text is one or more link placeholders and nothing else (spaces between them allowed): what the
    /// game's "Link" writes, never a line the player typed. Case-insensitive. Never throws.
    /// </summary>
    public static bool OnlyLinks(string? text, IReadOnlyList<string>? placeholders)
    {
        var t = text ?? "";
        if (placeholders == null || placeholders.Count == 0) return false;
        var i = 0;
        var any = false;
        while (i < t.Length)
        {
            if (char.IsWhiteSpace(t[i])) { i++; continue; }
            var matched = 0;
            foreach (var p in placeholders)
            {
                if (string.IsNullOrEmpty(p) || p.Length > t.Length - i) continue;
                if (string.Compare(t, i, p, 0, p.Length, StringComparison.OrdinalIgnoreCase) == 0) { matched = p.Length; break; }
            }
            if (matched == 0) return false;
            any = true;
            i += matched;
        }
        return any;
    }

    /// <summary>
    /// True when the line already ends with the placeholder(s) about to be added, so adding them again would only repeat
    /// them: "&lt;flag&gt;" is always the game's one current flag, so a second Ctrl+right-click on the map adds nothing new.
    /// Case-insensitive. Never throws.
    /// </summary>
    public static bool EndsWithSame(string? line, string? links)
    {
        var l = (line ?? "").TrimEnd();
        var t = (links ?? "").Trim();
        return t.Length > 0 && l.EndsWith(t, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when any of the placeholders occurs in the text (case-insensitive). Never throws.</summary>
    public static bool Contains(string? text, IReadOnlyList<string>? placeholders)
    {
        if (string.IsNullOrEmpty(text) || placeholders == null) return false;
        foreach (var p in placeholders)
            if (!string.IsNullOrEmpty(p) && text.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    /// <summary>True when moved game-box text is a link placeholder that wants a trailing space after insertion.</summary>
    public static bool NeedsTrailingSpace(string? text, IReadOnlyList<string>? linkPlaceholders) =>
        Contains(text, linkPlaceholders);

    /// <summary>
    /// The text with each item placeholder replaced by the item link's token, at most <paramref name="room"/> of them;
    /// each replaced one adds <paramref name="item"/> to <paramref name="added"/> (the input sends each as a real item
    /// link). With no item, or no room left, a placeholder stays as text and the game fills it in on send. Never throws.
    /// </summary>
    public static string WithItemLinks(string? text, IReadOnlyList<string>? itemPlaceholders, PendingItemLink? item, int room, List<PendingItemLink> added)
    {
        var t = text ?? "";
        if (item == null || room <= 0 || itemPlaceholders == null || itemPlaceholders.Count == 0 || string.IsNullOrEmpty(item.Token)) return t;
        System.Text.StringBuilder? sb = null;
        var i = 0;
        var copied = 0;
        while (i < t.Length && room > 0)
        {
            var matched = 0;
            foreach (var p in itemPlaceholders)
            {
                if (string.IsNullOrEmpty(p) || p.Length > t.Length - i) continue;
                if (string.Compare(t, i, p, 0, p.Length, StringComparison.OrdinalIgnoreCase) == 0) { matched = p.Length; break; }
            }
            if (matched == 0) { i++; continue; }
            sb ??= new System.Text.StringBuilder(t.Length + item.Token.Length);
            sb.Append(t, copied, i - copied).Append(item.Token);
            added.Add(item);
            room--;
            i += matched;
            copied = i;
        }
        if (sb == null) return t;
        sb.Append(t, copied, t.Length - copied);
        return sb.ToString();
    }

    /// <summary>
    /// The game's linked item as (base item id, HQ), from AgentChatLog.LinkedItem's id and flags. The id may carry the
    /// game's kind offset (Chat 2 reads it that way: HQ items 1,000,000 up), or be the base id with the HQ flag (bit 1,
    /// ClientStructs' InventoryItem.ItemFlags); both are read. Collectables (500,000 up) and key items (2,000,000 up) are
    /// null: Prime Chat cannot build those links, so the placeholder stays for the game to fill in.
    /// </summary>
    public static (uint ItemId, bool Hq)? LinkedItem(uint rawId, byte flags)
    {
        if (rawId == 0) return null;
        if (rawId < 500_000) return (rawId, (flags & 1) != 0);
        if (rawId is >= 1_000_000 and < 2_000_000) return (rawId - 1_000_000, true);
        return null;
    }
}
