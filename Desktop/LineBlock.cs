using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PrimeChat.Core;

namespace PrimeChat.Desktop;

/// <summary>One chat line ready to show: the message plus the brushes it needs.</summary>
internal sealed class LineVm
{
    public LineVm(ChatMessage message, Brush channel, bool showTag, bool showDate)
    {
        Message = message;
        Channel = channel;
        ShowTag = showTag;
        ShowDate = showDate;
    }

    public ChatMessage Message { get; }
    public Brush Channel { get; }
    public bool ShowTag { get; }
    public bool ShowDate { get; }

    /// <summary>For copy (Ctrl+C): "[12:34] [FC] Name: text".</summary>
    public override string ToString()
    {
        var m = Message;
        var t = m.Time.ToLocalTime().ToString(ShowDate ? "yyyy-MM-dd HH:mm" : "HH:mm", CultureInfo.CurrentCulture);
        var tag = ShowTag ? "[" + Channels.ShortTag(m.Channel) + "] " : "";
        var who = m.SenderName.Length > 0 ? m.SenderDisplay + ": " : "";
        return "[" + t + "] " + tag + who + m.PlainText;
    }
}

/// <summary>A TextBlock that draws a LineVm: time, channel tag, sender, then the segments in their colours.</summary>
internal sealed class LineBlock : TextBlock
{
    private static readonly Brush TimeBrush = Frozen(Color.FromRgb(0x80, 0x80, 0x80));
    private static readonly Dictionary<uint, Brush> SegmentBrushes = new();

    public static readonly DependencyProperty LineProperty = DependencyProperty.Register(
        nameof(Line), typeof(LineVm), typeof(LineBlock), new PropertyMetadata(null, (d, _) => ((LineBlock)d).Rebuild()));

    public LineVm? Line
    {
        get => (LineVm?)GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    internal static Brush FromRgba(uint rgba) =>
        Frozen(Color.FromArgb(255, (byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8)));

    private static Brush SegmentBrush(uint rgba)
    {
        lock (SegmentBrushes)
        {
            if (!SegmentBrushes.TryGetValue(rgba, out var b))
            {
                if (SegmentBrushes.Count > 512) SegmentBrushes.Clear();
                SegmentBrushes[rgba] = b = FromRgba(rgba);
            }
            return b;
        }
    }

    private void Rebuild()
    {
        Inlines.Clear();
        var line = Line;
        if (line == null) return;
        var m = line.Message;
        var time = m.Time.ToLocalTime().ToString(line.ShowDate ? "yyyy-MM-dd HH:mm " : "HH:mm ", CultureInfo.CurrentCulture);
        Inlines.Add(new Run(time) { Foreground = TimeBrush, FontSize = FontSize * 0.86 });
        if (line.ShowTag)
            Inlines.Add(new Run("[" + Channels.ShortTag(m.Channel) + "] ") { Foreground = line.Channel });
        if (m.SenderName.Length > 0)
        {
            // like the game: "Name >> text" for a tell you got, ">> Name: text" for one you sent
            var who = m.Channel switch
            {
                ChatChannel.TellIncoming => m.SenderDisplay + " >> ",
                ChatChannel.TellOutgoing => ">> " + m.SenderDisplay + ": ",
                _ => m.SenderDisplay + ": ",
            };
            Inlines.Add(new Run(who) { Foreground = line.Channel, FontWeight = FontWeights.SemiBold });
        }
        if (m.Segments.Count == 0)
        {
            Inlines.Add(new Run(m.PlainText) { Foreground = line.Channel });
            return;
        }
        foreach (var s in m.Segments)
        {
            if (s == null || s.Text.Length == 0) continue;
            var run = new Run(s.Text) { Foreground = s.Color.HasValue ? SegmentBrush(s.Color.Value) : line.Channel };
            if (s.Italic) run.FontStyle = FontStyles.Italic;
            if (s.Link != null) run.TextDecorations = System.Windows.TextDecorations.Underline;
            Inlines.Add(run);
        }
    }
}
