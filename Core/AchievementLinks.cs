// Pure. Decodes achievement links (macro 0x27, link type 5) arriving as RawPayload in chat.
using System;

namespace PrimeChat.Core;

public static class AchievementLinks
{
    public const byte LinkMacroChunk = 0x27;
    public const uint AchievementLinkType = 5;

    /// <summary>
    /// Extracts the Achievement sheet row id from an FFXIV link macro chunk:
    /// <c>0x02, 0x27, len, linkType(5), achievementId, ..., 0x03</c>. Never throws.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> chunk, out uint achievementId) =>
        TryParseRow(chunk, AchievementLinkType, out achievementId);

    /// <summary>The row id of a link macro chunk of the given link type (<c>0x02, 0x27, len, linkType, rowId, ..., 0x03</c>). Never throws.</summary>
    internal static bool TryParseRow(ReadOnlySpan<byte> chunk, uint wantedType, out uint achievementId)
    {
        achievementId = 0;
        if (chunk.Length < 6 || chunk[0] != 0x02 || chunk[1] != LinkMacroChunk || chunk[^1] != 0x03)
            return false;
        if (!SeColors.TryReadInt(chunk[2..], out var len, out var lenBytes) || len < 2)
            return false;
        var rest = chunk[(2 + lenBytes)..];
        if (rest.Length < len + 1)
            return false;
        var body = rest[..(int)len];
        if (!SeColors.TryReadInt(body, out var linkType, out var typeLen) || linkType != wantedType)
            return false;
        if (!SeColors.TryReadInt(body[typeLen..], out var rowId, out _) || rowId == 0)
            return false;
        achievementId = rowId;
        return true;
    }
}
