// 2026-12-10 auto channel: reads where the player is for Core.AutoChannel. Game thread only (ChatHost.OnUpdate).
using System;
using Dalamud.Game.ClientState.Conditions;
using Lumina.Excel.Sheets;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// One read per framework update: the duty kind of the territory (from the game's sheets, looked up once per
/// territory), whether the player is in a party of real players and in an alliance (IPartyList), and whether the
/// character is in a Free Company (its FC tag, read without allocating). Nothing here changes game state.
/// </summary>
internal sealed unsafe class GroupWatch
{
    private uint cachedTerritory = uint.MaxValue;
    private DutyKind cachedKind = DutyKind.None;

    /// <summary>The facts for this frame. Ready is false on loading screens and while logged out.</summary>
    public GroupFacts Read(bool loggedIn)
    {
        if (!loggedIn || !Svc.PlayerState.IsLoaded) return default;
        if (Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51]) return default;
        var lp = Svc.Objects.LocalPlayer;
        if (lp == null) return default;

        var terr = Svc.ClientState.TerritoryType;
        if (terr != cachedTerritory)
        {
            cachedTerritory = terr;
            cachedKind = KindOf(terr);
        }
        var kind = cachedKind;
        // a PvP area without a duty row (the Wolves' Den pier) or with one: Prime Chat leaves the channel alone
        if (Svc.ClientState.IsPvP) kind = DutyKind.PvP;

        var party = Svc.Party;
        var inParty = party.Length >= 2;
        var inAlliance = party.IsAlliance;
        var ch = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)lp.Address;
        var hasFc = ch != null && ch->FreeCompanyTag[0] != 0;
        return new GroupFacts(true, kind, inParty, inAlliance, hasFc);
    }

    /// <summary>TerritoryType -> ContentFinderCondition -> ContentType and ContentMemberType (parties, members per party).</summary>
    internal static DutyKind KindOf(uint territory)
    {
        try
        {
            if (!Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var t)) return DutyKind.None;
            var cfcId = t.ContentFinderCondition.RowId;
            if (cfcId == 0) return DutyKind.None;
            if (!Svc.Data.GetExcelSheet<ContentFinderCondition>().TryGetRow(cfcId, out var cfc)) return DutyKind.Other;
            var cmtId = cfc.ContentMemberType.RowId;
            int members = 0, parties = 0;
            if (Svc.Data.GetExcelSheet<ContentMemberType>().TryGetRow(cmtId, out var cmt))
            {
                members = cmt.MembersPerParty;
                parties = cmt.PartyCount;
            }
            return AutoChannel.Classify(cfcId, cfc.ContentType.RowId, members, parties);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "auto channel: duty kind");
            return DutyKind.Other; // unknown: leave the channel alone
        }
    }
}
