// Pure. Party tags (2026-12-12): the role colour and job of party and alliance members on their names.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>How a party or alliance member's name is marked in chat lines.</summary>
public enum PartyTagMode : byte
{
    Off = 0,
    /// <summary>The name in its role colour.</summary>
    Colour = 1,
    /// <summary>The role colour and the job's short name before it ("WHM").</summary>
    ColourAndJob = 2,
    /// <summary>The role colour and the game's job icon before it.</summary>
    ColourAndIcon = 3,
}

/// <summary>The game's three party roles. Crafters, gatherers and unknown jobs have none.</summary>
public enum PartyRole : byte
{
    None = 0,
    Tank = 1,
    Healer = 2,
    Dps = 3,
}

/// <summary>
/// Every job's short name, role and icon, read once from the game's ClassJob sheet (Game/JobSheet.cs). Immutable; thread-safe.
///
/// Sources (read with Lumina from the installed client, 12 Dec 2026):
///  - ClassJob.Abbreviation: the short name ("WHM"), in the client's language.
///  - ClassJob.Role: 1 tank (GLA PLD MRD WAR DRK GNB), 2 melee (PGL MNK LNC DRG ROG NIN SAM RPR VPR BST), 3 ranged and
///    casters (ARC BRD MCH DNC THM BLM ACN SMN RDM BLU PCT), 4 healer (CNJ WHM SCH AST SGE), 0 for crafters and
///    gatherers. Second source: xivdev's EXDSchema names the same values; every row read agrees with each job's role
///    in the game.
///  - Icons 062100 + job id: the game's role-framed job icons (tank blue, healer green, DPS red, crafter and gatherer
///    grey), present for jobs 1 to 43; each picture was drawn and checked against its job.
/// </summary>
public sealed class JobTable
{
    /// <summary>First icon of the game's role-framed job icons (ui/icon/062000/0621xx.tex): icon = this + job id.</summary>
    public const uint IconBase = 62100;

    public static readonly JobTable Empty = new(Array.Empty<string>(), Array.Empty<PartyRole>());

    private readonly string[] abbrev;
    private readonly PartyRole[] roles;

    private JobTable(string[] abbrev, PartyRole[] roles)
    {
        this.abbrev = abbrev;
        this.roles = roles;
    }

    public int Count => abbrev.Length;

    /// <summary>The table from sheet rows: (row id, abbreviation, the sheet's Role byte). Ids above 255 are left out.</summary>
    public static JobTable From(IEnumerable<(uint Id, string Abbreviation, byte Role)>? rows)
    {
        var max = -1;
        var list = new List<(uint, string, byte)>();
        if (rows != null)
        {
            foreach (var r in rows)
            {
                if (r.Id == 0 || r.Id > 255) continue;
                list.Add(r);
                max = Math.Max(max, (int)r.Id);
            }
        }
        if (max < 0) return Empty;
        var a = new string[max + 1];
        var ro = new PartyRole[max + 1];
        for (var i = 0; i < a.Length; i++) a[i] = "";
        foreach (var (id, ab, role) in list)
        {
            a[id] = (ab ?? "").Trim();
            ro[id] = PartyTags.RoleOf(role);
        }
        return new JobTable(a, ro);
    }

    /// <summary>The job's short name, "" when unknown.</summary>
    public string Abbreviation(byte job) => job < abbrev.Length ? abbrev[job] : "";

    public PartyRole Role(byte job) => job < roles.Length ? roles[job] : PartyRole.None;

    /// <summary>True when the sheet has this job (a tag can be shown for it).</summary>
    public bool Knows(byte job) => job != 0 && job < abbrev.Length && abbrev[job].Length > 0;

    /// <summary>The job's icon, 0 when the job is unknown.</summary>
    public uint Icon(byte job) => Knows(job) ? IconBase + job : 0u;
}

/// <summary>One party or alliance member as the game lists them: name, home world, current job.</summary>
public readonly struct RosterEntry
{
    public RosterEntry(string name, uint homeWorld, byte job, byte group = 0)
    {
        Name = name ?? "";
        HomeWorld = homeWorld;
        Job = job;
        Group = group;
    }

    public string Name { get; }
    public uint HomeWorld { get; }
    public byte Job { get; }
    /// <summary>Their alliance group in an alliance, 1 = A ... 6 = F; 0 unknown or no alliance (<see cref="AllianceLetters"/>).</summary>
    public byte Group { get; }
}

/// <summary>The rules of party tags: who gets one, its colour, its text.</summary>
public static class PartyTags
{
    /// <summary>Role colours, 0xRRGGBBAA. The game's three role families (its job icons: tank blue, healer green, DPS red),
    /// in shades that read on Prime Chat's dark background next to every channel colour.</summary>
    public const uint TankRgba = 0x6AA8FFFF;
    public const uint HealerRgba = 0x86D66AFF;
    public const uint DpsRgba = 0xF07070FF;

    /// <summary>The sheet's Role byte as a party role: 1 tank, 2 (melee) and 3 (ranged, casters) DPS, 4 healer (<see cref="JobTable"/>).</summary>
    public static PartyRole RoleOf(byte sheetRole) => sheetRole switch
    {
        1 => PartyRole.Tank,
        2 or 3 => PartyRole.Dps,
        4 => PartyRole.Healer,
        _ => PartyRole.None,
    };

    /// <summary>The role's colour, null for no role (the name keeps the channel colour).</summary>
    public static uint? Rgba(PartyRole role) => role switch
    {
        PartyRole.Tank => TankRgba,
        PartyRole.Healer => HealerRgba,
        PartyRole.Dps => DpsRgba,
        _ => null,
    };

    /// <summary>
    /// The job of the member with this name and home world, 0 when nobody matches. A line without a world (your own lines,
    /// some system lines) matches by name alone, but only when exactly one member has that name.
    /// </summary>
    public static byte JobOf(IReadOnlyList<RosterEntry>? roster, string? name, uint homeWorld)
    {
        if (roster == null || roster.Count == 0 || string.IsNullOrEmpty(name)) return 0;
        byte found = 0;
        var matches = 0;
        for (var i = 0; i < roster.Count; i++)
        {
            var e = roster[i];
            if (e.Job == 0 || !string.Equals(e.Name, name, StringComparison.Ordinal)) continue;
            if (homeWorld != 0 && e.HomeWorld != 0)
            {
                if (e.HomeWorld == homeWorld) return e.Job; // name and world: that one
                continue;
            }
            found = e.Job;
            matches++;
        }
        return matches == 1 ? found : (byte)0;
    }

    /// <summary>The tag for a line: the role colour, the text before the name ("WHM ") and the icon, all empty when the
    /// line shows no tag (setting off, no job known, or a job the sheet does not have).</summary>
    public static Tag For(ChatMessage? m, PartyTagMode mode, JobTable? jobs)
    {
        if (m == null || mode == PartyTagMode.Off || jobs == null || m.SenderJob == 0 || m.SenderName.Length == 0) return default;
        if (!jobs.Knows(m.SenderJob)) return default;
        var role = jobs.Role(m.SenderJob);
        var colour = Rgba(role);
        return mode switch
        {
            PartyTagMode.ColourAndJob => new Tag(colour, jobs.Abbreviation(m.SenderJob) + " ", 0),
            PartyTagMode.ColourAndIcon => new Tag(colour, "", jobs.Icon(m.SenderJob)),
            _ => new Tag(colour, "", 0),
        };
    }

    /// <summary>The colour (0xRRGGBBAA) the sender's name takes from its tag, or null. A colour the player picked for the
    /// line (<see cref="OwnColours.For"/>: their own say and tell lines, a tell partner's tells) wins: the name keeps it,
    /// and the job's short name or icon still shows the role.</summary>
    public static uint? NameColour(Tag tag, uint? own) => own.HasValue ? null : tag.Colour;

    /// <summary>What a line shows on its sender's name. Colour null = the channel colour.</summary>
    public readonly struct Tag
    {
        public Tag(uint? colour, string text, uint icon)
        {
            Colour = colour;
            textOrNull = text ?? "";
            Icon = icon;
        }

        public uint? Colour { get; }
        /// <summary>The job's short name and a space, or "".</summary>
        public string Text => textOrNull ?? ""; // never null, also for default(Tag)
        private readonly string? textOrNull;
        /// <summary>The job icon id, or 0.</summary>
        public uint Icon { get; }
        public bool Shown => Colour.HasValue || Text.Length > 0 || Icon != 0;
    }
}
