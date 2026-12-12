// Pure: no Dalamud / game types in this folder.
using System;

namespace PrimeChat.Core;

/// <summary>
/// The '/' key started a command (typed while PrimeChat held the keyboard, or the game's own chat key redirected here):
/// PrimeChat's input must start with '/', so what follows is never sent as plain text on the tab's channel.
///
/// Why a class of its own (2026-12-12, a tester's report: "/pchat" went out as "pchat"):
///  - the box only takes focus a frame or more after the key, so the '/' is put in by PrimeChat, not typed into it. The
///    old prefill replaced an EMPTY box only, one frame later; a letter typed in between dropped the '/' silently.
///    <see cref="Apply"/> puts the '/' in front of whatever was typed since the key, never doubled.
///  - the wait is timed (<see cref="WaitMs"/>), not counted in frames, so a slow frame rate does not end it early.
///  - <see cref="Guard"/> catches whatever still slips through: a line that began with the '/' key but has no '/' at
///    Enter is held once (put back with its '/'), never sent. Only lines the '/' key started are held: a first word
///    that merely matches a command ("say", "wave", "random") is ordinary chat and goes out as typed.
/// Draw thread only (the game thread).
/// </summary>
public sealed class SlashIntent
{
    /// <summary>How long the box may take to get the keyboard after the '/' key.</summary>
    public const long WaitMs = 1500;

    private bool waiting;
    private long requestedAt;
    private bool emptyAtKey;
    private bool insert;
    private bool armed;

    /// <summary>A '/' key is waiting for the box to get the keyboard.</summary>
    public bool Waiting => waiting;
    /// <summary>The box's next callback must put the '/' in front (<see cref="Apply"/>).</summary>
    public bool PendingInsert => insert;
    /// <summary>The line in the box began with the '/' key: Enter checks it (<see cref="Guard"/>).</summary>
    public bool Armed => armed;

    /// <summary>
    /// The '/' key was pressed. boxEmptyAtKey: the box held nothing when the key came (a draft typed before is left as it is).
    /// </summary>
    public void Request(long now, bool boxEmptyAtKey)
    {
        waiting = true;
        requestedAt = now;
        emptyAtKey = boxEmptyAtKey;
    }

    /// <summary>
    /// Once per frame after the box was drawn. True when a '/' was queued for the box (for the diag count).
    /// </summary>
    public bool Step(long now, bool active, string boxText)
    {
        if (!waiting) return false;
        if (!active)
        {
            if (now - requestedAt > WaitMs) waiting = false;
            return false;
        }
        waiting = false;
        boxText ??= "";
        if (boxText.TrimStart().StartsWith('/')) { armed = true; return false; } // the typed '/' reached the box itself
        if (!emptyAtKey && boxText.Length > 0) return false; // a draft from before the key: not ours to change
        insert = true;
        armed = true;
        return true;
    }

    /// <summary>The box's text with the pending '/' in front (the box's callback). Unchanged when nothing is pending.</summary>
    public string Apply(string buffer)
    {
        buffer ??= "";
        if (!insert) return buffer;
        insert = false;
        return buffer.TrimStart().StartsWith('/') ? buffer : "/" + buffer.TrimStart();
    }

    /// <summary>
    /// Enter, before anything is sent. null: send the line as typed. Otherwise the line began with the '/' key and lost
    /// its '/': do not send; put this text (the '/' back in front) in the box. Holds once per '/' key, so a line the
    /// player really means as chat goes out on the next Enter after taking the '/' out again.
    /// </summary>
    public string? Guard(string typed)
    {
        var wasArmed = armed || insert; // a '/' still pending never reached the box: it belongs in front all the same
        Reset();
        var t = (typed ?? "").TrimStart();
        if (!wasArmed || t.Length == 0 || t.StartsWith('/')) return null;
        return "/" + t;
    }

    /// <summary>The box gave up the keyboard (Esc, a click elsewhere) or the line was sent: the '/' key is over.</summary>
    public void Reset()
    {
        waiting = false;
        insert = false;
        armed = false;
    }
}
