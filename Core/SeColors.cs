// Pure. The game's colour chunks that Dalamud has no payload class for (they reach the bridge as raw payloads).
using System;

namespace PrimeChat.Core;

/// <summary>What one colour chunk does to the text colour stack.</summary>
public enum ColorChange : byte
{
    /// <summary>Not a colour chunk, or one that cannot be read: the stack is left alone.</summary>
    None,
    /// <summary>A literal colour: pushed.</summary>
    Push,
    /// <summary>A colour the game works out from its own settings (a parameter): pushed as "the line's channel colour",
    /// so the pop that closes it still lands on it.</summary>
    PushChannel,
    /// <summary>A colour of 0 (it would be invisible): the colour on top is pushed again.</summary>
    PushSame,
    /// <summary><c>&lt;color(stackcolor)&gt;</c>: back to the colour before.</summary>
    Pop,
}

/// <summary>
/// Reads the game's <c>&lt;color&gt;</c> chunk (macro 0x13). The game keeps one text colour stack: <c>&lt;colortype(n)&gt;</c>
/// (0x48, Dalamud's UIForegroundPayload) and <c>&lt;color(argb)&gt;</c> push on it, <c>&lt;colortype(0)&gt;</c> and
/// <c>&lt;color(stackcolor)&gt;</c> pop it. An item link in a player's message opens its rarity colour with
/// <c>&lt;colortype&gt;</c> and closes it with <c>&lt;color(stackcolor)&gt;</c> (Dalamud's SeStringEvaluator,
/// TryResolveFixedItemLink, and the bytes of the game's own saved chat log), so a reader that skips 0x13 keeps the
/// rarity colour on every word after the link. Never throws.
/// </summary>
public static class SeColors
{
    /// <summary>The <c>&lt;color&gt;</c> macro (Lumina MacroCode.Color).</summary>
    public const byte ColorChunk = 0x13;

    /// <summary>The <c>stackcolor</c> expression (Lumina ExpressionType.StackColor).</summary>
    public const byte StackColor = 0xEC;

    /// <summary>
    /// One whole chunk as Dalamud's RawPayload.Data gives it: 0x02, type, length, body, 0x03. <paramref name="rgba"/> is
    /// set for <see cref="ColorChange.Push"/> only, as 0xRRGGBBAA with the alpha forced opaque.
    /// </summary>
    public static ColorChange Read(ReadOnlySpan<byte> chunk, out uint rgba)
    {
        rgba = 0;
        if (chunk.Length < 4 || chunk[0] != 0x02 || chunk[1] != ColorChunk) return ColorChange.None;
        if (!TryReadInt(chunk[2..], out var len, out var lenBytes) || len == 0) return ColorChange.None;
        var rest = chunk[(2 + lenBytes)..];
        if (rest.Length < len) return ColorChange.None;
        var body = rest[..(int)len];
        if (body[0] == StackColor) return ColorChange.Pop;
        if (!TryReadInt(body, out var argb, out _)) return ColorChange.PushChannel;
        if (argb == 0) return ColorChange.PushSame;
        rgba = (argb << 8) | 0xFFu; // 0xAARRGGBB (BGRA in memory) to 0xRRGGBBAA, opaque
        return ColorChange.Push;
    }

    /// <summary>
    /// The game's integer expression (Lumina SeExpressionUtilities.TryDecodeUInt): 0x01-0xCF is the value plus one;
    /// 0xF0-0xFE is a packed value whose low four bits (plus one) say which of its four bytes follow, high byte first.
    /// Anything else (parameters, comparisons, strings) is not an integer.
    /// </summary>
    public static bool TryReadInt(ReadOnlySpan<byte> s, out uint value, out int length)
    {
        value = 0;
        length = 0;
        if (s.IsEmpty) return false;
        var b = s[0];
        if (b is > 0 and < 0xD0)
        {
            value = (uint)b - 1;
            length = 1;
            return true;
        }
        if (b is < 0xF0 or > 0xFE) return false;
        var mask = (b + 1) & 0xF;
        var n = 1;
        for (var shift = 24; shift >= 0; shift -= 8)
        {
            if ((mask & (1 << (shift / 8))) == 0) continue;
            if (n >= s.Length || s[n] == 0) return false;
            value |= (uint)s[n++] << shift;
        }
        length = n;
        return true;
    }
}
