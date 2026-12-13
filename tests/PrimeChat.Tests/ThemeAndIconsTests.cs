// Tests for Core/ChatTheme.cs, user-friendly defaults, v5 migration, and SenderIconId history persistence.
using System;
using System.Numerics;
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class ThemeAndIconsTests
{
    [Fact]
    public void EveryAestheticHasValidDefaultAndPresets()
    {
        foreach (ChatAesthetic a in Enum.GetValues<ChatAesthetic>())
        {
            var def = ChatThemes.DefaultPreset(a);
            var list = ChatThemes.PresetsFor(a);
            Assert.NotEmpty(list);
            Assert.Equal(def, list[0]);
            Assert.False(string.IsNullOrWhiteSpace(ChatThemes.DisplayName(a)));
            Assert.False(string.IsNullOrWhiteSpace(ChatThemes.Tagline(a)));
            Assert.InRange(def.Opacity, 0.2f, 1f);
            Assert.NotEqual(0u, def.AccentRgba & 0xFF);
            Assert.NotEqual(0u, def.SurfaceRgba & 0xFF);
        }
    }

    [Fact]
    public void DeriveDetectsLightAndDarkSurfacesAndGuaranteesBadgeContrast()
    {
        var dark = ChatThemes.Derive(ChatAesthetic.AetherGlass, 0x56CCF2FF, 0x0B1220FF, 0.86f);
        Assert.False(dark.IsLight);
        Assert.True(dark.TextPrimary.X > 0.8f);
        // Bright sky accent gets dark ink
        Assert.True(dark.BadgeInk.X < 0.2f);

        var light = ChatThemes.Derive(ChatAesthetic.TomestoneHud, 0x57534EFF, 0xDAD4BBFF, 0.95f);
        Assert.True(light.IsLight);
        Assert.True(light.TextPrimary.X < 0.2f);
        // Dark accent gets white ink
        Assert.True(light.BadgeInk.X > 0.9f);

        // Zeroed inputs safely fall back to defaults without NaN
        var fallback = ChatThemes.Derive(ChatAesthetic.Chronicle, 0u, 0u, float.NaN);
        Assert.Equal(ChatThemes.DefaultPreset(ChatAesthetic.Chronicle).AccentRgba, fallback.AccentRgba);
        Assert.Equal(ChatThemes.DefaultPreset(ChatAesthetic.Chronicle).SurfaceRgba, fallback.SurfaceRgba);
        Assert.True(float.IsFinite(fallback.Opacity));
    }

    [Fact]
    public void AdaptChannelColorPreservesDarkAndDarkensBrightPastelsOnLight()
    {
        var partyPastel = ChatThemes.ToVec4(0x66E5FFFF);
        var onDark = ChatThemes.AdaptChannelColor(partyPastel, isLight: false);
        Assert.Equal(partyPastel, onDark);

        var onLight = ChatThemes.AdaptChannelColor(partyPastel, isLight: true);
        Assert.True(ChatThemes.RelativeLuminance(onLight) < 0.30f);
        Assert.Equal(1f, onLight.W);
    }

    [Fact]
    public void ResolveIconPackHonoursOverridesAndMasterToggle()
    {
        Assert.Equal(ChatIconPack.GameDefault, ChatThemes.ResolveIconPack(ChatIconPack.FollowStyle, ChatAesthetic.AetherGlass, useCustomIcons: false));
        Assert.Equal(ChatIconPack.AetherGlass, ChatThemes.ResolveIconPack(ChatIconPack.FollowStyle, ChatAesthetic.AetherGlass, useCustomIcons: true));
        Assert.Equal(ChatIconPack.Chronicle, ChatThemes.ResolveIconPack(ChatIconPack.FollowStyle, ChatAesthetic.Chronicle, useCustomIcons: true));
        Assert.Equal(ChatIconPack.TomestoneHud, ChatThemes.ResolveIconPack(ChatIconPack.FollowStyle, ChatAesthetic.TomestoneHud, useCustomIcons: true));
        Assert.Equal(ChatIconPack.GameDefault, ChatThemes.ResolveIconPack(ChatIconPack.FollowStyle, ChatAesthetic.Legacy, useCustomIcons: true));
        Assert.Equal(ChatIconPack.Chronicle, ChatThemes.ResolveIconPack(ChatIconPack.Chronicle, ChatAesthetic.AetherGlass, useCustomIcons: true));
        Assert.Equal(ChatIconPack.TextTagsOnly, ChatThemes.ResolveIconPack(ChatIconPack.TextTagsOnly, ChatAesthetic.AetherGlass, useCustomIcons: false));
    }

    [Theory]
    [InlineData((char)0xE031, LinkKind.None, ChatIconId.Clock)]
    [InlineData((char)0xE034, LinkKind.None, ChatIconId.Sprout)]
    [InlineData((char)0xE03C, LinkKind.Item, ChatIconId.Hq)]
    [InlineData((char)0xE03D, LinkKind.Item, ChatIconId.Collectible)]
    [InlineData((char)0xE03E, LinkKind.None, ChatIconId.Dice)]
    [InlineData((char)0xE040, LinkKind.None, ChatIconId.AutoTranslateOpen)]
    [InlineData((char)0xE041, LinkKind.None, ChatIconId.AutoTranslateClose)]
    [InlineData((char)0xE049, LinkKind.None, ChatIconId.Gil)]
    [InlineData((char)0xE05D, LinkKind.None, ChatIconId.CrossWorld)]
    [InlineData((char)0xE0BB, LinkKind.Item, ChatIconId.ItemLink)]
    [InlineData((char)0xE0BB, LinkKind.Map, ChatIconId.MapFlag)]
    [InlineData((char)0xE0BB, LinkKind.Quest, ChatIconId.Quest)]
    [InlineData((char)0xE0BE, LinkKind.Quest, ChatIconId.Quest)]
    [InlineData((char)0xE0BF, LinkKind.Quest, ChatIconId.Quest)]
    public void SeIconCharMappingMatchesVerifiedDalamudCodepoints(char ch, LinkKind kind, ChatIconId expected)
    {
        Assert.True(ChatThemes.TryMapSeIconChar(ch, kind, out var actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(73u, ChatIconId.Dice)]
    [InlineData(77u, ChatIconId.Sprout)]
    [InlineData(78u, ChatIconId.MentorFull)]
    [InlineData(79u, ChatIconId.MentorBattle)]
    [InlineData(80u, ChatIconId.MentorTrade)]
    [InlineData(81u, ChatIconId.MentorFull)]
    [InlineData(88u, ChatIconId.CrossWorld)]
    [InlineData(95u, ChatIconId.Returner)]
    [InlineData(127u, ChatIconId.Rp)]
    [InlineData(178u, ChatIconId.PartyLead)]
    [InlineData(180u, ChatIconId.PartyLead)]
    public void BitmapFontIconMappingMatchesVerifiedDalamudIds(uint id, ChatIconId expected)
    {
        Assert.True(ChatThemes.TryMapBitmapFontIcon(id, out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void UserFriendlyDefaultsAndRoundTrip()
    {
        var s = new ChatSettings();
        Assert.Equal(ChatAesthetic.AetherGlass, s.Aesthetic);
        Assert.Equal(16f, s.FontSizePx);
        Assert.Equal(0.86f, s.WindowOpacity);
        Assert.Equal(30, s.IdleSeconds);
        Assert.Equal(0.50f, s.IdleOpacity);
        Assert.True(s.UseCustomIcons);
        Assert.True(s.ShowTabIcons);
        Assert.True(s.ShowInlineIcons);
        Assert.True(s.ShowPlayerBadges);
        Assert.True(s.HoverQuickActions);
        Assert.False(s.SetupCompleted);

        s.Aesthetic = ChatAesthetic.TomestoneHud;
        s.AccentColor = 0xF43F5EFF;
        s.SurfaceColor = 0x120D10FF;
        s.IconPack = ChatIconPack.Chronicle;
        s.SetupCompleted = true;

        var back = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(s))!;
        Assert.Equal(ChatAesthetic.TomestoneHud, back.Aesthetic);
        Assert.Equal(0xF43F5EFFu, back.AccentColor);
        Assert.Equal(0x120D10FFu, back.SurfaceColor);
        Assert.Equal(ChatIconPack.Chronicle, back.IconPack);
        Assert.True(back.SetupCompleted);
    }

    [Fact]
    public void MigrationVersion7To8PromptsSetupWizardOnce()
    {
        var s = new ChatSettings { SetupCompleted = true };
        var v = 7;
        Assert.True(ConfigMigration.Apply(ref v, s));
        Assert.Equal(ConfigMigration.CurrentVersion, v);
        Assert.True(v >= 8);
        Assert.False(s.SetupCompleted);

        s.SetupCompleted = true;
        Assert.False(ConfigMigration.Apply(ref v, s));
        Assert.True(s.SetupCompleted);
    }

    [Fact]
    public void HistoryCodecRoundTripsSenderIconIdOnlyWhenNonZero()
    {
        var plain = new ChatMessage
        {
            Time = DateTimeOffset.UtcNow,
            Channel = ChatChannel.Party,
            SenderName = "Alice",
            Segments = new[] { Segment.Plain("hi") },
        };
        var jsonPlain = HistoryCodec.Encode(plain);
        Assert.DoesNotContain("\"si\"", jsonPlain);
        Assert.Equal(0u, HistoryCodec.Decode(jsonPlain)!.SenderIconId);

        var badged = new ChatMessage
        {
            Time = DateTimeOffset.UtcNow,
            Channel = ChatChannel.Party,
            SenderName = "G'raha Tia",
            SenderIconId = 79,
            Segments = new[] { Segment.Plain("ready") },
        };
        var jsonBadged = HistoryCodec.Encode(badged);
        Assert.Contains("\"si\":79", jsonBadged);
        Assert.Equal(79u, HistoryCodec.Decode(jsonBadged)!.SenderIconId);
    }

    [Fact]
    public void CustomTabBarsSelectClickedTabBeforeLandingFrame()
    {
        var tabs = TabPresets.Defaults();
        var landing = new TabLanding();
        Assert.Equal(tabs[0].Id, landing.Frame(tabs[0].Id, tabs));

        // Clicking a tab to the right switches Current immediately when shown == clicked tab.
        landing.Clicked(tabs[2].Id);
        Assert.Equal(tabs[2].Id, landing.Frame(tabs[2].Id, tabs));
        Assert.True(landing.TakePick(tabs[2].Id));

        // Clicking a tab to the left switches Current immediately too.
        landing.Clicked(tabs[0].Id);
        Assert.Equal(tabs[0].Id, landing.Frame(tabs[0].Id, tabs));
        Assert.True(landing.TakePick(tabs[0].Id));

        // Both custom tab bars (DrawStyledHorizontal and DrawVerticalRail) must update shown from clickedTab.
        var tabBar = TestSource.Read("UI", "TabBar.cs");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(tabBar, @"if \(clickedTab != null\) shown = clickedTab;").Count);
    }
}
