// Which world a chat line's sender belongs to: decided once, when the line arrives, and kept with the line (BCL only).
using System;

namespace PrimeChat.Core;

/// <summary>
/// 2026-12-09 (root cause 8): a line keeps its sender's world id from the moment it arrives, also for senders from the
/// world you are on. Before, such a line had no world id and meant "the world I was on back then", which nothing could
/// tell any more after a reload or a world visit, so Add to Friend List and the nearby match were refused.
/// </summary>
public static class SenderWorlds
{
    /// <summary>
    /// The world to store with a line whose sender has a player link.
    /// Id: the sender's home world, exactly as the game gave it, also when it is the world you are on. A link without a
    /// world stays 0: a guess stored for good would be trusted for good (wrong-person risk); the diag counts how often
    /// that happens. Name: only for a world other than the one you are on (shown as "Name@World"); "" otherwise.
    /// </summary>
    public static (uint Id, string Name) AtArrival(uint linkWorldId, uint currentWorldId, Func<uint, string>? worldName)
    {
        if (linkWorldId == 0) return (0, "");
        if (linkWorldId == currentWorldId) return (linkWorldId, "");
        string name;
        try { name = worldName?.Invoke(linkWorldId) ?? ""; } catch { name = ""; }
        return (linkWorldId, name);
    }

    /// <summary>
    /// Is a line with this sender name yours? Names are only unique per home world: a player with your name from another
    /// world (cross-world party, alliance, Say) is not you. A link without a world, or your home world not known yet, falls
    /// back to the name alone.
    /// </summary>
    public static bool IsLocalName(string name, uint linkWorldId, string localName, uint localHomeWorldId)
    {
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(localName)) return false;
        if (!string.Equals(name, localName, StringComparison.Ordinal)) return false;
        return linkWorldId == 0 || localHomeWorldId == 0 || linkWorldId == localHomeWorldId;
    }

    /// <summary>The sender's home world name for tell targets: whenever the link has a world, also your own. "" when unknown.</summary>
    public static string HomeName(uint linkWorldId, Func<uint, string>? worldName)
    {
        if (linkWorldId == 0) return "";
        try { return worldName?.Invoke(linkWorldId) ?? ""; } catch { return ""; }
    }

    /// <summary>
    /// Which world a typed "First Last" most likely means, from the worlds players of that name were seen on.
    /// One world seen: that one. Two different worlds seen for the same name: "" (never pick between namesakes).
    /// </summary>
    public static string Remember(string? known, string seenWorld)
    {
        if (string.IsNullOrEmpty(seenWorld)) return known ?? "";
        if (known == null) return seenWorld;                 // first time
        if (known.Length == 0) return "";                    // already ambiguous: stays so
        return string.Equals(known, seenWorld, StringComparison.OrdinalIgnoreCase) ? known : "";
    }

    /// <summary>
    /// The home world to look for when acting on a line's sender (nearby match, party invite). A line with a world id
    /// is trusted whenever it arrived. A line without one (no player link, or saved before 0.1.8) means "the world I was
    /// on when it came in": only trusted when it arrived after you got to the world you are on now. 0 = cannot tell.
    /// </summary>
    public static uint ToMatch(uint lineWorldId, DateTimeOffset seenAt, uint currentWorldId, DateTimeOffset onThisWorldSince)
    {
        if (lineWorldId != 0) return lineWorldId;
        return seenAt < onThisWorldSince ? 0 : currentWorldId;
    }
}
