// 0.2.1 review fixes (chat format LAYOUT F2, N3): the time column and the own-colour wiring, tested from Core.
// Invented names only.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class LayoutColumnTests
{
    /// <summary>A made-up font: the width of a string is the sum of its characters' widths.</summary>
    private static Func<string, float> Font(Dictionary<char, float> wide, float other = 5f) =>
        s => s.Sum(c => wide.TryGetValue(c, out var w) ? w : other);

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void No_time_of_the_day_is_wider_than_the_column(bool h24, bool seconds)
    {
        // '1' is the widest digit here and AM is wider than PM: a column measured from 0 and 8 and PM only would be short
        var measure = Font(new Dictionary<char, float> { ['1'] = 9f, ['8'] = 6f, ['A'] = 9f, ['P'] = 7f, ['M'] = 8f, [':'] = 2f, [' '] = 3f });
        var column = TimeColumn.Width(h24, seconds, measure);
        var widest = 0f;
        var day = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var t = day; t < day.AddDays(1); t = t.AddSeconds(seconds ? 7 : 60))
            widest = Math.Max(widest, measure(TimeColumn.Text(t, h24, seconds) + " "));
        Assert.True(widest <= column, $"{widest} > {column}");
        Assert.True(column - widest <= (h24 ? 4f : 12f) * (seconds ? 3 : 2), "the column is not much wider than a real time");
    }

    [Theory]
    [InlineData('0')] [InlineData('1')] [InlineData('2')] [InlineData('3')] [InlineData('4')]
    [InlineData('5')] [InlineData('6')] [InlineData('7')] [InlineData('8')] [InlineData('9')]
    public void Whichever_digit_is_widest_in_the_font_the_column_holds_every_time(char widest)
    {
        var measure = Font(new Dictionary<char, float> { [widest] = 11f, [':'] = 2f, [' '] = 3f });
        foreach (var h24 in new[] { true, false })
        {
            var column = TimeColumn.Width(h24, false, measure);
            var day = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            for (var t = day; t < day.AddDays(1); t = t.AddMinutes(1))
                Assert.True(measure(TimeColumn.Text(t, h24, false) + " ") <= column, TimeColumn.Text(t, h24, false));
        }
    }

    [Fact]
    public void The_twelve_hour_column_takes_the_wider_of_AM_and_PM()
    {
        var amWide = Font(new Dictionary<char, float> { ['A'] = 20f });
        var pmWide = Font(new Dictionary<char, float> { ['P'] = 20f });
        Assert.Equal(amWide("00:00 AM "), TimeColumn.Width(false, false, amWide));
        Assert.Equal(pmWide("00:00 PM "), TimeColumn.Width(false, false, pmWide));
        Assert.Equal("h:mm tt", TimeColumn.Format(false, false));
        Assert.Equal("HH:mm:ss", TimeColumn.Format(true, true));
    }

    [Fact]
    public void The_chat_window_draws_times_and_measures_the_column_through_Core()
    {
        var layout = TestSource.Read("UI", "LineLayout.cs");
        Assert.Contains("TimeColumn.Width(style.H24, style.Seconds,", layout);
        Assert.Contains("var fmt = TimeColumn.Format(style.H24, style.Seconds);", layout);
        Assert.Contains("x = Math.Max(x, TimeColumnWidth(style));", layout); // the header line starts its tag at the column
        // grouped lines draw their time in the column too, and keep the name's width so their text starts under the first line's
        Assert.Contains("x += Measure(who.Lead, FontRole.Regular) + Measure(who.Alliance, FontRole.Small)", layout);
        Assert.Contains("+ (party.Icon != 0 ? IconAdvance() : 0f) + Measure(who.Job, FontRole.Small)", layout);
        Assert.Contains("+ Measure(who.Name, senderFont) + Measure(who.Sep, FontRole.Regular);", layout);
        Assert.True(layout.IndexOf("if (style.Timestamps || longDate)", StringComparison.Ordinal) < layout.IndexOf("if (header)", StringComparison.Ordinal));
        Assert.DoesNotContain("DigitsTo", layout);
    }

    // ------------------------------------------------------------------ own colours

    [Fact]
    public void A_partner_colour_works_with_no_colour_of_your_own()
    {
        var s = new ChatSettings { MyColour = null };
        s.TellPartnerColours["Ann Fenwick"] = 0x11223344u;
        var own = s.OwnColoursSnapshot();
        Assert.Equal(0x11223344u, own.For(Msg(ChatChannel.TellIncoming, "Ann Fenwick", "hi", world: "Brightmoor")));
        Assert.Null(own.For(Msg(ChatChannel.TellOutgoing, "Ann Fenwick", "hi", me: true)));
    }

    [Theory]
    [InlineData(ChatChannel.Shout)]
    [InlineData(ChatChannel.Yell)]
    [InlineData(ChatChannel.CustomEmote)]
    [InlineData(ChatChannel.Party)]
    public void Your_own_lines_outside_say_and_tells_keep_the_channel_colour(ChatChannel channel)
    {
        var s = new ChatSettings { MyColour = 0xAABBCCFFu };
        var own = s.OwnColoursSnapshot();
        Assert.Null(own.For(Msg(channel, "Bo Tarrow", "line", me: true)));
        Assert.Equal(0xAABBCCFFu, own.For(Msg(ChatChannel.Say, "Bo Tarrow", "line", me: true)));
    }

    [Fact]
    public void The_chat_window_colours_lines_from_the_own_colours_and_rebuilds_them_on_any_settings_change()
    {
        Assert.Contains("var own = ui.Own.For(m);", TestSource.Read("UI", "FeedView.cs"));
        var ui = TestSource.Read("UI", "ChatUi.cs");
        Assert.Contains("if (s.MyColour != ownMine || SettingsVersion != ownVersion)", ui);
        Assert.Contains("Own = s.OwnColoursSnapshot();", ui);
    }
}
