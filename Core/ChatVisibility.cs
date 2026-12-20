// Pure. Is any chat on screen, and when to offer a way back. See docs/dev/DESIGN.md §6.5.
using System;
using System.Globalization;

namespace PrimeChat.Core;

/// <summary>What the game reports about one of its windows (an "addon"): read on the framework thread.</summary>
public readonly record struct AddonLook(bool Found, bool Visible, int X, int Y, int Width, int Height, float Scale, byte Alpha);

public static class ChatVisibility
{
    /// <summary>At least this many pixels of the window must be inside the screen, both ways, to count as seen.</summary>
    public const int MinOnScreenPx = 24;

    /// <summary>Shown, not fully transparent, with a size, and at least partly inside the screen.</summary>
    public static bool OnScreen(AddonLook a, int screenW, int screenH)
    {
        if (!a.Found || !a.Visible || a.Alpha == 0 || screenW <= 0 || screenH <= 0) return false;
        var scale = a.Scale > 0 && float.IsFinite(a.Scale) ? a.Scale : 1f;
        var w = (int)MathF.Round(a.Width * scale);
        var h = (int)MathF.Round(a.Height * scale);
        if (w <= 0 || h <= 0) return false;
        var overlapW = Math.Min(a.X + w, screenW) - Math.Max(a.X, 0);
        var overlapH = Math.Min(a.Y + h, screenH) - Math.Max(a.Y, 0);
        return overlapW >= Math.Min(MinOnScreenPx, w) && overlapH >= Math.Min(MinOnScreenPx, h);
    }

    /// <summary>The game is not showing its own UI: the player's "hide UI" key, or a cutscene. Nothing of the game's
    /// (its chat log, tooltips, HUD parts) is expected on screen then, whether or not PrimeChat stays drawn.</summary>
    public static bool GameUiOff(bool uiHiddenByPlayer, bool cutscene) => uiHiddenByPlayer || cutscene;

    /// <summary>PrimeChat itself is not drawn because the game hides its UI: always with the player's "hide UI" key, and
    /// in a cutscene only when the player does not keep PrimeChat there (ChatSettings.ShowInCutscenes).</summary>
    public static bool PrimeChatHiddenByGame(bool uiHiddenByPlayer, bool cutscene, bool keepInCutscenes)
        => uiHiddenByPlayer || (cutscene && !keepInCutscenes);

    /// <summary>One diag line (numbers only).</summary>
    public static string Describe(AddonLook a, int screenW, int screenH)
    {
        var c = CultureInfo.InvariantCulture;
        if (!a.Found) return "not found";
        return "shown " + a.Visible + ", at " + a.X.ToString(c) + "," + a.Y.ToString(c) + ", size " + a.Width.ToString(c) + "x"
               + a.Height.ToString(c) + ", scale " + a.Scale.ToString("0.##", c) + ", opacity " + a.Alpha.ToString(c) + "/255, screen "
               + screenW.ToString(c) + "x" + screenH.ToString(c) + ", on screen " + OnScreen(a, screenW, screenH);
    }
}

/// <summary>
/// "Never no chat": when the player is in the game with its UI showing, PrimeChat is not on screen and neither is the
/// game's own chat log, for <see cref="AfterMs"/>, a small "Open chat" button is offered. "Not now" hides it until the
/// plugin loads again (a player may play without any chat on purpose).
/// </summary>
public sealed class NoChatGuard
{
    public const long AfterMs = 3000;

    private long since;   // when "no chat" began; 0 = a chat is visible
    private bool dismissed;

    public bool Showing { get; private set; }
    public int TimesShown { get; private set; }
    public long Since => since;

    /// <param name="gameHidesUi">cutscene, group pose or the player's "hide UI": nothing is expected on screen then</param>
    public bool Update(bool loggedIn, bool gameHidesUi, bool primeChatDrawn, bool nativeOnScreen, long nowMs)
    {
        var noChat = loggedIn && !gameHidesUi && !primeChatDrawn && !nativeOnScreen;
        if (!noChat)
        {
            since = 0;
            Showing = false;
            return false;
        }
        if (since == 0) since = nowMs == 0 ? 1 : nowMs;
        var show = !dismissed && nowMs - since >= AfterMs;
        if (show && !Showing) TimesShown++;
        Showing = show;
        return show;
    }

    /// <summary>"Not now": stay hidden for the rest of this load.</summary>
    public void Dismiss()
    {
        dismissed = true;
        Showing = false;
    }
}

/// <summary>
/// Only the player closes PrimeChat's window. Dalamud also closes a focused plugin window on the controller's B /
/// Circle (it ignores RespectCloseHotkey for that); such a close must not count, or "window closed" is saved and the
/// chat is gone after every reload. <see cref="Asked"/> marks the player's own close (title-bar X, /pchat);
/// <see cref="Check"/>, once per frame before Dalamud handles open/close, undoes any other close.
/// </summary>
public sealed class CloseGate
{
    private bool asked;
    private bool openAtLastCheck;

    public CloseGate(bool openNow) => openAtLastCheck = openNow;

    public void Asked() => asked = true;

    /// <summary>True when a close the player did not ask for was undone (isOpen is set back to true).</summary>
    public bool Check(ref bool isOpen)
    {
        var undone = false;
        if (!isOpen && openAtLastCheck && !asked)
        {
            isOpen = true;
            undone = true;
        }
        asked = false; // good for one check only: a close asked for and then undone by an open must not excuse a later one
        openAtLastCheck = isOpen;
        return undone;
    }
}
