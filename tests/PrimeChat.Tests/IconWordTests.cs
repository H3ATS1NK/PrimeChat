using System.Linq;
using PrimeChat.Core;
using Xunit;

/// <summary>Icons as words (Core.IconWords): the checked table, and the builder's use of it.</summary>
public class IconWordTests
{
    // The whole table, as checked against the game's files on 11 Dec 2026 (IconWords' doc names the sources).
    // A changed or added entry fails here until it is checked the same way.
    public static readonly (uint Id, string Word)[] Checked =
    {
        (77, "New Adventurer"), (78, "Mentor"), (79, "Battle Mentor"), (80, "Trade Mentor"), (81, "PvP Mentor"), (95, "Returner"),
        (82, "Tank"), (83, "Healer"), (84, "DPS"), (85, "Crafter"), (86, "Gatherer"),
        (128, "GLA"), (129, "PGL"), (130, "MRD"), (131, "LNC"), (132, "ARC"), (133, "CNJ"), (134, "THM"),
        (135, "CRP"), (136, "BSM"), (137, "ARM"), (138, "GSM"), (139, "LTW"), (140, "WVR"), (141, "ALC"), (142, "CUL"),
        (143, "MIN"), (144, "BTN"), (145, "FSH"),
        (146, "PLD"), (147, "MNK"), (148, "WAR"), (149, "DRG"), (150, "BRD"), (151, "WHM"), (152, "BLM"),
        (153, "ACN"), (154, "SMN"), (155, "SCH"), (156, "ROG"), (157, "NIN"), (158, "MCH"), (159, "DRK"),
        (160, "AST"), (161, "SAM"), (162, "RDM"), (163, "BLU"), (164, "GNB"), (165, "DNC"), (166, "RPR"),
        (167, "SGE"), (170, "VPR"), (171, "PCT"), (183, "BST"),
    };

    [Fact]
    public void The_table_is_exactly_the_checked_one()
    {
        var expected = Checked.ToDictionary(c => c.Id, c => c.Word);
        for (uint id = 0; id < 400; id++)
            Assert.Equal(expected.TryGetValue(id, out var w) ? w : null, IconWords.For(id));
        Assert.Null(IconWords.For(uint.MaxValue));
    }

    [Fact]
    public void A_known_icon_becomes_a_grey_word_in_brackets()
    {
        var b = new SegmentBuilder();
        b.Text("LFM ");
        b.Icon(82);
        b.Icon(151);
        b.Text(" for the trial");
        var s = b.Build();
        Assert.Equal(new[] { "LFM ", "[Tank][WHM]", " for the trial" }, s.Select(x => x.Text));
        Assert.Null(s[0].Color);
        Assert.Equal(IconWords.Rgba, s[1].Color);
        Assert.Null(s[2].Color);   // the colour ends with the word
    }

    [Fact]
    public void Other_icons_show_nothing_new()
    {
        var b = new SegmentBuilder();
        b.Text("a");
        b.Icon(12);      // a controller button
        b.Icon(88);      // cross-world: not in the table
        b.Icon(9999);    // no such icon
        b.Text("b");
        Assert.Equal(new[] { "ab" }, b.Build().Select(x => x.Text));
    }

    [Fact]
    public void A_word_inside_a_game_colour_keeps_that_colour_after_it()
    {
        var b = new SegmentBuilder();
        b.PushColor(0x11223344);
        b.Text("x");
        b.Icon(83);
        b.Text("y");
        b.PopColor();
        var s = b.Build();
        Assert.Equal(new[] { "x", "[Healer]", "y" }, s.Select(x => x.Text));
        Assert.Equal(new uint?[] { 0x11223344, IconWords.Rgba, 0x11223344 }, s.Select(x => x.Color));
    }

    [Fact]
    public void The_capture_hands_icons_to_the_builder_and_the_docs_say_so()
    {
        Assert.Contains("builder.Icon((uint)ic.Icon);", TestSource.Read("Game", "ChatCapture.cs"));
        var readme = TestSource.Read("README.md").Replace("\r\n", "\n");
        Assert.Contains("role, job and Novice Network icons show as a word in brackets", readme);
        Assert.DoesNotContain("Game icon glyphs inside messages (role icons and so on) are not drawn.", readme);
    }
}
