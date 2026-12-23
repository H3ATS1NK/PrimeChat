// Pure. See docs/dev/DESIGN.md §4.2.
using System;
using System.Collections.Generic;
using System.Text;

namespace PrimeChat.Core;

/// <summary>
/// One chat line, text-only model (no SeString). Immutable after it is added to a ChatStore,
/// except Id which the store assigns. Safe to share between threads once added.
/// </summary>
public sealed class ChatMessage
{
    /// <summary>Session-unique, increasing in arrival order. Assigned by ChatStore.Add/AddHistory; 0 before that. Not persisted.</summary>
    public long Id { get; internal set; }

    /// <summary>UTC time the game stamped (IChatMessage.Timestamp), or capture time if the game gave 0.</summary>
    public DateTimeOffset Time { get; init; }

    public ChatChannel Channel { get; init; }
    public RelationKind Source { get; init; }
    public RelationKind Target { get; init; }

    /// <summary>
    /// Plain sender name without world or party-number glyphs; "" for system lines.
    /// For TellOutgoing the game puts the RECIPIENT here; tell tabs treat it as "the partner" in both directions.
    /// </summary>
    public string SenderName { get; init; } = "";

    /// <summary>Sender home world row id (World sheet), 0 if same world as the player or unknown.</summary>
    public uint SenderWorldId { get; init; }

    /// <summary>
    /// 2026-12-09: the sender's home world name whenever the game gave one, also when it is the world you are on (SenderWorld
    /// is "" then). Used for tell targets, so a tell always goes to Name@HomeWorld, wherever you are when you answer.
    /// </summary>
    public string SenderHomeWorld { get; init; } = "";

    /// <summary>The world to address this sender on: the home world when known, else the shown world, else "".</summary>
    public string SenderTellWorld => SenderHomeWorld.Length > 0 ? SenderHomeWorld : SenderWorld;

    /// <summary>"Name@HomeWorld" when the home world is known, else what SenderDisplay shows. "" for system lines.</summary>
    public string SenderTellTarget => SenderName.Length > 0 && SenderTellWorld.Length > 0 ? SenderName + "@" + SenderTellWorld : SenderName;

    /// <summary>Sender world name ("Lamia"), "" if unknown/same world.</summary>
    public string SenderWorld { get; init; } = "";

    /// <summary>
    /// 2026-12-12 party tags: the sender's job (ClassJob row id) when the line arrived, if they were in your party or alliance
    /// then (you too, while you have a party); 0 otherwise. Kept in history. See <see cref="PartyTags"/>.
    /// </summary>
    public byte SenderJob { get; init; }

    /// <summary>2026-12-12 alliance letters: on an alliance chat line, the sender's alliance group when the line arrived
    /// (1 = A ... 6 = F), 0 when unknown. Kept in history. See <see cref="AllianceLetters"/>.</summary>
    public byte SenderAlliance { get; init; }

    /// <summary>True when the local player sent it (Source == LocalPlayer or outgoing tell, or the sender is the local player).</summary>
    public bool FromLocalPlayer { get; init; }

    /// <summary>Optional player status BitmapFontIcon id (sprout, returner, mentor, RP, party lead); 0 if none.</summary>
    public uint SenderIconId { get; init; }

    /// <summary>Message body as styled runs. Never null; may be empty.</summary>
    public IReadOnlyList<Segment> Segments { get; init; } = Array.Empty<Segment>();

    private string? plain;
    private int action; // 0 not yet known, 1 no, 2 yes (an int: safe to read from another thread)

    /// <summary>Wholly one star span ("*waves*"): drawn in bold with no name (<see cref="ActionLines"/>). Cached.</summary>
    public bool IsActionLine
    {
        get
        {
            var a = action;
            if (a == 0) action = a = ActionLines.IsAction(this) ? 2 : 1;
            return a == 2;
        }
    }

    /// <summary>Concatenated segment text (what search, filters and "copy text" use). Cached.</summary>
    public string PlainText => plain ??= BuildPlain();

    private string BuildPlain()
    {
        if (Segments.Count == 1) return Segments[0].Text;
        var sb = new StringBuilder();
        foreach (var s in Segments) sb.Append(s.Text);
        return sb.ToString();
    }

    /// <summary>"Name@World" when the world is known and differs, else "Name". "" for system lines.</summary>
    public string SenderDisplay => SenderWorld.Length > 0 && SenderName.Length > 0 ? SenderName + "@" + SenderWorld : SenderName;
}

/// <summary>A styled run of text. Links span one or more consecutive segments that share the same LinkInfo instance.</summary>
public sealed class Segment
{
    public string Text { get; init; } = "";

    /// <summary>Explicit colour from the message (UIForeground), 0xRRGGBBAA; null = use the channel colour.</summary>
    public uint? Color { get; init; }

    public bool Italic { get; init; }

    /// <summary>The link this run belongs to, or null. Consecutive runs of the same link share the same instance (reference equality).</summary>
    public LinkInfo? Link { get; init; }

    /// <summary>Inline game BitmapFontIcon id (0 = none). Text holds the fallback word (e.g. "[Tank]") if known.</summary>
    public uint InlineIcon { get; init; }

    public static Segment Plain(string text) => new() { Text = text };
}

public enum LinkKind : byte
{
    None = 0,
    Item = 1,
    Map = 2,
    Player = 3,
    Url = 4,
    Quest = 5,
    Status = 6,
    PartyFinder = 7,
    /// <summary>Another plugin's link (DalamudLinkPayload): PluginName and the command id in RowId. A click hands it to that
    /// plugin through Dalamud's link handlers. Kept for this session only: history saves its text, never the link.</summary>
    Plugin = 8,
    Achievement = 9,
    /// <summary>The game's emote link (RowId = Emote sheet row). A click opens the Emotes window on that emote.</summary>
    Emote = 10,
}

/// <summary>
/// Everything needed to act on a link without the original SeString. Flat (one class, unused fields default)
/// so it serialises trivially into history. Only the fields of the given Kind are meaningful.
/// </summary>
public sealed class LinkInfo
{
    public LinkKind Kind { get; init; }

    // Item: ItemId is the base id (no HQ/collectible offset). EventItem ids (>= 2,000,000) are kept as-is.
    public uint ItemId { get; init; }
    public bool Hq { get; init; }
    public bool Collectible { get; init; }

    // Map: raw values rebuild the flag exactly (MapLinkPayload(territory, map, rawX, rawY)); X/Y are the "nice" map coords for display.
    public uint TerritoryId { get; init; }
    public uint MapId { get; init; }
    public int RawX { get; init; }
    public int RawY { get; init; }
    public float X { get; init; }
    public float Y { get; init; }
    public string PlaceName { get; init; } = "";

    // Player
    public string PlayerName { get; init; } = "";
    public uint WorldId { get; init; }
    public string WorldName { get; init; } = "";

    // Url (already normalised: has a scheme, http or https only)
    public string Url { get; init; } = "";

    /// <summary>Quest / Status / PartyFinder listing row id; for Plugin the command id.</summary>
    public uint RowId { get; init; }

    // PartyFinder: the high 32 bits of the listing id (PartyFinderLinks.ListingOf); RowId holds the low 32 bits
    public uint ListingHigh { get; init; }
    // PartyFinder: the id was read whole (ListingHigh is real). False on lines saved before "lh" existed: those stay text.
    public bool ListingWhole { get; init; }

    // Plugin: the internal name of the plugin that made the link (DalamudLinkPayload.Plugin)
    public string PluginName { get; init; } = "";

    public static LinkInfo ForItem(uint itemId, bool hq, bool collectible = false) => new() { Kind = LinkKind.Item, ItemId = itemId, Hq = hq, Collectible = collectible };
    public static LinkInfo ForPlayer(string name, uint worldId, string worldName) => new() { Kind = LinkKind.Player, PlayerName = name, WorldId = worldId, WorldName = worldName };
    public static LinkInfo ForUrl(string url) => new() { Kind = LinkKind.Url, Url = url };
    public static LinkInfo ForMap(uint territoryId, uint mapId, int rawX, int rawY, float x, float y, string placeName) =>
        new() { Kind = LinkKind.Map, TerritoryId = territoryId, MapId = mapId, RawX = rawX, RawY = rawY, X = x, Y = y, PlaceName = placeName ?? "" };
    /// <summary>Quest / Status / PartyFinder link (row id = quest id, status id, or listing id).</summary>
    public static LinkInfo ForRow(LinkKind kind, uint rowId) => new() { Kind = kind, RowId = rowId };
    /// <summary>Another plugin's link; with no plugin name it is plain text (Kind None).</summary>
    public static LinkInfo ForPlugin(string? plugin, uint commandId) =>
        string.IsNullOrEmpty(plugin) ? new LinkInfo() : new() { Kind = LinkKind.Plugin, PluginName = plugin, RowId = commandId };
}
