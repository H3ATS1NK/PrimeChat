// Channel facts (§4.1) and settings persistence (§4.10).
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

public class ChannelTests
{
    [Fact]
    public void AllListsEveryNamedChannelOnce_ExceptNone()
    {
        var named = Enum.GetValues<ChatChannel>().Where(c => c != ChatChannel.None).OrderBy(c => c).ToArray();
        Assert.Equal(named, Channels.All.OrderBy(c => c).ToArray());
        Assert.Equal(Channels.All.Count, Channels.All.Distinct().Count());
        Assert.Equal(ChatChannel.Say, Channels.All[0]);
    }

    [Fact]
    public void FactsAreTotalForAnyValue()
    {
        for (var v = 0; v <= ushort.MaxValue; v += 7)
        {
            var c = (ChatChannel)(ushort)v;
            _ = Channels.GroupOf(c);
            Assert.False(string.IsNullOrEmpty(Channels.DisplayName(c)));
            Assert.NotNull(Channels.ShortTag(c));
            _ = Channels.IsPlayerChat(c);
            Assert.NotEqual(0u, Channels.DefaultColor(c) & 0xFF);
        }
    }

    [Fact]
    public void NamesTagsGroups()
    {
        Assert.Equal("Linkshell 3", Channels.DisplayName(ChatChannel.Ls3));
        Assert.Equal("CWLS 1", Channels.DisplayName(ChatChannel.CrossLinkShell1));
        Assert.Equal("CWLS 2", Channels.DisplayName(ChatChannel.CrossLinkShell2));
        Assert.Equal("CWLS 8", Channels.DisplayName(ChatChannel.CrossLinkShell8));
        Assert.Equal("Tell (in)", Channels.DisplayName(ChatChannel.TellIncoming));
        Assert.Equal("LS1", Channels.ShortTag(ChatChannel.Ls1));
        Assert.Equal("CW1", Channels.ShortTag(ChatChannel.CrossLinkShell1));
        Assert.Equal("CW8", Channels.ShortTag(ChatChannel.CrossLinkShell8));
        Assert.Equal("P", Channels.ShortTag(ChatChannel.Party));
        Assert.Equal("FC", Channels.ShortTag(ChatChannel.FreeCompany));
        Assert.Equal("T", Channels.ShortTag(ChatChannel.TellOutgoing));
        Assert.Equal(ChannelGroup.CrossLinkshell, Channels.GroupOf(ChatChannel.CrossLinkShell1));
        Assert.Equal(ChannelGroup.CrossLinkshell, Channels.GroupOf(ChatChannel.CrossLinkShell5));
        Assert.Equal(ChannelGroup.Linkshell, Channels.GroupOf(ChatChannel.Ls8));
        Assert.Equal(ChannelGroup.Combat, Channels.GroupOf(ChatChannel.Healing));
        Assert.Equal(ChannelGroup.Tell, Channels.GroupOf(ChatChannel.TellIncoming));
        Assert.Equal(ChannelGroup.Gm, Channels.GroupOf(ChatChannel.GmTell));
        Assert.Equal(ChannelGroup.Other, Channels.GroupOf((ChatChannel)999));
    }

    [Fact]
    public void PlayerChatCombatTell()
    {
        Assert.True(Channels.IsPlayerChat(ChatChannel.Say));
        Assert.True(Channels.IsPlayerChat(ChatChannel.CrossLinkShell4));
        Assert.True(Channels.IsPlayerChat(ChatChannel.CustomEmote));
        Assert.True(Channels.IsPlayerChat(ChatChannel.GmParty));
        Assert.False(Channels.IsPlayerChat(ChatChannel.SystemMessage));
        Assert.False(Channels.IsPlayerChat(ChatChannel.StandardEmote));
        Assert.False(Channels.IsPlayerChat(ChatChannel.LootRoll));
        Assert.True(Channels.IsCombat(ChatChannel.Damage) && Channels.IsCombat(ChatChannel.LoseDebuff));
        Assert.False(Channels.IsCombat(ChatChannel.GlamourNotifications));
        Assert.True(Channels.IsTell(ChatChannel.GmTell));
    }

    [Fact]
    public void DefaultColoursFromSpec()
    {
        Assert.Equal(0x66E5FFFFu, Channels.DefaultColor(ChatChannel.Party));
        Assert.Equal(0xABDBE5FFu, Channels.DefaultColor(ChatChannel.FreeCompany));
        Assert.Equal(0xFFB8DEFFu, Channels.DefaultColor(ChatChannel.TellIncoming));
        Assert.Equal(0xFFA666FFu, Channels.DefaultColor(ChatChannel.Shout));
        Assert.Equal(0xFFFF00FFu, Channels.DefaultColor(ChatChannel.Yell));
        Assert.Equal(0xD4FF7DFFu, Channels.DefaultColor(ChatChannel.Ls4));
        Assert.Equal(0xD4FF7DFFu, Channels.DefaultColor(ChatChannel.CrossLinkShell6));
        Assert.Equal(0xCCCCCCFFu, Channels.DefaultColor(ChatChannel.Echo));
        Assert.Equal(0xCCCCCCFFu, Channels.DefaultColor(ChatChannel.SystemMessage));
        Assert.Equal(0xFF4A4AFFu, Channels.DefaultColor(ChatChannel.ErrorMessage));
        Assert.Equal(0xEEEEEEFFu, Channels.DefaultColor(ChatChannel.Say));
    }

    [Fact]
    public void RgbaHelpers()
    {
        var c = Rgba.FromBytes(0x11, 0x22, 0x33, 0x44);
        Assert.Equal(0x11223344u, c);
        var (r, g, b, a) = Rgba.ToFloats(0xFF000080);
        Assert.Equal((1f, 0f, 0f), (r, g, b));
        Assert.Equal(128 / 255f, a, 3);
    }
}

public class SettingsPersistenceTests
{
    // Dalamud saves plugin configs with Newtonsoft (TypeNameHandling.Objects) and loads into the existing default object.
    private static readonly JsonSerializerSettings Json = new() { TypeNameHandling = TypeNameHandling.Objects };

    private sealed class Holder
    {
        public ChatSettings Settings { get; set; } = new();
    }

    [Fact]
    public void ListsAreReplacedNotAppended_OnEveryLoad()
    {
        var h = new Holder();
        h.Settings.LootKeywords = new List<string> { "Vous obtenez" };
        h.Settings.HistoryExcludedChannels.Remove(ChatChannel.Damage);
        h.Settings.Tabs = TabPresets.Defaults();
        h.Settings.Spam[SpamCategory.Combat] = SpamMode.Show;
        h.Settings.ColourOverrides[ChatChannel.Party] = 0x123456FF;

        var json = JsonConvert.SerializeObject(h, Json);
        for (var i = 0; i < 3; i++)
        {
            h = JsonConvert.DeserializeObject<Holder>(json, Json)!;
            json = JsonConvert.SerializeObject(h, Json);
        }

        Assert.Equal(new[] { "Vous obtenez" }, h.Settings.LootKeywords);
        Assert.DoesNotContain(ChatChannel.Damage, h.Settings.HistoryExcludedChannels);
        Assert.Contains(ChatChannel.Miss, h.Settings.HistoryExcludedChannels);
        Assert.Equal(6, h.Settings.Tabs.Count);
        Assert.Equal("General", h.Settings.Tabs[0].Name);
        Assert.Equal(TabPresets.Create(TabPresets.General).Channels.Count, h.Settings.Tabs[0].Channels.Count);
        Assert.Equal(SpamMode.Show, h.Settings.Spam[SpamCategory.Combat]);
        Assert.Equal(SpamMode.Fold, h.Settings.Spam[SpamCategory.Loot]);
        Assert.Equal(0x123456FFu, h.Settings.ColourOverrides[ChatChannel.Party]);
    }

    [Fact]
    public void EmptiedListStaysEmpty()
    {
        var h = new Holder();
        h.Settings.LootKeywords.Clear();
        var back = JsonConvert.DeserializeObject<Holder>(JsonConvert.SerializeObject(h, Json), Json)!;
        Assert.Empty(back.Settings.LootKeywords);
    }

    [Fact]
    public void NullsRepaired()
    {
        var back = JsonConvert.DeserializeObject<ChatSettings>("{\"LootKeywords\":null,\"Tabs\":null,\"Spam\":null}")!;
        Assert.NotNull(back.LootKeywords);
        Assert.NotNull(back.Tabs);
        Assert.NotNull(back.Spam);
        Assert.Equal(SpamMode.Show, back.SpamModeOf(SpamCategory.Loot));
        var o = back.ToDisplayOptions(null!, null!);
        Assert.True(o.ApplySpam);
    }

    [Fact]
    public void HistoryOptionsClamped()
    {
        var s = new ChatSettings { HistoryMaxTotalMb = 1, HistoryMaxFileMb = 1000, HistoryRetentionDays = -5 };
        var o = s.ToHistoryOptions("C:/x");
        Assert.Equal(8L << 20, o.MaxTotalBytes);
        Assert.Equal(64L << 20, o.MaxFileBytes);
        Assert.Equal(0, o.RetentionDays);
        Assert.Contains(ChatChannel.Damage, o.ExcludedChannels);
    }

    [Fact]
    public void DesktopWindowSettings_RoundTrip()
    {
        var h = new Holder
        {
            Settings = new ChatSettings
            {
                DesktopX = 120f,
                DesktopY = 90f,
                DesktopW = 820f,
                DesktopH = 510f,
                DesktopOnTop = true,
            },
        };
        var back = JsonConvert.DeserializeObject<Holder>(JsonConvert.SerializeObject(h, Json), Json)!;
        Assert.Equal(120f, back.Settings.DesktopX);
        Assert.Equal(90f, back.Settings.DesktopY);
        Assert.Equal(820f, back.Settings.DesktopW);
        Assert.Equal(510f, back.Settings.DesktopH);
        Assert.True(back.Settings.DesktopOnTop);
    }
}
