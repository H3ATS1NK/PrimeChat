// 0.2.1 review fixes (chat format TABS S1, S2): the unread pill never covers a name, and the tab text and width are
// built in Core, so the empty "99+" slot that made Party wider than Sys cannot come back unseen.
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

public class TabBadgeTests
{
    [Theory]
    [InlineData(false, 117f)] // ImGui: label + padding on both sides + 1
    [InlineData(true, 138f)]  // ImGui: label + padding on both sides + the close button (inner spacing + font size)
    public void A_tab_is_as_wide_as_ImGui_draws_it(bool tell, float width)
    {
        foreach (var unread in new[] { 0, 1, 150 })
            foreach (var counts in new[] { true, false })
                Assert.Equal(width, TabStrip.TabWidth(100f, 8f, tell, 4f + 18f, counts, unread));
    }

    [Fact]
    public void A_counting_tab_and_a_quiet_tab_get_the_same_text()
    {
        var party = TabPresets.Create(TabPresets.Party);
        var sys = TabPresets.Create(TabPresets.SystemLoot);
        Assert.True(party.CountUnread);
        Assert.False(sys.CountUnread);
        Assert.Equal("Pty", TabStrip.LabelText("Pty", ""));
        Assert.Equal(TabStrip.LabelText("Sys", "").Length, TabStrip.LabelText("Pty", "").Length);
        Assert.Equal("   Ann", TabStrip.LabelText("Ann", "   ")); // a pinned tell tab: room for the pin, nothing else
        Assert.Equal("FC###abc", TabStrip.LabelId("FC", "abc"));
    }

    [Fact]
    public void The_tab_bar_builds_every_label_and_width_from_the_Core_text_only()
    {
        var bar = TestSource.Read("UI", "TabBar.cs");
        var labels = TestSource.Body(bar, "private TabLabels Labels(TabDefinition tab, int unread)");
        Assert.Contains("var full = TabStrip.LabelText(tab.Name, lead);", labels);
        Assert.Contains("var shortText = TabStrip.LabelText(shortName, lead);", labels);
        Assert.Contains("TabStrip.LabelId(full, tab.Id), TabStrip.LabelId(shortText, tab.Id)", labels);
        Assert.Contains("ImGui.CalcTextSize(full).X", labels);
        Assert.Contains("ImGui.CalcTextSize(shortText).X", labels);
        // nothing else is glued to a name: no slot, no count, no padding string
        Assert.DoesNotMatch(new Regex(@"(tab\.Name|shortName|full|shortText)\s*\+"), labels);
        Assert.DoesNotMatch(new Regex(@"\+\s*(tab\.Name|shortName)"), labels);
        Assert.DoesNotContain("badgePad", bar);
        Assert.DoesNotContain("unread", Regex.Replace(labels, @"tab\.CountUnread, unread\)", ""));
    }

    [Theory]
    [InlineData(100f, 4f, 18f)]
    [InlineData(40f, 3f, 12f)]
    [InlineData(10f, 4f, 40f)]
    public void The_unread_pill_ends_above_the_letters_of_the_name(float tabTop, float padY, float fontSize)
    {
        var textTop = tabTop + padY;
        var bottom = TabStrip.BadgeBottom(tabTop, padY, fontSize);
        Assert.True(bottom >= textTop);
        Assert.True(bottom <= textTop + fontSize * 0.12f); // capitals and ascenders start lower than this in the chat fonts

        var badge = TestSource.Body(TestSource.Read("UI", "TabBar.cs"), "private void DrawBadge(");
        Assert.Contains("var bottom = TabStrip.BadgeBottom(min.Y, ImGui.GetStyle().FramePadding.Y, fs) - 1f;", badge);
        Assert.Contains(", bottom - h);", badge);
        Assert.DoesNotContain("min.Y + 1f", badge);
    }
}
