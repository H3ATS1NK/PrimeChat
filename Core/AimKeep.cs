// Pure. 0.2.1 review fix (tell tabs S3, widened): the input box's one aim rule as a small state, so the chat window and
// the pop-out keep a typed line on its channel and person the same way, and every case is testable.
namespace PrimeChat.Core;

/// <summary>
/// Whether the input box keeps a typed line on its own channel and person. The keep starts when the tab on screen
/// changes without the player picking it (closed, hidden at logout, closed elsewhere) while a line is typed
/// (InputAim.FollowsTab said no). It ends three ways:
/// <list type="bullet">
/// <item>the line is sent: the box follows the tab on screen again (<see cref="Sent"/> returns true);</item>
/// <item>the box becomes empty (cleared by hand): the box follows the tab on screen again
/// (<see cref="ReleaseIfEmpty"/> returns true);</item>
/// <item>the player picks a channel or person by hand: that pick is the aim now and nothing re-aims, so clearing the
/// line afterwards leaves the pick (<see cref="HandPick"/>).</item>
/// </list>
/// While it holds, nothing automatic (a tab change, the partner's world being learned) changes the channel or person
/// (<see cref="MayFollow"/>).
/// </summary>
public sealed class AimKeep
{
    /// <summary>True while a typed line keeps its own channel and person.</summary>
    public bool Kept { get; private set; }

    private TabDefinition? originalTab;
    public TabDefinition? CommandTab(TabDefinition? shown) => Kept ? originalTab : shown;

    /// <summary>The tab on screen changed. follow: InputAim.FollowsTab's answer. Returns follow: true when the box takes the
    /// new tab's channel and person now.</summary>
    public bool TabChanged(bool follow, TabDefinition? tab = null)
    {
        if (follow) originalTab = tab;
        Kept = !follow;
        return follow;
    }

    /// <summary>The player chose a channel or person by hand: the keep ends without re-aiming.</summary>
    public void HandPick() => Kept = false;

    /// <summary>Called whenever the box is looked at (every frame for the tab on screen). Returns true once, when a kept
    /// box has become empty: the keep ends and the box takes the channel and person of the tab on screen.</summary>
    public bool ReleaseIfEmpty(string? draft)
    {
        if (!Kept || !string.IsNullOrWhiteSpace(draft)) return false;
        Kept = false;
        return true;
    }

    /// <summary>The line was sent. Returns true when it had been kept: the box takes the tab on screen's channel and person
    /// again (nothing is remembered on that tab).</summary>
    public bool Sent()
    {
        var kept = Kept;
        Kept = false;
        return kept;
    }

    /// <summary>The one aim rule for an automatic change of the channel or person: allowed unless a typed line is kept.</summary>
    public bool MayFollow(string? draft) => InputAim.MayFollow(Kept, draft);
}
