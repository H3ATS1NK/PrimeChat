// Word-wrap + run building + cache. See docs/dev/DESIGN.md §7.3.
using System;
using System.Collections.Generic;
using System.Globalization;
using Dalamud.Bindings.ImGui;
using PrimeChat.Contracts;
using PrimeChat.Core;

namespace PrimeChat.UI;

internal enum RunColour : byte
{
    /// <summary>The message's channel colour (resolved at draw time, so colour changes need no relayout).</summary>
    Channel,
    /// <summary>Run.Colour (ABGR) from the message itself.</summary>
    Explicit,
    /// <summary>Theme.Muted (timestamps).</summary>
    Muted,
    /// <summary>Run.Colour (a party member's role colour on their name), unless the line takes a colour the player picked
    /// (Core.OwnColours): then that colour, as Core.PartyTags.NameColour says. Resolved at draw time like Channel.</summary>
    Role,
    /// <summary>Luminous dialogue quote ink in Storybook RP mode.</summary>
    Quote,
}

/// <summary>A styled piece of one visual line. X/W are relative to the line start.</summary>
internal struct Run
{
    public string Text;
    public float X;
    public float W;
    public uint Colour;
    public RunColour ColourKind;
    public FontRole Font;
    public LinkInfo? Link;
    /// <summary>Part of a search match (drawn with a background).</summary>
    public bool Match;
    /// <summary>Discord-mark style of a body run (bold is already in Font; italic, underline and strikethrough are drawn).</summary>
    public MarkStyle Style;
    /// <summary>A game icon drawn in place of text (a party member's job icon), 0 for a text run. Text is "" then.</summary>
    public uint Icon;
    /// <summary>An inline bitmap icon from gfdata.gfd / fonticon_ps5.tex (0 = none).</summary>
    public uint FontIcon;
    public float FontIconAspect;
    /// <summary>Custom icon-pack icon drawn instead of Text when not None.</summary>
    public ChatIconId CustomIcon;
    /// <summary>Right-aligned header timestamp (Aether Glass).</summary>
    public bool RightAligned;
}

/// <summary>A message laid out into visual lines for one width / font generation / settings version.</summary>
internal sealed class MessageLayout
{
    public ChatMessage Message = null!;
    public Run[] Runs = Array.Empty<Run>();
    /// <summary>LineCount + 1 entries: runs of line i are [LineStart[i], LineStart[i+1]).</summary>
    public int[] LineStart = { 0, 0 };
    public int LineCount = 1;
    public bool Header;
    public bool Tag;
    public bool LongDate;
    public bool Mention;
    /// <summary>LayoutCache use counter at the last lookup (least-recently-used pruning).</summary>
    public long Stamp;
    /// <summary>LayoutCache generation this layout was measured in (an older one is stale but still drawable).</summary>
    public int Gen;
}

/// <summary>The three fonts of this frame (pointers are only valid for the current frame).</summary>
internal struct FontSet
{
    public ImFontPtr Regular, Bold, Small;
    public float RegularSize, BoldSize, SmallSize;
    /// <summary>Height of one visual line including the gap.</summary>
    public float LineHeight;
    /// <summary>Tallest font size (text box height inside a line).</summary>
    public float TextHeight;

    public readonly ImFontPtr Font(FontRole r) => r switch { FontRole.Bold => Bold, FontRole.Small => Small, _ => Regular };
    public readonly float Size(FontRole r) => r switch { FontRole.Bold => BoldSize, FontRole.Small => SmallSize, _ => RegularSize };

    /// <summary>Y offset that roughly aligns baselines of smaller fonts with the regular text.</summary>
    public readonly float YOffset(FontRole r) => (TextHeight - Size(r)) * 0.75f;

    /// <summary>Returns this set scaled proportionally to <paramref name="regularPx"/> when overridden per tab.</summary>
    public readonly FontSet ScaledTo(float regularPx)
    {
        if (regularPx < 12f || RegularSize <= 0f || MathF.Abs(regularPx - RegularSize) < 0.25f) return this;
        var ratio = Math.Clamp(regularPx, 12f, 40f) / RegularSize;
        var s = this;
        s.RegularSize = RegularSize * ratio;
        s.BoldSize = BoldSize * ratio;
        s.SmallSize = Math.Max(9f, SmallSize * ratio);
        s.TextHeight = Math.Max(s.RegularSize, Math.Max(s.BoldSize, s.SmallSize));
        s.LineHeight = MathF.Ceiling(LineHeight * ratio);
        return s;
    }
}

/// <summary>Display settings that change how a message is laid out (snapshot per frame, no allocation).</summary>
internal struct LayoutStyle
{
    public bool Timestamps, H24, Seconds, BoldSenders, TextMarks;
    public TimestampClock Clock;
    public NameDisplayMode NameMode;
    public int GameLogNameType;
    /// <summary>Which lines mention the player (first name, last name, keywords); null = none.</summary>
    public MentionMatcher? Mentions;
    /// <summary>Mentions.Key, for the layout cache key.</summary>
    public string MentionKey;
    /// <summary>How party and alliance members' names are marked (Core.PartyTags).</summary>
    public PartyTagMode PartyTags;
    /// <summary>Every job's short name, role and icon (the game's ClassJob sheet); empty until the host has read it.</summary>
    public JobTable? Jobs;
    /// <summary>Alliance lines show the sender's alliance (Core.AllianceLetters).</summary>
    public bool AllianceTags;
    /// <summary>Draw inline game icons (role/job/mentor/controller glyphs) as graphics when loaded.</summary>
    public bool InlineGameIcons;
    public bool FontIconsReady;
    public Func<uint, float>? FontIconAspect;
    public ChatAesthetic Aesthetic;
    public ChatIconPack IconPack;
    public bool ShowInlineIcons, ShowPlayerBadges, IsLightSurface;
    public bool RpHighlightQuotes, RpDimOoc, RpHideTimestamps, RpHideNonRpIcons, RpColorSpeakerNames;
    public RpStyle RpStyle;
    private readonly int BaseFlagsKey =>
        (InlineGameIcons ? (1 << 18) : 0) | (FontIconsReady ? (1 << 19) : 0)
        | ((int)Clock << 10) | ((int)NameMode << 12) | ((GameLogNameType & 7) << 15)
        | (Timestamps ? 1 : 0) | (H24 ? 2 : 0) | (Seconds ? 4 : 0) | (BoldSenders ? 8 : 0) | (TextMarks ? 16 : 0)
        | ((int)PartyTags << 5) | (Jobs is { Count: > 0 } ? 256 : 0) | (AllianceTags ? 512 : 0);

    /// <summary>The flags that change wrapping, as one number for the layout cache key (a setting that is not here never re-measures the feed).</summary>
    public readonly long FlagsKey =>
        (long)BaseFlagsKey
        | ((ShowInlineIcons ? 1L : 0L) << 20) | ((ShowPlayerBadges ? 1L : 0L) << 21) | ((IsLightSurface ? 1L : 0L) << 22)
        | ((long)Aesthetic << 23) | ((long)IconPack << 27)
        | ((RpHighlightQuotes ? 1L : 0L) << 31) | ((RpDimOoc ? 1L : 0L) << 32)
        | ((RpHideTimestamps ? 1L : 0L) << 33) | ((RpHideNonRpIcons ? 1L : 0L) << 34)
        | ((RpColorSpeakerNames ? 1L : 0L) << 35) | ((long)RpStyle << 36);
}

/// <summary>
/// Turns a message into visual lines of runs by word-wrapping with the real font metrics. Not thread-safe; used on
/// the draw thread only. Layouts are cached by the callers (LayoutCache) so this runs once per message per width.
/// </summary>
internal sealed class LineLayout
{
    private readonly List<Run> runs = new();
    private readonly List<int> lineStarts = new();
    private readonly List<RpSpan> rpSpans = new();
    private FontSet fonts;
    private float x;
    private float indent;
    private float width;
    private MarkStyle mark;
    private bool action;
    private int timeColKey = -1;
    private float timeColSize, timeColW;
    private ImFontPtr timeColFont;

    /// <summary>Builds the layout. matchStart/matchLength mark a search hit in PlainText (-1 = none).</summary>
    public MessageLayout Build(ChatMessage m, bool header, bool tag, bool longDate, in LayoutStyle style, in FontSet f,
                               float availWidth, int matchStart = -1, int matchLength = 0)
    {
        fonts = f;
        width = Math.Max(40f, availWidth);
        runs.Clear();
        lineStarts.Clear();
        lineStarts.Add(0);
        x = 0;
        indent = 0;
        mark = MarkStyle.None;
        action = false;

        var mention = style.Mentions != null && style.Mentions.Matches(m);
        var timeWidth = 0f;
        var sc = Theme.Scale;
        var customIcons = style.IconPack is not (ChatIconPack.GameDefault or ChatIconPack.TextTagsOnly);
        var isRp = style.Aesthetic == ChatAesthetic.Storybook;
        var showTs = (style.Timestamps || longDate) && !(isRp && style.RpHideTimestamps && !longDate);
        var effectiveWidth = width;

        // Aesthetic-specific left gutter & timestamp columns
        var leftGutter = 0f;
        var hudTimeColW = 0f;
        if (style.Aesthetic == ChatAesthetic.AetherGlass)
            leftGutter = MathF.Ceiling(fonts.RegularSize * 1.55f + 6f * sc);
        else if (style.Aesthetic == ChatAesthetic.Chronicle)
            leftGutter = MathF.Ceiling(8f * sc);
        else if (style.Aesthetic == ChatAesthetic.Storybook)
            leftGutter = MathF.Ceiling((style.RpStyle == RpStyle.Casual ? 10f : 12f) * sc);
        else if (style.Aesthetic == ChatAesthetic.TomestoneHud)
        {
            if (showTs)
            {
                hudTimeColW = MathF.Ceiling(TimeColumnWidth(style) + 10f * sc);
                leftGutter = hudTimeColW + 6f * sc;
            }
            else
            {
                leftGutter = 6f * sc;
            }
        }

        x = leftGutter;

        // A grouped line (same sender, same channel, close in time: Core.RowBuilder) keeps its time and tag in their
        // columns and leaves the name out, keeping its width: the text starts right under the first line's text.
        if (showTs)
        {
            if (style.Aesthetic == ChatAesthetic.AetherGlass)
            {
                if (header)
                {
                    var tsText = FormatTime(m.Time, style, longDate);
                    var tsW = Measure(tsText, FontRole.Small);
                    runs.Add(new Run { Text = tsText, X = 0, W = tsW, Colour = 0, ColourKind = RunColour.Muted, Font = FontRole.Small, RightAligned = true });
                    effectiveWidth = Math.Max(40f, width - tsW - 14f * sc);
                }
            }
            else if (style.Aesthetic == ChatAesthetic.TomestoneHud)
            {
                if (header)
                {
                    var tsText = FormatTime(m.Time, style, longDate);
                    var tsW = Measure(tsText, FontRole.Small);
                    runs.Add(new Run { Text = tsText, X = Math.Max(2f * sc, hudTimeColW - tsW - 4f * sc), W = tsW, Colour = 0, ColourKind = RunColour.Muted, Font = FontRole.Small });
                }
                else
                {
                    var dotW = Measure("·", FontRole.Small);
                    runs.Add(new Run { Text = "·", X = Math.Max(2f * sc, hudTimeColW - dotW - 4f * sc), W = dotW, Colour = 0, ColourKind = RunColour.Muted, Font = FontRole.Small });
                }
                timeWidth = leftGutter;
            }
            else
            {
                AddPiece(FormatTime(m.Time, style, longDate) + " ", FontRole.Small, RunColour.Muted, 0, null, false, true);
                if (!longDate && x - leftGutter < width * 0.3f)
                {
                    if (leftGutter > 0f) x = Math.Max(x, leftGutter + TimeColumnWidth(style));
                    else x = Math.Max(x, TimeColumnWidth(style));
                }
                timeWidth = x;
            }
        }
        if (tag)
        {
            var t = Channels.ShortTag(m.Channel);
            if (isRp)
            {
                var coreRp = m.Channel is ChatChannel.Say or ChatChannel.CustomEmote or ChatChannel.StandardEmote;
                if (!(style.RpHideNonRpIcons && coreRp))
                {
                    if (customIcons)
                        AddCustomIconRun(ChatThemes.ChannelIcon(m.Channel), fonts.SmallSize * 1.05f, RunColour.Muted, 0, null, 4f * sc);
                    else if (t.Length > 0)
                        AddPiece("[" + t + "] ", FontRole.Small, RunColour.Muted, 0, null, false, true);
                }
            }
            else if (style.Aesthetic == ChatAesthetic.Chronicle && customIcons)
            {
                AddCustomIconRun(ChatThemes.ChannelIcon(m.Channel), fonts.SmallSize * 1.15f, RunColour.Channel, 0, null, 5f * sc);
            }
            else if (style.Aesthetic == ChatAesthetic.TomestoneHud)
            {
                if (customIcons)
                    AddCustomIconRun(ChatThemes.ChannelIcon(m.Channel), fonts.SmallSize * 1.05f, RunColour.Channel, 0, null, 3f * sc);
                if (t.Length > 0) AddPiece(t + "  ", FontRole.Small, RunColour.Channel, 0, null, false, true);
            }
            else if (style.Aesthetic != ChatAesthetic.AetherGlass)
            {
                if (t.Length > 0) AddPiece("[" + t + "] ", FontRole.Small, RunColour.Channel, 0, null, false, true);
            }
        }
        // an action line ("*She would walk away*") is the emote itself: bold, no name (Core.ActionLines; its menu holds the player's)
        action = ActionLines.HidesName(m, style.TextMarks);
        var who = SenderPrefix.Of(m, style.TextMarks, style.PartyTags, style.Jobs, style.AllianceTags);
        who = who.WithNameFormat(style.NameMode, style.GameLogNameType);
        if (who.Shown)
        {
            var displayName = isRp && style.RpHideNonRpIcons ? who.Name : who.Name;
            var worldOnly = m.SenderWorld;
            var separateWorldIcon = customIcons && !(isRp && style.RpHideNonRpIcons) && worldOnly.Length > 0
                && style.NameMode == NameDisplayMode.Full && displayName.EndsWith("@" + worldOnly, StringComparison.Ordinal);
            var cleanDisplayName = separateWorldIcon ? displayName.Substring(0, displayName.Length - worldOnly.Length - 1) : displayName;
            if (isRp && style.RpHideNonRpIcons && worldOnly.Length > 0 && cleanDisplayName.EndsWith("@" + worldOnly, StringComparison.Ordinal))
                cleanDisplayName = cleanDisplayName.Substring(0, cleanDisplayName.Length - worldOnly.Length - 1);

            ChatIconId badge = ChatIconId.None;
            if (style.ShowPlayerBadges && customIcons)
            {
                if (Channels.GroupOf(m.Channel) == ChannelGroup.Gm) badge = ChatIconId.Gm;
                else if (m.SenderIconId != 0) ChatThemes.TryMapBitmapFontIcon(m.SenderIconId, out badge);
                if (badge != ChatIconId.None && isRp && style.RpHideNonRpIcons && badge is not (ChatIconId.Rp or ChatIconId.Gm))
                    badge = ChatIconId.None;
            }
            var badgeSize = fonts.RegularSize * 0.92f;
            var badgePad = 3f * sc;
            var worldIcSize = fonts.SmallSize * 0.95f;
            var worldIcPad = 2f * sc;

            var senderFont = style.BoldSenders ? BoldOrRegular(cleanDisplayName) : FontRole.Regular;
            // a party member's tag (Core.PartyTags): the name in its role colour (a colour the player picked for the line
            // wins, at draw time), the job icon or short name before it in the role colour; in Storybook RP, literary speaker tint when not in a party colour
            var party = who.Party;
            var nameKind = party.Colour.HasValue ? RunColour.Role : RunColour.Channel;
            if (!party.Colour.HasValue && isRp && style.RpColorSpeakerNames) nameKind = RunColour.Explicit;
            var nameCol = party.Colour.HasValue ? Theme.PackRgba(party.Colour.Value | 0xFF)
                : isRp && style.RpColorSpeakerNames ? Theme.PackRgba(RpSpeakerPalette.ColorRgbaFor(m.SenderName, style.IsLightSurface, style.RpStyle))
                : 0u;
            var sepKind = party.Colour.HasValue ? RunColour.Channel
                : isRp && style.RpColorSpeakerNames && m.Channel != ChatChannel.CustomEmote && m.Channel != ChatChannel.StandardEmote ? RunColour.Explicit
                : RunColour.Channel;
            var sepCol = sepKind == RunColour.Explicit ? nameCol : 0u;

            if (header)
            {
                var senderLink = LinkInfo.ForPlayer(m.SenderName, m.SenderWorldId, m.SenderTellWorld); // the name menu addresses them on their home world
                if (badge != ChatIconId.None)
                {
                    var bCol = ChatIcons.DefaultSemanticColor(badge, style.IsLightSurface, 0xFFFFFFFFu);
                    AddCustomIconRun(badge, badgeSize, RunColour.Explicit, bCol, null, badgePad);
                }
                if (who.Lead.Length > 0) AddPiece(who.Lead, FontRole.Regular, RunColour.Channel, 0, null, false, true);
                if (who.Alliance.Length > 0) AddPiece(who.Alliance, FontRole.Small, RunColour.Channel, 0, senderLink, false, true);
                if (party.Icon != 0) AddIcon(party.Icon, senderLink);
                if (who.Job.Length > 0)
                    AddPiece(who.Job, FontRole.Small, party.Colour.HasValue ? RunColour.Explicit : RunColour.Muted, nameCol, senderLink, false, true);
                AddPiece(cleanDisplayName, senderFont, nameKind, nameCol, senderLink, false, true);
                if (separateWorldIcon)
                {
                    AddCustomIconRun(ChatIconId.CrossWorld, worldIcSize, RunColour.Muted, 0, senderLink, worldIcPad);
                    AddPiece(worldOnly, FontRole.Small, RunColour.Muted, 0, senderLink, false, true);
                }
                AddPiece(who.Sep, FontRole.Regular, sepKind, sepCol, null, false, true);
            }
            else
            {
                if (badge != ChatIconId.None) x += badgeSize + badgePad;
                if (separateWorldIcon) x += worldIcSize + worldIcPad + Measure(worldOnly, FontRole.Small);
                if (!ReferenceEquals(cleanDisplayName, who.Name)) x += Measure(cleanDisplayName, senderFont) - Measure(who.Name, senderFont);
                x += Measure(who.Lead, FontRole.Regular) + Measure(who.Alliance, FontRole.Small)
                     + (party.Icon != 0 ? IconAdvance() : 0f) + Measure(who.Job, FontRole.Small)
                     + Measure(who.Name, senderFont) + Measure(who.Sep, FontRole.Regular);
            }
        }
        indent = x;
        if (indent > effectiveWidth * 0.45f) indent = Math.Min(Math.Max(leftGutter, timeWidth), effectiveWidth * 0.45f);
        width = effectiveWidth;

        // body: pieces of the message's text with the style Discord's marks give them (Core.TextMarks), or one piece per
        // segment when the marks are switched off. Offsets are PlainText offsets, so a search hit lands on the right letters.
        var matchEnd = matchStart >= 0 ? matchStart + matchLength : -1;
        var pieces = style.TextMarks ? TextMarks.Apply(m.Segments) : TextMarks.AsTyped(m.Segments);
        foreach (var piece in pieces)
        {
            var seg = piece.Seg;
            if (seg.InlineIcon != 0 && style.InlineGameIcons)
            {
                if (customIcons && style.ShowInlineIcons && ChatThemes.TryMapBitmapFontIcon(seg.InlineIcon, out var customBodyIcon))
                {
                    var icCol = ChatIcons.DefaultSemanticColor(customBodyIcon, style.IsLightSurface, 0xFFFFFFFFu);
                    AddCustomIconRun(customBodyIcon, fonts.RegularSize * 0.95f, RunColour.Explicit, icCol, seg.Link, 2f * sc);
                    continue;
                }
                if (style.FontIconAspect != null)
                {
                    var asp = style.FontIconAspect(seg.InlineIcon);
                    if (asp > 0f)
                    {
                        AddFontIcon(seg.InlineIcon, asp, seg.Link);
                        continue;
                    }
                }
            }
            var text = piece.Text;
            if (string.IsNullOrEmpty(text)) continue;
            var ck = seg.Color.HasValue ? RunColour.Explicit : RunColour.Channel;
            var col = seg.Color.HasValue ? Theme.PackRgba(seg.Color.Value | 0xFF) : 0u;
            var font = (piece.Style & MarkStyle.Bold) != 0 ? BoldOrRegular(text) : FontRole.Regular;
            mark = piece.Style;
            var offset = piece.RawStart;
            var segEnd = offset + text.Length;
            if (matchStart >= 0 && matchLength > 0 && matchStart < segEnd && matchEnd > offset)
            {
                var a = Math.Max(matchStart, offset) - offset;
                var b = Math.Min(matchEnd, segEnd) - offset;
                if (a > 0) AddBodyText(text.Substring(0, a), font, ck, col, seg.Link, false, style, customIcons, m.Channel);
                AddBodyText(text.Substring(a, b - a), font, ck, col, seg.Link, true, style, customIcons, m.Channel);
                if (b < text.Length) AddBodyText(text.Substring(b), font, ck, col, seg.Link, false, style, customIcons, m.Channel);
            }
            else
            {
                AddBodyText(text, font, ck, col, seg.Link, false, style, customIcons, m.Channel);
            }
        }
        mark = MarkStyle.None;
        width = Math.Max(40f, availWidth);

        lineStarts.Add(runs.Count);
        var layout = new MessageLayout
        {
            Message = m,
            Runs = runs.ToArray(),
            LineStart = lineStarts.ToArray(),
            LineCount = lineStarts.Count - 1,
            Header = header,
            Tag = tag,
            LongDate = longDate,
            Mention = mention,
        };
        return layout;
    }

    /// <summary>Width of the time column at the small font (Core.TimeColumn: every digit, AM and PM), kept per format and font.</summary>
    private float TimeColumnWidth(in LayoutStyle style)
    {
        var key = (style.H24 ? 1 : 0) | (style.Seconds ? 2 : 0) | ((int)style.Clock << 2);
        if (key == timeColKey && Math.Abs(fonts.SmallSize - timeColSize) < 0.01f && fonts.Small.Equals(timeColFont)) return timeColW;
        timeColKey = key;
        timeColSize = fonts.SmallSize;
        timeColFont = fonts.Small;
        return timeColW = TimeColumn.Width(style.H24, style.Seconds, style.Clock, measureSmall ??= s => Measure(s, FontRole.Small));
    }

    private Func<string, float>? measureSmall;

    public static string FormatTime(DateTimeOffset utc, in LayoutStyle style, bool longDate)
    {
        if (style.Clock != TimestampClock.Local)
            return ClockFormat.Format(utc, style.Clock, style.H24, style.Seconds, longDate);
        var local = utc.ToLocalTime();
        var fmt = TimeColumn.Format(style.H24, style.Seconds);
        if (longDate) fmt = "yyyy-MM-dd " + fmt;
        return local.ToString(fmt, CultureInfo.InvariantCulture);
    }

    // ---------------------------------------------------------------- wrapping

    private void NewLine()
    {
        lineStarts.Add(runs.Count);
        x = indent;
    }

    /// <summary>An icon's square side: the regular text size, so it sits in the line like a letter.</summary>
    private float IconSide() => fonts.RegularSize > 0 ? fonts.RegularSize : fonts.TextHeight;

    /// <summary>The room an icon takes: its side and a small gap after it.</summary>
    private float IconAdvance() => IconSide() * 1.2f;

    /// <summary>A game icon as one run (never split; it goes to the next line only when it does not fit).</summary>
    private void AddIcon(uint icon, LinkInfo? link)
    {
        var w = IconAdvance();
        if (x + w > width && x > indent + 0.5f) NewLine();
        runs.Add(new Run { Text = "", X = x, W = w, ColourKind = RunColour.Channel, Font = FontRole.Regular, Link = link, Style = mark, Icon = icon });
        x += w;
    }

    private void AddFontIcon(uint iconId, float aspect, LinkInfo? link)
    {
        var iconW = IconSide() * aspect;
        var adv = iconW + Math.Max(1f, IconSide() * 0.1f);
        if (x + adv > width && x > indent + 0.5f) NewLine();
        runs.Add(new Run { Text = "", X = x, W = adv, ColourKind = RunColour.Channel, Font = FontRole.Regular, Link = link, Style = mark, FontIcon = iconId, FontIconAspect = aspect });
        x += adv;
    }

    private void AddCustomIconRun(ChatIconId icon, float iconSize, RunColour ck, uint col, LinkInfo? link, float padAfter, bool match = false)
    {
        var totalW = iconSize + padAfter;
        if (x + totalW > width && x > indent + 0.5f) NewLine();
        runs.Add(new Run { Text = "", X = x, W = iconSize, Colour = col, ColourKind = ck, Font = FontRole.Regular, Link = link, Match = match, Style = mark, CustomIcon = icon });
        x += totalW;
    }

    private void AddBodyText(string text, FontRole font, RunColour ck, uint col, LinkInfo? link, bool match, in LayoutStyle style, bool customIcons, ChatChannel channel)
    {
        if (style.Aesthetic == ChatAesthetic.Storybook
            && (style.RpHighlightQuotes || style.RpDimOoc)
            && ck == RunColour.Channel
            && link == null
            && mark == MarkStyle.None
            && RpTextParser.IsRpProseChannel(channel))
        {
            RpTextParser.Split(text, rpSpans);
            for (var sIdx = 0; sIdx < rpSpans.Count; sIdx++)
            {
                var sp = rpSpans[sIdx];
                var piece = sp.Start == 0 && sp.Length == text.Length ? text : text.Substring(sp.Start, sp.Length);
                var spCk = sp.Kind switch
                {
                    RpSpanKind.Quote when style.RpHighlightQuotes => RunColour.Quote,
                    RpSpanKind.Ooc when style.RpDimOoc => RunColour.Muted,
                    _ => ck,
                };
                AddInlineOrText(piece, font, spCk, spCk == ck ? col : 0u, link, match, style, customIcons);
            }
            return;
        }
        AddInlineOrText(text, font, ck, col, link, match, style, customIcons);
    }

    private void AddInlineOrText(string text, FontRole font, RunColour ck, uint col, LinkInfo? link, bool match, in LayoutStyle style, bool customIcons)
    {
        if (!style.ShowInlineIcons || !customIcons)
        {
            AddPiece(text, font, ck, col, link, match, false);
            return;
        }
        var linkKind = link?.Kind ?? LinkKind.None;
        var pos = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is < (char)0xE000 or > (char)0xF8FF) continue;
            if (!ChatThemes.TryMapSeIconChar(c, linkKind, out var iconId)) continue;
            if (i > pos) AddPiece(text.Substring(pos, i - pos), font, ck, col, link, match, false);
            var iconCol = ChatIcons.DefaultSemanticColor(iconId, style.IsLightSurface, ck == RunColour.Explicit ? col : 0xFFFFFFFFu);
            var iconCk = iconCol != 0xFFFFFFFFu ? RunColour.Explicit : ck;
            AddCustomIconRun(iconId, fonts.RegularSize * 0.96f, iconCk, iconCol, link, 2f * Theme.Scale, match);
            pos = i + 1;
        }
        if (pos < text.Length) AddPiece(text.Substring(pos), font, ck, col, link, match, false);
    }

    private void AddPiece(string text, FontRole font, RunColour ck, uint col, LinkInfo? link, bool match, bool noBreak)
    {
        var n = text.Length;
        var i = 0;
        var runStart = 0;
        var runX = x;

        void Flush(int end)
        {
            if (end > runStart)
            {
                runs.Add(new Run
                {
                    Text = runStart == 0 && end == n ? text : text.Substring(runStart, end - runStart),
                    X = runX, W = x - runX, Colour = col, ColourKind = ck, Font = font, Link = link, Match = match, Style = mark,
                });
            }
            runStart = end;
        }

        while (i < n)
        {
            var c = text[i];
            if (c == '\n' || c == '\r')
            {
                Flush(i);
                NewLine();
                i++;
                if (c == '\r' && i < n && text[i] == '\n') i++;
                runStart = i;
                runX = x;
                continue;
            }

            // token = word + its trailing spaces (the whole piece when noBreak)
            int wordEnd, j;
            if (noBreak)
            {
                wordEnd = n;
                while (wordEnd > i && text[wordEnd - 1] == ' ') wordEnd--;
                if (wordEnd == i) wordEnd = n;
                j = n;
            }
            else
            {
                j = i;
                while (j < n && text[j] != ' ' && text[j] != '\n' && text[j] != '\r') j++;
                wordEnd = j;
                while (j < n && text[j] == ' ') j++;
            }

            var wWord = Measure(text.AsSpan(i, wordEnd - i), font);
            if (x + wWord > width && x > indent + 0.5f)
            {
                Flush(i);
                NewLine();
                runX = x;
            }

            if (x + wWord > width)
            {
                // longer than a whole line: split by characters
                var k = i;
                while (k < wordEnd)
                {
                    var avail = width - x;
                    var acc = 0f;
                    var fit = 0;
                    while (k + fit < wordEnd)
                    {
                        var step = char.IsHighSurrogate(text[k + fit]) && k + fit + 1 < wordEnd ? 2 : 1;
                        var adv = Measure(text.AsSpan(k + fit, step), font);
                        if (acc + adv > avail && (fit > 0 || x > indent + 0.5f)) break;
                        acc += adv;
                        fit += step;
                    }
                    if (fit == 0)
                    {
                        Flush(k);
                        NewLine();
                        runX = x;
                        continue;
                    }
                    x += acc;
                    k += fit;
                    if (k < wordEnd)
                    {
                        Flush(k);
                        NewLine();
                        runX = x;
                    }
                }
                if (j > wordEnd) x += Measure(text.AsSpan(wordEnd, j - wordEnd), font);
                i = j;
                continue;
            }

            x += j > wordEnd ? Measure(text.AsSpan(i, j - i), font) : wWord;
            i = j;
        }
        Flush(n);
    }

    /// <summary>Bold when the bold font has every character of text, else regular: bold never loses a character (the
    /// default choice's bold font holds only BoldGlyphs.Ranges; a Japanese or symbol piece keeps its glyphs).</summary>
    private FontRole BoldOrRegular(string text) => BoldGlyphs.Covers(text, boldHas ??= BoldHas) ? FontRole.Bold : FontRole.Regular;

    private Func<char, bool>? boldHas;

    private bool BoldHas(char c)
    {
        var bold = fonts.Bold;
        if (bold.IsNull) return BoldGlyphs.InRanges(c);
        unsafe { return bold.FindGlyphNoFallback(c) != null; }
    }

    private float Measure(string s, FontRole role) => Measure(s.AsSpan(), role);

    private float Measure(ReadOnlySpan<char> s, FontRole role)
    {
        if (s.IsEmpty) return 0;
        var font = fonts.Font(role);
        var size = fonts.Size(role);
        if (font.IsNull) return ImGui.CalcTextSize(new ImU8String(s)).X;
        return ImGui.CalcTextSizeA(font, size, float.MaxValue, 0, new ImU8String(s), out _).X;
    }
}

/// <summary>
/// Layout cache for the live feed: per message Id, invalidated as a whole only when the width (rounded to 8 px), the
/// font generation or the display settings change. Each entry also remembers header/tag so grouping changes rebuild
/// it. When it grows past twice the store capacity, only the least recently used entries are dropped (never all at
/// once: that would re-layout a whole feed in one frame). Lines keep their own references, so a dropped entry that is
/// still on screen keeps drawing; it is only measured again if it is needed again.
/// </summary>
internal sealed class LayoutCache
{
    private readonly Dictionary<long, MessageLayout> map = new();
    private readonly List<long> dropScratch = new();
    private readonly LineLayout builder = new();
    private int key = int.MinValue;
    private int softKey = int.MinValue;
    private int gen;
    private long uses;

    public int Count => map.Count;

    /// <summary>True while some layouts are still from before the last width/flag change (see Validate with a soft key).</summary>
    public bool Refreshing { get; set; }

    /// <summary>Changes whenever a width/flag/mention/font change makes existing layouts stale (per-view refresh tracking).</summary>
    public int Generation => gen;

    /// <summary>
    /// Like Validate(newKey, capacity), but a change of only 'newSoftKey' (width, display flags, mentions) keeps the old
    /// layouts as stale instead of dropping them: the caller re-measures a few per frame (Refresh) and draws the stale
    /// ones meanwhile, so no single frame re-measures a whole feed. A change of 'newKey' (fonts) still drops everything,
    /// because a layout measured with another font would be drawn wrongly.
    /// </summary>
    public bool Validate(int newKey, int newSoftKey, int capacity)
    {
        if (newKey == key && newSoftKey == softKey)
        {
            if (map.Count > Math.Max(1000, capacity * 2)) Prune(Math.Max(500, capacity));
            return false;
        }
        if (newKey != key) { map.Clear(); Refreshing = false; }
        else Refreshing = true;
        key = newKey;
        softKey = newSoftKey;
        gen++;
        return true;
    }

    /// <summary>The cached layout even when stale (no measuring); builds only when there is none at all.</summary>
    public MessageLayout GetOrStale(ChatMessage m, bool header, bool tag, in LayoutStyle style, in FontSet fonts, float width)
    {
        if (m.Id != 0 && map.TryGetValue(m.Id, out var l) && l.Header == header && l.Tag == tag && ReferenceEquals(l.Message, m))
        {
            uses++;
            l.Stamp = uses;
            return l;
        }
        return Get(m, header, tag, style, fonts, width);
    }

    /// <summary>Call once per frame before Get. Returns true when everything was dropped (caller re-builds lines).</summary>
    public bool Validate(int newKey, int capacity)
    {
        if (newKey == key)
        {
            if (map.Count > Math.Max(1000, capacity * 2)) Prune(Math.Max(500, capacity));
            return false;
        }
        key = newKey;
        map.Clear();
        return true;
    }

    /// <summary>Keeps the entries used by the last 'keep' lookups (at most 'keep' entries remain). O(entries), rare.</summary>
    private void Prune(int keep)
    {
        var cutoff = uses - keep;
        dropScratch.Clear();
        foreach (var kv in map)
            if (kv.Value.Stamp < cutoff) dropScratch.Add(kv.Key);
        foreach (var id in dropScratch) map.Remove(id);
        dropScratch.Clear();
    }

    public MessageLayout Get(ChatMessage m, bool header, bool tag, in LayoutStyle style, in FontSet fonts, float width)
    {
        uses++;
        if (m.Id != 0 && map.TryGetValue(m.Id, out var l) && l.Header == header && l.Tag == tag && l.Gen == gen && ReferenceEquals(l.Message, m))
        {
            l.Stamp = uses;
            return l;
        }
        l = builder.Build(m, header, tag, false, style, fonts, width);
        l.Stamp = uses;
        l.Gen = gen;
        if (m.Id != 0) map[m.Id] = l;
        return l;
    }

    public MessageLayout BuildUncached(ChatMessage m, bool longDate, in LayoutStyle style, in FontSet fonts, float width, int matchStart, int matchLength) =>
        builder.Build(m, true, true, longDate, style, fonts, width, matchStart, matchLength);

    public void Clear() => map.Clear();
}
