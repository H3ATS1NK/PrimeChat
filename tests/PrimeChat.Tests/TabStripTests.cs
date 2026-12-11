// 2026-12-06 user request: "there's barely ever space for the tabs".
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class TabStripTests
{
    [Theory]
    [InlineData("General", "Gen")]
    [InlineData("Free Company", "FC")]
    [InlineData("Linkshell 1", "LS1")]
    [InlineData("Linkshell 8", "LS8")]
    [InlineData("Cross-world Linkshell 2", "CW2")]
    [InlineData("Tells", "Tell")]
    [InlineData("Tell", "Tell")]
    [InlineData("System / Loot", "Sys")]
    [InlineData("Party", "Pty")]
    [InlineData("Hunt Train Spam", "HTS")]
    [InlineData("Roleplay", "Role")]
    [InlineData("Say", "Say")]
    [InlineData("RP", "RP")]
    public void ShortNames(string name, string expected) => Assert.Equal(expected, TabStrip.ShortName(name));

    [Fact]
    public void TellTab_UsesTheFirstName() => Assert.Equal("Ann", TabStrip.ShortName("Ann Lee", tellTab: true));

    [Fact]
    public void ShortIsNeverLonger()
    {
        foreach (var n in new[] { "A", "Ab", "Abcde", "X Y", "Q 9", "" })
            Assert.True(TabStrip.ShortName(n).Length <= n.Length, n);
    }

    private static float[] W(params float[] w) => w;

    [Fact]
    public void EverythingFits_FullNames()
    {
        var r = TabStrip.Layout(W(60, 80, 70), W(30, 30, 30), 4, 300, 30, 0);
        Assert.False(r.Short);
        Assert.All(r.Visible, Assert.True);
        Assert.Equal(0, r.Hidden);
    }

    [Fact]
    public void Tight_ShortNamesForAll_NothingHidden()
    {
        var r = TabStrip.Layout(W(60, 80, 70), W(30, 30, 30), 4, 120, 30, 2);
        Assert.True(r.Short);
        Assert.All(r.Visible, Assert.True);
    }

    [Fact]
    public void TooTight_TheRestGoesToTheMenu_InOrder()
    {
        // room for the menu (30 + 4) and two short tabs (30 + 4 + 30)
        var r = TabStrip.Layout(W(60, 80, 70, 90, 50), W(30, 30, 30, 30, 30), 4, 100, 30, 0);
        Assert.True(r.Short);
        Assert.Equal(new[] { true, true, false, false, false }, r.Visible);
        Assert.Equal(3, r.Hidden);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void TheActiveTabIsAlwaysOnTheStrip(int active)
    {
        var r = TabStrip.Layout(W(60, 80, 70, 90, 50), W(30, 30, 30, 30, 30), 4, 70, 30, active);
        Assert.True(r.Visible[active]);
        Assert.Equal(4, r.Hidden); // only room for one
    }

    [Fact]
    public void ActiveFarRight_StillLeavesTheFirstOnes()
    {
        var r = TabStrip.Layout(W(60, 80, 70, 90, 50), W(30, 30, 30, 30, 30), 4, 100, 30, 4);
        Assert.Equal(new[] { true, false, false, false, true }, r.Visible);
    }

    [Fact]
    public void NoRoomAtAll_TheActiveTabStays() // ImGui shrinks it rather than hiding it
    {
        var r = TabStrip.Layout(W(60, 80), W(30, 30), 4, 5, 30, 1);
        Assert.Equal(new[] { false, true }, r.Visible);
    }

    [Fact]
    public void Empty() => Assert.Equal(0, TabStrip.Layout(W(), W(), 4, 100, 30, -1).Hidden);

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void Source_TheStripNeverScrollsAndUsesTheLayout()
    {
        var code = File.ReadAllText(Path.Combine(Root(), "UI", "TabBar.cs"));
        Assert.DoesNotContain("FittingPolicyScroll", code);
        Assert.DoesNotContain("ListPopupButton", code);
        Assert.Contains("TabStrip.Layout(", code);
        Assert.Contains("landing.Pending ?? Current?.Id", code); // the tab about to be selected (L1/R1, a landing) is placed on the strip
        // cycling covers every tab, on the strip or in the menu
        Assert.Matches(new Regex(@"public void Step\(int dir\)\s*\{\s*var tabs = ui\.Host\.Settings\.Tabs;"), code);
    }
}
