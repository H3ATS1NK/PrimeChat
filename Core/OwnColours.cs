// 0.2.1 (the owner, 2026-12-11). Pure. Colours on this PC only: nothing about them is sent.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>
/// Colours the player picks for their own screen: ONE colour of their own for their say and tell lines, and, apart from
/// it, one colour per tell partner for that partner's tells. Stored in the plugin's own settings on this PC. Immutable:
/// the desktop window gets a copy.
/// </summary>
public sealed class OwnColours
{
    public static readonly OwnColours None = new(null, null);

    public OwnColours(uint? mine, IReadOnlyDictionary<string, uint>? partners)
    {
        Mine = mine;
        var p = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (partners != null)
            foreach (var kv in partners)
                if (!string.IsNullOrWhiteSpace(kv.Key)) p[PartnerKey(kv.Key)] = kv.Value;
        Partners = p;
    }

    /// <summary>Your colour (0xRRGGBBAA) for your own say and tell lines; null = the channel colour.</summary>
    public uint? Mine { get; }

    /// <summary>Tell partner (name without world, any case) -> the colour of their tells on this screen.</summary>
    public IReadOnlyDictionary<string, uint> Partners { get; }

    /// <summary>A tell partner's key: the name without the world, trimmed ("Ann Fenwick@Brightmoor" -> "Ann Fenwick").</summary>
    public static string PartnerKey(string? partner)
    {
        var p = (partner ?? "").Trim();
        var at = p.IndexOf('@');
        return (at < 0 ? p : p.Substring(0, at)).Trim();
    }

    /// <summary>The colour (0xRRGGBBAA) a line's name and text take instead of the channel colour, or null. The game's
    /// own colours inside a message still win over it.</summary>
    public uint? For(ChatMessage? m)
    {
        if (m == null) return null;
        switch (m.Channel)
        {
            case ChatChannel.Say when m.FromLocalPlayer:
            case ChatChannel.TellOutgoing:
                return Mine;
            case ChatChannel.TellIncoming:
                return m.SenderName.Length > 0 && Partners.TryGetValue(PartnerKey(m.SenderName), out var c) ? c : null;
            default:
                return null;
        }
    }
}
