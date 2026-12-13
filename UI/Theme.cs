// Colour and spacing helpers. See docs/dev/DESIGN.md §7. The palette is the shared base-game theme
// (Shared/PrimeTheme.cs); only chat-specific colours live here, built from it.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

/// <summary>
/// Colour conversions and the few fixed UI colours. Core colours are 0xRRGGBBAA; ImGui's packed colours are
/// 0xAABBGGRR (ABGR). Everything here is allocation-free. Chat text keeps its channel colours; the window around it
/// uses the game's dark theme (PrimeColors).
/// </summary>
internal static class Theme
{
    public static readonly Vector4 Muted = PrimeColors.Muted;
    public static readonly Vector4 Faint = PrimeColors.Faint;
    public static readonly Vector4 Error = PrimeColors.Bad;
    public static readonly Vector4 Warning = PrimeColors.Warn;
    public static readonly Vector4 Good = PrimeColors.Good;
    public static readonly Vector4 Accent = PrimeColors.Accent;
    /// <summary>Unread counts.</summary>
    public static readonly Vector4 Unread = PrimeColors.Orange;
    /// <summary>The "New" marker in the feed: the game's active-tab amber.</summary>
    public static readonly Vector4 Marker = PrimeColors.Amber;
    /// <summary>Day dividers.</summary>
    public static readonly Vector4 Divider = PrimeColors.Gold;
    /// <summary>Window text (cream).</summary>
    public static readonly Vector4 Text = PrimeColors.Text;

    /// <summary>Subtle background behind lines that mention the player (GoldBright at 13%).</summary>
    public static readonly uint MentionBg = Pack(PrimeColors.WithAlpha(PrimeColors.GoldBright, 0.13f));
    /// <summary>Background of the message under the mouse / nav cursor: the game's warm list hover, half strength.</summary>
    public static readonly uint HoverBg = Pack(PrimeColors.WithAlpha(PrimeColors.HoverGlow, PrimeColors.HoverGlow.W * 0.5f));
    /// <summary>Background behind a search match (Amber at 30%).</summary>
    public static readonly uint MatchBg = Pack(PrimeColors.WithAlpha(PrimeColors.Amber, 0.30f));

    public static float Scale => ImGuiHelpers.GlobalScale;

    /// <summary>Vector4 (0..1) -> ImGui ABGR.</summary>
    public static uint Pack(Vector4 c)
    {
        static uint B(float f) => (uint)Math.Clamp((int)(f * 255f + 0.5f), 0, 255);
        return B(c.W) << 24 | B(c.Z) << 16 | B(c.Y) << 8 | B(c.X);
    }

    /// <summary>Core 0xRRGGBBAA -> ImGui ABGR.</summary>
    public static uint PackRgba(uint rgba)
    {
        var r = (rgba >> 24) & 0xFF; var g = (rgba >> 16) & 0xFF; var b = (rgba >> 8) & 0xFF; var a = rgba & 0xFF;
        return a << 24 | b << 16 | g << 8 | r;
    }

    public static Vector4 FromRgba(uint rgba)
    {
        var (r, g, b, a) = Rgba.ToFloats(rgba);
        return new Vector4(r, g, b, a);
    }

    public static uint ToRgba(Vector4 c)
    {
        static byte B(float f) => (byte)Math.Clamp((int)(f * 255f + 0.5f), 0, 255);
        return Rgba.FromBytes(B(c.X), B(c.Y), B(c.Z), B(c.W));
    }

    /// <summary>Multiplies the alpha of an ABGR colour.</summary>
    public static uint MulAlpha(uint abgr, float mul)
    {
        if (mul >= 0.999f) return abgr;
        var a = (uint)Math.Clamp((int)(((abgr >> 24) & 0xFF) * mul), 0, 255);
        return (abgr & 0x00FFFFFF) | a << 24;
    }

    public static Vector4 WithAlpha(Vector4 c, float a) => new(c.X, c.Y, c.Z, a);

    /// <summary>The game's item rarity colours, UIColor 549/551/553/555/561 (1 white, 2 green, 3 blue, 4 purple, 7 pink).</summary>
    public static Vector4 Rarity(byte rarity) => Rarity(rarity, isLight: false);

    /// <summary>Light-surface-aware rarity colours so item names stay readable on bright custom themes.</summary>
    public static Vector4 Rarity(byte rarity, bool isLight)
    {
        if (!isLight)
        {
            return rarity switch
            {
                2 => PrimeColors.Rgb(0xC0FFC0),
                3 => PrimeColors.Rgb(0x5990FF),
                4 => PrimeColors.Purple,
                7 => PrimeColors.Rgb(0xFA89B6),
                _ => PrimeColors.Rgb(0xF3F3F3),
            };
        }
        return rarity switch
        {
            2 => PrimeColors.Rgb(0x15803D),
            3 => PrimeColors.Rgb(0x1D4ED8),
            4 => PrimeColors.Rgb(0x7E22CE),
            7 => PrimeColors.Rgb(0xBE185D),
            _ => PrimeColors.Rgb(0x18181B),
        };
    }

    /// <summary>
    /// A horizontal rule on the draw list that fades between two alphas (left to right): day dividers fade out
    /// away from their label, the "New" marker fades in toward its label.
    /// </summary>
    public static void FadeLine(ImDrawListPtr dl, float x0, float x1, float y, Vector4 color, float alphaLeft, float alphaRight, float thickness = 1f)
    {
        if (x1 - x0 < 1f) return;
        var l = Pack(WithAlpha(color, alphaLeft));
        var r = Pack(WithAlpha(color, alphaRight));
        var t = Math.Max(1f, thickness);
        dl.AddRectFilledMultiColor(new Vector2(x0, y - t * 0.5f), new Vector2(x1, y + t * 0.5f), l, r, r, l);
    }
}
