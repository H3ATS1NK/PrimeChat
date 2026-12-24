using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using PrimeChat.Core;

namespace PrimeChat.Game;

// Framework thread only. Desktop requests carry only the revision number across threads.
internal sealed unsafe class ChatEnvironment
{
    private readonly record struct State(ulong Character, uint World, uint Territory, uint Duty,
        ulong Party, int Members, GroupFacts Group);
    private State previous;
    private long revision;
    private uint intendedUse;
    private HashSet<string>? worlds;

    public DeliveryChecks Checks { get; }

    public ChatEnvironment(Func<PendingAutoTranslate, bool> contains)
    {
        Checks = new DeliveryChecks(ChatPayloads.Resolve, contains, IsPublicWorld,
            GameLinkWords.NativeOnly, GameLinkWords.Flag, ReadPin);
    }

    private bool IsPublicWorld(string name)
    {
        worlds ??= Svc.Data.GetExcelSheet<World>().Where(w => w.IsPublic)
            .Select(w => w.Name.ExtractText()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return worlds.Contains(name);
    }

    internal static bool MapExists(uint territory, uint map) =>
        territory != 0 && map != 0 && Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out _) &&
        Svc.Data.GetExcelSheet<Map>().TryGetRow(map, out var row) && row.TerritoryType.RowId == territory;

    public static MapPin? ReadPin()
    {
        var map = AgentMap.Instance();
        if (map == null || map->FlagMarkerCount != 1 || map->FlagMapMarkers.IsEmpty) return null;
        var marker = map->FlagMapMarkers[0];
        if (!MapExists(marker.TerritoryId, marker.MapId) ||
            !float.IsFinite(marker.XFloat) || !float.IsFinite(marker.YFloat)) return null;
        return new MapPin(marker.TerritoryId, marker.MapId, marker.XFloat, marker.YFloat);
    }

    public void Invalidate()
    {
        previous = default;
        Checks.Context = default;
    }

    public void Observe(GroupFacts group, uint world, uint territory, uint duty, long lastReply)
    {
        if (!group.Ready || world == 0 || territory == 0) { Invalidate(); return; }
        var character = Svc.PlayerState.ContentId;
        if (character == 0) { Invalidate(); return; }
        var state = new State(character, world, territory, duty,
            group.InParty ? (ulong)Svc.Party.PartyId : 0, Svc.Party.Length, group);
        if (state == previous)
        {
            Checks.Context = Checks.Context with { LastReply = lastReply };
            return;
        }
        if (previous.Territory != territory)
        {
            if (!Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var zone))
            {
                Invalidate();
                return;
            }
            intendedUse = zone.TerritoryIntendedUse.RowId;
        }
        previous = state;
        Checks.Context = new(++revision, group, DeliveryContext.NeedsNativeTells(intendedUse, group.Duty), lastReply);
    }
}
