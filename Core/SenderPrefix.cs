// Pure. Same-sender grouping (2026-12-12): one place that says how a line names its sender.
namespace PrimeChat.Core;

/// <summary>
/// The sender part of a chat line: Lead + Name + Sep (">> " + "Name@World" + ": " for a tell you sent, "Name" + " >> "
/// for one you got, "Name" + " " for an emote, "Name" + ": " otherwise). The chat window and the desktop window draw it
/// from here. A grouped line (<see cref="RowBuilder"/>, ShowHeader false) leaves it out but keeps its width, so its text
/// starts right under the first line's text. Empty for a system line and for an action line (the line is the emote).
/// </summary>
public readonly struct SenderPrefix
{
    public SenderPrefix(string lead, string name, string sep)
    {
        Lead = lead;
        Name = name;
        Sep = sep;
    }

    public string Lead { get; }
    public string Name { get; }
    public string Sep { get; }

    /// <summary>True when the line shows a sender.</summary>
    public bool Shown => !string.IsNullOrEmpty(Name);

    /// <summary>The whole prefix as one string (for measuring).</summary>
    public override string ToString() => Shown ? Lead + Name + Sep : "";

    public static SenderPrefix Of(ChatMessage m, bool textMarks)
    {
        if (m == null || m.SenderName.Length == 0 || ActionLines.HidesName(m, textMarks)) return default;
        var name = m.SenderDisplay;
        return m.Channel switch
        {
            ChatChannel.TellOutgoing => new SenderPrefix(">> ", name, ": "),
            ChatChannel.TellIncoming or ChatChannel.GmTell => new SenderPrefix("", name, " >> "),
            ChatChannel.CustomEmote or ChatChannel.StandardEmote => new SenderPrefix("", name, " "),
            _ => new SenderPrefix("", name, ": "),
        };
    }
}
