// 0.2.1 chat format, part 1: default tab names and tab widths (the owner, 2026-12-11).
using PrimeChat.Core;
using Xunit;

public class ChatFormatTabTests
{
    [Fact]
    public void NewDefaultTabsCarryThePlainNames()
    {
        Assert.Equal(new[] { "General", "Party", "FC", "LS", "Tell", "Sys" }, TabPresets.Defaults().Select(t => t.Name));
        // the "Add tab" buttons keep the long, clear names
        Assert.Equal("Free Company", TabPresets.NameOf(TabPresets.FreeCompany));
        Assert.Equal("System / Loot", TabPresets.NameOf(TabPresets.SystemLoot));
    }

    [Fact]
    public void MigrationRenamesUntouchedDefaultsAndKeepsChosenNames()
    {
        var s = new ChatSettings
        {
            Tabs = new List<TabDefinition>
            {
                new() { Name = "General", PresetKey = TabPresets.General },
                new() { Name = "Party", PresetKey = TabPresets.Party },
                new() { Name = "Free Company", PresetKey = TabPresets.FreeCompany },
                new() { Name = "Linkshells / CWLS", PresetKey = TabPresets.Linkshells },
                new() { Name = "Tells", PresetKey = TabPresets.Tells },
                new() { Name = "Loot and stuff", PresetKey = TabPresets.SystemLoot }, // the player renamed it
                new() { Name = "System / Loot" },                                    // custom tab, no preset: never touched
                TabPresets.TellTab("Tells@Brightmoor"),                      // tell tab named like a preset: never touched
            },
        };
        var v = 4;
        Assert.True(ConfigMigration.Apply(ref v, s));
        Assert.Equal(ConfigMigration.CurrentVersion, v);
        Assert.Equal(new[] { "General", "Party", "FC", "LS", "Tell", "Loot and stuff", "System / Loot", "Tells" }, s.Tabs.Select(t => t.Name));

        // runs once: a later rename back to the old name stays
        s.Tabs[2].Name = "Free Company";
        Assert.False(ConfigMigration.Apply(ref v, s));
        Assert.Equal("Free Company", s.Tabs[2].Name);
    }

    [Fact]
    public void RenameIsCaseExact()
    {
        var t = new TabDefinition { Name = "tells", PresetKey = TabPresets.Tells };
        Assert.Equal(0, TabPresets.RenameOldDefaults(new[] { t }));
        Assert.Equal("tells", t.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATabsWidthIsTheSameWithZeroOneAndManyUnreadLines(bool tell)
    {
        var w0 = TabStrip.TabWidth(30f, 6f, tell, 18f, countUnread: true, unread: 0);
        Assert.Equal(w0, TabStrip.TabWidth(30f, 6f, tell, 18f, countUnread: true, unread: 1));
        Assert.Equal(w0, TabStrip.TabWidth(30f, 6f, tell, 18f, countUnread: true, unread: 150));
        Assert.Equal(w0, TabStrip.TabWidth(30f, 6f, tell, 18f, countUnread: false, unread: 0));
    }

    [Fact]
    public void ThreeLetterNamesGetEqualWidths()
    {
        // the cause of "Pty is so much bigger than Sys": Party counts unread lines, System / Loot does not
        var party = TabPresets.Create(TabPresets.Party);
        var sys = TabPresets.Create(TabPresets.SystemLoot);
        Assert.True(party.CountUnread);
        Assert.False(sys.CountUnread);
        const float threeLetters = 27f; // the same measured label width for "Pty" and "Sys"
        Assert.Equal(TabStrip.TabWidth(threeLetters, 6f, false, 18f, party.CountUnread, 0), TabStrip.TabWidth(threeLetters, 6f, false, 18f, sys.CountUnread, 0));
        Assert.Equal(TabStrip.TabWidth(threeLetters, 6f, false, 18f, party.CountUnread, 42), TabStrip.TabWidth(threeLetters, 6f, false, 18f, sys.CountUnread, 0));
    }

    [Theory]
    [InlineData(1, "1")]
    [InlineData(99, "99")]
    [InlineData(100, "99+")]
    [InlineData(150, "99+")]
    public void BadgeText(int unread, string expected) => Assert.Equal(expected, TabStrip.BadgeText(unread));
}
