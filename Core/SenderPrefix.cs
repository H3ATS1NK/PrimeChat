// Pure. Same-sender grouping (2026-12-12): one place that says how a line names its sender.
namespace PrimeChat.Core;

/// <summary>
/// The sender part of a chat line: Lead + Alliance + Job + Name + Sep (">> " + "Name@World" + ": " for a tell you sent,
/// "Name" + " >> " for one you got, "Name" + " " for an emote, "Name" + ": " otherwise). Alliance is the sender's alliance on
/// an alliance line ("(B) ", see <see cref="AllianceLetters"/>), Job a party member's job tag ("WHM ", see
/// <see cref="PartyTags"/>), Party its colour and icon. The chat window and the desktop window draw it from here. A grouped
/// line (<see cref="RowBuilder"/>, ShowHeader false) leaves it out but keeps its width, so its text starts right under the
/// first line's text. Empty for a system line and for a styled action line in RP mode.
/// </summary>
public readonly struct SenderPrefix
{
    public SenderPrefix(string lead, string name, string sep, PartyTags.Tag party = default, string alliance = "")
    {
        Lead = lead;
        Name = name;
        Sep = sep;
        Party = party;
        allianceOrNull = alliance;
    }

    public string Lead { get; }
    public string Name { get; }
    public string Sep { get; }
    /// <summary>The party tag: role colour for the name, job text, job icon (all empty when none).</summary>
    public PartyTags.Tag Party { get; }
    /// <summary>The job's short name and a space before the name, or "".</summary>
    public string Job => Party.Text;
    /// <summary>The sender's alliance on an alliance line ("(B) "), or "".</summary>
    public string Alliance => allianceOrNull ?? ""; // never null, also for default(SenderPrefix)
    private readonly string? allianceOrNull;

    /// <summary>True when the line shows a sender.</summary>
    public bool Shown => !string.IsNullOrEmpty(Name);

    public SenderPrefix WithNameFormat(NameDisplayMode mode, int gameLogNameType) =>
        Shown ? new SenderPrefix(Lead, NameFormat.Apply(Name, mode, gameLogNameType), Sep, Party, Alliance) : this;

    /// <summary>The whole prefix as one string (for measuring). An icon is not in it: the chat window measures that itself.</summary>
    public override string ToString() => Shown ? Lead + Alliance + Job + Name + Sep : "";

    public static SenderPrefix Of(ChatMessage m, bool textMarks, bool rpMode = false) => Of(m, textMarks, PartyTagMode.Off, null, rpMode: rpMode);

    /// <summary>The sender part with its party tag (<see cref="PartyTags.For"/>) and, with allianceLetters on, its alliance
    /// on an alliance line (<see cref="AllianceLetters.For"/>).</summary>
    public static SenderPrefix Of(ChatMessage m, bool textMarks, PartyTagMode partyTags, JobTable? jobs, bool allianceLetters = false, bool rpMode = false)
    {
        if (m == null || m.SenderName.Length == 0 || ActionLines.HidesName(m, textMarks, rpMode)) return default;
        var name = m.SenderDisplay;
        var tag = PartyTags.For(m, partyTags, jobs);
        var alliance = AllianceLetters.For(m, allianceLetters);
        return m.Channel switch
        {
            ChatChannel.TellOutgoing => new SenderPrefix(">> ", name, ": ", tag, alliance),
            ChatChannel.TellIncoming or ChatChannel.GmTell => new SenderPrefix("", name, " >> ", tag, alliance),
            ChatChannel.CustomEmote or ChatChannel.StandardEmote => new SenderPrefix("", name, " ", tag, alliance),
            _ => new SenderPrefix("", name, ": ", tag, alliance),
        };
    }
}
