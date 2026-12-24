// Pure. See docs/dev/DESIGN.md §4.4.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PrimeChat.Core;

/// <summary>Where a plain (non-slash) line goes. Each maps to the game's own channel command.</summary>
public enum SendChannel : byte
{
    Say, Yell, Shout, Party, Alliance, FreeCompany, NoviceNetwork, PvPTeam,
    Ls1, Ls2, Ls3, Ls4, Ls5, Ls6, Ls7, Ls8,
    Cwls1, Cwls2, Cwls3, Cwls4, Cwls5, Cwls6, Cwls7, Cwls8,
    Tell, Emote, Echo,
}

public static class SendChannels
{
    /// <summary>Every send channel in picker order.</summary>
    public static IReadOnlyList<SendChannel> All { get; } = Array.AsReadOnly((SendChannel[])Enum.GetValues(typeof(SendChannel)));

    /// <summary>The game command used as prefix: "/s", "/y", "/sh", "/p", "/a", "/fc", "/n", "/pvpteam", "/l1".."/l8", "/cwl1".."/cwl8", "/t", "/em", "/e".</summary>
    public static string Prefix(SendChannel c)
    {
        if (c is >= SendChannel.Ls1 and <= SendChannel.Ls8) return LsPrefix[c - SendChannel.Ls1];
        if (c is >= SendChannel.Cwls1 and <= SendChannel.Cwls8) return CwlsPrefix[c - SendChannel.Cwls1];
        return c switch
        {
            SendChannel.Say => "/s",
            SendChannel.Yell => "/y",
            SendChannel.Shout => "/sh",
            SendChannel.Party => "/p",
            SendChannel.Alliance => "/a",
            SendChannel.FreeCompany => "/fc",
            SendChannel.NoviceNetwork => "/n",
            SendChannel.PvPTeam => "/pvpteam",
            SendChannel.Tell => "/t",
            SendChannel.Emote => "/em",
            SendChannel.Echo => "/e",
            _ => "/s",
        };
    }

    private static readonly string[] LsPrefix = { "/l1", "/l2", "/l3", "/l4", "/l5", "/l6", "/l7", "/l8" };
    private static readonly string[] CwlsPrefix = { "/cwl1", "/cwl2", "/cwl3", "/cwl4", "/cwl5", "/cwl6", "/cwl7", "/cwl8" };
    private static readonly string[] LsLabel = { "LS1", "LS2", "LS3", "LS4", "LS5", "LS6", "LS7", "LS8" };
    private static readonly string[] CwlsLabel = { "CWLS1", "CWLS2", "CWLS3", "CWLS4", "CWLS5", "CWLS6", "CWLS7", "CWLS8" };

    /// <summary>Label for the channel picker: "Say", "Party", "LS1", "CWLS1", "Tell", ...</summary>
    public static string Label(SendChannel c)
    {
        if (c is >= SendChannel.Ls1 and <= SendChannel.Ls8) return LsLabel[c - SendChannel.Ls1];
        if (c is >= SendChannel.Cwls1 and <= SendChannel.Cwls8) return CwlsLabel[c - SendChannel.Cwls1];
        return c switch
        {
            SendChannel.FreeCompany => "Free Company",
            SendChannel.NoviceNetwork => "Novice Network",
            SendChannel.PvPTeam => "PvP Team",
            _ => c.ToString(),
        };
    }

    // /dice has its own mode names. In particular Alliance is "al", not the chat prefix "/a".
    // https://na.finalfantasyxiv.com/lodestone/playguide/db/text_command/74e28154eb2/
    internal static string? DiceMode(SendChannel c) => c switch
    {
        SendChannel.Party => "p",
        SendChannel.Alliance => "al",
        SendChannel.FreeCompany => "fc",
        SendChannel.PvPTeam => "pvpteam",
        >= SendChannel.Ls1 and <= SendChannel.Cwls8 => Prefix(c)[1..],
        _ => null,
    };

    /// <summary>The incoming channel this send channel shows up as (for colouring the picker).</summary>
    public static ChatChannel ToChatChannel(SendChannel c)
    {
        if (c is >= SendChannel.Ls1 and <= SendChannel.Ls8) return (ChatChannel)((ushort)ChatChannel.Ls1 + (c - SendChannel.Ls1));
        if (c == SendChannel.Cwls1) return ChatChannel.CrossLinkShell1;
        if (c is >= SendChannel.Cwls2 and <= SendChannel.Cwls8) return (ChatChannel)((ushort)ChatChannel.CrossLinkShell2 + (c - SendChannel.Cwls2));
        return c switch
        {
            SendChannel.Say => ChatChannel.Say,
            SendChannel.Yell => ChatChannel.Yell,
            SendChannel.Shout => ChatChannel.Shout,
            SendChannel.Party => ChatChannel.Party,
            SendChannel.Alliance => ChatChannel.Alliance,
            SendChannel.FreeCompany => ChatChannel.FreeCompany,
            SendChannel.NoviceNetwork => ChatChannel.NoviceNetwork,
            SendChannel.PvPTeam => ChatChannel.PvPTeam,
            SendChannel.Tell => ChatChannel.TellOutgoing,
            SendChannel.Emote => ChatChannel.CustomEmote,
            SendChannel.Echo => ChatChannel.Echo,
            _ => ChatChannel.Say,
        };
    }

    /// <summary>
    /// The natural reply channel for a received message (Party -> Party, Ls3 -> Ls3, TellIncoming -> Tell, ...),
    /// null for channels you cannot talk in (system, combat, loot...).
    /// </summary>
    public static SendChannel? FromIncoming(ChatChannel c)
    {
        var v = (ushort)c;
        if (v is >= 16 and <= 23) return (SendChannel)((int)SendChannel.Ls1 + v - 16);
        if (c == ChatChannel.CrossLinkShell1) return SendChannel.Cwls1;
        if (v is >= 101 and <= 107) return (SendChannel)((int)SendChannel.Cwls2 + v - 101);
        return c switch
        {
            ChatChannel.Say => SendChannel.Say,
            ChatChannel.Yell => SendChannel.Yell,
            ChatChannel.Shout => SendChannel.Shout,
            ChatChannel.Party or ChatChannel.CrossParty => SendChannel.Party,
            ChatChannel.Alliance => SendChannel.Alliance,
            ChatChannel.FreeCompany => SendChannel.FreeCompany,
            ChatChannel.NoviceNetwork => SendChannel.NoviceNetwork,
            ChatChannel.PvPTeam => SendChannel.PvPTeam,
            ChatChannel.TellIncoming or ChatChannel.TellOutgoing or ChatChannel.GmTell => SendChannel.Tell,
            ChatChannel.CustomEmote => SendChannel.Emote,
            _ => null,
        };
    }
}

public enum SendRejectReason : byte
{
    None = 0,
    Empty,
    /// <summary>More than OutgoingBuilder.MaxBytes UTF-8 bytes (text plus encoded links).</summary>
    TooLong,
    /// <summary>Contains a control character (&lt; 0x20, 0x7F) or a line break: the game would mangle it, so we refuse.</summary>
    InvalidCharacters,
    /// <summary>SendChannel.Tell with no "Name@World" target and the text is not a slash command.</summary>
    NoTellTarget,
    UnsupportedDiceChannel,
    AmbiguousLink,
    InvalidChannel,
}

/// <summary>An item the player chose to link ("Link in chat"); Token is the exact text placed in the input box, e.g. "[Iron Ingot]".</summary>
public sealed record PendingItemLink(string Token, uint ItemId, bool Hq, string DisplayName, bool Collectible = false)
{
    public static PendingItemLink? FromRow(uint id, string name, bool hq, bool collectible, bool canBeHq,
        bool canBeCollectible, bool alwaysCollectible)
    {
        if (id == 0 || id is >= 500_000 and < 2_000_000 || string.IsNullOrWhiteSpace(name)) return null;
        if (id >= 2_000_000 && (hq || collectible)) return null;
        if (hq && (!canBeHq || collectible)) return null;
        if (collectible ? !(canBeCollectible || alwaysCollectible) : alwaysCollectible) return null;
        var suffix = hq ? " \uE03C" : collectible ? " \uE03D" : "";
        return new("[" + name + suffix + "]", id, hq, name, collectible);
    }
}

/// <summary>An auto-translate phrase chosen from Tab completion; Token is the bracketed text in the input box.</summary>
public sealed record PendingAutoTranslate(string Token, uint Group, uint Key, string DisplayText);

/// <summary>A piece of an outgoing line: plain text, an item link, or an auto-translate payload.</summary>
public readonly record struct OutgoingPart(string Text, PendingItemLink? Item, PendingAutoTranslate? AutoTranslate = null);

/// <summary>The result of validating what the player typed. Parts is empty when Reject != None.</summary>
public sealed record OutgoingLine(SendRejectReason Reject, IReadOnlyList<OutgoingPart> Parts, string PreviewText)
{
    public MapPin? Pin { get; init; }
    public bool Ok => Reject == SendRejectReason.None;
    public bool HasItemLinks { get { foreach (var p in Parts) if (p.Item != null) return true; return false; } }
    public bool HasPayloads { get { foreach (var p in Parts) if (p.Item != null || p.AutoTranslate != null) return true; return false; } }

    /// <summary>Short player-facing explanation of Reject ("" when Ok).</summary>
    public string RejectMessage => OutgoingBuilder.Describe(Reject);
}

/// <summary>
/// Builds exactly what will be sent. Rules (A implements, tests cover):
///  - typed is trimmed at both ends (whitespace only). Empty after trimming -> Empty.
///  - Any control char (&lt; 0x20, 0x7F..0x9F), a Unicode line/paragraph separator, or a broken surrogate pair anywhere
///    in typed (or in the tell target) -> InvalidCharacters (never "fixed up": we never send something different).
///  - Slash commands pass through except for /dice without a mode, which uses the selected group.
///    Leading whitespace before "/" sends as plain text. Item tokens still convert.
///  - otherwise the line is: Prefix(channel) + " " + typed; for Tell: "/t " + tellTarget + " " + typed (NoTellTarget if null/blank).
///  - Each PendingItemLink whose Token occurs in the text: its FIRST occurrence becomes an item part; later
///    occurrences and tokens without a pending link stay plain text. (Two pending links with the same token claim
///    the first and second occurrence.) Tokens are only searched in what the player typed, never in the prefix.
///  - Byte length: UTF-8 of all text parts + ItemLinkByteCost per item part must be &lt;= MaxBytes, else TooLong.
///  - PreviewText = the line as plain text with item tokens left as typed (shown in the UI and used for input history).
/// Never throws.
/// </summary>
public static class OutgoingBuilder
{
    /// <summary>The game's chat input limit (bytes). Never exceed: oversized lines are refused, not truncated.</summary>
    public const int MaxBytes = 500;

    /// <summary>Conservative byte cost of one encoded item-link payload (link start + colours + name + terminator).</summary>
    public const int ItemLinkByteCost = 80;

    /// <summary>Conservative byte cost of one encoded auto-translate payload.</summary>
    public const int AutoTranslateByteCost = 16;

    /// <summary>
    /// The one way a line the player typed becomes an OutgoingLine, for the in-game input and the companion window alike:
    /// the visible address must already contain a world, including for a local tell.
    /// </summary>
    public static OutgoingLine Prepare(string typed, SendChannel channel, string? tellTarget, IReadOnlyList<PendingItemLink>? links,
                                       Func<string, string?>? knownWorld, string? localWorld,
                                       IReadOnlyList<PendingAutoTranslate>? autoTranslates = null)
    {
        typed = Complete(typed, channel, tellTarget, out var target);
        return Build(typed, channel, target, links, out _, autoTranslates);
    }

    /// <summary>
    /// UTF-8 bytes the game would get for this typed line, counted exactly as <see cref="Prepare"/> counts them (channel
    /// prefix or "/t First Last@World", trimmed text, ItemLinkByteCost per item link), for a live "123/500" counter.
    /// Counted even when the line is over the limit; 0 when there is nothing to send yet. Never throws.
    /// </summary>
    public static int PreparedBytes(string typed, SendChannel channel, string? tellTarget, IReadOnlyList<PendingItemLink>? links,
                                    Func<string, string?>? knownWorld, string? localWorld,
                                    IReadOnlyList<PendingAutoTranslate>? autoTranslates = null)
    {
        try
        {
            typed = Complete(typed, channel, tellTarget, out var target);
            Build(typed, channel, target, links, out var bytes, autoTranslates);
            return bytes;
        }
        catch (Exception) { return 0; }
    }

    private static string Complete(string? typed, SendChannel channel, string? tellTarget, out string? target)
    {
        typed ??= "";
        // A suggestion is never authority to send. The visible address must already be complete.
        target = channel == SendChannel.Tell ? (tellTarget ?? "").Trim() : null;
        if (typed.StartsWith('/')) typed = MeToEmote(typed, channel);
        return typed;
    }

    /// <summary>
    /// The game's own subcommand words of /me (TextCommand 424, the "Me" emote, Emote 23): "motion" (English and Japanese
    /// clients), "bw" (German), "animation" (French). "/me" alone or with one of them is the game's Me emote.
    /// </summary>
    private static readonly string[] MeSubcommands = { "motion", "bw", "animation" };

    internal static bool IsMeAction(string? typed)
    {
        if (typed == null || typed.Length <= 3 || !typed.StartsWith("/me", StringComparison.OrdinalIgnoreCase)
            || !char.IsWhiteSpace(typed[3])) return false;
        var rest = typed.AsSpan(3).Trim();
        if (rest.IsEmpty) return false;
        foreach (var word in MeSubcommands)
            if (rest.Equals(word, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    internal static int CommandEnd(string text)
    {
        var end = 0;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        return end;
    }

    internal static bool IsImplicitDice(ReadOnlySpan<char> command, ReadOnlySpan<char> arguments)
    {
        if (!command.Equals("/dice", StringComparison.OrdinalIgnoreCase)
            && !command.Equals("/dé", StringComparison.OrdinalIgnoreCase)
            && !command.Equals("/zufall", StringComparison.OrdinalIgnoreCase)) return false;
        var args = arguments.Trim();
        return args.IsEmpty || !args.ContainsAnyExceptInRange('0', '9');
    }

    /// <summary>
    /// 2026-12-11 (the owner: "/me do: character name (insert text after /me)"). "/me text" becomes an action in the
    /// conversation it was typed in. In say, shout and yell it is sent as the game's custom emote "/em text" (only the
    /// command word changes). In a tell, party, alliance, FC, linkshell, other group channel or echo it is sent on that channel
    /// as "*text*", which Prime Chat draws as an action line in RP mode and other players read as the usual role-play form, so the
    /// words never leave that conversation. "/me" alone, or with the game's own subcommand ("/me motion"), is the game's
    /// Me emote and goes to the game untouched. "/me" must be the whole first word ("/meow" is left alone). Any case.
    /// </summary>
    public static string MeToEmote(string typed, SendChannel channel = SendChannel.Say)
    {
        if (!IsMeAction(typed)) return typed ?? "";
        var rest = typed.Substring(3).Trim();
        if (channel is SendChannel.Say or SendChannel.Shout or SendChannel.Yell or SendChannel.Emote)
            return "/em" + typed.Substring(3);
        return "*" + rest + "*"; // stays in this conversation: Build adds the channel or "/t" and the partner
    }

    public static OutgoingLine Build(string typed, SendChannel channel, string? tellTarget, IReadOnlyList<PendingItemLink>? links,
                                     IReadOnlyList<PendingAutoTranslate>? autoTranslates = null)
        => Build(typed, channel, tellTarget, links, out _, autoTranslates);

    private static OutgoingLine Build(string typed, SendChannel channel, string? tellTarget, IReadOnlyList<PendingItemLink>? links, out int bytes,
                                      IReadOnlyList<PendingAutoTranslate>? autoTranslates = null)
    {
        bytes = 0;
        var raw = typed ?? "";
        var t = raw.Trim();
        if (t.Length == 0) return Reject(SendRejectReason.Empty, "");
        if (!Enum.IsDefined(channel)) return Reject(SendRejectReason.InvalidChannel, t);
        if (HasInvalidChars(raw)) return Reject(SendRejectReason.InvalidCharacters, t);

        string line;
        int bodyStart;
        if (raw[0] == '/')
        {
            line = t;
            bodyStart = 0;
            // A bare roll uses vanilla's last channel, which can differ from this tab.
            // Add a mode only to /dice and /dice <limit>. Leave explicit destinations alone.
            var end = CommandEnd(t);
            if (TellTarget.IsCommand(t[..end]) && !TellTarget.TryReadCommand(t, out _))
                return Reject(SendRejectReason.NoTellTarget, t);
            if (IsImplicitDice(t.AsSpan(0, end), t.AsSpan(end)))
            {
                var mode = SendChannels.DiceMode(channel);
                if (mode == null) return Reject(SendRejectReason.UnsupportedDiceChannel, t);
                var limit = t.AsSpan(end).TrimStart();
                line = limit.IsEmpty ? $"/dice {mode}" : $"/dice {mode} {limit}";
                bodyStart = line.Length;
            }
        }
        else if (channel == SendChannel.Tell)
        {
            var target = (tellTarget ?? "").Trim();
            if (target.Length == 0) return Reject(SendRejectReason.NoTellTarget, t);
            if (HasInvalidChars(target)) return Reject(SendRejectReason.InvalidCharacters, t);
            if (!TellTarget.IsQualified(target)) return Reject(SendRejectReason.NoTellTarget, t);
            line = "/t " + target + " " + t;
            bodyStart = line.Length - t.Length;
        }
        else
        {
            line = SendChannels.Prefix(channel) + " " + t;
            bodyStart = line.Length - t.Length;
        }

        // Identical labels can denote distinct objects. An edit can reorder or remove an occurrence.
        // Never guess which of two different targets survived.
        if (Conflicting(links, static x => x.Token, line) || Conflicting(autoTranslates, static x => x.Token, line))
            return Reject(SendRejectReason.AmbiguousLink, line);

        // Claim item tokens and auto-translate tokens (first free occurrence per pending entry).
        List<(int Start, int Length, PendingItemLink? Link, PendingAutoTranslate? At)>? claims = null;
        if (links != null)
        {
            foreach (var l in links)
            {
                if (l == null || string.IsNullOrEmpty(l.Token)) continue;
                ClaimToken(line, bodyStart, l.Token, l, null, ref claims);
            }
        }
        if (autoTranslates != null)
        {
            foreach (var at in autoTranslates)
            {
                if (at == null || string.IsNullOrEmpty(at.Token)) continue;
                ClaimToken(line, bodyStart, at.Token, null, at, ref claims);
            }
        }

        var parts = new List<OutgoingPart>();
        if (claims == null)
        {
            parts.Add(new OutgoingPart(line, null));
            bytes = Encoding.UTF8.GetByteCount(line);
        }
        else
        {
            claims.Sort((a, b) => a.Start.CompareTo(b.Start));
            var pos = 0;
            foreach (var c in claims)
            {
                if (c.Start > pos)
                {
                    var text = line.Substring(pos, c.Start - pos);
                    parts.Add(new OutgoingPart(text, null));
                    bytes += Encoding.UTF8.GetByteCount(text);
                }
                if (c.Link != null)
                {
                    parts.Add(new OutgoingPart(c.Link.Token, c.Link));
                    bytes += ItemLinkByteCost;
                }
                else if (c.At != null)
                {
                    parts.Add(new OutgoingPart(c.At.Token, null, c.At));
                    bytes += AutoTranslateByteCost;
                }
                pos = c.Start + c.Length;
            }
            if (pos < line.Length)
            {
                var text = line.Substring(pos);
                parts.Add(new OutgoingPart(text, null));
                bytes += Encoding.UTF8.GetByteCount(text);
            }
        }

        if (bytes > MaxBytes) return Reject(SendRejectReason.TooLong, line);
        return new OutgoingLine(SendRejectReason.None, parts, line);
    }

    private static bool Conflicting<T>(IReadOnlyList<T>? entries, Func<T, string> token, string line) where T : class
    {
        if (entries == null || entries.Count < 2) return false;
        var seen = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            if (e == null || string.IsNullOrEmpty(token(e))) continue;
            if (!seen.TryAdd(token(e), e) && !e.Equals(seen[token(e)]) && line.Contains(token(e), StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static void ClaimToken(string line, int bodyStart, string token, PendingItemLink? link, PendingAutoTranslate? at,
                                   ref List<(int Start, int Length, PendingItemLink? Link, PendingAutoTranslate? At)>? claims)
    {
        var from = bodyStart;
        while (from <= line.Length - token.Length)
        {
            var atIdx = line.IndexOf(token, from, StringComparison.Ordinal);
            if (atIdx < 0) break;
            if (!Overlaps(claims, atIdx, token.Length))
            {
                (claims ??= new()).Add((atIdx, token.Length, link, at));
                break;
            }
            from = atIdx + 1;
        }
    }

    /// <summary>Bytes the line would use (text UTF-8 + payload costs), for a live "123/500" counter. Never throws.</summary>
    public static int ByteCount(OutgoingLine line)
    {
        var n = 0;
        if (line?.Parts == null) return 0;
        foreach (var p in line.Parts)
            n += p.Item != null ? ItemLinkByteCost : p.AutoTranslate != null ? AutoTranslateByteCost : Encoding.UTF8.GetByteCount(p.Text ?? "");
        return n;
    }

    /// <summary>Short player-facing text for a reject reason ("" for None).</summary>
    public static string Describe(SendRejectReason r) => r switch
    {
        SendRejectReason.None => "",
        SendRejectReason.InvalidChannel => "Choose a valid channel. Your draft is unchanged.",
        SendRejectReason.AmbiguousLink => "Two different links have the same label. Remove both and insert one at a time.",
        SendRejectReason.UnsupportedDiceChannel => "This channel doesn't support /dice. Choose a group channel or type a destination such as /dice p 20. Nothing was sent.",
        SendRejectReason.Empty => "Nothing to send.",
        SendRejectReason.TooLong => "Too long for the game's chat (500 bytes). Nothing was sent.",
        SendRejectReason.InvalidCharacters => "The text contains a line break or control character. Nothing was sent.",
        SendRejectReason.NoTellTarget => "Who should get the tell? Enter \"First Last@World\".",
        _ => "Not sent.",
    };

    private static bool Overlaps(List<(int Start, int Length, PendingItemLink? Link, PendingAutoTranslate? At)>? claims, int start, int length)
    {
        if (claims == null) return false;
        foreach (var c in claims)
            if (start < c.Start + c.Length && c.Start < start + length) return true;
        return false;
    }

    private static OutgoingLine Reject(SendRejectReason r, string preview) => new(r, Array.Empty<OutgoingPart>(), preview);

    private static bool HasInvalidChars(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c < 0x20 || (c >= 0x7F && c <= 0x9F) || c == (char)0x2028 || c == (char)0x2029) return true;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return true;
                i++;
            }
            else if (char.IsLowSurrogate(c)) return true;
        }
        return false;
    }
}

/// <summary>Tell target helpers. Pure string work; world names are passed in by the bridge.</summary>
public static class TellTarget
{
    /// <summary>"Name Surname@World" (no spaces around @). Missing worlds are for display only.</summary>
    public static string Format(string playerName, string worldName) =>
        string.IsNullOrEmpty(worldName) ? playerName ?? "" : (playerName ?? "") + "@" + worldName;

    /// <summary>True when a and b refer to the same player ("First Last" or "First Last@World"): names match
    /// case-insensitively, and worlds must match, including missing worlds. Never throws.</summary>
    public static bool SamePerson(string? a, string? b)
    {
        static (string Name, string World) Split(string? s)
        {
            var t = (s ?? "").Trim();
            var at = t.IndexOf('@');
            return at < 0 ? (t, "") : (t.Substring(0, at).Trim(), t.Substring(at + 1).Trim());
        }
        var (an, aw) = Split(a);
        var (bn, bw) = Split(b);
        if (an.Length == 0 || !string.Equals(an, bn, StringComparison.OrdinalIgnoreCase)) return false;
        return string.Equals(aw, bw, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsQualified(string? text) =>
        TryParse(text, out var name, out var world) && world.Length != 0 && text == Format(name, world);

    // Keep an explicit world, including the current world. Missing data stays unresolved.
    public static string FromNative(string name, uint worldId, Func<uint, string> lookup)
    {
        if (name.Contains('@') || worldId == 0) return name;
        return Format(name, lookup(worldId));
    }

    public static bool IsCommand(string command) =>
        command.Equals("/t", StringComparison.OrdinalIgnoreCase) || command.Equals("/tell", StringComparison.OrdinalIgnoreCase);

    public static bool TryReadCommand(string text, out string address)
    {
        address = "";
        Match match;
        try { match = TellCommandRegex.Match(text); }
        catch (RegexMatchTimeoutException) { return false; }
        if (!match.Success || !IsQualified(match.Groups[2].Value)) return false;
        address = match.Groups[2].Value;
        return true;
    }

    private static readonly Regex TellCommandRegex = new(
        @"^(/(?:t|tell)\s+)(\S+ \S+)(\s.*)?$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(50));

    /// <summary>
    /// Splits "Name Surname@World" (world optional). False if the name is not two words of letters/'/- (each word
    /// 2-15 characters, starting with a letter) or the world is not letters only. Never throws.
    /// </summary>
    public static bool TryParse(string? text, out string playerName, out string worldName)
    {
        playerName = ""; worldName = "";
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        var at = s.IndexOf('@');
        string name, world;
        if (at < 0) { name = s; world = ""; }
        else
        {
            if (s.IndexOf('@', at + 1) >= 0) return false;
            name = s.Substring(0, at).Trim();
            world = s.Substring(at + 1).Trim();
            if (world.Length == 0) return false;
        }

        var words = name.Split(' ');
        if (words.Length != 2) return false;
        foreach (var w in words)
        {
            if (w.Length < 2 || w.Length > 15 || !char.IsLetter(w[0])) return false;
            foreach (var c in w)
                if (!char.IsLetter(c) && c != '\'' && c != '-') return false;
        }
        foreach (var c in world)
            if (!char.IsLetter(c)) return false;

        playerName = words[0] + " " + words[1];
        worldName = world;
        return true;
    }
}

/// <summary>
/// Up/Down recall of lines the player sent (PreviewText), newest last, capped. Pure, per window.
/// Up from a fresh line saves the draft; Down past the newest restores it. Duplicate consecutive entries are not added.
/// Not thread-safe (UI thread only). Never throws.
/// </summary>
public sealed class InputHistory
{
    private sealed record Entry(string Text, PendingItemLink[] Items, PendingAutoTranslate[] Phrases);
    private readonly List<Entry> entries = new();
    private int cursor = -1;   // -1 = editing the draft; else index into entries
    private Entry? draft;
    private Entry? recalled;

    public InputHistory(int capacity = 100) { Capacity = Math.Max(1, capacity); }
    public int Capacity { get; private set; }
    public int Count => entries.Count;

    /// <summary>True while Up/Down is showing a recalled line (not the draft).</summary>
    public bool IsBrowsing => cursor >= 0;

    public void Resize(int capacity)
    {
        Capacity = Math.Max(1, capacity);
        if (entries.Count > Capacity) entries.RemoveRange(0, entries.Count - Capacity);
        ResetCursor();
    }

    public void Add(string line, IEnumerable<PendingItemLink>? items = null, IEnumerable<PendingAutoTranslate>? phrases = null)
    {
        if (string.IsNullOrWhiteSpace(line)) { ResetCursor(); return; }
        var entry = new Entry(line, items?.ToArray() ?? [], phrases?.ToArray() ?? []);
        if (entries.Count == 0 || entries[^1].Text != line ||
            !entries[^1].Items.SequenceEqual(entry.Items) || !entries[^1].Phrases.SequenceEqual(entry.Phrases))
        {
            entries.Add(entry);
            if (entries.Count > Capacity) entries.RemoveRange(0, entries.Count - Capacity);
        }
        ResetCursor();
    }

    public void RestoreLinks(List<PendingItemLink> items, List<PendingAutoTranslate> phrases)
    {
        items.Clear();
        phrases.Clear();
        if (recalled == null) return;
        items.AddRange(recalled.Items);
        phrases.AddRange(recalled.Phrases);
    }

    /// <summary>Returns the text to show after pressing Up (older), or null if there is nothing older.</summary>
    public string? Older(string currentDraft, IEnumerable<PendingItemLink>? items = null, IEnumerable<PendingAutoTranslate>? phrases = null)
    {
        if (entries.Count == 0) return null;
        if (cursor < 0)
        {
            draft = new Entry(currentDraft ?? "", items?.ToArray() ?? [], phrases?.ToArray() ?? []);
            cursor = entries.Count - 1;
            return (recalled = entries[cursor]).Text;
        }
        if (cursor == 0) return null;
        cursor--;
        return (recalled = entries[cursor]).Text;
    }

    /// <summary>Returns the text to show after pressing Down (newer / the saved draft), or null if already at the draft.</summary>
    public string? Newer()
    {
        if (cursor < 0) return null;
        if (cursor < entries.Count - 1)
        {
            cursor++;
            return (recalled = entries[cursor]).Text;
        }
        cursor = -1;
        recalled = draft;
        draft = null;
        return recalled?.Text;
    }

    /// <summary>Called after a send or when the player edits the text: navigation restarts from the newest.</summary>
    public void ResetCursor()
    {
        cursor = -1;
        draft = recalled = null;
    }

    public IReadOnlyList<string> Snapshot() => entries.Select(x => x.Text).ToArray();
}
