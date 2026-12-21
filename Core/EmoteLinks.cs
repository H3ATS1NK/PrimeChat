// Pure. Decodes the game's emote links (macro 0x27, link type 15) arriving as RawPayload in chat, such as "Lookout" in
// the sightseeing log message. In the game's chat a click opens the Emotes window on that emote.
using System;

namespace PrimeChat.Core;

public static class EmoteLinks
{
    public const uint EmoteLinkType = 15;

    /// <summary>The Emote sheet row id of an emote link chunk. Never throws.</summary>
    public static bool TryParse(ReadOnlySpan<byte> chunk, out uint emoteId) =>
        AchievementLinks.TryParseRow(chunk, EmoteLinkType, out emoteId);
}
