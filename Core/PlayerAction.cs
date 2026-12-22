using System;

namespace PrimeChat.Core;

public enum PlayerAction { Menu, Invite, Examine, Plate, SearchInfo, Target }

/// <summary>Identity from a player link. No native pointers or identifiers survive a click.</summary>
internal readonly record struct PlayerActionTarget(string Name, uint World)
{
    internal static bool Available(bool loggedIn, bool loaded, bool pvp, bool zoning) =>
        loggedIn && loaded && !pvp && !zoning;

    internal static bool TryResolve(string name, uint worldId, DateTimeOffset seenAt,
        uint currentWorld, DateTimeOffset worldSince, string localName, uint homeWorld,
        out PlayerActionTarget target)
    {
        target = default;
        if (currentWorld == 0 || homeWorld == 0 || string.IsNullOrEmpty(localName)
            || !TellTarget.TryParse(name, out var clean, out var suffix) || suffix.Length != 0) return false;

        // A worldless line is usable only in the same world session. Never fall back to a
        // different home world because a namesake happens to be the only player nearby.
        var world = SenderWorlds.ToMatch(worldId, seenAt, currentWorld, worldSince);
        if (world is 0 or > ushort.MaxValue) return false;
        target = new(clean, world);
        return !target.Matches(localName, homeWorld);
    }

    // Only the displayed portion of the HUD list is supplied. Party order and HUD order can differ.
    internal static int UniquePartySlot(ReadOnlySpan<uint> entities, uint entity)
    {
        if (entity is 0 or 0xE0000000) return -1;
        var slot = entities.IndexOf(entity);
        return slot >= 0 && slot == entities.LastIndexOf(entity) ? slot : -1;
    }

    internal bool Matches(string name, uint homeWorld) =>
        World == homeWorld && string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);
}
