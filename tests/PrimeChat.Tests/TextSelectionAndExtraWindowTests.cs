using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public sealed class TextSelectionAndExtraWindowTests
{
    [Fact]
    public void SingleLineForwardAndBackwardSelectionExtractsExactText()
    {
        var lines = new[] { "Hello Eorzea world!" };
        var sel = new TextSelection();
        sel.Begin(0, 6);
        sel.Update(0, 12);
        sel.End();

        Assert.True(sel.HasSelection);
        Assert.Equal("Eorzea", sel.Extract(lines));

        // Backward drag produces identical normalized text.
        sel.Begin(0, 12);
        sel.Update(0, 6);
        sel.End();
        Assert.Equal("Eorzea", sel.Extract(lines));
    }

    [Fact]
    public void MultiLineSelectionExtractsAndClamps()
    {
        var lines = new[] { "First line here", "Second line", "Third line" };
        var sel = new TextSelection();
        sel.Begin(2, 5);
        sel.Update(0, 6);
        sel.End();

        Assert.Equal("line here\nSecond line\nThird", sel.Extract(lines));
        Assert.True(sel.LineSpan(0, lines[0].Length, out var f0, out var t0));
        Assert.Equal((6, 15), (f0, t0));
        Assert.True(sel.LineSpan(1, lines[1].Length, out var f1, out var t1));
        Assert.Equal((0, 11), (f1, t1));
        Assert.True(sel.LineSpan(2, lines[2].Length, out var f2, out var t2));
        Assert.Equal((0, 5), (f2, t2));
    }

    [Fact]
    public void EmptyAndClearedSelectionHasNoSpan()
    {
        var lines = new[] { "First", "Second" };
        var sel = new TextSelection();
        sel.Begin(0, 3);
        sel.End();
        Assert.False(sel.HasSelection);
        Assert.Equal("", sel.Extract(lines));
        Assert.False(sel.LineSpan(0, lines[0].Length, out _, out _));

        sel.Begin(0, 1);
        sel.Update(1, 2);
        sel.Clear();
        Assert.False(sel.HasSelection);
        Assert.Equal("", sel.Extract(lines));
    }

    [Fact]
    public void ExtraWindowsRoundTripAndRepairInvalidEntries()
    {
        var s = new ChatSettings();
        s.ExtraWindows.Add(new ExtraWindowConfig { Id = "w1", TabId = "general", LockWindow = true, ClickThrough = false });
        s.ExtraWindows.Add(new ExtraWindowConfig { Id = "w2", TabId = "  " });
        s.ExtraWindows.Add(null!);

        var json = JsonConvert.SerializeObject(s);
        var loaded = JsonConvert.DeserializeObject<ChatSettings>(json)!;

        Assert.Single(loaded.ExtraWindows);
        Assert.Equal("w1", loaded.ExtraWindows[0].Id);
        Assert.Equal("general", loaded.ExtraWindows[0].TabId);
        Assert.True(loaded.ExtraWindows[0].LockWindow);
        Assert.False(loaded.ExtraWindows[0].ClickThrough);
    }
}
