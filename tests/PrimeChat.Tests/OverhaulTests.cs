// The 2026-12 overhaul: config migration, mentions, spam-aware unread, tell tracking, mark all read.
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public class MigrationTests
{
    [Fact]
    public void Version1WithHidingOffBecomesOnAndVersion2()
    {
        var s = new ChatSettings { HideNativeChat = false };
        var v = 1;
        Assert.True(ConfigMigration.Apply(ref v, s));
        Assert.True(s.HideNativeChat);
        Assert.Equal(ConfigMigration.CurrentVersion, v);
    }

    [Fact]
    public void Version2WithHidingOffStaysOff()
    {
        var s = new ChatSettings { HideNativeChat = false };
        var v = 2;
        ConfigMigration.Apply(ref v, s); // v3 runs, v2 does not
        Assert.False(s.HideNativeChat);
        Assert.Equal(ConfigMigration.CurrentVersion, v);
    }

    [Fact]
    public void Version3_ReopensAWindowClosedByTheControllerBug_Once()
    {
        var s = new ChatSettings { WindowOpen = false };
        var v = 2;
        Assert.True(ConfigMigration.Apply(ref v, s));
        Assert.True(s.WindowOpen);
        Assert.Equal(ConfigMigration.CurrentVersion, v);
        s.WindowOpen = false; // the player closes it afterwards: that sticks
        Assert.False(ConfigMigration.Apply(ref v, s));
        Assert.False(s.WindowOpen);
    }

    [Fact]
    public void NewSettingsHideTheNativeChat() => Assert.True(new ChatSettings().HideNativeChat);

    [Fact]
    public void CutscenesKeepPrimeChatByDefaultAndOffSticks()
    {
        Assert.True(new ChatSettings().ShowInCutscenes);
        // a config saved before the setting existed: on
        var old = JsonConvert.DeserializeObject<Stored>("{\"Settings\":{\"HideNativeChat\":true}}",
            new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })!;
        Assert.True(old.Settings.ShowInCutscenes);
        // switched off by the player: stays off after a save and load
        old.Settings.ShowInCutscenes = false;
        var again = JsonConvert.DeserializeObject<Stored>(JsonConvert.SerializeObject(old))!;
        var v = again.Version;
        ConfigMigration.Apply(ref v, again.Settings);
        Assert.False(again.Settings.ShowInCutscenes);
    }

    [Fact]
    public void GroupPoseKeepsPrimeChatByDefaultAndOffSticks()
    {
        Assert.True(new ChatSettings().ShowInGroupPose);
        // a config saved before the setting existed: on
        var old = JsonConvert.DeserializeObject<Stored>("{\"Settings\":{\"HideNativeChat\":true}}",
            new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })!;
        Assert.True(old.Settings.ShowInGroupPose);
        // switched off by the player: stays off after a save and load
        old.Settings.ShowInGroupPose = false;
        var again = JsonConvert.DeserializeObject<Stored>(JsonConvert.SerializeObject(old))!;
        var v = again.Version;
        ConfigMigration.Apply(ref v, again.Settings);
        Assert.False(again.Settings.ShowInGroupPose);
    }

    [Fact]
    public void NullSettingsIsANoOp()
    {
        var v = 1;
        Assert.False(ConfigMigration.Apply(ref v, null));
        Assert.Equal(1, v);
    }

    private sealed class Stored
    {
        public int Version { get; set; } = ConfigMigration.CurrentVersion;
        public ChatSettings Settings { get; set; } = new();
    }

    [Fact]
    public void Version1JsonFileIsMigratedOnLoad()
    {
        // the player's real v1 file shape: hiding off, other settings present
        const string json = "{\"Version\":1,\"Settings\":{\"HideNativeChat\":false,\"FontSizePx\":22.0,\"LootKeywords\":[\"You obtain\"]}}";
        var cfg = JsonConvert.DeserializeObject<Stored>(json, new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })!;
        Assert.False(cfg.Settings.HideNativeChat);
        var v = cfg.Version;
        Assert.True(ConfigMigration.Apply(ref v, cfg.Settings));
        Assert.True(cfg.Settings.HideNativeChat);
        Assert.Equal(22f, cfg.Settings.FontSizePx);
        Assert.Equal(ConfigMigration.CurrentVersion, v);

        // saved again and switched off by the player: stays off on the next load
        cfg.Version = v;
        cfg.Settings.HideNativeChat = false;
        var again = JsonConvert.DeserializeObject<Stored>(JsonConvert.SerializeObject(cfg))!;
        var v2 = again.Version;
        Assert.False(ConfigMigration.Apply(ref v2, again.Settings));
        Assert.False(again.Settings.HideNativeChat);
    }

    [Fact]
    public void MissingVersionCountsAsCurrent()
    {
        var cfg = JsonConvert.DeserializeObject<Stored>("{\"Settings\":{\"HideNativeChat\":false}}")!;
        var v = cfg.Version;
        Assert.False(ConfigMigration.Apply(ref v, cfg.Settings));
        Assert.False(cfg.Settings.HideNativeChat);
    }

    [Fact]
    public void NewListSurvivesNewtonsoftRoundTrip()
    {
        var s = new ChatSettings();
        s.HighlightKeywords.Add("Fluffy");
        var back = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(s))!;
        Assert.Equal(new[] { "Fluffy" }, back.HighlightKeywords);
        var nulled = JsonConvert.DeserializeObject<ChatSettings>("{\"HighlightKeywords\":null}")!;
        Assert.NotNull(nulled.HighlightKeywords);
    }
}

public class MentionTests
{
    [Fact]
    public void FirstNameWholeWordCaseInsensitive()
    {
        var m = MentionMatcher.For("Ann Lee", true, false, null);
        Assert.True(m.Matches(Msg(ChatChannel.Party, "Bob Roe", "hey ann, ready?")));
        Assert.False(m.Matches(Msg(ChatChannel.Party, "Bob Roe", "the annual raid")));
        Assert.False(m.Matches(Msg(ChatChannel.Party, "Bob Roe", "Lee is late")));
    }

    [Fact]
    public void LastNameAndKeywords()
    {
        var m = MentionMatcher.For("Ann Lee", true, true, new[] { "Fluffy", " ", "x" });
        Assert.True(m.Matches(Msg(ChatChannel.Say, "Bob Roe", "Lee is late")));
        Assert.True(m.Matches(Msg(ChatChannel.FreeCompany, "Bob Roe", "where is FLUFFY?")));
        Assert.False(m.Matches(Msg(ChatChannel.Say, "Bob Roe", "fluffyness")));
        Assert.False(m.Matches(Msg(ChatChannel.Say, "Bob Roe", "x marks it"))); // one-letter words are ignored
    }

    [Fact]
    public void OwnLinesAndSystemLinesNeverMatch()
    {
        var m = MentionMatcher.For("Ann Lee", true, false, null);
        Assert.False(m.Matches(Msg(ChatChannel.Say, "Ann Lee", "Ann here", me: true)));
        Assert.False(m.Matches(Msg(ChatChannel.SystemMessage, "", "Ann Lee joined the party.")));
    }

    [Fact]
    public void KeysAndEmpty()
    {
        Assert.True(MentionMatcher.For("", true, true, null).IsEmpty);
        Assert.Equal(MentionMatcher.For("Ann Lee", true, false, null).Key, MentionMatcher.For("ann lee", true, false, null).Key);
        Assert.NotEqual(MentionMatcher.For("Ann Lee", true, false, null).Key, MentionMatcher.For("Ann Lee", true, true, null).Key);
        Assert.True(MentionMatcher.ContainsWord("ok, Ann!", "ann"));
        Assert.True(MentionMatcher.ContainsWord("Ann", "Ann"));
        Assert.False(MentionMatcher.ContainsWord("Ann2", "Ann"));
    }
}

public class StoreOverhaulTests
{
    private static TabDefinition Tab(string id, bool foldSpam, params ChatChannel[] ch) =>
        new() { Id = id, Name = id, FoldSpam = foldSpam, Channels = new HashSet<ChatChannel>(ch) };

    private static ChatStore Store(params TabDefinition[] tabs) => new(1000, tabs, autoTellTabs: false);

    [Fact]
    public void FoldedOrHiddenSpamDoesNotCountAsUnread()
    {
        var s = Store(Tab("gen", true, ChatChannel.Say, ChatChannel.LootNotice, ChatChannel.SystemMessage, ChatChannel.Progress),
                      Tab("sys", false, ChatChannel.LootNotice, ChatChannel.SystemMessage));
        var settings = new ChatSettings();
        s.SetSpamRules(settings.Spam, settings.LootKeywords);
        s.Add(Msg(ChatChannel.LootNotice, "", "Bob Roe obtains a potion."));       // Loot: Fold
        s.Add(Msg(ChatChannel.SystemMessage, "", "You obtain 3 gil."));            // loot keyword: Fold
        s.Add(Msg(ChatChannel.Progress, "", "You gain 300 experience points.")); // Progress: Show -> counts
        s.Add(Msg(ChatChannel.Say, "Bob Roe", "hi"));                              // counts
        Assert.Equal(2, s.UnreadCount("gen"));
        Assert.Equal(2, s.UnreadCount("sys")); // tab shows everything: counts as before
    }

    [Fact]
    public void WithoutSpamRulesEverythingCounts()
    {
        var s = Store(Tab("gen", true, ChatChannel.Say, ChatChannel.LootNotice));
        s.Add(Msg(ChatChannel.LootNotice, "", "loot"));
        s.Add(Msg(ChatChannel.Say, "Bob Roe", "hi"));
        Assert.Equal(2, s.UnreadCount("gen"));
    }

    [Fact]
    public void FirstUnreadSkipsQuietSpam()
    {
        var s = Store(Tab("gen", true, ChatChannel.Say, ChatChannel.LootNotice));
        s.SetSpamRules(new ChatSettings().Spam, null);
        s.Add(Msg(ChatChannel.LootNotice, "", "loot"));
        var say = Msg(ChatChannel.Say, "Bob Roe", "hi");
        s.Add(say);
        Assert.Equal(say.Id, s.FirstUnreadId("gen"));
    }

    [Fact]
    public void RecentTellPartnersNewestFirstWithoutDuplicates()
    {
        var s = Store(Tab("t", false, ChatChannel.TellIncoming, ChatChannel.TellOutgoing));
        var v0 = s.TellPartnersVersion;
        s.Add(Msg(ChatChannel.TellIncoming, "Ann Lee", "a", world: "Lamia", worldId: 1));
        s.Add(Msg(ChatChannel.TellOutgoing, "Bob Roe", "b"));
        s.Add(Msg(ChatChannel.TellIncoming, "ann lee", "c", world: "lamia", worldId: 1));
        s.Add(Msg(ChatChannel.Say, "Cid Nan", "not a tell"));
        var l = new List<string>();
        s.CopyRecentTellPartners(l);
        Assert.Equal(new[] { "ann lee@lamia", "Bob Roe" }, l);
        Assert.NotEqual(v0, s.TellPartnersVersion);
    }

    [Fact]
    public void RestoredTellsAreOlderPartners()
    {
        var s = Store(Tab("t", false, ChatChannel.TellIncoming, ChatChannel.TellOutgoing));
        s.Add(Msg(ChatChannel.TellIncoming, "Ann Lee", "live"));
        s.AddHistory(new[] { Msg(ChatChannel.TellIncoming, "Old Pal", "old", T0.AddDays(-1)), Msg(ChatChannel.TellIncoming, "Ann Lee", "old2", T0.AddDays(-1)) });
        var l = new List<string>();
        s.CopyRecentTellPartners(l);
        Assert.Equal(new[] { "Ann Lee", "Old Pal" }, l);
    }

    [Fact]
    public void LastIncomingTell()
    {
        var s = Store(Tab("t", false, ChatChannel.TellIncoming, ChatChannel.TellOutgoing));
        Assert.Equal(("", 0L), s.LastIncomingTell);
        var a = Msg(ChatChannel.TellIncoming, "Ann Lee", "hi", world: "Lamia", worldId: 1);
        s.Add(a);
        s.Add(Msg(ChatChannel.TellOutgoing, "Bob Roe", "mine"));
        Assert.Equal(("Ann Lee@Lamia", a.Id), s.LastIncomingTell);
    }

    [Fact]
    public void TellTabCapIsReported()
    {
        var s = new ChatStore(1000, Array.Empty<TabDefinition>(), autoTellTabs: true, maxTellTabs: 1);
        s.Add(Msg(ChatChannel.TellIncoming, "Ann Lee", "1"));
        Assert.Equal(0, s.TellTabsRefused);
        s.Add(Msg(ChatChannel.TellIncoming, "Bob Roe", "2"));
        s.Add(Msg(ChatChannel.TellIncoming, "Bob Roe", "3"));
        Assert.Equal(1, s.TellTabsRefused); // once per person, not per line
        s.Add(Msg(ChatChannel.TellOutgoing, "Cy Doe", "mine"));
        Assert.Equal(1, s.TellTabsRefused); // a tell I send never raises the notice
        s.Add(Msg(ChatChannel.TellIncoming, "Dee Fox", "4"));
        Assert.Equal(2, s.TellTabsRefused);
    }

    [Fact]
    public void MarkAllReadAndNextUnreadTab()
    {
        var s = Store(Tab("a", false, ChatChannel.Say), Tab("b", false, ChatChannel.Party), Tab("c", false, ChatChannel.FreeCompany));
        Assert.Null(s.NextUnreadTab(null));
        s.Add(Msg(ChatChannel.Party, "Bob Roe", "p"));
        s.Add(Msg(ChatChannel.Say, "Bob Roe", "s"));
        Assert.Equal("b", s.NextUnreadTab("a"));
        Assert.Equal("a", s.NextUnreadTab("b"));
        Assert.Equal("a", s.NextUnreadTab("c"));
        Assert.Equal("a", s.NextUnreadTab(null));
        Assert.Equal("a", s.NextUnreadTab("gone"));
        s.MarkRead("b");
        Assert.Equal("a", s.NextUnreadTab("a")); // itself last
        var v = s.Version;
        s.MarkAllRead();
        Assert.NotEqual(v, s.Version);
        Assert.Equal(0, s.UnreadCount("a"));
        Assert.Equal(0, s.FirstUnreadId("a"));
        Assert.Null(s.NextUnreadTab(null));
        v = s.Version;
        s.MarkAllRead();
        Assert.Equal(v, s.Version);
    }
}
