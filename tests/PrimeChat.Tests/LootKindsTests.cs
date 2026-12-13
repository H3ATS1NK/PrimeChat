// Loot notices split in two (2026-12-12): gil and item loot. Templates mirror LogMessage sheet rows (read with Lumina).
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class LootKindsTests
{
    private static GilPart T(string s) => GilPart.Text(s);
    private static GilPart N => GilPart.Gap(number: true);
    private static GilPart Any => GilPart.Gap(number: false);

    // the shapes of the sheet rows: 1258 (en), 2163, 2244 and 2246 (en, an "if" then a number), 1258 (fr, plural "if"),
    // 1258 (ja, the number first), 2246 (de, soft hyphen macros inside a word). Row 1257 ("Unable to obtain gil.", no
    // amount) is not a gain: the sheet rule leaves it out (SheetRowRule), so it is not here.
    private static GilTemplates Sheet() => GilTemplates.From(new IReadOnlyList<GilPart>[]
    {
        new[] { T("You obtain "), N, T(" gil.") },
        new[] { T("A bonus of "), Any, N, T(" gil has been awarded for swift first-time completion of duty objectives.") },
        new[] { T("A bonus of "), Any, N, T(" gil has been awarded for being an adventurer in need.") },
        new[] { T("A bonus of "), Any, N, T(" gil has been awarded for using the duty roulette.") },
        new[] { T("Vous obtenez "), N, T(" gil"), Any, T(".") },
        new[] { N, T("ギルを手に入れた。") },
        new[] { T("Für deinen Mut, dich einer zufälligen Heraus"), Any, T("forde"), Any, T("rung zu stellen, erhältst du "), Any, N, T(" Gil.") },
    });

    [Theory]
    [InlineData("You obtain 1,250 gil.", true)]
    [InlineData("You obtain 3 gil.", true)]
    [InlineData("You obtain a black copper gil.", false)]   // an item named like gil: the gap must be a number
    [InlineData("You obtain 2 Allagan tomestones of poetics.", false)]
    [InlineData("You obtain 1,250 gil. Extra", false)]
    [InlineData("A bonus of 12,000 experience points and 3,500 gil has been awarded for using the duty roulette.", true)]
    [InlineData("A bonus of 3,500 gil has been awarded for using the duty roulette.", true)]
    [InlineData("Vous obtenez 1 000 gils.", true)]
    [InlineData("Vous obtenez 1 gil.", true)]
    [InlineData("1,000ギルを手に入れた。", true)]
    [InlineData("ブラックカッパーギルを手に入れた。", false)]
    [InlineData("Für deinen Mut, dich einer zufälligen Heraus­forde­rung zu stellen, erhältst du einen Routine-Bonus von 1.000 und 2.500 Gil.", true)]
    [InlineData("Für deinen Mut, dich einer zufälligen Herausforderung zu stellen, erhältst du 2.500 Gil.", true)]
    [InlineData("Unable to obtain gil.", false)]            // no gil gained: it stays with item loot
    [InlineData("", false)]
    public void TemplatesMatchTheGameText(string text, bool gil) => Assert.Equal(gil, Sheet().Matches(text));

    // Live English lines in the four gil shapes and the item shapes the game printed in play (Prime Chat history,
    // 6-12 Dec 2026; amounts changed), classified as the capture does.
    [Theory]
    [InlineData("You obtain 31 gil.", true)]
    [InlineData("You obtain 12,480 gil.", true)]
    [InlineData("A bonus of 41,250 experience points and 1,200 gil has been awarded for swift first-time completion of duty objectives.", true)]
    [InlineData("A bonus of 8,604 experience points and 1,105 gil has been awarded for being an adventurer in need.", true)]
    [InlineData("A bonus of 23,040 experience points and 2,940 gil has been awarded for using the duty roulette.", true)]
    [InlineData("A bonus of 9,540 experience points has been awarded for first-time completion of this duty.", false)]
    [InlineData("You obtain 52 Allagan tomestones of poetics.", false)]
    [InlineData("You obtain 13 MGP.", false)]
    [InlineData("You obtain a pair of Vigil cuffs.", false)] // "gil" inside an item's name
    [InlineData("You obtain a Vigil eyepatch.", false)]
    public void LiveLinesSortAsTheyCame(string text, bool gil) =>
        Assert.Equal(gil ? ChatChannel.LootGil : ChatChannel.LootNotice, LootKinds.Classify(ChatChannel.LootNotice, new[] { Segment.Plain(text) }, Sheet()));

    [Fact]
    public void NeighbouringPiecesJoin()
    {
        var t = GilTemplates.From(new IReadOnlyList<GilPart>[]
        {
            new[] { T("You "), T("obtain "), N, N, T(" gil.") }, // two gaps in a row: any text
            new[] { N, Any },                                   // no literal text: dropped
        });
        Assert.Equal(1, t.Count);
        Assert.True(t.Matches("You obtain lots of gil."));
        Assert.Equal(0, GilTemplates.From(null).Count);
    }

    [Fact]
    public void SheetRowRule()
    {
        var en = new[] { "Gil", "gil" };
        Assert.True(LootKinds.IsGilRow(62, new[] { "You obtain ", " gil." }, en, hasAmount: true));
        Assert.False(LootKinds.IsGilRow(57, new[] { "You receive ", " gil." }, en, true));     // a system line, not loot
        Assert.False(LootKinds.IsGilRow(62, new[] { "You obtain ", "." }, en, true));           // an item row: the name is a macro
        Assert.True(LootKinds.IsGilRow(62, new[] { "ギルを手に入れた。" }, new[] { "ギル" }, true));
        // row 1257 in every language: names gil with no amount, a notice that gil was not gained
        Assert.False(LootKinds.IsGilRow(62, new[] { "Unable to obtain gil." }, en, hasAmount: false));
        Assert.False(LootKinds.IsGilRow(62, new[] { "Impossible d'obtenir les gils." }, new[] { "Gil", "gil", "gils" }, false));
        Assert.False(LootKinds.IsGilRow(62, null, en, true));
    }

    private static Segment Item(uint id, string text) => new() { Text = text, Link = LinkInfo.ForItem(id, false) };

    [Fact]
    public void ClassifyKeepsEveryOtherChannel()
    {
        var segs = new[] { Segment.Plain("You obtain 1,250 gil.") };
        Assert.Equal(ChatChannel.LootGil, LootKinds.Classify(ChatChannel.LootNotice, segs, Sheet()));
        Assert.Equal(ChatChannel.SystemMessage, LootKinds.Classify(ChatChannel.SystemMessage, segs, Sheet()));
        Assert.Equal(ChatChannel.LootRoll, LootKinds.Classify(ChatChannel.LootRoll, segs, Sheet()));
        Assert.Equal(ChatChannel.LootNotice, LootKinds.Classify(ChatChannel.LootNotice, new[] { Segment.Plain("You obtain a potion.") }, Sheet()));
        Assert.Equal(ChatChannel.LootNotice, LootKinds.Classify(ChatChannel.LootNotice, segs, null)); // sheet not read yet
        Assert.Equal(ChatChannel.LootNotice, LootKinds.Classify(ChatChannel.LootNotice, Array.Empty<Segment>(), Sheet()));
    }

    [Fact]
    public void ItemLinksDecideFirst()
    {
        // a link to item 1 is gil whatever the words; a link to any other item is item loot even if the words match
        var gilLink = new[] { Segment.Plain("You obtain 5 "), Item(LootKinds.GilItemId, "gil"), Segment.Plain(".") };
        Assert.Equal(ChatChannel.LootGil, LootKinds.Classify(ChatChannel.LootNotice, gilLink, null));
        var copper = new[] { Segment.Plain("You obtain 1 "), Item(21079, "black copper"), Segment.Plain(" gil.") };
        Assert.Equal(ChatChannel.LootNotice, LootKinds.Classify(ChatChannel.LootNotice, copper, Sheet()));
    }

    [Fact]
    public void GilIsAKindUnderLoot()
    {
        Assert.Equal(ChannelGroup.Loot, Channels.GroupOf(ChatChannel.LootGil));
        Assert.Equal(ChannelGroup.Loot, Channels.GroupOf(ChatChannel.LootNotice));
        Assert.Equal("Gil", Channels.DisplayName(ChatChannel.LootGil));
        Assert.Equal("Item loot", Channels.DisplayName(ChatChannel.LootNotice));
        Assert.Equal("Gil", Channels.ShortTag(ChatChannel.LootGil));
        Assert.NotEqual(Channels.DefaultColor(ChatChannel.LootNotice), Channels.DefaultColor(ChatChannel.LootGil));
        Assert.False(Channels.IsPlayerChat(ChatChannel.LootGil));
        Assert.Null(SendChannels.FromIncoming(ChatChannel.LootGil));
        Assert.Equal(SpamCategory.Loot, SpamClassifier.Classify(Msg(ChatChannel.LootGil, "", "You obtain 5 gil."), null));

        // the tab picker lists a group as one run: gil sits right after item loot
        var all = Channels.All.ToList();
        Assert.Equal(all.IndexOf(ChatChannel.LootNotice) + 1, all.IndexOf(ChatChannel.LootGil));
        Assert.Equal(ChannelGroup.Loot, Channels.GroupOf(all[all.IndexOf(ChatChannel.LootGil) + 1]));
        Assert.Equal(1, all.Count(c => c == ChatChannel.LootGil));
    }

    [Fact]
    public void EachKindHasItsOwnTabFilter()
    {
        var items = new TabDefinition { Name = "Items", Channels = { ChatChannel.LootNotice } };
        var gil = new TabDefinition { Name = "Gil", Channels = { ChatChannel.LootGil } };
        var gilLine = Msg(ChatChannel.LootGil, "", "You obtain 5 gil.");
        var itemLine = Msg(ChatChannel.LootNotice, "", "You obtain a potion.");
        Assert.True(new TabMatcher(gil).Matches(gilLine));
        Assert.False(new TabMatcher(gil).Matches(itemLine));
        Assert.True(new TabMatcher(items).Matches(itemLine));
        Assert.False(new TabMatcher(items).Matches(gilLine));
    }

    [Fact]
    public void NewTabsShowBothWhereTheyShowLoot()
    {
        foreach (var key in new[] { TabPresets.General, TabPresets.SystemLoot })
        {
            var ch = TabPresets.ChannelsOf(key);
            Assert.Contains(ChatChannel.LootNotice, ch);
            Assert.Contains(ChatChannel.LootGil, ch);
        }
        Assert.DoesNotContain(ChatChannel.LootGil, TabPresets.ChannelsOf(TabPresets.Party));
    }

    [Fact]
    public void MigrationKeepsLootTabsShowingBoth()
    {
        var loot = new TabDefinition { Name = "Loot", Channels = { ChatChannel.LootNotice, ChatChannel.LootRoll } };
        var say = new TabDefinition { Name = "Say", Channels = { ChatChannel.Say } };
        var hidden = TabPresets.TellTab("Ivy Lark");
        hidden.Channels.Add(ChatChannel.LootNotice);
        var s = new ChatSettings
        {
            Tabs = new List<TabDefinition> { loot, say },
            HiddenTellTabs = new List<TabDefinition> { hidden },
            HistoryExcludedChannels = new HashSet<ChatChannel> { ChatChannel.LootNotice, ChatChannel.Damage },
        };
        var v = 6;
        Assert.True(ConfigMigration.Apply(ref v, s));
        Assert.Equal(ConfigMigration.CurrentVersion, v);
        Assert.Contains(ChatChannel.LootGil, loot.Channels);
        Assert.DoesNotContain(ChatChannel.LootGil, say.Channels);
        Assert.Contains(ChatChannel.LootGil, hidden.Channels);
        Assert.Contains(ChatChannel.LootGil, s.HistoryExcludedChannels);

        // once: a player who then takes gil out of the tab keeps that choice
        loot.Channels.Remove(ChatChannel.LootGil);
        Assert.False(ConfigMigration.Apply(ref v, s));
        Assert.DoesNotContain(ChatChannel.LootGil, loot.Channels);
    }

    [Fact]
    public void GilLinesRouteThroughTheStore()
    {
        var general = TabPresets.Create(TabPresets.General);
        var party = TabPresets.Create(TabPresets.Party);
        var store = new ChatStore(500, new[] { general, party });
        store.Add(Msg(ChatChannel.LootGil, "", "You obtain 5 gil."));
        var feed = new List<ChatMessage>();
        long seen = -1;
        store.CopyFeed(general.Id, feed, ref seen);
        Assert.Single(feed);
        seen = -1;
        store.CopyFeed(party.Id, feed, ref seen);
        Assert.Empty(feed);
    }
}
