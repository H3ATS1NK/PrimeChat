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
/// </summary>
internal sealed unsafe class PartyRoster
{
    private readonly List<RosterEntry> entries = new(32);

    /// <summary>The members now (empty when the player has no group). Valid until the next Read.</summary>
    public IReadOnlyList<RosterEntry> Read()
    {
        entries.Clear();
        var gm = GroupManager.Instance();
        if (gm != null)
        {
            ref var g = ref gm->MainGroup;
            var party = g.PartyMembers;
            var n = Math.Min((int)g.MemberCount, party.Length);
            for (var i = 0; i < n; i++) Add(party[i].NameString, party[i].HomeWorld, party[i].ClassJob);
            if (g.IsAlliance)
            {
                var alliance = g.AllianceMembers;
                for (var i = 0; i < alliance.Length; i++)
                    if (alliance[i].Name[0] != 0) Add(alliance[i].NameString, alliance[i].HomeWorld, alliance[i].ClassJob);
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

    private void Add(string? name, uint world, byte job)
    {
        if (string.IsNullOrEmpty(name) || job == 0) return;
        foreach (var e in entries)
            if (e.HomeWorld == world && string.Equals(e.Name, name, StringComparison.Ordinal)) return; // the same member from both lists
        entries.Add(new RosterEntry(name, world, job));
    }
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
