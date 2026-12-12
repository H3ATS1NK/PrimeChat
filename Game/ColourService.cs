// See docs/dev/DESIGN.md §6.7.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.Config;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Channel colours: the player's override, else the game's own Log Window colour (IGameConfig UiConfig ColorSay...),
/// else Channels.DefaultColor. Game colours are cached and re-read after UiConfigChanged / login (lazily, on the
/// next request from the draw).
/// </summary>
internal sealed class ColourService : IDisposable
{
    private static readonly (ChatChannel Channel, UiConfigOption Option)[] Map = BuildMap();

    private readonly Dictionary<ChatChannel, Vector4> game = new();
    private volatile bool dirty = true;
    private bool subscribed;

    public void Start()
    {
        if (subscribed) return;
        Svc.GameConfig.UiConfigChanged += OnConfigChanged;
        subscribed = true;
    }

    public void Dispose()
    {
        if (!subscribed) return;
        Svc.GameConfig.UiConfigChanged -= OnConfigChanged;
        subscribed = false;
    }

    public void MarkDirty() => dirty = true;

    private void OnConfigChanged(object? sender, ConfigChangeEvent e)
    {
        try
        {
            if (e.Option is UiConfigOption o && (int)o is >= (int)UiConfigOption.ColorSay and <= (int)UiConfigOption.ColorGathering)
                dirty = true;
        }
        catch { dirty = true; }
    }

    /// <summary>Player override -> game colour (if UseGameColours) -> Channels.DefaultColor. Alpha 1.</summary>
    public Vector4 ChannelColour(ChatSettings s, ChatChannel c)
    {
        try
        {
            if (s.ColourOverrides != null && s.ColourOverrides.TryGetValue(c, out var o)) return FromRgba(o, opaque: true);
            if (s.UseGameColours && TryGame(c, out var g)) return g;
            return FromRgba(Channels.DefaultColor(c), opaque: true);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "channel colour");
            return Vector4.One;
        }
    }

    /// <summary>The game's own colour for the channel (or the built-in default when the game has none for it).</summary>
    public Vector4 GameChannelColour(ChatChannel c)
    {
        try
        {
            return TryGame(c, out var g) ? g : FromRgba(Channels.DefaultColor(c), opaque: true);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "game channel colour");
            return Vector4.One;
        }
    }

    private bool TryGame(ChatChannel c, out Vector4 colour)
    {
        if (dirty) Reload();
        return game.TryGetValue(c, out colour);
    }

    private void Reload()
    {
        dirty = false;
        game.Clear();
        if (!Svc.ClientState.IsLoggedIn) { dirty = true; return; } // per-character settings: read once logged in
        foreach (var (channel, option) in Map)
        {
            try
            {
                if (Svc.GameConfig.TryGet(option, out uint v)) game[channel] = FromGameValue(v);
            }
            catch (Exception ex) { BridgeLog.Warn(ex, "read game colour"); }
        }
    }

    /// <summary>
    /// The ONE place that knows the byte order of the game's colour options. Assumed 0x??RRGGBB (top byte ignored).
    /// Verify in game (DESIGN §8.3.3): Say near white, Shout orange, Party blue. If red and blue are swapped, the value
    /// is 0x??BBGGRR: swap r and b here.
    /// </summary>
    internal static Vector4 FromGameValue(uint v)
    {
        var r = (v >> 16) & 0xFF;
        var g = (v >> 8) & 0xFF;
        var b = v & 0xFF;
        return new Vector4(r / 255f, g / 255f, b / 255f, 1f);
    }

    internal static Vector4 FromRgba(uint rgba, bool opaque)
    {
        var (r, g, b, a) = Rgba.ToFloats(rgba);
        return new Vector4(r, g, b, opaque ? 1f : a);
    }

    private static (ChatChannel, UiConfigOption)[] BuildMap()
    {
        var m = new List<(ChatChannel, UiConfigOption)>
        {
            (ChatChannel.Say, UiConfigOption.ColorSay),
            (ChatChannel.Shout, UiConfigOption.ColorShout),
            (ChatChannel.TellIncoming, UiConfigOption.ColorTell),
            (ChatChannel.TellOutgoing, UiConfigOption.ColorTell),
            (ChatChannel.GmTell, UiConfigOption.ColorTell),
            (ChatChannel.Party, UiConfigOption.ColorParty),
            (ChatChannel.CrossParty, UiConfigOption.ColorParty),
            (ChatChannel.Alliance, UiConfigOption.ColorAlliance),
            (ChatChannel.FreeCompany, UiConfigOption.ColorFCompany),
            (ChatChannel.PvPTeam, UiConfigOption.ColorPvPGroup),
            (ChatChannel.PvpTeamAnnouncement, UiConfigOption.ColorPvPGroupAnnounce),
            (ChatChannel.NoviceNetwork, UiConfigOption.ColorBeginner),
            (ChatChannel.NoviceNetworkSystem, UiConfigOption.ColorBeginnerAnnounce),
            (ChatChannel.CustomEmote, UiConfigOption.ColorEmoteUser),
            (ChatChannel.StandardEmote, UiConfigOption.ColorEmote),
            (ChatChannel.Yell, UiConfigOption.ColorYell),
            (ChatChannel.CrossLinkShell1, UiConfigOption.ColorCWLS),
            (ChatChannel.CrossLinkShell2, UiConfigOption.ColorCWLS2),
            (ChatChannel.CrossLinkShell3, UiConfigOption.ColorCWLS3),
            (ChatChannel.CrossLinkShell4, UiConfigOption.ColorCWLS4),
            (ChatChannel.CrossLinkShell5, UiConfigOption.ColorCWLS5),
            (ChatChannel.CrossLinkShell6, UiConfigOption.ColorCWLS6),
            (ChatChannel.CrossLinkShell7, UiConfigOption.ColorCWLS7),
            (ChatChannel.CrossLinkShell8, UiConfigOption.ColorCWLS8),
            (ChatChannel.Damage, UiConfigOption.ColorAttackSuccess),
            (ChatChannel.Miss, UiConfigOption.ColorAttackFailure),
            (ChatChannel.Action, UiConfigOption.ColorAction),
            (ChatChannel.Item, UiConfigOption.ColorItem),
            (ChatChannel.Healing, UiConfigOption.ColorCureGive),
            (ChatChannel.GainBuff, UiConfigOption.ColorBuffGive),
            (ChatChannel.LoseBuff, UiConfigOption.ColorBuffGive),
            (ChatChannel.GainDebuff, UiConfigOption.ColorDebuffGive),
            (ChatChannel.LoseDebuff, UiConfigOption.ColorDebuffGive),
            (ChatChannel.Echo, UiConfigOption.ColorEcho),
            (ChatChannel.SystemMessage, UiConfigOption.ColorSysMsg),
            (ChatChannel.FreeCompanyAnnouncement, UiConfigOption.ColorFCAnnounce),
            (ChatChannel.FreeCompanyLoginLogout, UiConfigOption.ColorFCAnnounce),
            (ChatChannel.SystemError, UiConfigOption.ColorSysBattle), // kind 58 is the game's battle system messages
            (ChatChannel.ErrorMessage, UiConfigOption.ColorSysErr),
            (ChatChannel.GatheringSystemMessage, UiConfigOption.ColorSysGathering),
            (ChatChannel.NPCDialogue, UiConfigOption.ColorNpcSay),
            (ChatChannel.NPCDialogueAnnouncements, UiConfigOption.ColorNpcSay),
            (ChatChannel.LootNotice, UiConfigOption.ColorItemNotice),
            (ChatChannel.Progress, UiConfigOption.ColorGrowup),
            (ChatChannel.LootRoll, UiConfigOption.ColorLoot),
            (ChatChannel.Crafting, UiConfigOption.ColorCraft),
            (ChatChannel.Gathering, UiConfigOption.ColorGathering),
        };
        m.Add((ChatChannel.Ls1, UiConfigOption.ColorLS1));
        m.Add((ChatChannel.Ls2, UiConfigOption.ColorLS2));
        m.Add((ChatChannel.Ls3, UiConfigOption.ColorLS3));
        m.Add((ChatChannel.Ls4, UiConfigOption.ColorLS4));
        m.Add((ChatChannel.Ls5, UiConfigOption.ColorLS5));
        m.Add((ChatChannel.Ls6, UiConfigOption.ColorLS6));
        m.Add((ChatChannel.Ls7, UiConfigOption.ColorLS7));
        m.Add((ChatChannel.Ls8, UiConfigOption.ColorLS8));
        return m.ToArray();
    }
}
