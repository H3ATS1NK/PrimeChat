// 0.2.1 review fix (tell tabs M1): a note set while the window is hidden (title screen, logout) is still seen.
using PrimeChat.Core;
using Xunit;

public class StatusLineTests
{

    [Fact]
    public void A_note_set_while_the_window_is_hidden_is_shown_at_the_first_draw_for_its_full_time()
    {
        var line = new StatusLine();
        line.Set(TellTabs.PutAwayNote(2), StatusKind.Info); // at the title screen or at logout: nothing draws
        const long login = 600_000; // ten minutes later the window draws for the first time
        Assert.Equal(TellTabs.PutAwayNote(2), line.Current(login).Text);
        Assert.Equal(TellTabs.PutAwayNote(2), line.Current(login + 4_900).Text);
        Assert.Equal("", line.Current(login + 5_100).Text);
        Assert.Equal("", line.Current(login + 5_200).Text);
    }

    [Fact]
    public void A_newer_note_replaces_an_older_one_and_starts_its_own_time()
    {
        var line = new StatusLine();
        line.Set("first", StatusKind.Info);
        Assert.Equal("first", line.Current(1_000).Text);
        line.Set("second", StatusKind.Warning);
        Assert.Equal(("second", StatusKind.Warning), line.Current(5_500));
        Assert.Equal("second", line.Current(15_000).Text); // a warning stays 10 s from its first draw
        Assert.Equal("", line.Current(15_600).Text);
        line.Set("", StatusKind.Info);
        Assert.Equal("", line.Current(16_000).Text);
    }

    [Fact]
    public void The_chat_window_reads_its_status_line_from_StatusLine()
    {
        var ui = TestSource.Read("UI", "ChatUi.cs");
        Assert.Contains("private readonly StatusLine status = new();", ui);
        Assert.Contains("internal (string Text, StatusKind Kind) CurrentStatus() => status.Current(Environment.TickCount64);", ui);
        Assert.DoesNotContain("StatusEntry", ui);
    }

}
