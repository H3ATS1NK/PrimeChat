// Party tags (2026-12-12): who is in the player's party or alliance right now, and on which job. Game thread only.
using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Reads the player's group the way the game keeps it: GroupManager's main group (the party, and in an alliance the other
/// parties' members too) and, for a cross-world party outside a duty, InfoProxyCrossRealm (the game keeps that party there,
/// not in GroupManager). Dalamud's own party list reads the same GroupManager group. Read when a chat line with a sender
/// arrives (ChatCapture, framework thread); the list is reused. Changes nothing.
/// In an alliance each GroupManager member also gets their alliance group (Core.AllianceLetters): your own party the
/// group of displayed slot 0, each block of the alliance member list the next slot's. A cross-world party's members from
/// InfoProxyCrossRealm get none from there.
/// </summary>
internal sealed unsafe class PartyRoster
{
    private readonly List<RosterEntry> entries = new(32);
    private readonly byte[] slotGroups = new byte[AllianceLetters.MaxGroups];

    // diag (no names): the last alliance read, slot by slot, and how many members each block had
    internal string LastAlliance { get; private set; } = "";

    /// <summary>The members now (empty when the player has no group). Valid until the next Read.</summary>
    public IReadOnlyList<RosterEntry> Read()
    {
        entries.Clear();
        var gm = GroupManager.Instance();
        if (gm != null)
        {
            ref var g = ref gm->MainGroup;
            var small = g.IsSmallGroupAlliance;
            var letters = AllianceLetters.SlotGroups(g.IsAlliance, small, g.AllianceGroupIndices, slotGroups);
            var party = g.PartyMembers;
            var n = Math.Min((int)g.MemberCount, party.Length);
            for (var i = 0; i < n; i++) Add(party[i].NameString, party[i].HomeWorld, party[i].ClassJob, slotGroups[0]);
            if (g.IsAlliance)
            {
                var alliance = g.AllianceMembers;
                for (var i = 0; i < alliance.Length; i++)
                {
                    if (alliance[i].Name[0] == 0) continue;
                    var slot = AllianceLetters.SlotOfAllianceMember(i, small);
                    Add(alliance[i].NameString, alliance[i].HomeWorld, alliance[i].ClassJob, letters && slot > 0 ? slotGroups[slot] : (byte)0);
                }
                NoteAlliance(ref g, small, letters);
            }
        }
        var cr = InfoProxyCrossRealm.Instance();
        if (cr != null && cr->IsInCrossRealmParty)
        {
            var groups = cr->CrossRealmGroups;
            var gc = Math.Min((int)cr->GroupCount, groups.Length);
            for (var gi = 0; gi < gc; gi++)
            {
                var members = groups[gi].GroupMembers;
                var mc = Math.Min((int)groups[gi].GroupMemberCount, members.Length);
                for (var i = 0; i < mc; i++)
                    Add(members[i].NameString, (uint)Math.Max((short)0, members[i].HomeWorld), members[i].ClassJobId);
            }
        }
        return entries;
    }

    private void Add(string? name, uint world, byte job, byte group = 0)
    {
        if (string.IsNullOrEmpty(name) || job == 0) return;
        foreach (var e in entries)
            if (e.HomeWorld == world && string.Equals(e.Name, name, StringComparison.Ordinal)) return; // the same member from both lists
        entries.Add(new RosterEntry(name, world, job, group));
    }

    /// <summary>Diagnostics for the one in-game check this needs: the game's slot list, each slot's letter, and the members
    /// per block of the alliance list (no names). Kept only when it changes.</summary>
    private void NoteAlliance(ref GroupManager.Group g, bool small, bool letters)
    {
        var idx = g.AllianceGroupIndices;
        var count = AllianceLetters.SlotCount(true, small);
        Span<int> perBlock = stackalloc int[AllianceLetters.MaxGroups];
        var alliance = g.AllianceMembers;
        for (var i = 0; i < alliance.Length; i++)
        {
            if (alliance[i].Name[0] == 0) continue;
            var b = i / (small ? 4 : 8);
            if (b < perBlock.Length) perBlock[b]++;
        }
        // one number for what is shown, so the text is built only when it changes (this runs for every chat line in an alliance)
        var sig = (small ? 1L : 0L) | (letters ? 2L : 0L);
        for (var s = 0; s < count && s < idx.Length; s++) sig = sig * 8 + Math.Min(7, (int)idx[s]);
        for (var b = 0; b < count - 1; b++) sig = sig * 9 + Math.Min(8, perBlock[b]);
        if (sig == lastSig && LastAlliance.Length > 0) return;
        lastSig = sig;
        var key = (small ? "6x4" : "3x8") + (letters ? " ok" : " unusable") + ", slots";
        for (var s = 0; s < count && s < idx.Length; s++) key += " " + idx[s].ToString(System.Globalization.CultureInfo.InvariantCulture);
        key += ", members per block";
        for (var b = 0; b < count - 1; b++) key += " " + perBlock[b].ToString(System.Globalization.CultureInfo.InvariantCulture);
        LastAlliance = key;
    }

    private long lastSig = -1;
}

/// <summary>Reads <see cref="JobTable"/> from the ClassJob sheet (client language). Once, off the framework thread.</summary>
internal static class JobSheet
{
    public static JobTable Build()
    {
        var rows = new List<(uint, string, byte)>(48);
        foreach (var j in Svc.Data.GetExcelSheet<ClassJob>())
            rows.Add((j.RowId, j.Abbreviation.ExtractText(), j.Role));
        return JobTable.From(rows);
    }
}
