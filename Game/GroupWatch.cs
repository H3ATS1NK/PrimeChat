// 2026-12-10 auto channel: reads where the player is for Core.AutoChannel. Game thread only (ChatHost.OnUpdate).
using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// One read per framework update: the duty the player is in (the game's live duty id, checked against the territory,
/// else the territory's duty link, else the duty rows that name the territory; sheet lookups once per territory or
/// duty id), whether the player is in a party and an alliance (IPartyList), the visible FC tag and the game's
/// situations where the game can hide that tag. Nothing here
/// changes game state.
/// </summary>
internal sealed unsafe class GroupWatch
{
    private uint cachedTerritory = uint.MaxValue;
    private DutyKind cachedTerritoryKind = DutyKind.None;
    private uint cachedLiveCfc = uint.MaxValue;
    private uint cachedLiveCfcTerritory;
    private DutyKind cachedLiveKind = DutyKind.None;
    private Dictionary<uint, DutyKind>? namedByDuty; // territories with no duty link that duty rows name (built once)

    /// <summary>The facts for this frame. Ready is false on loading screens and while logged out.</summary>
    public GroupFacts Read(bool loggedIn)
    {
        var playerLoaded = loggedIn && Svc.PlayerState.IsLoaded;
        var betweenAreas = Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51];
        var lp = playerLoaded && !betweenAreas ? Svc.Objects.LocalPlayer : null;
        DutyReady = lp != null;
        if (lp == null) return AutoChannel.Facts(loggedIn, playerLoaded, betweenAreas, false, DutyKind.None, false, 0, false, false);

        var terr = Svc.ClientState.TerritoryType;
        if (terr != cachedTerritory)
        {
            cachedTerritory = terr;
            cachedTerritoryKind = TerritoryKind(terr);
            cachedTerritoryCfc = TerritoryCfc(terr);
        }
        var gm = GameMain.Instance();
        uint liveCfc = gm != null ? gm->CurrentContentFinderConditionId : 0u;
        if (liveCfc != cachedLiveCfc)
        {
            cachedLiveCfc = liveCfc;
            (cachedLiveKind, cachedLiveCfcTerritory) = CfcKind(liveCfc);
        }
        namedByDuty ??= BuildNamedByDuty();
        DutyKind? named = namedByDuty.TryGetValue(terr, out var nk) ? nk : null;
        var kind = AutoChannel.ResolveKind(terr, liveCfc, cachedLiveCfcTerritory, cachedLiveKind, cachedTerritoryKind, named);
        DutyId = DutyEntry.Resolve(terr, liveCfc, cachedLiveCfcTerritory, cachedTerritoryCfc);
        Territory = terr;

        var party = Svc.Party;
        var ch = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)lp.Address;
        var fcTag = ch != null && ch->FreeCompanyTag[0] != 0;
        // A raid can hide both the tag and the Wanderer marker. Use the duty flags even before
        // a duty row resolves. Data Center Travel still restricts FC chat.
        var inDuty = kind is DutyKind.OneParty or DutyKind.Alliance or DutyKind.Field ||
            Svc.Condition[ConditionFlag.BoundByDuty] || Svc.Condition[ConditionFlag.BoundByDuty56] ||
            Svc.Condition[ConditionFlag.BoundByDuty95];
        var deferFcCheck = !fcTag && ch != null && (inDuty && !Svc.ClientState.IsPvP
            ? !ch->IsTraveler() && !ch->IsVoyager()
            : ch->IsWanderer());
        return AutoChannel.Facts(loggedIn, playerLoaded, betweenAreas, true, kind, Svc.ClientState.IsPvP,
            party.Length, party.IsAlliance, fcTag, deferFcCheck);
    }

    /// <summary>The duty the player is in (ContentFinderCondition row id, 0 for none), from the last Read (Core.DutyEntry.Resolve).</summary>
    public uint DutyId { get; private set; }

    /// <summary>The territory of the last Read that could see the player.</summary>
    public uint Territory { get; private set; }

    /// <summary>The last Read could see the player (false on loading screens and while logged out).</summary>
    public bool DutyReady { get; private set; }

    /// <summary>A duty's name in the client's language ("" when the row is missing).</summary>
    public static string DutyName(uint cfcId)
    {
        if (cfcId == 0) return "";
        try
        {
            return Svc.Data.GetExcelSheet<ContentFinderCondition>().TryGetRow(cfcId, out var cfc) ? cfc.Name.ExtractText() : "";
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "duty name");
            return "";
        }
    }

    private uint cachedTerritoryCfc;

    /// <summary>The territory's own duty link row id (TerritoryType.ContentFinderCondition), 0 when none.</summary>
    private static uint TerritoryCfc(uint territory)
    {
        try { return Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var t) ? t.ContentFinderCondition.RowId : 0u; }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "duty entry: territory duty");
            return 0;
        }
    }

    /// <summary>The territory's own duty link: TerritoryType.ContentFinderCondition (None when 0).</summary>
    private static DutyKind TerritoryKind(uint territory)
    {
        try
        {
            if (!Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var t)) return DutyKind.None;
            return CfcKind(t.ContentFinderCondition.RowId).Kind;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "auto channel: territory kind");
            return DutyKind.Other; // unknown: leave the channel alone
        }
    }

    /// <summary>A duty row's kind (ContentType, ContentMemberType parties x members) and the territory it names.</summary>
    private static (DutyKind Kind, uint Territory) CfcKind(uint cfcId)
    {
        if (cfcId == 0) return (DutyKind.None, 0);
        try
        {
            if (!Svc.Data.GetExcelSheet<ContentFinderCondition>().TryGetRow(cfcId, out var cfc)) return (DutyKind.Other, 0);
            return (Kind(cfc), cfc.TerritoryType.RowId);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "auto channel: duty kind");
            return (DutyKind.Other, 0);
        }
    }

    private static DutyKind Kind(ContentFinderCondition cfc)
    {
        int members = 0, parties = 0;
        if (Svc.Data.GetExcelSheet<ContentMemberType>().TryGetRow(cfc.ContentMemberType.RowId, out var cmt))
        {
            members = cmt.MembersPerParty;
            parties = cmt.PartyCount;
        }
        return AutoChannel.Classify(cfc.RowId, cfc.ContentType.RowId, members, parties);
    }

    /// <summary>Territories whose own duty link is 0 but that duty rows name (39 in the game's sheets of 2026-12-10:
    /// Heaven-on-High's ten floors, Crystalline Conflict arenas, Gold Saucer rooms, solo boards, the first Diadem).</summary>
    private static Dictionary<uint, DutyKind> BuildNamedByDuty()
    {
        var byTerritory = new Dictionary<uint, List<DutyKind>>();
        try
        {
            var terrSheet = Svc.Data.GetExcelSheet<TerritoryType>();
            foreach (var cfc in Svc.Data.GetExcelSheet<ContentFinderCondition>())
            {
                var t = cfc.TerritoryType.RowId;
                if (t == 0 || cfc.RowId == 0 || cfc.Name.ExtractText().Length == 0) continue; // unnamed rows are not duties
                if (terrSheet.TryGetRow(t, out var tr) && tr.ContentFinderCondition.RowId != 0) continue; // linked: not needed
                if (!byTerritory.TryGetValue(t, out var list)) byTerritory[t] = list = new List<DutyKind>();
                list.Add(Kind(cfc));
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "auto channel: duty map"); }
        var map = new Dictionary<uint, DutyKind>();
        foreach (var (t, kinds) in byTerritory)
            if (AutoChannel.Agree(kinds) is { } k) map[t] = k;
        return map;
    }
}
