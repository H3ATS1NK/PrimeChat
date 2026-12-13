// Pure: no Dalamud / ImGui types in this folder. Defines the chat aesthetics, perceptual 2-colour recolour engine,
// light/dark auto-contrast adaptation, and FFXIV default icon -> custom icon pack mappings.
using System;
using System.Collections.Generic;
using System.Numerics;

namespace PrimeChat.Core;

public enum ChatAesthetic : byte
{
    Legacy = 0,
    AetherGlass = 1,
    Chronicle = 2,
    TomestoneHud = 3,
    Storybook = 4,
}

public enum RpStyle : byte
{
    Casual = 0,
    Formal = 1,
    Romantic = 2,
}

public enum ChatIconPack : byte
{
    FollowStyle = 0,
    GameDefault = 1,
    AetherGlass = 2,
    Chronicle = 3,
    TomestoneHud = 4,
    TextTagsOnly = 5,
    Storybook = 6,
}

public enum ChatIconId : byte
{
    None = 0,

    // Inline game & link markers
    Hq = 1,
    Collectible = 2,
    ItemLink = 3,
    MapFlag = 4,
    AutoTranslateOpen = 5,
    AutoTranslateClose = 6,
    AutoTranslate = 7,
    CrossWorld = 8,
    Gil = 9,
    Dice = 10,
    Clock = 11,
    Quest = 12,

    // Player status & veteran badges
    Sprout = 13,
    Returner = 14,
    MentorFull = 15,
    MentorBattle = 16,
    MentorTrade = 17,
    PartyLead = 18,
    Rp = 19,
    Gm = 20,

    // Chat channel emblems
    ChSay = 21,
    ChShout = 22,
    ChYell = 23,
    ChTell = 24,
    ChParty = 25,
    ChAlliance = 26,
    ChFreeCompany = 27,
    ChLinkshell = 28,
    ChNovice = 29,
    ChPvp = 30,
    ChEmote = 31,
    ChSystem = 32,

    // Window chrome & controls
    UiSearch = 33,
    UiFilter = 34,
    UiGamepad = 35,
    UiPopOut = 36,
    UiPopIn = 37,
    UiSettings = 38,
    UiJump = 39,
    UiClose = 40,
    UiAdd = 41,
    UiLock = 42,
    UiMore = 43,
    UiScene = 44,
    UiExport = 45,
    UiVeil = 46,
}

/// <summary>One curated colour preset (0xRRGGBBAA colours, opacity 0..1).</summary>
public readonly record struct ThemePreset(string Name, uint AccentRgba, uint SurfaceRgba, float Opacity);

/// <summary>Complete derived visual tokens for a style + accent + surface + opacity.</summary>
public readonly record struct ThemePalette(
    ChatAesthetic Aesthetic,
    bool IsLight,
    float Opacity,
    uint AccentRgba,
    uint SurfaceRgba,
    Vector4 Accent,
    Vector4 Surface,
    Vector4 Bg,
    Vector4 BgSolid,
    Vector4 BgRaised,
    Vector4 BgInset,
    Vector4 BgRail,
    Vector4 BgHover,
    Vector4 BgPopup,
    Vector4 Border,
    Vector4 BorderStrong,
    Vector4 RimHighlight,
    Vector4 Groove,
    Vector4 TextPrimary,
    Vector4 TextSecondary,
    Vector4 TextMuted,
    Vector4 TextFaint,
    Vector4 BadgeInk,
    Vector4 AccentSoft,
    Vector4 AccentMed,
    Vector4 AccentGlow,
    Vector4 AccentBorder,
    Vector4 MentionBg,
    Vector4 MatchBg,
    Vector4 ScrollbarBg,
    Vector4 ScrollbarGrab,
    Vector4 ScrollbarGrabHover,
    Vector4 ScrollbarGrabActive,
    Vector4 Good,
    Vector4 Warn,
    Vector4 Bad,
    Vector4 Unread);

/// <summary>Pure theme math, presets, and icon ID mappings (never throws).</summary>
public static class ChatThemes
{
    private static readonly ThemePreset[] GlassPresets =
    {
        new("Aether Sky",    0x56CCF2FF, 0x0B1220FF, 0.86f),
        new("Sakura Mist",   0xF472B6FF, 0x180E18FF, 0.86f),
        new("Amethyst Void", 0xC084FCFF, 0x130D1FFF, 0.86f),
        new("Sunlit Amber",  0xFBBF24FF, 0x17130CFF, 0.86f),
        new("Frost Light",   0x0284C7FF, 0xEEF4FAFF, 0.92f),
    };

    private static readonly ThemePreset[] ChroniclePresets =
    {
        new("Sovereign Gold",    0xE5B869FF, 0x16120FFF, 0.92f),
        new("Ishgard Cobalt",    0x7CB7F2FF, 0x0F141DFF, 0.92f),
        new("Garlean Crimson",   0xE86A6AFF, 0x191012FF, 0.92f),
        new("Gridanian Moss",    0x86D68BFF, 0x101712FF, 0.92f),
        new("Vellum Parchment",  0x9A6B2FFF, 0xEFE7D8FF, 0.96f),
    };

    private static readonly ThemePreset[] TomestonePresets =
    {
        new("Solution Nine",    0xA78BFAFF, 0x0E1015FF, 0.92f),
        new("Allagan Crimson",  0xF43F5EFF, 0x120D10FF, 0.92f),
        new("Tactical Emerald", 0x34D399FF, 0x0B1210FF, 0.92f),
        new("ElvUI Ice",        0x38BDF8FF, 0x0D1117FF, 0.92f),
        new("YoRHa Sand",       0x57534EFF, 0xDAD4BBFF, 0.95f),
    };

    private static readonly ThemePreset[] RpCasualPresets =
    {
        new("Tavern Amber",    0xF4A261FF, 0x191412FF, 0.88f),
        new("Matcha Cafe",     0x84CC9BFF, 0x111815FF, 0.88f),
        new("Twilight Coffee", 0xA7B4F8FF, 0x131522FF, 0.88f),
        new("Peach Soda",      0xFB928EFF, 0x1B1316FF, 0.88f),
        new("Cream Journal",   0xB45309FF, 0xF7F2E8FF, 0.95f),
    };

    private static readonly ThemePreset[] RpFormalPresets =
    {
        new("Ishgard Noir",      0xDFB874FF, 0x121116FF, 0.92f),
        new("Sharlayan Ink",     0x88BCEFFF, 0x0F141DFF, 0.92f),
        new("Ul'dah Brocade",    0xE89D72FF, 0x181210FF, 0.92f),
        new("Ala Mhigan Wine",   0xE57D8AFF, 0x171013FF, 0.92f),
        new("Ivory Manuscript",  0x8B5E2AFF, 0xF4EDE0FF, 0.96f),
    };

    private static readonly ThemePreset[] RpRomanticPresets =
    {
        new("Velvet Rose",     0xF08CA8FF, 0x170E14FF, 0.90f),
        new("Candlelit Silk",  0xF2B880FF, 0x191114FF, 0.90f),
        new("Midnight Orchid", 0xD896FFFF, 0x130D1BFF, 0.90f),
        new("Crimson Boudoir", 0xF46A7CFF, 0x180C10FF, 0.92f),
        new("Blush Ivory",     0xBE185DFF, 0xFBF2F5FF, 0.96f),
    };

    private static readonly ThemePreset[] LegacyPresets =
    {
        new("Prime Dark", 0xFFB610FF, 0x24211EFF, 0.94f),
    };

    public static ThemePreset DefaultPreset(ChatAesthetic a) => DefaultPreset(a, RpStyle.Casual);

    public static ThemePreset DefaultPreset(ChatAesthetic a, RpStyle rp) => a switch
    {
        ChatAesthetic.AetherGlass => GlassPresets[0],
        ChatAesthetic.Chronicle => ChroniclePresets[0],
        ChatAesthetic.TomestoneHud => TomestonePresets[0],
        ChatAesthetic.Storybook => rp switch
        {
            RpStyle.Formal => RpFormalPresets[0],
            RpStyle.Romantic => RpRomanticPresets[0],
            _ => RpCasualPresets[0],
        },
        _ => LegacyPresets[0],
    };

    public static IReadOnlyList<ThemePreset> PresetsFor(ChatAesthetic a) => PresetsFor(a, RpStyle.Casual);

    public static IReadOnlyList<ThemePreset> PresetsFor(ChatAesthetic a, RpStyle rp) => a switch
    {
        ChatAesthetic.AetherGlass => GlassPresets,
        ChatAesthetic.Chronicle => ChroniclePresets,
        ChatAesthetic.TomestoneHud => TomestonePresets,
        ChatAesthetic.Storybook => rp switch
        {
            RpStyle.Formal => RpFormalPresets,
            RpStyle.Romantic => RpRomanticPresets,
            _ => RpCasualPresets,
        },
        _ => LegacyPresets,
    };

    public static string DisplayName(RpStyle rp) => rp switch
    {
        RpStyle.Formal => "Formal (Gilded Folio)",
        RpStyle.Romantic => "Romantic (Velvet Boudoir)",
        _ => "Casual (Hearthside)",
    };

    public static string ShortName(RpStyle rp) => rp switch
    {
        RpStyle.Formal => "Formal",
        RpStyle.Romantic => "Romantic",
        _ => "Casual",
    };

    public static string Tagline(RpStyle rp) => rp switch
    {
        RpStyle.Formal => "Stately double-ruled manuscript with diamond finials, crisp chapter rules & royal ink tones",
        RpStyle.Romantic => "Plush candlelit velvet boudoir with rose-silk ambient glow, dreamy dialogue & 1-click Privacy Veil",
        _ => "Warm hearthside tavern lounge with sunlit glow, soft pill tabs & relaxed everyday storytelling",
    };

    public static void ApplyRpStyle(ChatSettings s, RpStyle style)
    {
        s.RpStyle = style;
        var def = DefaultPreset(ChatAesthetic.Storybook, style);
        s.RpAccentColor = def.AccentRgba;
        s.RpSurfaceColor = def.SurfaceRgba;
        s.RpWindowOpacity = def.Opacity;
        if (s.Aesthetic == ChatAesthetic.Storybook)
        {
            s.AccentColor = def.AccentRgba;
            s.SurfaceColor = def.SurfaceRgba;
            s.WindowOpacity = def.Opacity;
        }
    }

    public static string DisplayName(ChatAesthetic a) => a switch
    {
        ChatAesthetic.AetherGlass => "Aether Glass",
        ChatAesthetic.Chronicle => "Chronicle",
        ChatAesthetic.TomestoneHud => "Tomestone HUD",
        ChatAesthetic.Storybook => "Storybook (RP)",
        _ => "Legacy (Original)",
    };

    public static string Tagline(ChatAesthetic a) => a switch
    {
        ChatAesthetic.AetherGlass => "Floating dark-frost glass, pill tabs, right timestamps, detached pill composer",
        ChatAesthetic.Chronicle => "Dark-fantasy editorial codex with corner diamond finials & gilded ribbon tabs",
        ChatAesthetic.TomestoneHud => "Two-column tactical command deck with chamfered corners & vertical tab rail",
        ChatAesthetic.Storybook => "Serene literary folio for roleplay — highlighted dialogue, muted OOC, scene focus & minimal clutter",
        _ => "Original Prime Chat dark-brown window & single-column log",
    };

    public static string DisplayName(ChatIconPack p) => p switch
    {
        ChatIconPack.FollowStyle => "Follow aesthetic style",
        ChatIconPack.GameDefault => "Game default silhouettes",
        ChatIconPack.AetherGlass => "Aether Glass (Luminous soft-line)",
        ChatIconPack.Chronicle => "Chronicle (Gilded crest)",
        ChatIconPack.TomestoneHud => "Tomestone HUD (Vector telemetry)",
        ChatIconPack.TextTagsOnly => "Text tags only ([P], [FC])",
        ChatIconPack.Storybook => "Storybook (Quill & ink)",
        _ => p.ToString(),
    };

    public static ChatIconPack ResolveIconPack(ChatIconPack configured, ChatAesthetic aesthetic, bool useCustomIcons)
    {
        if (configured == ChatIconPack.TextTagsOnly) return ChatIconPack.TextTagsOnly;
        if (!useCustomIcons || configured == ChatIconPack.GameDefault) return ChatIconPack.GameDefault;
        if (configured == ChatIconPack.FollowStyle)
        {
            return aesthetic switch
            {
                ChatAesthetic.AetherGlass => ChatIconPack.AetherGlass,
                ChatAesthetic.Chronicle => ChatIconPack.Chronicle,
                ChatAesthetic.TomestoneHud => ChatIconPack.TomestoneHud,
                ChatAesthetic.Storybook => ChatIconPack.Storybook,
                _ => ChatIconPack.GameDefault,
            };
        }
        return configured;
    }

    /// <summary>
    /// Toggles between Storybook (RP) mode and the player's last non-RP aesthetic, preserving both colour palettes.
    /// Returns true when RP mode is now active, false when restored to normal chat.
    /// </summary>
    public static bool ToggleRpMode(ChatSettings s)
    {
        if (s.Aesthetic != ChatAesthetic.Storybook)
        {
            s.LastNonRpAesthetic = Enum.IsDefined(s.Aesthetic) ? s.Aesthetic : ChatAesthetic.AetherGlass;
            s.LastNonRpAccentColor = s.AccentColor;
            s.LastNonRpSurfaceColor = s.SurfaceColor;
            s.LastNonRpWindowOpacity = s.WindowOpacity;

            var defRp = DefaultPreset(ChatAesthetic.Storybook, s.RpStyle);
            s.Aesthetic = ChatAesthetic.Storybook;
            s.AccentColor = (s.RpAccentColor & 0xFF) != 0 ? s.RpAccentColor : defRp.AccentRgba;
            s.SurfaceColor = (s.RpSurfaceColor & 0xFF) != 0 ? s.RpSurfaceColor : defRp.SurfaceRgba;
            s.WindowOpacity = float.IsFinite(s.RpWindowOpacity) ? Math.Clamp(s.RpWindowOpacity, 0.2f, 1f) : defRp.Opacity;
            return true;
        }

        s.RpAccentColor = s.AccentColor;
        s.RpSurfaceColor = s.SurfaceColor;
        s.RpWindowOpacity = s.WindowOpacity;

        var target = s.LastNonRpAesthetic != ChatAesthetic.Storybook && Enum.IsDefined(s.LastNonRpAesthetic)
            ? s.LastNonRpAesthetic
            : ChatAesthetic.AetherGlass;
        var defNorm = DefaultPreset(target);
        s.Aesthetic = target;
        s.AccentColor = (s.LastNonRpAccentColor & 0xFF) != 0 ? s.LastNonRpAccentColor : defNorm.AccentRgba;
        s.SurfaceColor = (s.LastNonRpSurfaceColor & 0xFF) != 0 ? s.LastNonRpSurfaceColor : defNorm.SurfaceRgba;
        s.WindowOpacity = float.IsFinite(s.LastNonRpWindowOpacity) ? Math.Clamp(s.LastNonRpWindowOpacity, 0.2f, 1f) : defNorm.Opacity;
        return false;
    }

    public static Vector4 ToVec4(uint rgba)
    {
        var (r, g, b, a) = Rgba.ToFloats(rgba);
        return new Vector4(r, g, b, a);
    }

    public static uint ToRgba(Vector4 c, float? forceAlpha = null)
    {
        static byte B(float f) => (byte)Math.Clamp((int)(f * 255f + 0.5f), 0, 255);
        return Rgba.FromBytes(B(c.X), B(c.Y), B(c.Z), B(forceAlpha ?? c.W));
    }

    public static Vector4 WithAlpha(Vector4 c, float a) => new(c.X, c.Y, c.Z, Math.Clamp(a, 0f, 1f));

    public static Vector4 Mix(Vector4 a, Vector4 b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new Vector4(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t);
    }

    /// <summary>WCAG relative luminance (0..1) from sRGB Vector4.</summary>
    public static float RelativeLuminance(Vector4 c)
    {
        static float Lin(float v)
        {
            v = Math.Clamp(v, 0f, 1f);
            return v <= 0.03928f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
        }
        return 0.2126f * Lin(c.X) + 0.7152f * Lin(c.Y) + 0.0722f * Lin(c.Z);
    }

    /// <summary>Derives every surface, border, text, and glow token from Accent + Surface + Opacity.</summary>
    public static ThemePalette Derive(ChatAesthetic aesthetic, uint accentRgba, uint surfaceRgba, float opacity)
    {
        var def = DefaultPreset(aesthetic);
        if ((accentRgba & 0xFF) == 0 && accentRgba == 0) accentRgba = def.AccentRgba;
        if ((surfaceRgba & 0xFF) == 0 && surfaceRgba == 0) surfaceRgba = def.SurfaceRgba;
        accentRgba |= 0xFFu;
        surfaceRgba |= 0xFFu;
        var op = float.IsFinite(opacity) ? Math.Clamp(opacity, 0.2f, 1f) : def.Opacity;

        var acc = ToVec4(accentRgba);
        var surf = ToVec4(surfaceRgba);
        var isLight = RelativeLuminance(surf) > 0.42f;
        var white = new Vector4(1f, 1f, 1f, 1f);
        var black = new Vector4(12f / 255f, 14f / 255f, 20f / 255f, 1f);

        var raised = Mix(surf, isLight ? white : white, isLight ? 0.48f : 0.08f);
        var inset = Mix(surf, black, isLight ? 0.08f : 0.36f);
        var rail = Mix(surf, black, isLight ? 0.05f : 0.24f);
        var hover = isLight ? Mix(surf, acc, 0.13f) : Mix(surf, white, 0.09f);
        var popup = isLight ? Mix(surf, white, 0.72f) : Mix(surf, black, 0.32f);

        var textPrimary = isLight ? ToVec4(0x18181BFF) : ToVec4(0xF3F4F6FF);
        var textSecondary = isLight ? ToVec4(0x3F3F46FF) : ToVec4(0xCBD5E1FF);
        var textMuted = isLight ? ToVec4(0x52525BFF) : ToVec4(0x94A3B8FF);
        var textFaint = isLight ? ToVec4(0x71717AFF) : ToVec4(0x64748BFF);
        var badgeInk = RelativeLuminance(acc) > 0.38f ? ToVec4(0x0B0E14FF) : white;

        var border = isLight ? new Vector4(0.06f, 0.09f, 0.16f, 0.17f) : new Vector4(1f, 1f, 1f, 0.13f);
        var borderStrong = isLight ? new Vector4(0.06f, 0.09f, 0.16f, 0.28f) : new Vector4(1f, 1f, 1f, 0.24f);
        var rimHighlight = isLight ? new Vector4(1f, 1f, 1f, 0.78f) : new Vector4(1f, 1f, 1f, 0.26f);
        var groove = new Vector4(0f, 0f, 0f, isLight ? 0.14f : 0.55f);

        var good = isLight ? ToVec4(0x15803DFF) : ToVec4(0x97DC60FF);
        var warn = isLight ? ToVec4(0xB45309FF) : ToVec4(0xF5EB67FF);
        var bad = isLight ? ToVec4(0xDC2626FF) : ToVec4(0xE9624CFF);
        var unread = isLight ? ToVec4(0xC2410CFF) : ToVec4(0xF08E37FF);

        return new ThemePalette(
            Aesthetic: aesthetic,
            IsLight: isLight,
            Opacity: op,
            AccentRgba: accentRgba,
            SurfaceRgba: surfaceRgba,
            Accent: acc,
            Surface: surf,
            Bg: WithAlpha(surf, op),
            BgSolid: surf,
            BgRaised: WithAlpha(raised, Math.Min(1f, op + 0.06f)),
            BgInset: WithAlpha(inset, Math.Min(1f, op + 0.08f)),
            BgRail: WithAlpha(rail, Math.Min(1f, op + 0.06f)),
            BgHover: WithAlpha(hover, Math.Min(1f, op + 0.05f)),
            BgPopup: WithAlpha(popup, 0.97f),
            Border: border,
            BorderStrong: borderStrong,
            RimHighlight: rimHighlight,
            Groove: groove,
            TextPrimary: textPrimary,
            TextSecondary: textSecondary,
            TextMuted: textMuted,
            TextFaint: textFaint,
            BadgeInk: badgeInk,
            AccentSoft: WithAlpha(acc, isLight ? 0.14f : 0.15f),
            AccentMed: WithAlpha(acc, isLight ? 0.24f : 0.28f),
            AccentGlow: WithAlpha(acc, isLight ? 0.36f : 0.42f),
            AccentBorder: WithAlpha(acc, 0.62f),
            MentionBg: WithAlpha(acc, isLight ? 0.13f : 0.14f),
            MatchBg: WithAlpha(warn, isLight ? 0.24f : 0.28f),
            ScrollbarBg: new Vector4(0f, 0f, 0f, isLight ? 0.07f : 0.20f),
            ScrollbarGrab: isLight ? new Vector4(0.25f, 0.28f, 0.35f, 0.28f) : new Vector4(0.75f, 0.78f, 0.84f, 0.28f),
            ScrollbarGrabHover: isLight ? new Vector4(0.25f, 0.28f, 0.35f, 0.48f) : new Vector4(0.75f, 0.78f, 0.84f, 0.48f),
            ScrollbarGrabActive: WithAlpha(acc, 0.75f),
            Good: good,
            Warn: warn,
            Bad: bad,
            Unread: unread);
    }

    /// <summary>Darkens bright pastel channel colours on light surfaces so chat remains crisp and legible.</summary>
    public static Vector4 AdaptChannelColor(Vector4 raw, bool isLight)
    {
        var c = new Vector4(Math.Clamp(raw.X, 0f, 1f), Math.Clamp(raw.Y, 0f, 1f), Math.Clamp(raw.Z, 0f, 1f), 1f);
        if (!isLight) return c;
        var lum = RelativeLuminance(c);
        if (lum <= 0.24f) return c;

        // Pull toward a deep saturated version of the same hue rather than muddy grey
        var max = Math.Max(c.X, Math.Max(c.Y, c.Z));
        var min = Math.Min(c.X, Math.Min(c.Y, c.Z));
        var delta = max - min;
        if (delta < 0.08f)
            return new Vector4(0.14f, 0.16f, 0.20f, 1f); // near-white/grey text -> crisp charcoal

        var scale = Math.Clamp(0.24f / Math.Max(0.25f, lum), 0.28f, 0.72f);
        // Slightly boost chroma around the dominant channel before scaling
        var avg = (c.X + c.Y + c.Z) / 3f;
        var rx = Math.Clamp(avg + (c.X - avg) * 1.25f, 0f, 1f) * scale;
        var gx = Math.Clamp(avg + (c.Y - avg) * 1.25f, 0f, 1f) * scale;
        var bx = Math.Clamp(avg + (c.Z - avg) * 1.25f, 0f, 1f) * scale;
        return new Vector4(rx, gx, bx, 1f);
    }

    public static ChatIconId ChannelIcon(ChatChannel c) => Channels.GroupOf(c) switch
    {
        ChannelGroup.Say => ChatIconId.ChSay,
        ChannelGroup.Shout => ChatIconId.ChShout,
        ChannelGroup.Yell => ChatIconId.ChYell,
        ChannelGroup.Tell => ChatIconId.ChTell,
        ChannelGroup.Party => ChatIconId.ChParty,
        ChannelGroup.Alliance => ChatIconId.ChAlliance,
        ChannelGroup.FreeCompany => ChatIconId.ChFreeCompany,
        ChannelGroup.Linkshell or ChannelGroup.CrossLinkshell => ChatIconId.ChLinkshell,
        ChannelGroup.NoviceNetwork => ChatIconId.ChNovice,
        ChannelGroup.PvPTeam => ChatIconId.ChPvp,
        ChannelGroup.Emote => ChatIconId.ChEmote,
        ChannelGroup.Loot => ChatIconId.Dice,
        ChannelGroup.Gm => ChatIconId.Gm,
        _ => ChatIconId.ChSystem,
    };

    public static ChatIconId SendChannelIcon(SendChannel c) => ChannelIcon(SendChannels.ToChatChannel(c));

    public static ChatIconId TabIcon(TabDefinition tab)
    {
        if (tab == null) return ChatIconId.ChSay;
        if (tab.TellPartner != null) return ChatIconId.ChTell;
        switch (tab.PresetKey)
        {
            case TabPresets.General: return ChatIconId.ChSay;
            case TabPresets.Party: return ChatIconId.ChParty;
            case TabPresets.Alliance: return ChatIconId.ChAlliance;
            case TabPresets.FreeCompany: return ChatIconId.ChFreeCompany;
            case TabPresets.Linkshells: return ChatIconId.ChLinkshell;
            case TabPresets.Tells: return ChatIconId.ChTell;
            case TabPresets.SystemLoot: return ChatIconId.Dice;
            case TabPresets.Combat: return ChatIconId.MentorBattle;
            case TabPresets.Roleplay: return ChatIconId.Rp;
        }
        if (tab.Channels.Contains(ChatChannel.Party) || tab.Channels.Contains(ChatChannel.CrossParty)) return ChatIconId.ChParty;
        if (tab.Channels.Contains(ChatChannel.FreeCompany)) return ChatIconId.ChFreeCompany;
        if (tab.Channels.Contains(ChatChannel.TellIncoming) || tab.Channels.Contains(ChatChannel.TellOutgoing)) return ChatIconId.ChTell;
        if (tab.Channels.Contains(ChatChannel.Alliance)) return ChatIconId.ChAlliance;
        foreach (var ch in tab.Channels) return ChannelIcon(ch);
        return ChatIconId.ChSay;
    }

    /// <summary>
    /// Maps FFXIV's Private-Use Area (SeIconChar) inline glyphs to custom ChatIconId icons.
    /// Verified against Dalamud API 15 SeIconChar constants.
    /// </summary>
    public static bool TryMapSeIconChar(char ch, LinkKind linkKind, out ChatIconId icon)
    {
        icon = (ushort)ch switch
        {
            0xE031 => ChatIconId.Clock,
            0xE034 => ChatIconId.Sprout,
            0xE03C => ChatIconId.Hq,
            0xE03D => ChatIconId.Collectible,
            0xE03E => ChatIconId.Dice,
            0xE040 => ChatIconId.AutoTranslateOpen,
            0xE041 => ChatIconId.AutoTranslateClose,
            0xE049 => ChatIconId.Gil,
            0xE05D => ChatIconId.CrossWorld,
            0xE0BB => linkKind == LinkKind.Map ? ChatIconId.MapFlag
                    : linkKind == LinkKind.Quest ? ChatIconId.Quest
                    : ChatIconId.ItemLink,
            0xE0BE or 0xE0BF => ChatIconId.Quest,
            _ => ChatIconId.None,
        };
        return icon != ChatIconId.None;
    }

    /// <summary>
    /// Maps Dalamud BitmapFontIcon enum IDs (verified API 15 values) to custom ChatIconId badges.
    /// </summary>
    public static bool TryMapBitmapFontIcon(uint id, out ChatIconId icon)
    {
        icon = id switch
        {
            73 => ChatIconId.Dice,
            77 => ChatIconId.Sprout,
            78 or 81 => ChatIconId.MentorFull,
            79 => ChatIconId.MentorBattle,
            80 => ChatIconId.MentorTrade,
            88 => ChatIconId.CrossWorld,
            95 => ChatIconId.Returner,
            127 => ChatIconId.Rp,
            178 or 180 => ChatIconId.PartyLead,
            _ => ChatIconId.None,
        };
        return icon != ChatIconId.None;
    }
}
