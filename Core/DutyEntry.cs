// Pure. The "Entering <duty>." line (2026-12-12): one local line when the player enters a duty.
using System;

namespace PrimeChat.Core;

/// <summary>
/// The "Entering &lt;duty&gt;." line (2026-12-12): one local line when the player enters a duty. Follows the territory and
/// the duty id each framework tick. A new territory is watched for <see cref="SettleTicks"/> ticks before its duty is
/// named, so the game's live duty id (it can come a moment after the territory, and tells apart duties that share one) is
/// the one named. A duty that only becomes known later in the same territory is named then. The place the player is in
/// when Prime Chat starts or the character logs in gets no line. Not thread-safe: framework thread only.
/// </summary>
public sealed class DutyEntry
{
    /// <summary>Ready ticks in a new territory before its duty is named (about half a second at 60 frames a second).</summary>
    public const int SettleTicks = 30;

    private bool known;
    private uint territory;
    private int settled;
    private uint named; // the duty named (or taken as the start) in this territory, 0 = none yet

    /// <summary>The duty to announce now, or 0. ready is false on loading screens and while logged out (nothing changes
    /// then); loggedIn false forgets the place, so the next login's place is the baseline again.</summary>
    public uint Observe(bool loggedIn, bool ready, uint territoryId, uint dutyId)
    {
        if (!loggedIn) { known = false; territory = 0; named = 0; settled = 0; return 0; }
        if (!ready) return 0;
        if (!known)
        {
            known = true;
            territory = territoryId;
            settled = SettleTicks;
            named = dutyId; // the start: no line
            return 0;
        }
        if (territoryId != territory)
        {
            territory = territoryId;
            settled = 0;
            named = 0;
        }
        if (settled < SettleTicks)
        {
            settled++;
            if (settled < SettleTicks) return 0;
        }
        if (named != 0 || dutyId == 0) return 0; // one line per territory visit
        named = dutyId;
        return dutyId;
    }

    /// <summary>
    /// The duty the player is in: the game's live duty id when its duty row names this territory (GameMain's
    /// CurrentContentFinderConditionId; it tells apart duties that share a territory), else the territory's own duty link
    /// (TerritoryType.ContentFinderCondition), else 0. PartyIcons picks its duty the same two ways.
    /// </summary>
    public static uint Resolve(uint territory, uint liveCfc, uint liveCfcTerritory, uint territoryCfc)
    {
        if (liveCfc != 0 && liveCfcTerritory == territory) return liveCfc;
        return territoryCfc;
    }

    /// <summary>The line's text: "Entering the Navel." ("" when the duty has no name).</summary>
    public static string Text(string? dutyName)
    {
        var n = (dutyName ?? "").Trim();
        return n.Length == 0 ? "" : "Entering " + n + ".";
    }

    /// <summary>
    /// PartyIcons prints its own "Entering ..." line on a duty's territory unless its ChatContentMessage setting is false
    /// (its Configuration/Settings.cs: default true; ViewModeSetter.OnTerritoryChanged prints it). json is its settings file
    /// (pluginConfigs/PartyIcons.json); a missing or unreadable file means the default.
    /// </summary>
    public static bool PartyIconsPrintsIt(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return true;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return true;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (string.Equals(p.Name, "ChatContentMessage", StringComparison.OrdinalIgnoreCase))
                    return p.Value.ValueKind != System.Text.Json.JsonValueKind.False;
            return true;
        }
        catch (Exception)
        {
            return true;
        }
    }
}
