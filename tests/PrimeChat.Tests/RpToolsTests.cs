// Tests for Core/RpTools.cs, ChatAesthetic.Storybook, ChatIconPack.Storybook, TabPresets.Roleplay, and RP settings.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;
using static TestUtil;

namespace PrimeChat.Tests;

public class RpToolsTests
{
    [Fact]
    public void RpTextParser_HighlightsStraightAndCurlyQuotesAndKeepsApostrophesNormal()
    {
        var spans = new List<RpSpan>();
        const string line = "G'raha smiles warmly. \"We don't know yet,\" he murmurs, \u201Cbut we will.\u201D";
        RpTextParser.Split(line, spans);

        var texts = spans.Select(s => (s.Kind, Text: line.Substring(s.Start, s.Length))).ToList();
        Assert.Equal(new[]
        {
            (RpSpanKind.Normal, "G'raha smiles warmly. "),
            (RpSpanKind.Quote, "\"We don't know yet,\""),
            (RpSpanKind.Normal, " he murmurs, "),
            (RpSpanKind.Quote, "\u201Cbut we will.\u201D"),
        }, texts);
    }

    [Fact]
    public void RpTextParser_DetectsInlineAndWholeLineOocBlocks()
    {
        var spans = new List<RpSpan>();

        const string mixed = "steps aside. \"Watch out!\" (( sorry for slow typing ))";
        RpTextParser.Split(mixed, spans);
        Assert.Equal(4, spans.Count);
        Assert.Equal(RpSpanKind.Normal, spans[0].Kind);
        Assert.Equal(RpSpanKind.Quote, spans[1].Kind);
        Assert.Equal(RpSpanKind.Normal, spans[2].Kind);
        Assert.Equal(RpSpanKind.Ooc, spans[3].Kind);
        Assert.Equal("(( sorry for slow typing ))", mixed.Substring(spans[3].Start, spans[3].Length));
        Assert.False(RpTextParser.IsPureOoc(mixed));

        RpTextParser.Split("[OOC] need a quick bio break", spans);
        Assert.Single(spans);
        Assert.Equal(RpSpanKind.Ooc, spans[0].Kind);
        Assert.True(RpTextParser.IsPureOoc("[OOC] need a quick bio break"));

        RpTextParser.Split("  [[ brb 1 min ]] ", spans);
        Assert.Contains(spans, s => s.Kind == RpSpanKind.Ooc);
        Assert.True(RpTextParser.IsPureOoc("  [[ brb 1 min ]] "));
    }

    [Fact]
    public void RpTextParser_HandlesUnclosedOocEmptyAndToggleWrap()
    {
        var spans = new List<RpSpan>();
        RpTextParser.Split("", spans);
        Assert.Empty(spans);

        RpTextParser.Split("glances up (( unclosed ooc", spans);
        Assert.Equal(2, spans.Count);
        Assert.Equal(RpSpanKind.Normal, spans[0].Kind);
        Assert.Equal(RpSpanKind.Ooc, spans[1].Kind);

        Assert.Equal("(( hello ))", RpTextParser.ToggleOocWrap("hello"));
        Assert.Equal("hello", RpTextParser.ToggleOocWrap("(( hello ))"));
        Assert.Equal("((  ))", RpTextParser.ToggleOocWrap(""));
    }

    [Fact]
    public void RpSpeakerPalette_NormalizesWorldAndRespectsContrast()
    {
        Assert.Equal("Y'shtola Rhul", RpSpeakerPalette.NormalizeName("Y'shtola Rhul@Balmung"));
        Assert.Equal(
            RpSpeakerPalette.ColorRgbaFor("Y'shtola Rhul", isLight: false),
            RpSpeakerPalette.ColorRgbaFor("y'shtola rhul@Balmung", isLight: false));

        var dark = ChatThemes.ToVec4(RpSpeakerPalette.ColorRgbaFor("Alisaie Leveilleur", isLight: false));
        var light = ChatThemes.ToVec4(RpSpeakerPalette.ColorRgbaFor("Alisaie Leveilleur", isLight: true));
        Assert.True(ChatThemes.RelativeLuminance(dark) > 0.35f);
        Assert.True(ChatThemes.RelativeLuminance(light) < 0.25f);
    }

    [Fact]
    public void RpPostSplitter_SplitsAtSentenceAndWordAndRespectsUtf8Bytes()
    {
        Assert.False(RpPostSplitter.TrySplit("Short emote.", 200, out var same, out var empty));
        Assert.Equal("Short emote.", same);
        Assert.Equal("", empty);

        const string twoSentences = "She sets the leather-bound ledger upon the mahogany counter and taps a gloved finger lightly. Then she looks up with a faint, knowing smile across the dim tavern room.";
        Assert.True(RpPostSplitter.TrySplit(twoSentences, 130, out var first, out var rest));
        Assert.EndsWith("lightly.", first);
        Assert.StartsWith("Then she", rest);
        Assert.True(Encoding.UTF8.GetByteCount(first) <= 130);

        // Multi-byte UTF-8 punctuation & CJK text never exceeds byte budget or breaks surrogate/rune integrity
        const string multiByte = "She sighs\u2014\u201CWell\u2026 perhaps another cup of tea?\u201D \u3042\u3044\u3046\u3048\u304a\u304b\u304d\u304f\u3051\u3053\u3055\u3057\u3059\u305b\u305d";
        Assert.True(RpPostSplitter.TrySplit(multiByte, 60, out var mFirst, out var mRest));
        Assert.True(Encoding.UTF8.GetByteCount(mFirst) <= 60);
        Assert.False(string.IsNullOrEmpty(mRest));
    }

    [Fact]
    public void RpSceneTracker_PinsFiltersAndClearsFocusWhenEmpty()
    {
        var tracker = new RpSceneTracker();
        Assert.Equal(0, tracker.Count);
        Assert.False(tracker.FocusOnly);

        Assert.True(tracker.TogglePin("Krile Baldesion@Balmung"));
        Assert.True(tracker.IsPinned("Krile Baldesion"));
        Assert.True(tracker.IsPinned("krile baldesion@Mateus"));

        tracker.SetFocusOnly(true);
        Assert.True(tracker.FocusOnly);

        var partnerMsg = Msg(ChatChannel.CustomEmote, "Krile Baldesion", "waves.");
        var strangerMsg = Msg(ChatChannel.Say, "Random Crowder", "hey everyone");
        var myMsg = Msg(ChatChannel.Say, "My Hero", "hello", me: true);
        var tellMsg = Msg(ChatChannel.TellIncoming, "Far Friend", "psst");

        Assert.True(tracker.IsPartnerMessage(partnerMsg));
        Assert.False(tracker.IsPartnerMessage(myMsg));
        Assert.True(tracker.MatchesScene(partnerMsg));
        Assert.False(tracker.MatchesScene(strangerMsg));
        Assert.True(tracker.MatchesScene(myMsg));
        Assert.True(tracker.MatchesScene(tellMsg));

        // Unpinning last partner automatically drops FocusOnly
        Assert.False(tracker.TogglePin("Krile Baldesion"));
        Assert.Equal(0, tracker.Count);
        Assert.False(tracker.FocusOnly);
        Assert.True(tracker.MatchesScene(strangerMsg));
    }

    [Fact]
    public void RpSceneExporter_FormatsProseMarkdownSkipsNoiseAndTogglesOoc()
    {
        var msgs = new[]
        {
            Msg(ChatChannel.SystemMessage, "", "You enter The Quicksands."),
            Msg(ChatChannel.CustomEmote, "Y'shtola", "turns a page calmly."),
            Msg(ChatChannel.Say, "Thancred", "\"Did you find anything?\""),
            Msg(ChatChannel.Party, "Urianger", "(( heading to grab tea, brb ))"),
            Msg(ChatChannel.TellIncoming, "Minfilia", "Stay alert."),
            Msg(ChatChannel.RandomNumber, "", "Dice Roll: 84"),
        };

        var mdOpts = new RpSceneExporter.ExportOptions(Markdown: true, IncludeTimestamps: false, IncludeOoc: false, Use24HourClock: true, SceneTitle: "Ul'dah Evening", IncludeTells: true);
        var (md, mdCount) = RpSceneExporter.Format(msgs, mdOpts);
        Assert.Equal(4, mdCount);
        Assert.Contains("# Ul'dah Evening", md);
        Assert.Contains("*Y'shtola turns a page calmly.*", md);
        Assert.Contains("**Thancred:** \"Did you find anything?\"", md);
        Assert.Contains("*(Whisper — Minfilia)* Stay alert.", md);
        Assert.Contains("> Dice Roll: 84", md);
        Assert.DoesNotContain("brb", md);
        Assert.DoesNotContain("You enter The Quicksands.", md);

        var txtOpts = new RpSceneExporter.ExportOptions(Markdown: false, IncludeTimestamps: true, IncludeOoc: true, Use24HourClock: true, IncludeTells: true);
        var (txt, txtCount) = RpSceneExporter.Format(msgs, txtOpts);
        Assert.Equal(5, txtCount);
        Assert.Contains("(( heading to grab tea, brb ))", txt);
        Assert.Contains("Y'shtola turns a page calmly.", txt);
        Assert.Contains("Thancred: \"Did you find anything?\"", txt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PrivateTellsRequireOptInAndStillRespectPinnedPartners(bool markdown)
    {
        var scene = new RpSceneTracker();
        scene.TogglePin("Test Sender");
        var msgs = new[]
        {
            Msg(ChatChannel.TellIncoming, "Test Sender", "in scene"),
            Msg(ChatChannel.TellIncoming, "Other Player", "unrelated"),
            new ChatMessage { Channel = ChatChannel.TellOutgoing, SenderName = "Other Player",
                FromLocalPlayer = true, Segments = [Segment.Plain("private reply")] },
        };
        var opts = new RpSceneExporter.ExportOptions(markdown, false, false, true);
        Assert.Equal(0, RpSceneExporter.Format(msgs, opts).LineCount);
        var result = RpSceneExporter.Format(msgs, opts with { IncludeTells = true }, scene.MatchesPinnedExport);
        Assert.Equal(1, result.LineCount);
        Assert.Contains("in scene", result.Text);
    }

    [Fact]
    public void StorybookAestheticAndRoleplayTabPresetAreConfiguredProperly()
    {
        Assert.Equal(ChatIconPack.Storybook, ChatThemes.ResolveIconPack(ChatIconPack.FollowStyle, ChatAesthetic.Storybook, useCustomIcons: true));
        Assert.Equal(ChatIconId.Rp, ChatThemes.TabIcon(TabPresets.Create(TabPresets.Roleplay)));

        var presets = ChatThemes.PresetsFor(ChatAesthetic.Storybook);
        Assert.Equal(5, presets.Count);
        Assert.Contains(presets, p => !ChatThemes.Derive(ChatAesthetic.Storybook, p.AccentRgba, p.SurfaceRgba, p.Opacity).IsLight);
        Assert.Contains(presets, p => ChatThemes.Derive(ChatAesthetic.Storybook, p.AccentRgba, p.SurfaceRgba, p.Opacity).IsLight);

        var rpTab = TabPresets.Create(TabPresets.Roleplay);
        Assert.Equal("Roleplay", rpTab.Name);
        Assert.Equal(SendChannel.Emote, rpTab.LastSendChannel);
        Assert.False(rpTab.ShowChannelTag);
        Assert.Contains(ChatChannel.Say, rpTab.Channels);
        Assert.Contains(ChatChannel.CustomEmote, rpTab.Channels);
        Assert.Contains(ChatChannel.RandomNumber, rpTab.Channels);

        // Existing default tab set stays unchanged (6 tabs)
        Assert.Equal(6, TabPresets.Defaults().Count);

        var s = new ChatSettings { Aesthetic = ChatAesthetic.Storybook, RpHideNonRpIcons = false, RpParagraphSpacing = false };
        var back = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(s))!;
        Assert.Equal(ChatAesthetic.Storybook, back.Aesthetic);
        Assert.False(back.RpHideNonRpIcons);
        Assert.False(back.RpParagraphSpacing);
        Assert.True(back.RpHighlightQuotes);
    }

    [Fact]
    public void ToggleRpMode_PreservesBothPalettesBackAndForthAndRecoversSafely()
    {
        var s = new ChatSettings
        {
            Aesthetic = ChatAesthetic.TomestoneHud,
            AccentColor = 0xF43F5EFF,
            SurfaceColor = 0x120D10FF,
            WindowOpacity = 0.91f,
        };

        // Switch ON -> enters Storybook with default/saved RP colours
        Assert.True(ChatThemes.ToggleRpMode(s));
        Assert.Equal(ChatAesthetic.Storybook, s.Aesthetic);
        Assert.Equal(ChatAesthetic.TomestoneHud, s.LastNonRpAesthetic);
        Assert.Equal(0xF43F5EFFu, s.LastNonRpAccentColor);

        // Customize RP to light "Ivory Novel"
        s.AccentColor = 0x9F1239FF;
        s.SurfaceColor = 0xF5EFE4FF;
        s.WindowOpacity = 0.96f;

        // Switch OFF -> restores TomestoneHud + Allagan Crimson
        Assert.False(ChatThemes.ToggleRpMode(s));
        Assert.Equal(ChatAesthetic.TomestoneHud, s.Aesthetic);
        Assert.Equal(0xF43F5EFFu, s.AccentColor);
        Assert.Equal(0x120D10FFu, s.SurfaceColor);
        Assert.Equal(0.91f, s.WindowOpacity, 3);

        // Switch ON again -> restores Ivory Novel RP palette
        Assert.True(ChatThemes.ToggleRpMode(s));
        Assert.Equal(ChatAesthetic.Storybook, s.Aesthetic);
        Assert.Equal(0x9F1239FFu, s.AccentColor);
        Assert.Equal(0xF5EFE4FFu, s.SurfaceColor);
        Assert.Equal(0.96f, s.WindowOpacity, 3);

        // Corrupted fallback check
        s.LastNonRpAesthetic = (ChatAesthetic)99;
        s.LastNonRpAccentColor = 0u;
        s.LastNonRpSurfaceColor = 0u;
        s.LastNonRpWindowOpacity = float.NaN;
        Assert.False(ChatThemes.ToggleRpMode(s));
        Assert.Equal(ChatAesthetic.AetherGlass, s.Aesthetic);
        Assert.True(float.IsFinite(s.WindowOpacity));
        Assert.NotEqual(0u, s.AccentColor & 0xFF);
    }

    [Fact]
    public void StudioIconAtlasesExistWithExact512x384PngDimensions()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);

        var expected = new[] { "icons_default.png", "icons_glass.png", "icons_chronicle.png", "icons_tomestone.png", "icons_storybook.png" };
        foreach (var file in expected)
        {
            var path = Path.Combine(dir!, "Assets", "Icons", file);
            Assert.True(File.Exists(path), "Missing atlas: " + path);
            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 24);
            // PNG signature + IHDR width (bytes 16..19 big-endian) and height (20..23 big-endian)
            Assert.Equal((byte)0x89, bytes[0]);
            Assert.Equal((byte)'P', bytes[1]);
            Assert.Equal((byte)'N', bytes[2]);
            Assert.Equal((byte)'G', bytes[3]);
            var w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            var h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            Assert.Equal(512, w);
            Assert.Equal(384, h);
        }
    }

    [Fact]
    public void RpStylesHaveFiveValidPresetsEach_AndApplySafely()
    {
        var s = new ChatSettings { Aesthetic = ChatAesthetic.Storybook };
        foreach (var mood in new[] { RpStyle.Casual, RpStyle.Formal, RpStyle.Romantic })
        {
            var presets = ChatThemes.PresetsFor(ChatAesthetic.Storybook, mood);
            Assert.Equal(5, presets.Count);
            Assert.Contains(presets, p => !ChatThemes.Derive(ChatAesthetic.Storybook, p.AccentRgba, p.SurfaceRgba, p.Opacity).IsLight);
            Assert.Contains(presets, p => ChatThemes.Derive(ChatAesthetic.Storybook, p.AccentRgba, p.SurfaceRgba, p.Opacity).IsLight);

            ChatThemes.ApplyRpStyle(s, mood);
            Assert.Equal(ChatAesthetic.Storybook, s.Aesthetic);
            Assert.Equal(mood, s.RpStyle);
            var def = ChatThemes.DefaultPreset(ChatAesthetic.Storybook, mood);
            Assert.Equal(def.AccentRgba, s.AccentColor);
            Assert.Equal(def.SurfaceRgba, s.SurfaceColor);
            Assert.Equal(def.Opacity, s.WindowOpacity, 3);
            Assert.Equal(def.AccentRgba, s.RpAccentColor);
            Assert.Equal(def.SurfaceRgba, s.RpSurfaceColor);
            Assert.NotEqual("", ChatThemes.DisplayName(mood));
            Assert.NotEqual("", ChatThemes.ShortName(mood));
            Assert.NotEqual("", ChatThemes.Tagline(mood));
        }

        // Calling ApplyRpStyle while in a non-RP aesthetic stages the RP mood without overwriting active non-RP colours
        var nonRp = new ChatSettings { Aesthetic = ChatAesthetic.AetherGlass, AccentColor = 0x112233FFu };
        ChatThemes.ApplyRpStyle(nonRp, RpStyle.Formal);
        Assert.Equal(ChatAesthetic.AetherGlass, nonRp.Aesthetic);
        Assert.Equal(0x112233FFu, nonRp.AccentColor);
        Assert.Equal(RpStyle.Formal, nonRp.RpStyle);
        var formalDef = ChatThemes.DefaultPreset(ChatAesthetic.Storybook, RpStyle.Formal);
        Assert.Equal(formalDef.AccentRgba, nonRp.RpAccentColor);
    }

    [Fact]
    public void ToggleRpMode_PreservesRpStyle()
    {
        var s = new ChatSettings
        {
            Aesthetic = ChatAesthetic.AetherGlass,
            AccentColor = 0x38BDF8FFu,
            SurfaceColor = 0x0B1018FFu,
            WindowOpacity = 0.86f,
        };
        ChatThemes.ApplyRpStyle(s, RpStyle.Romantic);
        var romanticDef = ChatThemes.DefaultPreset(ChatAesthetic.Storybook, RpStyle.Romantic);

        // Toggle ON -> enters Storybook with staged Romantic mood
        Assert.True(ChatThemes.ToggleRpMode(s));
        Assert.Equal(ChatAesthetic.Storybook, s.Aesthetic);
        Assert.Equal(RpStyle.Romantic, s.RpStyle);
        Assert.Equal(romanticDef.AccentRgba, s.AccentColor);
        Assert.Equal(romanticDef.SurfaceRgba, s.SurfaceColor);

        // Toggle OFF -> restores AetherGlass while preserving RpStyle.Romantic
        Assert.False(ChatThemes.ToggleRpMode(s));
        Assert.Equal(ChatAesthetic.AetherGlass, s.Aesthetic);
        Assert.Equal(RpStyle.Romantic, s.RpStyle);
        Assert.Equal(0x38BDF8FFu, s.AccentColor);

        // Toggle back ON -> Storybook keeps Romantic mood
        Assert.True(ChatThemes.ToggleRpMode(s));
        Assert.Equal(ChatAesthetic.Storybook, s.Aesthetic);
        Assert.Equal(RpStyle.Romantic, s.RpStyle);
        Assert.Equal(romanticDef.AccentRgba, s.AccentColor);
    }

    [Fact]
    public void RpSpeakerPalette_ReturnsMoodAwareHighAlphaColours()
    {
        foreach (var mood in new[] { RpStyle.Casual, RpStyle.Formal, RpStyle.Romantic })
        {
            var darkCol = RpSpeakerPalette.ColorRgbaFor("Y'shtola Rhul", false, mood);
            var lightCol = RpSpeakerPalette.ColorRgbaFor("Y'shtola Rhul", true, mood);
            Assert.Equal(0xFFu, darkCol & 0xFFu);
            Assert.Equal(0xFFu, lightCol & 0xFFu);
        }
    }
}
