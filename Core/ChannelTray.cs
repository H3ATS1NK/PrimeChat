// 2026-12-12 tester request: a compact channel picker. The input bar shows the channel as its short line tag ("FC", "LS1",
// "T"); a click or the pad's A opens every channel at once as a tray. Pure (tested); UI/InputBar draws it.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>How the input bar shows the channel the next line goes to.</summary>
public enum ChannelPickerStyle : byte
{
    /// <summary>The channel's short line tag ("FC", "LS1"); a click opens the tray with every channel.</summary>
    Compact = 0,
    /// <summary>The channel's full name in a drop-down list (the look before 0.2.2).</summary>
    Full = 1,
}

/// <summary>
/// The channel tray: every send channel in four short columns (chat, groups, Linkshells, Cross-world Linkshells), so a
/// pick is one look and, on a controller, a few D-pad steps in two directions instead of up to 26 steps down one long
/// list. The compact picker's text is the same short tag the feed draws before a line (<see cref="Channels.ShortTag"/>),
/// so the input bar and the lines it produces name a channel the same way. All strings are built once: nothing here
/// allocates while drawing.
/// </summary>
public static class ChannelTray
{
    /// <summary>The tray's columns, each in its order. Every send channel is in exactly one column.</summary>
    public static IReadOnlyList<SendChannel[]> Columns { get; } = new[]
    {
        new[] { SendChannel.Say, SendChannel.Yell, SendChannel.Shout, SendChannel.Tell, SendChannel.Emote, SendChannel.Echo },
        new[] { SendChannel.Party, SendChannel.Alliance, SendChannel.FreeCompany, SendChannel.NoviceNetwork, SendChannel.PvPTeam },
        new[] { SendChannel.Ls1, SendChannel.Ls2, SendChannel.Ls3, SendChannel.Ls4, SendChannel.Ls5, SendChannel.Ls6, SendChannel.Ls7, SendChannel.Ls8 },
        new[] { SendChannel.Cwls1, SendChannel.Cwls2, SendChannel.Cwls3, SendChannel.Cwls4, SendChannel.Cwls5, SendChannel.Cwls6, SendChannel.Cwls7, SendChannel.Cwls8 },
    };

    /// <summary>Column headings, in the order of <see cref="Columns"/>.</summary>
    public static IReadOnlyList<string> Headings { get; } = new[] { "Chat", "Groups", "Linkshells", "Cross-world" };

    /// <summary>The most rows any column has (the tray's height in rows).</summary>
    public static int Rows { get; } = MaxRows();

    private static readonly int Count = Enum.GetValues(typeof(SendChannel)).Length;
    private static readonly string[] Tags = Build(c => Channels.ShortTag(SendChannels.ToChatChannel(c)));
    private static readonly string[] Tips = Build(c => SendChannels.Label(c) + " (" + SendChannels.Prefix(c) + ")\n"
        + "Click for every channel. Ctrl+Up / Ctrl+Down in the input also switch.");
    private static readonly string[] CompactLabels = Build(c => Tag(c) + "###pc_chan");
    private static readonly string[] TrayLabels = Build(c => SendChannels.Label(c) + "##pc_tray" + ((int)c).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The short tag shown in the compact picker: the feed's line tag of the channel ("S", "FC", "LS1", "CW1", "T").</summary>
    public static string Tag(SendChannel c) => (int)c < Tags.Length ? Tags[(int)c] : "?";

    /// <summary>The compact picker's tooltip: the full name, the game's command for it, and how to change it.</summary>
    public static string Tip(SendChannel c) => (int)c < Tips.Length ? Tips[(int)c] : "";

    /// <summary>The compact picker's ImGui label: the tag, with an id that stays the same whatever the channel.</summary>
    public static string CompactLabel(SendChannel c) => (int)c < CompactLabels.Length ? CompactLabels[(int)c] : "?###pc_chan";

    /// <summary>A tray entry's ImGui label: the channel's full name with an id of its own.</summary>
    public static string TrayLabel(SendChannel c) => (int)c < TrayLabels.Length ? TrayLabels[(int)c] : "?";

    /// <summary>
    /// Where the tray opens: above the picker when it fits there (the input bar sits at the bottom of the window, so the
    /// tray covers chat lines, not the box being typed in), else below. Inputs in screen pixels.
    /// </summary>
    public static bool OpensUpward(float pickerTop, float screenTop, float trayHeight) => pickerTop - screenTop >= trayHeight;

    private static string[] Build(Func<SendChannel, string> f)
    {
        var a = new string[Count];
        for (var i = 0; i < Count; i++) a[i] = f((SendChannel)i);
        return a;
    }

    private static int MaxRows()
    {
        var m = 0;
        foreach (var col in Columns) m = Math.Max(m, col.Length);
        return m;
    }
}
