// Pure: no Dalamud / ImGui types in this folder.
// Roleplay text parsing (dialogue quotes, OOC muting), per-speaker palettes,
// safe manual post splitting, scene partner tracking, and local scene log export.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PrimeChat.Core;

public enum RpSpanKind : byte
{
    Normal = 0,
    Quote = 1,
    Ooc = 2,
}

public readonly record struct RpSpan(int Start, int Length, RpSpanKind Kind);

/// <summary>Zero-regex linear parser for RP narration, spoken "dialogue quotes", and (( OOC )) / [[ OOC ]] / [OOC] blocks.</summary>
public static class RpTextParser
{
    public static void Split(string text, List<RpSpan> into)
    {
        into.Clear();
        if (string.IsNullOrEmpty(text)) return;

        var n = text.Length;
        var ws = 0;
        while (ws < n && char.IsWhiteSpace(text[ws])) ws++;
        if (ws < n && StartsWithOocPrefix(text, ws))
        {
            into.Add(new RpSpan(0, n, RpSpanKind.Ooc));
            return;
        }

        var i = 0;
        var normalStart = 0;
        void FlushNormal(int end)
        {
            if (end > normalStart) AddCoalesced(into, normalStart, end - normalStart, RpSpanKind.Normal);
            normalStart = end;
        }

        while (i < n)
        {
            var c = text[i];

            // Inline OOC: (( ... )) or [[ ... ]]
            if ((c == '(' && i + 1 < n && text[i + 1] == '(') || (c == '[' && i + 1 < n && text[i + 1] == '['))
            {
                var closeCh = c == '(' ? ')' : ']';
                var closeIdx = FindDoubleClose(text, i + 2, closeCh);
                var end = closeIdx >= 0 ? closeIdx + 2 : n;
                FlushNormal(i);
                AddCoalesced(into, i, end - i, RpSpanKind.Ooc);
                i = end;
                normalStart = i;
                continue;
            }

            // Spoken dialogue quotes: "..." or “...”
            if (c == '"' || c == '\u201C')
            {
                var closeIdx = FindClosingQuote(text, i + 1, c);
                if (closeIdx > i)
                {
                    FlushNormal(i);
                    var end = closeIdx + 1;
                    AddCoalesced(into, i, end - i, RpSpanKind.Quote);
                    i = end;
                    normalStart = i;
                    continue;
                }
                // Unclosed quote with >= 2 chars remaining (still highlight dialogue to end)
                if (n - (i + 1) >= 2)
                {
                    FlushNormal(i);
                    AddCoalesced(into, i, n - i, RpSpanKind.Quote);
                    i = n;
                    normalStart = n;
                    break;
                }
            }

            i++;
        }

        FlushNormal(n);
    }

    private static bool StartsWithOocPrefix(string text, int start)
    {
        if (text.AsSpan(start).StartsWith("[OOC]", StringComparison.OrdinalIgnoreCase)) return true;
        if (text.AsSpan(start).StartsWith("(OOC)", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static int FindDoubleClose(string text, int from, char closeCh)
    {
        for (var j = from; j + 1 < text.Length; j++)
        {
            if (text[j] == closeCh && text[j + 1] == closeCh) return j;
        }
        return -1;
    }

    private static int FindClosingQuote(string text, int from, char openCh)
    {
        var closeAlt = openCh == '\u201C' ? '\u201D' : '"';
        for (var j = from; j < text.Length; j++)
        {
            var ch = text[j];
            if (ch == '"' || ch == closeAlt) return j;
        }
        return -1;
    }

    private static void AddCoalesced(List<RpSpan> into, int start, int length, RpSpanKind kind)
    {
        if (length <= 0) return;
        if (into.Count > 0 && into[^1].Kind == kind && into[^1].Start + into[^1].Length == start)
        {
            var prev = into[^1];
            into[^1] = new RpSpan(prev.Start, prev.Length + length, kind);
        }
        else
        {
            into.Add(new RpSpan(start, length, kind));
        }
    }

    public static bool IsPureOoc(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var spans = new List<RpSpan>(4);
        Split(text, spans);
        var hasOoc = false;
        foreach (var s in spans)
        {
            if (s.Kind == RpSpanKind.Ooc)
            {
                hasOoc = true;
                continue;
            }
            if (!text.AsSpan(s.Start, s.Length).IsWhiteSpace()) return false;
        }
        return hasOoc;
    }

    /// <summary>Toggles outer "(( ... ))" OOC brackets around a draft in the local composer.</summary>
    public static string ToggleOocWrap(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return "((  ))";
        if (t.StartsWith("((", StringComparison.Ordinal) && t.EndsWith("))", StringComparison.Ordinal) && t.Length >= 4)
            return t.Substring(2, t.Length - 4).Trim();
        return "(( " + t + " ))";
    }

    public static bool IsRpProseChannel(ChatChannel ch)
    {
        var v = (ushort)ch;
        if (v is >= 16 and <= 23) return true; // Ls1..Ls8
        if (v == 37 || v is >= 101 and <= 107) return true; // Cwls1..Cwls8
        return ch is ChatChannel.Say or ChatChannel.CustomEmote or ChatChannel.Yell or ChatChannel.Shout
            or ChatChannel.Party or ChatChannel.CrossParty or ChatChannel.TellIncoming or ChatChannel.TellOutgoing
            or ChatChannel.FreeCompany or ChatChannel.GmTell;
    }
}

/// <summary>Deterministic harmonious per-character colour palette for Storybook mode.</summary>
public static class RpSpeakerPalette
{
    private static readonly uint[] DarkCasualPalette =
    {
        0xF3C48AFF, // warm amber
        0xF2A7C3FF, // rose quartz
        0x95DDB2FF, // sage
        0x9DC8FAFF, // sky periwinkle
        0xC9B2FAFF, // lavender
        0xF6A692FF, // coral
        0x84D9D2FF, // teal mist
        0xE9DC8BFF, // champagne
        0xE2AEF5FF, // lilac blush
        0xF8BE95FF, // apricot
    };

    private static readonly uint[] DarkFormalPalette =
    {
        0xE7C675FF, // antique gold
        0x93C5FDFF, // royal sapphire
        0x86EFACFF, // courtly emerald
        0xF59E9EFF, // crimson velvet
        0xD8B4FEFF, // regal amethyst
        0xFDE047FF, // gilded champagne
        0x67E8F9FF, // sharlayan azure
        0xFCA5A5FF, // brocade ruby
        0xFDBA74FF, // ambercrest
        0xC4B5FDFF, // dusk violet
    };

    private static readonly uint[] DarkRomanticPalette =
    {
        0xF5A8C0FF, // blush rose
        0xF7C49EFF, // champagne silk
        0xE5B4FAFF, // candlelit orchid
        0xFA9FA7FF, // warm petal coral
        0xFAD5B8FF, // soft peach glow
        0xD4B8FCFF, // midnight lavender
        0xF9B8D8FF, // pink pearl
        0xF2AE95FF, // rosewood ember
        0xE295C8FF, // velvet mauve
        0xF6D39BFF, // honeyed amber
    };

    private static readonly uint[] LightCasualPalette =
    {
        0x9A3412FF, // burnt sienna
        0x86198FFF, // plum
        0x166534FF, // forest
        0x1D4ED8FF, // sapphire
        0x4338CAFF, // indigo
        0x9F1239FF, // crimson
        0x115E59FF, // pine teal
        0x854D0EFF, // ochre
        0x6B21A8FF, // mulberry
        0x0369A1FF, // slate blue
    };

    private static readonly uint[] LightFormalPalette =
    {
        0x78350FFF, // walnut ink
        0x1E3A8AFF, // deep navy
        0x14532DFF, // evergreen
        0x7F1D1DFF, // garnet
        0x581C87FF, // imperial purple
        0x713F12FF, // bronze ink
        0x0F766EFF, // viridian
        0x881337FF, // claret
        0x312E81FF, // midnight ink
        0x0C4A6EFF, // prussian blue
    };

    private static readonly uint[] LightRomanticPalette =
    {
        0x9F1239FF, // deep rosewood
        0x86198FFF, // velvet plum
        0x9D174DFF, // mulberry wine
        0x9A3412FF, // warm copper rose
        0x6B21A8FF, // twilight orchid
        0xBE123CFF, // ruby petal
        0x7C2D12FF, // spiced mahogany
        0x701A75FF, // midnight wine
        0x881337FF, // burgundy silk
        0xA21CAFFF, // orchid ink
    };

    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var trimmed = name.Trim();
        var at = trimmed.IndexOf('@');
        return (at >= 0 ? trimmed.Substring(0, at) : trimmed).Trim();
    }

    public static uint ColorRgbaFor(string? senderName, bool isLight) => ColorRgbaFor(senderName, isLight, RpStyle.Casual);

    public static uint ColorRgbaFor(string? senderName, bool isLight, RpStyle style)
    {
        var norm = NormalizeName(senderName);
        if (norm.Length == 0) return isLight ? 0x18181BFF : 0xF3F4F6FF;

        uint hash = 2166136261u;
        for (var i = 0; i < norm.Length; i++)
        {
            var c = char.ToUpperInvariant(norm[i]);
            hash ^= (byte)(c & 0xFF);
            hash *= 16777619u;
            if (c > 0xFF)
            {
                hash ^= (byte)(c >> 8);
                hash *= 16777619u;
            }
        }
        var pal = (style, isLight) switch
        {
            (RpStyle.Formal, true) => LightFormalPalette,
            (RpStyle.Formal, false) => DarkFormalPalette,
            (RpStyle.Romantic, true) => LightRomanticPalette,
            (RpStyle.Romantic, false) => DarkRomanticPalette,
            (_, true) => LightCasualPalette,
            _ => DarkCasualPalette,
        };
        return pal[hash % (uint)pal.Length];
    }
}

/// <summary>Splits an oversize RP post cleanly at sentence/word boundaries within UTF-8 byte limits. Never sends anything.</summary>
public static class RpPostSplitter
{
    public static bool TrySplit(string? text, int maxUtf8Bytes, out string firstPart, out string remainder)
    {
        text ??= "";
        if (maxUtf8Bytes < 16 || Encoding.UTF8.GetByteCount(text) <= maxUtf8Bytes)
        {
            firstPart = text;
            remainder = "";
            return false;
        }

        // Largest char index whose UTF-8 slice fits within maxUtf8Bytes (never splitting surrogate pairs).
        var limit = 0;
        var bytes = 0;
        while (limit < text.Length)
        {
            var step = char.IsHighSurrogate(text[limit]) && limit + 1 < text.Length ? 2 : 1;
            var charBytes = Encoding.UTF8.GetByteCount(text.AsSpan(limit, step));
            if (bytes + charBytes > maxUtf8Bytes) break;
            bytes += charBytes;
            limit += step;
        }

        if (limit <= 0)
        {
            firstPart = text;
            remainder = "";
            return false;
        }

        var splitAt = -1;

        // 1. Prefer last sentence-ending punctuation before whitespace in the back half of the allowed slice.
        var minSentenceIdx = Math.Max(1, limit / 2);
        for (var i = limit - 1; i >= minSentenceIdx; i--)
        {
            if (i + 1 >= text.Length || !char.IsWhiteSpace(text[i + 1])) continue;
            var ch = text[i];
            if (ch is '.' or '!' or '?')
            {
                splitAt = i + 1;
                break;
            }
            if ((ch is '"' or '\u201D') && i > 0 && text[i - 1] is '.' or '!' or '?')
            {
                splitAt = i + 1;
                break;
            }
        }

        // 2. Fallback: last whitespace boundary in the back three-quarters.
        if (splitAt < 0)
        {
            var minWordIdx = Math.Max(1, limit / 4);
            for (var i = limit; i >= minWordIdx; i--)
            {
                if (i < text.Length && char.IsWhiteSpace(text[i]))
                {
                    splitAt = i;
                    break;
                }
            }
        }

        // 3. Hard fallback at rune-safe UTF-8 byte boundary.
        if (splitAt < 0) splitAt = limit;

        firstPart = text.Substring(0, splitAt).TrimEnd();
        remainder = text.Substring(splitAt).TrimStart();
        if (firstPart.Length == 0 || remainder.Length == 0)
        {
            firstPart = text.Substring(0, limit);
            remainder = text.Substring(limit);
        }
        return firstPart.Length > 0 && remainder.Length > 0 && Encoding.UTF8.GetByteCount(firstPart) <= maxUtf8Bytes;
    }
}

/// <summary>Session-only RP scene partner tracker & "Scene Only" feed filter.</summary>
public sealed class RpSceneTracker
{
    public const int MaxPartners = 24;

    private readonly List<string> partners = new();
    private readonly HashSet<string> set = new(StringComparer.OrdinalIgnoreCase);

    public int Count => partners.Count;
    public bool FocusOnly { get; private set; }
    public int Version { get; private set; }
    public IReadOnlyList<string> Partners => partners;

    public bool IsPinned(string? senderName)
    {
        var norm = RpSpeakerPalette.NormalizeName(senderName);
        return norm.Length > 0 && set.Contains(norm);
    }

    /// <summary>Pins or unpins senderName. Returns true when pinned, false when unpinned.</summary>
    public bool TogglePin(string? senderName)
    {
        var norm = RpSpeakerPalette.NormalizeName(senderName);
        if (norm.Length == 0) return false;
        if (set.Remove(norm))
        {
            RemoveFromList(norm);
            if (partners.Count == 0) FocusOnly = false;
            Version++;
            return false;
        }
        if (partners.Count >= MaxPartners)
        {
            var oldest = partners[0];
            partners.RemoveAt(0);
            set.Remove(oldest);
        }
        set.Add(norm);
        partners.Add(norm);
        Version++;
        return true;
    }

    public bool Unpin(string? senderName)
    {
        var norm = RpSpeakerPalette.NormalizeName(senderName);
        if (norm.Length == 0 || !set.Remove(norm)) return false;
        RemoveFromList(norm);
        if (partners.Count == 0) FocusOnly = false;
        Version++;
        return true;
    }

    public void Clear()
    {
        if (partners.Count == 0 && !FocusOnly) return;
        partners.Clear();
        set.Clear();
        FocusOnly = false;
        Version++;
    }

    public void SetFocusOnly(bool on)
    {
        var next = on && partners.Count > 0;
        if (next == FocusOnly) return;
        FocusOnly = next;
        Version++;
    }

    public bool IsPartnerMessage(ChatMessage m) =>
        m != null && !m.FromLocalPlayer && m.SenderName.Length > 0 && IsPinned(m.SenderName);

    // A tell stays visible while reading so it is never missed. Exporting is separate:
    // on outgoing tells SenderName identifies the partner even when FromLocalPlayer is true.
    public bool MatchesPinnedExport(ChatMessage m) =>
        (m.FromLocalPlayer && !Channels.IsTell(m.Channel)) || IsPinned(m.SenderName);

    public bool MatchesScene(ChatMessage m)
    {
        if (m == null) return false;
        if (!FocusOnly || partners.Count == 0) return true;
        if (m.FromLocalPlayer || Channels.IsTell(m.Channel)) return true;
        return m.SenderName.Length > 0 && IsPinned(m.SenderName);
    }

    private void RemoveFromList(string norm)
    {
        for (var i = 0; i < partners.Count; i++)
        {
            if (string.Equals(partners[i], norm, StringComparison.OrdinalIgnoreCase))
            {
                partners.RemoveAt(i);
                break;
            }
        }
    }
}

/// <summary>Formats visible RP messages into clean story prose or Markdown transcripts.</summary>
public static class RpSceneExporter
{
    public readonly record struct ExportOptions(
        bool Markdown,
        bool IncludeTimestamps,
        bool IncludeOoc,
        bool Use24HourClock,
        string? SceneTitle = null,
        bool IncludeTells = false);

    public static (string Text, int LineCount) Format(
        IReadOnlyList<ChatMessage> messages,
        in ExportOptions opts,
        Func<ChatMessage, bool>? filter = null)
    {
        var sb = new StringBuilder();
        if (opts.Markdown && !string.IsNullOrWhiteSpace(opts.SceneTitle))
            sb.Append("# ").Append(opts.SceneTitle.Trim()).Append("\n\n");

        var count = 0;
        for (var i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            if (m == null) continue;
            if (!RpTextParser.IsRpProseChannel(m.Channel)
                && m.Channel is not (ChatChannel.StandardEmote or ChatChannel.RandomNumber))
                continue;
            if (!opts.IncludeTells && Channels.IsTell(m.Channel)) continue;
            if (filter != null && !filter(m)) continue;

            var body = CleanGlyphs(m.PlainText).Trim();
            if (body.Length == 0) continue;
            if (!opts.IncludeOoc && RpTextParser.IsPureOoc(body)) continue;

            if (count > 0) sb.Append("\n\n");

            var ts = "";
            if (opts.IncludeTimestamps)
            {
                var local = m.Time.ToLocalTime();
                var fmt = opts.Use24HourClock ? "HH:mm" : "h:mm tt";
                ts = "[" + local.ToString(fmt, CultureInfo.InvariantCulture) + "] ";
            }

            var sender = string.IsNullOrWhiteSpace(m.SenderName) ? "Unknown" : m.SenderName;
            if (m.Channel is ChatChannel.CustomEmote or ChatChannel.StandardEmote)
            {
                if (opts.Markdown) sb.Append(ts).Append('*').Append(sender).Append(' ').Append(body).Append('*');
                else sb.Append(ts).Append(sender).Append(' ').Append(body);
            }
            else if (Channels.IsTell(m.Channel))
            {
                if (opts.Markdown) sb.Append(ts).Append("*(Whisper — ").Append(sender).Append(")* ").Append(body);
                else sb.Append(ts).Append("[Whisper] ").Append(sender).Append(": ").Append(body);
            }
            else if (m.Channel == ChatChannel.RandomNumber)
            {
                if (opts.Markdown) sb.Append(ts).Append("> ").Append(body);
                else sb.Append(ts).Append("[Roll] ").Append(body);
            }
            else
            {
                if (opts.Markdown) sb.Append(ts).Append("**").Append(sender).Append(":** ").Append(body);
                else sb.Append(ts).Append(sender).Append(": ").Append(body);
            }
            count++;
        }

        return (sb.ToString(), count);
    }

    public static string CleanGlyphs(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var hasPua = false;
        foreach (var ch in text)
        {
            if (ch is >= (char)0xE000 and <= (char)0xF8FF) { hasPua = true; break; }
        }
        if (!hasPua) return text;
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is not (>= (char)0xE000 and <= (char)0xF8FF)) sb.Append(ch);
        }
        return sb.ToString();
    }
}
