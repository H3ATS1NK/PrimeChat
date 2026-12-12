// Pure. Alliance letters (2026-12-12): which alliance (A, B, C...) the sender of an alliance chat line is in.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>
/// The sender's alliance on alliance chat lines, from the game's own group list (Game/PartyRoster.cs reads it when the line
/// arrives). Group numbers here: 0 unknown, 1 = A ... 6 = F.
///
/// Source: FFXIVClientStructs GroupManager.Group. AllianceFlags says alliance (0x01) and "6 groups of 4 rather than 3 groups
/// of 8" (0x02); AllianceGroupIndices maps each displayed alliance group slot to its group number (0 = A), 3 slots in a
/// normal alliance and 6 in a small-group one; PartyMembers is your own party and AllianceMembers (20) the other parties.
/// The sizes line up only one way: slot 0 is your own party (the party list), and each further slot is the next block of
/// AllianceMembers (2 blocks of 8 in a 3x8 alliance, 5 blocks of 4 in a 6x4 one). A list that is not one letter per slot,
/// each letter once, gives no letters at all; nothing is guessed.
/// </summary>
public static class AllianceLetters
{
    public const int MaxGroups = 6;

    private static readonly string[] Tags = { "", "(A) ", "(B) ", "(C) ", "(D) ", "(E) ", "(F) " };

    /// <summary>The tag before the sender's name ("(B) "), "" when unknown.</summary>
    public static string Tag(byte group) => group <= MaxGroups ? Tags[group] : "";

    /// <summary>The number of displayed alliance group slots: 3 (3x8), 6 (6x4), 0 when not in an alliance.</summary>
    public static int SlotCount(bool isAlliance, bool smallGroups) => !isAlliance ? 0 : smallGroups ? 6 : 3;

    /// <summary>
    /// Each slot's group (1 = A) from the game's slot list (group numbers, 0 = A). False, and every slot unknown, unless
    /// every slot holds a different group number below the slot count.
    /// </summary>
    public static bool SlotGroups(bool isAlliance, bool smallGroups, ReadOnlySpan<byte> gameIndices, Span<byte> groupBySlot)
    {
        groupBySlot.Clear();
        var count = SlotCount(isAlliance, smallGroups);
        if (count == 0 || gameIndices.Length < count || groupBySlot.Length < count) return false;
        Span<bool> seen = stackalloc bool[MaxGroups];
        for (var i = 0; i < count; i++)
        {
            var g = gameIndices[i];
            if (g >= count || seen[g])
            {
                groupBySlot.Clear();
                return false;
            }
            seen[g] = true;
            groupBySlot[i] = (byte)(g + 1);
        }
        return true;
    }

    /// <summary>The displayed slot of the member at this index of the game's alliance member list (the other parties, one
    /// block each, after your own party's slot 0); -1 outside the alliance's slots.</summary>
    public static int SlotOfAllianceMember(int index, bool smallGroups)
    {
        if (index < 0) return -1;
        var slot = 1 + index / (smallGroups ? 4 : 8);
        return slot < SlotCount(true, smallGroups) ? slot : -1;
    }

    /// <summary>
    /// The group of the member with this name and home world, 0 when unknown. With a world, the member with that name and
    /// world. Without one (your own lines), the only member with that name; two with the same name give 0.
    /// </summary>
    public static byte GroupOf(IReadOnlyList<RosterEntry>? roster, string? name, uint homeWorld)
    {
        if (roster == null || roster.Count == 0 || string.IsNullOrEmpty(name)) return 0;
        byte found = 0;
        var matches = 0;
        for (var i = 0; i < roster.Count; i++)
        {
            var e = roster[i];
            if (!string.Equals(e.Name, name, StringComparison.Ordinal)) continue;
            if (homeWorld != 0 && e.HomeWorld != 0)
            {
                if (e.HomeWorld == homeWorld) return e.Group;
                continue;
            }
            found = e.Group;
            matches++;
        }
        return matches == 1 ? found : (byte)0;
    }

    /// <summary>The tag a line shows: only on alliance chat lines, with the setting on and the group known.</summary>
    public static string For(ChatMessage? m, bool on) =>
        on && m != null && m.Channel == ChatChannel.Alliance && m.SenderName.Length > 0 ? Tag(m.SenderAlliance) : "";
}
