// Item link hover: the game's own item tooltip or Prime Chat's card (2026-12-12). Pure: the id the game wants, when to
// open and close the game's tooltip, whether it really showed, and where it goes so Prime Chat never covers it.
using System;

namespace PrimeChat.Core;

/// <summary>What hovering an item link shows.</summary>
public enum ItemHoverStyle : byte
{
    /// <summary>The game's own item tooltip, with what other plugins add to it (prices and the like).</summary>
    GameTooltip = 0,
    /// <summary>Prime Chat's own short card from the game data.</summary>
    PrimeChat = 1,
}

/// <summary>What the bridge does to the game's item tooltip now.</summary>
public enum TipStep : byte
{
    None,
    Open,
    Close,
}

/// <summary>One hover's answer: what to do to the game's tooltip, and whether Prime Chat draws its own card instead.</summary>
public readonly record struct TipHover(TipStep Step, bool DrawOwn);

public static class GameItemTip
{
    // Dalamud.Utility.ItemKind (Collectible 500000, Hq 1000000, EventItem 2000000) and its ItemPayload.RawItemId: the id the game
    // keeps for an item in chat, and the id the game's item tooltip and Dalamud's IGameGui.HoveredItem carry.
    public const uint CollectibleOffset = 500_000;
    public const uint HqOffset = 1_000_000;
    public const uint EventItemStart = 2_000_000;

    /// <summary>The game's id for an item link (LinkInfo keeps the base id and the HQ / collectable flags). Key items keep
    /// their own id. 0 when there is no item.</summary>
    public static uint RawId(uint itemId, bool hq, bool collectible)
    {
        if (itemId == 0) return 0;
        if (itemId >= EventItemStart) return itemId;
        if (itemId >= CollectibleOffset) return 0; // not a base id: never guess which item it is
        return itemId + (hq ? HqOffset : collectible ? CollectibleOffset : 0);
    }

    /// <summary>A key item (the game's EventItem sheet): its tooltip is the game's key item kind.</summary>
    public static bool IsKeyItem(uint rawId) => rawId >= EventItemStart;

    public const int EdgeMargin = 8;
    public const int Gap = 8;

    /// <summary>
    /// Where the game's item tooltip goes. Prime Chat is drawn over the game's own windows, so a tooltip under it cannot be
    /// read: a tooltip that touches Prime Chat goes beside it, level with the hovered link, on the side with room (the right
    /// when both have it and Prime Chat is in the screen's left half). A controller-focused link always gets its tooltip
    /// beside it (the mouse may be anywhere). Null: leave it where the game put it.
    /// </summary>
    public static (short X, short Y)? Place(HudRect tip, HudRect chat, HudRect link, int screenW, int screenH, bool fromPad)
    {
        if (!tip.IsValid || !chat.IsValid || screenW <= 0 || screenH <= 0) return null;
        if (!fromPad && !tip.Intersects(chat)) return null;
        var roomRight = screenW - EdgeMargin - (chat.Right + Gap);
        var roomLeft = chat.X - Gap - EdgeMargin;
        bool right;
        if (roomRight >= tip.Width && roomLeft >= tip.Width) right = chat.CenterX <= screenW / 2;
        else if (roomRight >= tip.Width) right = true;
        else if (roomLeft >= tip.Width) right = false;
        else right = roomRight >= roomLeft;
        var x = right ? chat.Right + Gap : chat.X - Gap - tip.Width;
        x = Math.Clamp(x, EdgeMargin, Math.Max(EdgeMargin, screenW - EdgeMargin - tip.Width));
        var y = link.IsValid ? link.Y : tip.Y;
        y = Math.Clamp(y, EdgeMargin, Math.Max(EdgeMargin, screenH - EdgeMargin - tip.Height));
        if (x == tip.X && y == tip.Y) return null;
        return ((short)Math.Clamp(x, short.MinValue, short.MaxValue), (short)Math.Clamp(y, short.MinValue, short.MaxValue));
    }
}

/// <summary>
/// The game's item tooltip for one hovered link at a time. The draw reports each frame's hover (<see cref="Hover"/>); the
/// framework update reports whether the game shows it (<see cref="Tick"/>). It opens once per hovered item and closes
/// when no item link has been hovered for <see cref="LingerFrames"/> updates. Measured, not assumed: when the game has not
/// shown it within <see cref="ConfirmFrames"/> updates, Prime Chat's own card is drawn for that hover; after
/// <see cref="MaxMisses"/> such hovers in a row (or a failed game call) the game's tooltip is not tried again until the
/// plugin reloads. Game thread only.
/// </summary>
public sealed class GameItemTipGate
{
    public const int ConfirmFrames = 8;
    public const int MaxMisses = 3;
    public const int LingerFrames = 2;

    private enum Phase : byte { Idle, Opening, Shown, Missed }

    private Phase phase;
    private uint id;
    private long hoverFrame;
    private long openedFrame;
    private int misses;

    /// <summary>The game's tooltip is not used again this session.</summary>
    public bool Broken { get; private set; }
    /// <summary>The item the game's tooltip was opened for (0 = none).</summary>
    public uint OpenId => phase is Phase.Opening or Phase.Shown ? id : 0;
    /// <summary>The game was asked to show the tooltip and it is not closed yet.</summary>
    public bool IsOpen => phase is Phase.Opening or Phase.Shown;
    /// <summary>The game shows it (seen by <see cref="Tick"/>).</summary>
    public bool IsShown => phase == Phase.Shown;
    /// <summary>No item link hovered lately: nothing to follow.</summary>
    public bool IsIdle => phase == Phase.Idle;
    /// <summary>Hovers the game did not show (diagnostics).</summary>
    public int TotalMisses { get; private set; }

    /// <summary>
    /// The draw: an item link is hovered (or controller-focused) at this frame. canUse: the game's tooltip may be used now
    /// (the setting, logged in, Prime Chat in the game window, the game's tooltip window found). Step Open: open the game's
    /// tooltip for rawId now; Close: close it (Prime Chat's card takes over). DrawOwn: draw Prime Chat's card this frame.
    /// </summary>
    public TipHover Hover(uint rawId, long frame, bool canUse)
    {
        if (Broken || !canUse || rawId == 0)
        {
            var wasOpen = IsOpen;
            phase = Phase.Idle;
            id = 0;
            return new TipHover(wasOpen ? TipStep.Close : TipStep.None, true);
        }
        hoverFrame = frame;
        if (phase == Phase.Missed && id == rawId) return new TipHover(TipStep.None, true);
        if (phase == Phase.Idle || id != rawId)
        {
            phase = Phase.Opening;
            id = rawId;
            openedFrame = frame;
            return new TipHover(TipStep.Open, false);
        }
        return new TipHover(TipStep.None, false);
    }

    /// <summary>The framework update. shown: the game's item tooltip is on screen now. Close: the bridge closes it.</summary>
    public TipStep Tick(long frame, bool shown)
    {
        if (phase == Phase.Idle) return TipStep.None;
        if (frame - hoverFrame >= LingerFrames)
        {
            var close = IsOpen;
            phase = Phase.Idle;
            id = 0;
            return close ? TipStep.Close : TipStep.None;
        }
        switch (phase)
        {
            case Phase.Opening when shown:
                phase = Phase.Shown;
                misses = 0;
                break;
            case Phase.Opening when frame - openedFrame >= ConfirmFrames:
                phase = Phase.Missed;
                TotalMisses++;
                if (++misses >= MaxMisses) Broken = true;
                return TipStep.Close;
            case Phase.Shown when !shown:
                // the game closed it while the link is still hovered (another window took it): Prime Chat's card for the
                // rest of this hover; not a miss, the game did show it
                phase = Phase.Missed;
                return TipStep.Close;
        }
        return TipStep.None;
    }

    /// <summary>A game call failed: Prime Chat's card from now on. Close: the bridge closes what may be open.</summary>
    public TipStep Fail()
    {
        Broken = true;
        var close = IsOpen;
        phase = Phase.Idle;
        id = 0;
        return close ? TipStep.Close : TipStep.None;
    }

    /// <summary>Unload, logout: close what is open. Close: the bridge closes it.</summary>
    public TipStep Reset()
    {
        var close = IsOpen;
        phase = Phase.Idle;
        id = 0;
        return close ? TipStep.Close : TipStep.None;
    }
}
