// Pure.
namespace PrimeChat.Core;

/// <summary>
/// The game's chat icons (the ids of Dalamud's <c>BitmapFontIcon</c>) that mean something in a chat line, as the short word
/// Prime Chat shows in their place: "[Tank]", "[WHM]", "[Mentor]". Any other icon shows nothing, as before. (Drawing the
/// real icons is for after launch.)
///
/// Sources, checked against each other on 11 Dec 2026 (game 2026.11.25), read-only through Lumina:
///  - id to meaning: Dalamud's BitmapFontIcon names, against the game's own icon art for each id (common/font/gfdata.gfd
///    and fonticon_ps5.tex, drawn side by side). Every id here matched.
///  - job words: the game's ClassJob sheet. Each job icon's name matched a ClassJob row; the word is that row's
///    abbreviation.
///  - Novice Network words: the game's OnlineStatus sheet. Each icon matched the row's own icon. 79 reads
///    "Battle Mentor": the sheet's "Battle Mentor" and "PvE Mentor" rows share one icon.
///  - role words (Tank, Healer, DPS, Crafter, Gatherer): the icon art (shield, cross, sword, hammer, pick).
/// </summary>
public static class IconWords
{
    /// <summary>The words' colour, 0xRRGGBBAA: the theme's muted grey, so they read as a mark, not as typed text.</summary>
    public const uint Rgba = 0xA0A0A0FF;

    public static string? For(uint id) => id switch
    {
        77 => "New Adventurer",
        78 => "Mentor",
        79 => "Battle Mentor",
        80 => "Trade Mentor",
        81 => "PvP Mentor",
        95 => "Returner",
        82 => "Tank",
        83 => "Healer",
        84 => "DPS",
        85 => "Crafter",
        86 => "Gatherer",
        128 => "GLA", 129 => "PGL", 130 => "MRD", 131 => "LNC", 132 => "ARC", 133 => "CNJ", 134 => "THM",
        135 => "CRP", 136 => "BSM", 137 => "ARM", 138 => "GSM", 139 => "LTW", 140 => "WVR", 141 => "ALC", 142 => "CUL",
        143 => "MIN", 144 => "BTN", 145 => "FSH",
        146 => "PLD", 147 => "MNK", 148 => "WAR", 149 => "DRG", 150 => "BRD", 151 => "WHM", 152 => "BLM",
        153 => "ACN", 154 => "SMN", 155 => "SCH", 156 => "ROG", 157 => "NIN", 158 => "MCH", 159 => "DRK",
        160 => "AST", 161 => "SAM", 162 => "RDM", 163 => "BLU", 164 => "GNB", 165 => "DNC", 166 => "RPR",
        167 => "SGE", 170 => "VPR", 171 => "PCT", 183 => "BST",
        _ => null,
    };
}
