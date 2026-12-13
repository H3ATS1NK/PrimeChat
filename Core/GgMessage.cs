// Optional after-duty message (opt-in, off by default): one plain-text message after a duty completes ("GGWP").
// The game side is Game/GgDriver.cs; this file is the whole decision and is tested offline (tests/.../GgMessageTests.cs).
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>Where the message goes. Alliance goes to the alliance only while one exists, else to the party.</summary>
public enum GgChannel : byte { Party, Alliance, Say }

/// <summary>The player's set-up (Prime Chat settings, "After a duty").</summary>
public sealed class GgSettings
{
    public const float MaxDelaySeconds = 30f;
    public const int MaxTextLength = 400;

    public bool Enabled { get; set; } = false;
    /// <summary>One message per line; with several lines one is picked at random (never the same one twice in a row).</summary>
    public string Messages { get; set; } = "GGWP";
    public float DelaySeconds { get; set; } = 3f;
    public GgChannel Channel { get; set; } = GgChannel.Party;
}

/// <summary>What the game says this frame. <paramref name="OtherPlayers"/>: party members that are players other than
/// you (an NPC companion has no content id and does not count). <paramref name="Typing"/>: Prime Chat's input box holds
/// text or has the keyboard, the controller keyboard is open, or the game's own chat input is in use.</summary>
public readonly record struct GgFacts(bool LoggedIn, uint Territory, bool BoundByDuty, bool BetweenAreas,
    int OtherPlayers, bool InAlliance, bool Typing);

public enum GgStep : byte
{
    /// <summary>Nothing waiting.</summary>
    Idle,
    /// <summary>Waiting for the delay, or for the player to stop typing.</summary>
    Waiting,
    /// <summary>Send <see cref="GgDecision.Text"/> now (then call MarkSent, or Drop / leave it waiting if the game was busy).</summary>
    Send,
    /// <summary>The waiting message was dropped; <see cref="GgDecision.Reason"/> says why.</summary>
    Dropped,
}

public readonly record struct GgDecision(GgStep Step, string Text = "", SendChannel Channel = SendChannel.Party, string Reason = "");

/// <summary>
/// One message per duty completion, after the player's delay, to people who can read it:
/// - armed only by a duty completion (Dalamud IDutyState.DutyCompleted), and only once per stay in that duty's area;
/// - never alone or with NPC companions only (checked when the duty completes and again when it would send);
/// - never after the player has left the duty (another area, a loading screen, no longer bound by duty, logged out);
/// - never while the player is typing: it waits until the box is free, and drops the message if that takes longer than
///   <see cref="LateMs"/> past the delay (a "GG" long after the moment reads as noise, and the player's own line wins);
/// - only messages, never commands: a line that starts with "/" is skipped.
/// </summary>
public sealed class GgMessage
{
    /// <summary>How long past the delay a message may still go (typing, the game's send queue busy).</summary>
    public const long LateMs = 15_000;

    private uint armedTerritory; // 0: nothing waiting
    private long dueAt;
    private uint handledTerritory; // the area whose completion was handled; cleared once the player is elsewhere
    private string lastText = "";
    private readonly Func<int, int> pick;

    /// <param name="pick">Returns a number in [0, n): which of n messages to use (tests pass a fixed one).</param>
    public GgMessage(Func<int, int>? pick = null)
    {
        var rng = new Random();
        this.pick = pick ?? (n => rng.Next(n));
    }

    public bool Pending => armedTerritory != 0;

    /// <summary>The duty in <paramref name="territory"/> was completed. Arms the message unless it is switched off, the
    /// player has nobody to read it, or this stay already had one.</summary>
    public bool OnCompleted(uint territory, int otherPlayers, long now, GgSettings? s)
    {
        if (s == null || !s.Enabled || territory == 0) return false;
        if (handledTerritory == territory) return false; // once per completion: a second event in the same stay is ignored
        handledTerritory = territory;
        if (otherPlayers <= 0) return false; // alone, Trust, Duty Support, solo duty
        if (Usable(s.Messages).Count == 0) return false;
        armedTerritory = territory;
        dueAt = now + (long)(Math.Clamp(s.DelaySeconds, 0f, GgSettings.MaxDelaySeconds) * 1000f);
        return true;
    }

    /// <summary>Every framework tick.</summary>
    public GgDecision Tick(in GgFacts f, long now, GgSettings? s)
    {
        // the stay is over once the player is in another area: the next completion of the same duty counts again
        if (handledTerritory != 0 && f.LoggedIn && !f.BetweenAreas && f.Territory != handledTerritory) handledTerritory = 0;
        if (!f.LoggedIn) handledTerritory = 0;
        if (armedTerritory == 0) return new GgDecision(GgStep.Idle);

        if (s == null || !s.Enabled) return Drop("switched off");
        if (!f.LoggedIn || f.BetweenAreas || f.Territory != armedTerritory || !f.BoundByDuty) return Drop("you left the duty");
        if (f.OtherPlayers <= 0) return Drop("nobody else is in the party");
        if (now < dueAt) return new GgDecision(GgStep.Waiting);
        if (now - dueAt > LateMs) return Drop(f.Typing ? "you were typing" : "too late");
        if (f.Typing) return new GgDecision(GgStep.Waiting);

        var texts = Usable(s.Messages);
        if (texts.Count == 0) return Drop("no message set");
        var text = texts.Count == 1 ? texts[0] : PickOther(texts);
        var ch = s.Channel switch
        {
            GgChannel.Say => SendChannel.Say,
            GgChannel.Alliance when f.InAlliance => SendChannel.Alliance,
            _ => SendChannel.Party,
        };
        return new GgDecision(GgStep.Send, text, ch);
    }

    /// <summary>The game took the line: nothing waits any more.</summary>
    public void MarkSent(string text)
    {
        lastText = text;
        armedTerritory = 0;
    }

    /// <summary>Drops the waiting message (the send was refused, or the plugin unloads).</summary>
    public void Drop() => armedTerritory = 0;

    private GgDecision Drop(string reason)
    {
        armedTerritory = 0;
        return new GgDecision(GgStep.Dropped, Reason: reason);
    }

    private string PickOther(List<string> texts)
    {
        var others = texts.FindAll(t => !string.Equals(t, lastText, StringComparison.Ordinal));
        if (others.Count == 0) others = texts;
        var i = pick(others.Count);
        return others[Math.Clamp(i, 0, others.Count - 1)];
    }

    /// <summary>The lines that can be sent: trimmed, not empty, no command ("/..."), at most MaxTextLength characters.</summary>
    public static List<string> Usable(string? messages)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(messages)) return list;
        foreach (var raw in messages.Split('\n'))
        {
            var t = raw.Trim();
            if (t.Length == 0 || t[0] == '/' || t.Length > GgSettings.MaxTextLength) continue;
            if (!list.Contains(t)) list.Add(t);
        }
        return list;
    }

    /// <summary>A party member counts as someone to read the message when it has a content id (a character of an account)
    /// that is not the player's own. Trust and Duty Support NPCs have none.</summary>
    public static bool IsOtherPlayer(ulong contentId, ulong ownContentId) => contentId != 0 && contentId != ownContentId;

    public static string ChannelLabel(GgChannel c) => c switch
    {
        GgChannel.Alliance => "Alliance (Party when there is none)",
        GgChannel.Say => "Say",
        _ => "Party",
    };
}
