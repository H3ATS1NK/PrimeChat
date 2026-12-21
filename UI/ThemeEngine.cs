// Dynamic theme engine: drives ImGui style vars/colours, custom backdrops & frames (Aether Glass, Chronicle,
// Tomestone HUD, Legacy), themed UI helpers, and reusable live mini-chat previews.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

internal sealed class ThemeEngine
{
    private readonly Stack<(bool Legacy, int Colors, int Vars)> stack = new();

    private ChatAesthetic cachedAesthetic = (ChatAesthetic)255;
    private RpStyle cachedRpStyle = (RpStyle)255;
    private uint cachedAccent;
    private uint cachedSurface;
    private float cachedOpacity = -1f;
    private bool cachedUseIcons;
    private ChatIconPack cachedPackConfig = (ChatIconPack)255;
    private bool suppressOuterFrame;

    public ThemePalette Palette { get; private set; } = ChatThemes.Derive(ChatAesthetic.AetherGlass, 0x56CCF2FF, 0x0B1220FF, 0.86f);
    public ChatIconPack ResolvedIcons { get; private set; } = ChatIconPack.AetherGlass;
    public RpStyle ActiveRpStyle { get; private set; } = RpStyle.Casual;

    public void Sync(ChatSettings s)
    {
        if (s.Aesthetic == cachedAesthetic
            && s.RpStyle == cachedRpStyle
            && s.AccentColor == cachedAccent
            && s.SurfaceColor == cachedSurface
            && Math.Abs(s.WindowOpacity - cachedOpacity) < 0.001f
            && s.UseCustomIcons == cachedUseIcons
            && s.IconPack == cachedPackConfig)
            return;

        cachedAesthetic = s.Aesthetic;
        cachedRpStyle = s.RpStyle;
        cachedAccent = s.AccentColor;
        cachedSurface = s.SurfaceColor;
        cachedOpacity = s.WindowOpacity;
        cachedUseIcons = s.UseCustomIcons;
        cachedPackConfig = s.IconPack;

        ActiveRpStyle = s.RpStyle;
        Palette = ChatThemes.Derive(s.Aesthetic, s.AccentColor, s.SurfaceColor, s.WindowOpacity);
        ResolvedIcons = ChatThemes.ResolveIconPack(s.IconPack, s.Aesthetic, s.UseCustomIcons);
    }

    public void PushWindow(ChatSettings s, float bgAlpha, bool isChatWindow, bool noBorder = false)
    {
        Sync(s);
        if (isChatWindow) suppressOuterFrame = noBorder;
        if (s.Aesthetic == ChatAesthetic.Legacy)
        {
            PrimeTheme.PushWindow(compact: s.CompactMode, bgAlpha: bgAlpha);
            if (noBorder) ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            stack.Push((true, 0, noBorder ? 1 : 0));
            return;
        }

        var pal = Palette;
        var sc = Theme.Scale;
        var compact = isChatWindow && s.CompactMode;
        int v = 0, c = 0;
        void Var(ImGuiStyleVar k, float x) { ImGui.PushStyleVar(k, x); v++; }
        void Var2(ImGuiStyleVar k, Vector2 x) { ImGui.PushStyleVar(k, x * sc); v++; }
        void Col(ImGuiCol k, Vector4 x) { ImGui.PushStyleColor(k, x); c++; }

        var winRound = s.Aesthetic switch
        {
            ChatAesthetic.AetherGlass => 14f * sc,
            ChatAesthetic.Chronicle => 5f * sc,
            ChatAesthetic.TomestoneHud => 0f,
            ChatAesthetic.Storybook => s.RpStyle switch
            {
                RpStyle.Formal => 4f * sc,
                RpStyle.Romantic => 16f * sc,
                _ => 14f * sc,
            },
            _ => 6f * sc,
        };
        var frameRound = s.Aesthetic switch
        {
            ChatAesthetic.AetherGlass => 8f * sc,
            ChatAesthetic.Chronicle => 3f * sc,
            ChatAesthetic.TomestoneHud => 0f,
            ChatAesthetic.Storybook => s.RpStyle switch
            {
                RpStyle.Formal => 2f * sc,
                RpStyle.Romantic => 10f * sc,
                _ => 9f * sc,
            },
            _ => 4f * sc,
        };

        Var(ImGuiStyleVar.WindowRounding, winRound);
        var winPad = compact ? new Vector2(8, 6)
            : isChatWindow && s.Aesthetic == ChatAesthetic.Storybook
                ? (s.RpStyle == RpStyle.Romantic ? new Vector2(16, 12) : new Vector2(14, 11))
                : new Vector2(12, 10);
        Var2(ImGuiStyleVar.WindowPadding, winPad);
        // Custom frames draw their own crisp ImDrawList border / chamfer for the main chat window
        Var(ImGuiStyleVar.WindowBorderSize, isChatWindow ? 0f : 1f);
        Var(ImGuiStyleVar.ChildRounding, s.Aesthetic == ChatAesthetic.AetherGlass ? 10f * sc : frameRound);
        Var(ImGuiStyleVar.ChildBorderSize, 1f);
        Var(ImGuiStyleVar.PopupRounding, s.Aesthetic == ChatAesthetic.AetherGlass ? 10f * sc : 4f * sc);
        Var(ImGuiStyleVar.PopupBorderSize, 1f);
        Var(ImGuiStyleVar.FrameRounding, frameRound);
        Var2(ImGuiStyleVar.FramePadding, compact ? new Vector2(6, 3) : new Vector2(8, 5));
        Var(ImGuiStyleVar.FrameBorderSize, 1f);
        Var2(ImGuiStyleVar.ItemSpacing, compact ? new Vector2(6, 4) : new Vector2(8, 6));
        Var2(ImGuiStyleVar.ItemInnerSpacing, new Vector2(6, 4));
        Var(ImGuiStyleVar.IndentSpacing, 16 * sc);
        Var2(ImGuiStyleVar.CellPadding, compact ? new Vector2(4, 2) : new Vector2(6, 4));
        Var(ImGuiStyleVar.ScrollbarSize, 10 * sc);
        Var(ImGuiStyleVar.ScrollbarRounding, s.Aesthetic == ChatAesthetic.TomestoneHud ? 0f : 5 * sc);
        Var(ImGuiStyleVar.GrabMinSize, 12 * sc);
        Var(ImGuiStyleVar.GrabRounding, frameRound);
        Var(ImGuiStyleVar.TabRounding, frameRound);

        // Transparent WindowBg on the main chat window because DrawWindowBackdrop paints the custom gradient/chamfer
        var winBg = isChatWindow ? new Vector4(0, 0, 0, 0) : ChatThemes.WithAlpha(pal.BgSolid, Math.Clamp(bgAlpha, 0.85f, 0.99f));

        Col(ImGuiCol.Text, pal.TextPrimary);
        Col(ImGuiCol.TextDisabled, pal.TextFaint);
        Col(ImGuiCol.TextSelectedBg, pal.AccentMed);
        Col(ImGuiCol.WindowBg, winBg);
        Col(ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0));
        Col(ImGuiCol.PopupBg, pal.BgPopup);
        Col(ImGuiCol.Border, s.Aesthetic == ChatAesthetic.AetherGlass ? pal.BorderStrong : pal.AccentBorder);
        Col(ImGuiCol.BorderShadow, new Vector4(0, 0, 0, 0));
        Col(ImGuiCol.TitleBg, pal.BgRail);
        Col(ImGuiCol.TitleBgActive, pal.BgRaised);
        Col(ImGuiCol.TitleBgCollapsed, pal.BgRail);
        Col(ImGuiCol.MenuBarBg, pal.BgRail);
        Col(ImGuiCol.ModalWindowDimBg, new Vector4(0, 0, 0, 0.52f));

        Col(ImGuiCol.FrameBg, pal.BgInset);
        Col(ImGuiCol.FrameBgHovered, pal.BgHover);
        Col(ImGuiCol.FrameBgActive, pal.AccentSoft);
        Col(ImGuiCol.CheckMark, pal.Accent);
        Col(ImGuiCol.SliderGrab, pal.Accent);
        Col(ImGuiCol.SliderGrabActive, ChatThemes.Mix(pal.Accent, new Vector4(1, 1, 1, 1), 0.2f));

        Col(ImGuiCol.Button, pal.BgRaised);
        Col(ImGuiCol.ButtonHovered, pal.BgHover);
        Col(ImGuiCol.ButtonActive, pal.AccentMed);

        Col(ImGuiCol.Header, pal.AccentSoft);
        Col(ImGuiCol.HeaderHovered, pal.BgHover);
        Col(ImGuiCol.HeaderActive, pal.AccentMed);

        Col(ImGuiCol.Separator, pal.Border);
        Col(ImGuiCol.SeparatorHovered, pal.AccentBorder);
        Col(ImGuiCol.SeparatorActive, pal.Accent);
        Col(ImGuiCol.ResizeGrip, ChatThemes.WithAlpha(pal.Accent, 0.20f));
        Col(ImGuiCol.ResizeGripHovered, ChatThemes.WithAlpha(pal.Accent, 0.55f));
        Col(ImGuiCol.ResizeGripActive, pal.Accent);

        Col(ImGuiCol.Tab, pal.BgInset);
        Col(ImGuiCol.TabHovered, pal.BgHover);
        Col(ImGuiCol.TabActive, pal.AccentMed);
        Col(ImGuiCol.TabUnfocused, pal.BgInset);
        Col(ImGuiCol.TabUnfocusedActive, pal.AccentSoft);

        Col(ImGuiCol.ScrollbarBg, pal.ScrollbarBg);
        Col(ImGuiCol.ScrollbarGrab, pal.ScrollbarGrab);
        Col(ImGuiCol.ScrollbarGrabHovered, pal.ScrollbarGrabHover);
        Col(ImGuiCol.ScrollbarGrabActive, pal.ScrollbarGrabActive);

        Col(ImGuiCol.TableHeaderBg, pal.BgRaised);
        Col(ImGuiCol.TableBorderStrong, pal.BorderStrong);
        Col(ImGuiCol.TableBorderLight, pal.Border);
        Col(ImGuiCol.TableRowBg, new Vector4(0, 0, 0, 0));
        Col(ImGuiCol.TableRowBgAlt, ChatThemes.WithAlpha(pal.TextPrimary, 0.03f));

        Col(ImGuiCol.PlotHistogram, pal.Accent);
        Col(ImGuiCol.PlotHistogramHovered, pal.AccentBorder);
        Col(ImGuiCol.PlotLines, pal.Accent);
        Col(ImGuiCol.NavHighlight, pal.Accent);
        Col(ImGuiCol.DragDropTarget, pal.Accent);

        stack.Push((false, c, v));
    }

    public void PopWindow()
    {
        if (stack.Count == 0) return;
        var (legacy, c, v) = stack.Pop();
        if (legacy)
        {
            if (v > 0) ImGui.PopStyleVar(v);
            PrimeTheme.PopWindow();
            return;
        }
        if (c > 0) ImGui.PopStyleColor(c);
        if (v > 0) ImGui.PopStyleVar(v);
    }

    /// <summary>Draws the translucent custom background behind the main chat window's contents.</summary>
    public void DrawWindowBackdrop(float bgAlpha)
    {
        var pal = Palette;
        if (pal.Aesthetic == ChatAesthetic.Legacy) return;

        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var max = pos + size;
        var dl = ImGui.GetWindowDrawList();
        var sc = Theme.Scale;

        if (pal.Aesthetic == ChatAesthetic.AetherGlass)
        {
            var r = 14f * sc;
            var topCol = Theme.Pack(ChatThemes.WithAlpha(pal.BgRaised, Math.Clamp(bgAlpha * 1.04f, 0.1f, 0.98f)));
            var botCol = Theme.Pack(ChatThemes.WithAlpha(pal.BgSolid, Math.Clamp(bgAlpha, 0.08f, 0.96f)));
            dl.AddRectFilled(pos, max, botCol, r);
            // Subtle top-half frosted sheen
            var sheenH = Math.Min(size.Y * 0.45f, 120f * sc);
            dl.AddRectFilledMultiColor(pos + new Vector2(2f, 1f), new Vector2(max.X - 2f, pos.Y + sheenH),
                Theme.MulAlpha(topCol, 0.65f), Theme.MulAlpha(topCol, 0.65f),
                Theme.MulAlpha(botCol, 0f), Theme.MulAlpha(botCol, 0f));
        }
        else if (pal.Aesthetic == ChatAesthetic.Chronicle)
        {
            var fill = Theme.Pack(ChatThemes.WithAlpha(pal.BgSolid, Math.Clamp(bgAlpha, 0.1f, 0.98f)));
            dl.AddRectFilled(pos, max, fill, 5f * sc);
        }
        else if (pal.Aesthetic == ChatAesthetic.TomestoneHud)
        {
            var cut = 10f * sc;
            var fill = Theme.Pack(ChatThemes.WithAlpha(pal.BgSolid, Math.Clamp(bgAlpha, 0.1f, 0.98f)));
            ChamferRectFilled(dl, pos, max, cut, fill);
        }
        else if (pal.Aesthetic == ChatAesthetic.Storybook)
        {
            var aBg = Math.Clamp(bgAlpha, 0.1f, 0.98f);
            var baseCol = Theme.Pack(ChatThemes.WithAlpha(pal.BgSolid, aBg));
            var rp = ActiveRpStyle;
            if (rp == RpStyle.Formal)
            {
                dl.AddRectFilled(pos, max, baseCol, 4f * sc);
                var topGlow = Theme.Pack(ChatThemes.WithAlpha(pal.BgRaised, Math.Clamp(aBg * 0.65f, 0f, 0.85f)));
                var zero = Theme.MulAlpha(baseCol, 0f);
                dl.AddRectFilledMultiColor(pos + new Vector2(2f, 2f), new Vector2(max.X - 2f, pos.Y + Math.Min(size.Y * 0.45f, 130f * sc)),
                    topGlow, topGlow, zero, zero);
                // Subtle vertical left margin ink rule
                dl.AddLine(new Vector2(pos.X + 7f * sc, pos.Y + 8f * sc), new Vector2(pos.X + 7f * sc, max.Y - 8f * sc),
                    Theme.MulAlpha(Theme.Pack(pal.Accent), 0.22f * aBg), 1f * sc);
            }
            else if (rp == RpStyle.Romantic)
            {
                var r = 16f * sc;
                dl.AddRectFilled(pos, max, baseCol, r);
                // Dual candlelit corner ambient blooms (warm silk rose glow top-right & plum-rose glow bottom-left)
                var warmBloom = Theme.Pack(ChatThemes.WithAlpha(ChatThemes.Mix(pal.BgRaised, pal.Accent, 0.34f), aBg * 0.42f));
                var softBloom = Theme.Pack(ChatThemes.WithAlpha(ChatThemes.Mix(pal.BgRaised, pal.Accent, 0.22f), aBg * 0.28f));
                var zero = Theme.MulAlpha(baseCol, 0f);
                var glowH = Math.Min(size.Y * 0.58f, 180f * sc);
                dl.AddRectFilledMultiColor(pos + new Vector2(4f, 2f), new Vector2(max.X - 4f, pos.Y + glowH),
                    softBloom, warmBloom, zero, zero);
                dl.AddRectFilledMultiColor(new Vector2(pos.X + 4f, max.Y - glowH * 0.7f), max - new Vector2(4f, 2f),
                    zero, zero, softBloom, warmBloom);
            }
            else
            {
                // Casual (Hearthside): warm sunlit top-left lantern wash fading smoothly across rounded surface
                var r = 14f * sc;
                dl.AddRectFilled(pos, max, baseCol, r);
                var hearthGlow = Theme.Pack(ChatThemes.WithAlpha(ChatThemes.Mix(pal.BgRaised, pal.Accent, 0.24f), aBg * 0.48f));
                var zero = Theme.MulAlpha(baseCol, 0f);
                var sheenH = Math.Min(size.Y * 0.55f, 150f * sc);
                dl.AddRectFilledMultiColor(pos + new Vector2(3f, 2f), new Vector2(max.X - 3f, pos.Y + sheenH),
                    hearthGlow, Theme.MulAlpha(hearthGlow, 0.35f), zero, zero);
            }
        }
    }

    /// <summary>Draws the signature outer perimeter frame (specular rim, diamond finials, or chamfer border).</summary>
    public void DrawWindowFrame(float alpha)
    {
        var pal = Palette;
        if (pal.Aesthetic == ChatAesthetic.Legacy || suppressOuterFrame) return;

        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var max = pos + size;
        var dl = ImGui.GetWindowDrawList();
        var sc = Theme.Scale;

        if (pal.Aesthetic == ChatAesthetic.AetherGlass)
        {
            var r = 14f * sc;
            dl.AddRect(pos, max, Theme.MulAlpha(Theme.Pack(pal.BorderStrong), alpha), r, ImDrawFlags.None, 1f);
            // Crisp 1px top specular glass rim
            dl.AddLine(new Vector2(pos.X + r, pos.Y + 1f), new Vector2(max.X - r, pos.Y + 1f),
                Theme.MulAlpha(Theme.Pack(pal.RimHighlight), alpha), 1f);
        }
        else if (pal.Aesthetic == ChatAesthetic.Chronicle)
        {
            var rim = Theme.MulAlpha(Theme.Pack(pal.AccentBorder), alpha);
            var inner = Theme.MulAlpha(Theme.Pack(pal.Border), alpha);
            var acc = Theme.MulAlpha(Theme.Pack(pal.Accent), alpha);
            dl.AddRect(pos, max, rim, 5f * sc, ImDrawFlags.None, 1f);
            dl.AddRect(pos + new Vector2(3f * sc, 3f * sc), max - new Vector2(3f * sc, 3f * sc), inner, 3f * sc, ImDrawFlags.None, 1f);

            // Four corner diamond finials
            var d = 4.2f * sc;
            void Diamond(Vector2 c) =>
                dl.AddQuadFilled(new Vector2(c.X, c.Y - d), new Vector2(c.X + d, c.Y), new Vector2(c.X, c.Y + d), new Vector2(c.X - d, c.Y), acc);
            Diamond(pos + new Vector2(4f * sc, 4f * sc));
            Diamond(new Vector2(max.X - 4f * sc, pos.Y + 4f * sc));
            Diamond(new Vector2(pos.X + 4f * sc, max.Y - 4f * sc));
            Diamond(max - new Vector2(4f * sc, 4f * sc));
        }
        else if (pal.Aesthetic == ChatAesthetic.TomestoneHud)
        {
            var cut = 10f * sc;
            var rim = Theme.MulAlpha(Theme.Pack(pal.AccentBorder), alpha);
            var acc = Theme.MulAlpha(Theme.Pack(pal.Accent), alpha);
            ChamferRect(dl, pos, max, cut, rim, 1.2f);
            // Sharp corner accent ticks
            dl.AddLine(new Vector2(pos.X + cut, pos.Y + 1f), new Vector2(pos.X + cut + 16f * sc, pos.Y + 1f), acc, 2f);
            dl.AddLine(new Vector2(max.X - cut - 16f * sc, max.Y - 1f), new Vector2(max.X - cut, max.Y - 1f), acc, 2f);
        }
        else if (pal.Aesthetic == ChatAesthetic.Storybook)
        {
            var rp = ActiveRpStyle;
            var acc = Theme.MulAlpha(Theme.Pack(pal.Accent), alpha);
            if (rp == RpStyle.Formal)
            {
                var rim = Theme.MulAlpha(Theme.Pack(pal.AccentBorder), alpha * 0.85f);
                var inner = Theme.MulAlpha(Theme.Pack(pal.Border), alpha);
                dl.AddRect(pos, max, rim, 4f * sc, ImDrawFlags.None, 1f);
                dl.AddRect(pos + new Vector2(3.5f * sc, 3.5f * sc), max - new Vector2(3.5f * sc, 3.5f * sc), inner, 2f * sc, ImDrawFlags.None, 1f);
                // Ornate corner diamond pips + top center diamond clasp
                var d = 3.6f * sc;
                void Pip(Vector2 c) =>
                    dl.AddQuadFilled(new Vector2(c.X, c.Y - d), new Vector2(c.X + d, c.Y), new Vector2(c.X, c.Y + d), new Vector2(c.X - d, c.Y), acc);
                Pip(pos + new Vector2(4.5f * sc, 4.5f * sc));
                Pip(new Vector2(max.X - 4.5f * sc, pos.Y + 4.5f * sc));
                Pip(new Vector2(pos.X + 4.5f * sc, max.Y - 4.5f * sc));
                Pip(max - new Vector2(4.5f * sc, 4.5f * sc));
                Pip(new Vector2((pos.X + max.X) * 0.5f, pos.Y + 2f * sc));
            }
            else if (rp == RpStyle.Romantic)
            {
                var r = 16f * sc;
                var outerHalo = Theme.MulAlpha(Theme.Pack(pal.Accent), alpha * 0.22f);
                var rim = Theme.MulAlpha(Theme.Pack(pal.AccentBorder), alpha * 0.78f);
                dl.AddRect(pos - new Vector2(1f, 1f), max + new Vector2(1f, 1f), outerHalo, r, ImDrawFlags.None, 2.2f * sc);
                dl.AddRect(pos, max, rim, r, ImDrawFlags.None, 1f);
                // Specular silk shimmer arc across top edge
                Theme.FadeLine(dl, pos.X + r, max.X - r, pos.Y + 1.2f * sc, pal.RimHighlight, 0.05f * alpha, 0.55f * alpha, 1f);
                // Subtle rose-diamond corner accents at top-left & bottom-right
                var d = 3.2f * sc;
                var tl = pos + new Vector2(r * 0.65f, r * 0.65f);
                dl.AddQuadFilled(new Vector2(tl.X, tl.Y - d), new Vector2(tl.X + d, tl.Y), new Vector2(tl.X, tl.Y + d), new Vector2(tl.X - d, tl.Y), Theme.MulAlpha(acc, 0.72f));
            }
            else
            {
                // Casual (Hearthside)
                var r = 14f * sc;
                dl.AddRect(pos, max, Theme.MulAlpha(Theme.Pack(pal.BorderStrong), alpha), r, ImDrawFlags.None, 1f);
                Theme.FadeLine(dl, pos.X + r, max.X - r, pos.Y + 1f, pal.RimHighlight, 0.1f * alpha, 0.7f * alpha, 1f);
                Theme.FadeLine(dl, pos.X + size.X * 0.25f, pos.X + size.X * 0.75f, pos.Y + 1.5f * sc, pal.Accent, 0.0f, 0.65f * alpha, 1.5f * sc);
            }
        }
    }

    public static void ChamferRectFilled(ImDrawListPtr dl, Vector2 min, Vector2 max, float cut, uint col)
    {
        cut = Math.Min(cut, Math.Min(max.X - min.X, max.Y - min.Y) * 0.45f);
        dl.PathClear();
        dl.PathLineTo(new Vector2(min.X + cut, min.Y));
        dl.PathLineTo(new Vector2(max.X - cut, min.Y));
        dl.PathLineTo(new Vector2(max.X, min.Y + cut));
        dl.PathLineTo(new Vector2(max.X, max.Y - cut));
        dl.PathLineTo(new Vector2(max.X - cut, max.Y));
        dl.PathLineTo(new Vector2(min.X + cut, max.Y));
        dl.PathLineTo(new Vector2(min.X, max.Y - cut));
        dl.PathLineTo(new Vector2(min.X, min.Y + cut));
        dl.PathFillConvex(col);
    }

    public static void ChamferRect(ImDrawListPtr dl, Vector2 min, Vector2 max, float cut, uint col, float thickness = 1f)
    {
        cut = Math.Min(cut, Math.Min(max.X - min.X, max.Y - min.Y) * 0.45f);
        dl.PathClear();
        dl.PathLineTo(new Vector2(min.X + cut, min.Y));
        dl.PathLineTo(new Vector2(max.X - cut, min.Y));
        dl.PathLineTo(new Vector2(max.X, min.Y + cut));
        dl.PathLineTo(new Vector2(max.X, max.Y - cut));
        dl.PathLineTo(new Vector2(max.X - cut, max.Y));
        dl.PathLineTo(new Vector2(min.X + cut, max.Y));
        dl.PathLineTo(new Vector2(min.X, max.Y - cut));
        dl.PathLineTo(new Vector2(min.X, min.Y + cut));
        dl.PathStroke(col, ImDrawFlags.Closed, thickness);
    }

    // =========================================================================
    // Adaptive UI Helpers (Work cleanly on all 4 aesthetics + Light/Dark surfaces)
    // =========================================================================

    public Vector4 TextPrimary => Palette.Aesthetic == ChatAesthetic.Legacy ? PrimeColors.Text : Palette.TextPrimary;
    public Vector4 TextMuted => Palette.Aesthetic == ChatAesthetic.Legacy ? PrimeColors.Muted : Palette.TextMuted;
    public Vector4 AccentCol => Palette.Aesthetic == ChatAesthetic.Legacy ? PrimeColors.Gold : Palette.Accent;
    public Vector4 ErrorCol => Palette.Aesthetic == ChatAesthetic.Legacy ? PrimeColors.Bad : Palette.Bad;
    public Vector4 WarnCol => Palette.Aesthetic == ChatAesthetic.Legacy ? PrimeColors.Warn : Palette.Warn;
    public Vector4 GoodCol => Palette.Aesthetic == ChatAesthetic.Legacy ? PrimeColors.Good : Palette.Good;

    public void Section(string label, bool rule = true)
    {
        if (Palette.Aesthetic == ChatAesthetic.Legacy) { PrimeTheme.Section(label, rule); return; }
        var sc = Theme.Scale;
        ImGui.Dummy(new Vector2(0, 3 * sc));
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        using (PrimeTheme.Font(PrimeFont.Bold))
            ImGui.TextColored(Palette.Accent, label);
        if (!rule) return;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var x = max.X + 8 * sc;
        if (right - x > 16 * sc)
            Theme.FadeLine(ImGui.GetWindowDrawList(), x, right, (min.Y + max.Y) * 0.5f, Palette.Accent, 0.5f, 0f, 1f * sc);
    }

    public void Muted(string text, bool wrap = true)
    {
        if (Palette.Aesthetic == ChatAesthetic.Legacy) { PrimeTheme.Muted(text, wrap); return; }
        if (!wrap) { ImGui.TextColored(Palette.TextMuted, text); return; }
        ImGui.PushStyleColor(ImGuiCol.Text, Palette.TextMuted);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    public void Divider(float spacing = 4f)
    {
        if (Palette.Aesthetic == ChatAesthetic.Legacy) { PrimeTheme.Divider(spacing); return; }
        var sc = Theme.Scale;
        ImGui.Dummy(new Vector2(0, spacing * sc * 0.5f));
        var p = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        ImGui.GetWindowDrawList().AddLine(p, p + new Vector2(w, 0), Theme.Pack(Palette.Border), 1f);
        ImGui.Dummy(new Vector2(w, 1f + spacing * sc * 0.5f));
    }

    public bool Button(string label, ButtonKind kind = ButtonKind.Secondary, float width = 0f, bool disabled = false)
    {
        if (Palette.Aesthetic == ChatAesthetic.Legacy) return PrimeTheme.Button(label, kind, width, disabled);

        var pal = Palette;
        var sc = Theme.Scale;
        var small = kind == ButtonKind.Small;
        var primary = kind == ButtonKind.Primary;
        int c = 0, v = 0;

        if (disabled) ImGui.BeginDisabled(true);
        if (small) { ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6, 2) * sc); v++; }
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f); v++;
        if (primary)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, pal.Accent); c++;
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ChatThemes.Mix(pal.Accent, new Vector4(1, 1, 1, 1), 0.14f)); c++;
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, ChatThemes.Mix(pal.Accent, new Vector4(0, 0, 0, 1), 0.14f)); c++;
            ImGui.PushStyleColor(ImGuiCol.Text, pal.BadgeInk); c++;
            ImGui.PushStyleColor(ImGuiCol.Border, pal.AccentBorder); c++;
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, pal.BgRaised); c++;
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, pal.BgHover); c++;
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, pal.AccentMed); c++;
            ImGui.PushStyleColor(ImGuiCol.Text, pal.TextPrimary); c++;
            ImGui.PushStyleColor(ImGuiCol.Border, pal.BorderStrong); c++;
        }

        var size = PrimeTheme.ButtonSize(label, kind, width);
        var pressed = ImGui.Button(label, size);
        var hovered = ImGui.IsItemHovered();
        ImGui.PopStyleColor(c);
        ImGui.PopStyleVar(v);
        if (disabled) ImGui.EndDisabled();

        if (hovered && !disabled)
        {
            var r = ImGui.GetStyle().FrameRounding;
            ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Theme.Pack(pal.AccentBorder), r, ImDrawFlags.None, 1.4f * sc);
        }
        return pressed && !disabled;
    }

    public bool PrimaryButton(string label, float width = 0f, bool disabled = false) => Button(label, ButtonKind.Primary, width, disabled);
    public bool SecondaryButton(string label, float width = 0f, bool disabled = false) => Button(label, ButtonKind.Secondary, width, disabled);
    public bool SmallButton(string label, float width = 0f, bool disabled = false) => Button(label, ButtonKind.Small, width, disabled);

    public void Tooltip(string text, float wrapEm = 22f)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * wrapEm);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        EndTooltip();
    }

    public void BeginTooltip()
    {
        if (Palette.Aesthetic == ChatAesthetic.Legacy) { PrimeTheme.BeginTooltip(); return; }
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Palette.BgPopup);
        ImGui.PushStyleColor(ImGuiCol.Border, Palette.AccentBorder);
        ImGui.PushStyleColor(ImGuiCol.Text, Palette.TextPrimary);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 6) * Theme.Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.BeginTooltip();
    }

    public void EndTooltip()
    {
        if (Palette.Aesthetic == ChatAesthetic.Legacy) { PrimeTheme.EndTooltip(); return; }
        ImGui.EndTooltip();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(3);
    }

    public bool BeginCard(string id, float height = 0f)
    {
        var pal = Palette;
        var sc = Theme.Scale;
        var isLeg = pal.Aesthetic == ChatAesthetic.Legacy;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, isLeg ? PrimeColors.PanelRaised : ChatThemes.WithAlpha(pal.BgRaised, 0.78f));
        ImGui.PushStyleColor(ImGuiCol.Border, isLeg ? PrimeColors.PanelBorder : pal.Border);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, pal.Aesthetic == ChatAesthetic.AetherGlass ? 10f * sc : 5f * sc);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * sc);
        return ImGui.BeginChild(id, new Vector2(0, height), true, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NavFlattened);
    }

    public void EndCard()
    {
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
    }

    public void StatTile(string label, string value, Vector4? valueColor = null, float width = 0f)
    {
        if (Palette.Aesthetic == ChatAesthetic.Legacy) { PrimeTheme.StatTile(label, value, valueColor, width); return; }
        var pal = Palette;
        var sc = Theme.Scale;
        var pad = new Vector2(10, 6) * sc;
        var ls = ImGui.CalcTextSize(label) * 0.85f;
        var vs = ImGui.CalcTextSize(value);
        var size = new Vector2(Math.Max(width, Math.Max(ls.X, vs.X) + pad.X * 2), ls.Y + vs.Y + pad.Y * 2 + 2 * sc);
        var pos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var r = pal.Aesthetic == ChatAesthetic.AetherGlass ? 8f * sc : 4f * sc;
        dl.AddRectFilled(pos, pos + size, Theme.Pack(pal.BgInset), r);
        dl.AddRect(pos, pos + size, Theme.Pack(pal.Border), r, ImDrawFlags.None, 1f);
        ImGui.SetCursorScreenPos(pos + pad);
        ImGui.SetWindowFontScale(0.85f);
        ImGui.TextColored(pal.TextMuted, label);
        ImGui.SetWindowFontScale(1f);
        ImGui.SetCursorScreenPos(pos + new Vector2(pad.X, pad.Y + ls.Y + 2 * sc));
        ImGui.TextColored(valueColor ?? pal.TextPrimary, value);
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(size);
    }

    /// <summary>Draws a live mini-chat preview window for the Settings page and Setup Wizard.</summary>
    public void DrawMiniPreview(ChatSettings s, float width, float height)
    {
        var pal = ChatThemes.Derive(s.Aesthetic, s.AccentColor, s.SurfaceColor, s.WindowOpacity);
        var pack = ChatThemes.ResolveIconPack(s.IconPack, s.Aesthetic, s.UseCustomIcons);
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(Math.Max(220f, width), Math.Max(130f, height));
        var max = pos + size;
        var dl = ImGui.GetWindowDrawList();
        var sc = Theme.Scale;

        // Simulated game dusk gradient behind preview so window opacity is clearly visible
        dl.AddRectFilledMultiColor(pos, max,
            Theme.PackRgba(0x161D35FF), Theme.PackRgba(0x281D38FF),
            Theme.PackRgba(0x0E1424FF), Theme.PackRgba(0x1D283EFF));
        dl.AddRect(pos, max, Theme.Pack(pal.BorderStrong), 8f * sc);

        var pad = 12f * sc;
        var w0 = pos + new Vector2(pad, pad);
        var w1 = max - new Vector2(pad, pad);
        var rpStyle = s.RpStyle;
        var r = s.Aesthetic == ChatAesthetic.AetherGlass ? 11f * sc
            : s.Aesthetic == ChatAesthetic.TomestoneHud ? 0f
            : s.Aesthetic == ChatAesthetic.Storybook
                ? (rpStyle == RpStyle.Formal ? 4f * sc : 11f * sc)
            : 4f * sc;

        if (s.Aesthetic == ChatAesthetic.TomestoneHud)
            ChamferRectFilled(dl, w0, w1, 8f * sc, Theme.Pack(pal.Bg));
        else
            dl.AddRectFilled(w0, w1, Theme.Pack(pal.Bg), r);

        var borderCol = s.Aesthetic == ChatAesthetic.AetherGlass
            ? Theme.Pack(pal.BorderStrong)
            : s.Aesthetic == ChatAesthetic.Storybook && rpStyle == RpStyle.Casual
                ? Theme.Pack(pal.BorderStrong)
                : Theme.Pack(pal.AccentBorder);
        if (s.Aesthetic == ChatAesthetic.TomestoneHud)
            ChamferRect(dl, w0, w1, 8f * sc, borderCol, 1f);
        else
            dl.AddRect(w0, w1, borderCol, r, ImDrawFlags.None, 1f);

        if (s.Aesthetic == ChatAesthetic.AetherGlass)
            dl.AddLine(new Vector2(w0.X + r, w0.Y + 1f), new Vector2(w1.X - r, w0.Y + 1f), Theme.Pack(pal.RimHighlight), 1f);
        else if (s.Aesthetic == ChatAesthetic.Storybook)
        {
            if (rpStyle == RpStyle.Formal)
            {
                dl.AddRect(w0 + new Vector2(3f * sc, 3f * sc), w1 - new Vector2(3f * sc, 3f * sc), Theme.Pack(pal.Border), 2f * sc);
                var acc = Theme.Pack(pal.Accent);
                var d = 3f * sc;
                dl.AddQuadFilled(new Vector2(w0.X + 4, w0.Y + 4 - d), new Vector2(w0.X + 4 + d, w0.Y + 4), new Vector2(w0.X + 4, w0.Y + 4 + d), new Vector2(w0.X + 4 - d, w0.Y + 4), acc);
                dl.AddQuadFilled(new Vector2(w1.X - 4, w0.Y + 4 - d), new Vector2(w1.X - 4 + d, w0.Y + 4), new Vector2(w1.X - 4, w0.Y + 4 + d), new Vector2(w1.X - 4 - d, w0.Y + 4), acc);
            }
            else if (rpStyle == RpStyle.Romantic)
            {
                var roseGlow = Theme.Pack(ChatThemes.WithAlpha(ChatThemes.Mix(pal.BgRaised, pal.Accent, 0.35f), 0.36f));
                var zero = Theme.Pack(ChatThemes.WithAlpha(pal.BgSolid, 0f));
                dl.AddRectFilledMultiColor(w0 + new Vector2(3f, 2f), new Vector2(w1.X - 3f, (w0.Y + w1.Y) * 0.55f), zero, roseGlow, zero, zero);
                dl.AddRect(w0 - new Vector2(1f, 1f), w1 + new Vector2(1f, 1f), Theme.Pack(ChatThemes.WithAlpha(pal.Accent, 0.25f)), r, ImDrawFlags.None, 2f * sc);
            }
            else
            {
                var warm = Theme.Pack(ChatThemes.WithAlpha(ChatThemes.Mix(pal.BgRaised, pal.Accent, 0.24f), 0.38f));
                var zero = Theme.Pack(ChatThemes.WithAlpha(pal.BgSolid, 0f));
                dl.AddRectFilledMultiColor(w0 + new Vector2(3f, 2f), new Vector2(w1.X - 3f, (w0.Y + w1.Y) * 0.5f), warm, zero, zero, zero);
                Theme.FadeLine(dl, w0.X + r, w1.X - r, w0.Y + 1f, pal.RimHighlight, 0.1f, 0.7f, 1f);
            }
        }
        else if (s.Aesthetic == ChatAesthetic.Chronicle)
        {
            var acc = Theme.Pack(pal.Accent);
            var d = 3.2f * sc;
            dl.AddQuadFilled(new Vector2(w0.X + 3, w0.Y + 3 - d), new Vector2(w0.X + 3 + d, w0.Y + 3), new Vector2(w0.X + 3, w0.Y + 3 + d), new Vector2(w0.X + 3 - d, w0.Y + 3), acc);
            dl.AddQuadFilled(new Vector2(w1.X - 3, w0.Y + 3 - d), new Vector2(w1.X - 3 + d, w0.Y + 3), new Vector2(w1.X - 3, w0.Y + 3 + d), new Vector2(w1.X - 3 - d, w0.Y + 3), acc);
        }

        if (s.Aesthetic == ChatAesthetic.Storybook)
        {
            var sx = w0.X + 12f * sc;
            var sy = w0.Y + 8f * sc;
            if (rpStyle == RpStyle.Formal)
            {
                dl.AddText(new Vector2(sx + 6f * sc, sy + 2f * sc), Theme.Pack(pal.Accent), "Roleplay");
                dl.AddLine(new Vector2(sx + 4f * sc, sy + 18f * sc), new Vector2(sx + 58f * sc, sy + 18f * sc), Theme.Pack(pal.Accent), 1.8f * sc);
            }
            else if (rpStyle == RpStyle.Romantic)
            {
                var p0 = new Vector2(sx, sy);
                var p1 = new Vector2(sx + 62f * sc, sy + 18f * sc);
                dl.AddRectFilled(p0, p1, Theme.Pack(pal.AccentSoft), 9f * sc);
                dl.AddRect(p0, p1, Theme.Pack(pal.AccentBorder), 9f * sc);
                dl.AddText(new Vector2(sx + 9f * sc, sy + 2f * sc), Theme.Pack(pal.TextPrimary), "Roleplay");
            }
            else
            {
                dl.AddRectFilled(new Vector2(sx, sy), new Vector2(sx + 62f * sc, sy + 18f * sc), Theme.Pack(pal.AccentSoft), 9f * sc);
                dl.AddText(new Vector2(sx + 9f * sc, sy + 2f * sc), Theme.Pack(pal.TextPrimary), "Roleplay");
            }
            dl.AddText(new Vector2(sx + 74f * sc, sy + 2f * sc), Theme.Pack(pal.TextMuted), "Tells");
            Theme.FadeLine(dl, sx, w1.X - 10 * sc, sy + 22f * sc, pal.Border, 0.9f, 0.1f, 1f);
            sy += 28f * sc;

            var lineHStory = ImGui.GetTextLineHeight() + 5f * sc;
            // Line 1: Fading partner highlight + style speaker colour + prose + bright quote
            var hLeft = Theme.Pack(ChatThemes.WithAlpha(pal.Accent, 0.16f));
            var hZero = Theme.Pack(ChatThemes.WithAlpha(pal.Accent, 0f));
            dl.AddRectFilledMultiColor(new Vector2(sx, sy), new Vector2(w1.X - 10 * sc, sy + lineHStory), hLeft, hZero, hZero, hLeft);
            dl.AddRectFilled(new Vector2(sx, sy + 1), new Vector2(sx + 2.5f * sc, sy + lineHStory - 1), Theme.Pack(pal.Accent), 1.2f * sc);
            var lx = sx + 7f * sc;
            var sampleSpeaker1 = rpStyle == RpStyle.Romantic ? "Alisaie" : rpStyle == RpStyle.Formal ? "Aymeric" : "G'raha";
            var sampleAction1 = rpStyle == RpStyle.Romantic ? " brushes close, voice low. " : rpStyle == RpStyle.Formal ? " inclines his head. " : " nudges the mug over. ";
            var sampleQuote1 = rpStyle == RpStyle.Romantic ? "\"Stay a little longer.\"" : rpStyle == RpStyle.Formal ? "\"Your counsel, please.\"" : "\"Tea's still warm!\"";
            var spkCol = s.RpColorSpeakerNames
                ? Theme.PackRgba(RpSpeakerPalette.ColorRgbaFor(sampleSpeaker1, pal.IsLight, rpStyle))
                : Theme.Pack(pal.TextPrimary);
            dl.AddText(new Vector2(lx, sy), spkCol, sampleSpeaker1);
            lx += ImGui.CalcTextSize(sampleSpeaker1).X;
            var proseCol = Theme.Pack(pal.TextSecondary);
            dl.AddText(new Vector2(lx, sy), proseCol, sampleAction1);
            lx += ImGui.CalcTextSize(sampleAction1).X;
            var quoteCol = s.RpHighlightQuotes ? Theme.Pack(ChatThemes.Mix(pal.TextPrimary, pal.Accent, 0.30f)) : proseCol;
            dl.AddText(new Vector2(lx, sy), quoteCol, sampleQuote1);
            sy += lineHStory + 3f * sc;

            // Line 2: Muted OOC note
            var sampleSpeaker2 = rpStyle == RpStyle.Romantic ? "Urianger:" : rpStyle == RpStyle.Formal ? "Lucia:" : "Krile:";
            var spk2Col = s.RpColorSpeakerNames
                ? Theme.PackRgba(RpSpeakerPalette.ColorRgbaFor(sampleSpeaker2, pal.IsLight, rpStyle))
                : Theme.Pack(pal.TextPrimary);
            dl.AddText(new Vector2(sx + 7f * sc, sy), spk2Col, sampleSpeaker2);
            var x2 = sx + 7f * sc + ImGui.CalcTextSize(sampleSpeaker2 + " ").X;
            dl.AddText(new Vector2(x2, sy), Theme.Pack(s.RpDimOoc ? pal.TextMuted : pal.TextSecondary), "(( brb 2 mins! ))");

            // Sleek borderless RP composer preview
            var sbar0 = new Vector2(sx, w1.Y - 24f * sc);
            var sbar1 = new Vector2(w1.X - 10f * sc, w1.Y - 5f * sc);
            var compRound = rpStyle == RpStyle.Formal ? 3f * sc : 9f * sc;
            dl.AddRectFilled(sbar0, sbar1, Theme.Pack(pal.BgInset), compRound);
            dl.AddRect(sbar0, sbar1, Theme.Pack(pal.AccentBorder), compRound);
            dl.AddText(sbar0 + new Vector2(10f * sc, 2f * sc), Theme.Pack(pal.Accent), "Emote");
            dl.AddText(sbar0 + new Vector2(54f * sc, 2f * sc), Theme.Pack(pal.TextMuted), "· Say · Party   ((OOC))   142/500");

            ImGui.Dummy(size);
            return;
        }

        // Content area origin (Tomestone shifts right for sidebar rail)
        var xStart = w0.X + 10f * sc;
        var y = w0.Y + 8f * sc;
        if (s.Aesthetic == ChatAesthetic.TomestoneHud)
        {
            var railW = 64f * sc;
            dl.AddRectFilled(w0 + new Vector2(1, 8 * sc), new Vector2(w0.X + railW, w1.Y - 8 * sc), Theme.Pack(pal.BgRail));
            dl.AddLine(new Vector2(w0.X + railW, w0.Y + 2), new Vector2(w0.X + railW, w1.Y - 2), Theme.Pack(pal.Border));
            dl.AddRectFilled(w0 + new Vector2(2, 12 * sc), w0 + new Vector2(5 * sc, 28 * sc), Theme.Pack(pal.Accent)); // the "General" tab marker: its bottom is 28 below the preview, not 28 from the top of the screen
            dl.AddText(w0 + new Vector2(10 * sc, 12 * sc), Theme.Pack(pal.TextPrimary), "General");
            dl.AddText(w0 + new Vector2(10 * sc, 32 * sc), Theme.Pack(pal.TextMuted), "Party");
            xStart = w0.X + railW + 10f * sc;
        }
        else
        {
            // Top tab bar strip
            var pillCol = Theme.Pack(pal.AccentMed);
            dl.AddRectFilled(new Vector2(xStart, y), new Vector2(xStart + 62f * sc, y + 18f * sc), pillCol, s.Aesthetic == ChatAesthetic.AetherGlass ? 9f * sc : 3f * sc);
            if (s.ShowTabIcons && pack != ChatIconPack.TextTagsOnly)
                ChatIcons.Draw(dl, ChatIconId.ChSay, pack, new Vector2(xStart + 6 * sc, y + 3 * sc), 12f * sc, Theme.Pack(pal.Accent));
            dl.AddText(new Vector2(xStart + (s.ShowTabIcons ? 21f : 8f) * sc, y + 2 * sc), Theme.Pack(pal.TextPrimary), "General");
            dl.AddText(new Vector2(xStart + 72f * sc, y + 2 * sc), Theme.Pack(pal.TextMuted), "Party");
            dl.AddLine(new Vector2(xStart, y + 22f * sc), new Vector2(w1.X - 10 * sc, y + 22f * sc), Theme.Pack(pal.Border));
            y += 27f * sc;
        }

        // Sample lines
        var partyCol = Theme.Pack(ChatThemes.AdaptChannelColor(Theme.FromRgba(0x66E5FFFF), pal.IsLight));
        var fcCol = Theme.Pack(ChatThemes.AdaptChannelColor(Theme.FromRgba(0xABDBE5FF), pal.IsLight));
        var lineH = ImGui.GetTextLineHeight() + 4f * sc;

        // Line 1: Party message with Battle Mentor + HQ item
        if (s.Aesthetic == ChatAesthetic.Chronicle)
            dl.AddRectFilled(new Vector2(xStart, y + 1), new Vector2(xStart + 2f * sc, y + lineH - 2), partyCol);
        var cx = xStart + 6f * sc;
        if (pack != ChatIconPack.TextTagsOnly)
        {
            ChatIcons.Draw(dl, ChatIconId.ChParty, pack, new Vector2(cx, y + 2), 13f * sc, partyCol);
            cx += 17f * sc;
        }
        if (s.ShowPlayerBadges && pack != ChatIconPack.TextTagsOnly)
        {
            ChatIcons.Draw(dl, ChatIconId.MentorBattle, pack, new Vector2(cx, y + 2), 13f * sc, ChatIcons.DefaultSemanticColor(ChatIconId.MentorBattle, pal.IsLight, partyCol));
            cx += 16f * sc;
        }
        dl.AddText(new Vector2(cx, y), partyCol, "G'raha Tia: Ready check!");
        y += lineH;

        // Line 2: Mentioned FC line with Sprout + HQ
        dl.AddRectFilled(new Vector2(xStart, y), new Vector2(w1.X - 10 * sc, y + lineH), Theme.Pack(pal.MentionBg), 3f * sc);
        dl.AddRectFilled(new Vector2(xStart, y + 1), new Vector2(xStart + 3f * sc, y + lineH - 1), Theme.Pack(pal.Accent), 1.5f * sc);
        cx = xStart + 6f * sc;
        if (pack != ChatIconPack.TextTagsOnly)
        {
            ChatIcons.Draw(dl, ChatIconId.ChFreeCompany, pack, new Vector2(cx, y + 2), 13f * sc, fcCol);
            cx += 17f * sc;
        }
        if (s.ShowPlayerBadges && pack != ChatIconPack.TextTagsOnly)
        {
            ChatIcons.Draw(dl, ChatIconId.Sprout, pack, new Vector2(cx, y + 2), 13f * sc, ChatIcons.DefaultSemanticColor(ChatIconId.Sprout, pal.IsLight, fcCol));
            cx += 16f * sc;
        }
        dl.AddText(new Vector2(cx, y), fcCol, "Alisaie: Crafted [Moqueca]");
        if (s.ShowInlineIcons && pack != ChatIconPack.TextTagsOnly)
        {
            var tw = ImGui.CalcTextSize("Alisaie: Crafted [Moqueca]").X;
            ChatIcons.Draw(dl, ChatIconId.Hq, pack, new Vector2(cx + tw + 4f * sc, y + 2), 13f * sc, ChatIcons.DefaultSemanticColor(ChatIconId.Hq, pal.IsLight, fcCol));
        }

        // Bottom composer hint bar
        var bar0 = new Vector2(xStart, w1.Y - 24f * sc);
        var bar1 = new Vector2(w1.X - 10f * sc, w1.Y - 6f * sc);
        dl.AddRectFilled(bar0, bar1, Theme.Pack(pal.BgInset), s.Aesthetic == ChatAesthetic.AetherGlass ? 9f * sc : 3f * sc);
        dl.AddRect(bar0, bar1, Theme.Pack(pal.Border), s.Aesthetic == ChatAesthetic.AetherGlass ? 9f * sc : 3f * sc);
        dl.AddText(bar0 + new Vector2(8f * sc, 2f * sc), partyCol, "Party");
        dl.AddText(bar0 + new Vector2(46f * sc, 2f * sc), Theme.Pack(pal.TextMuted), "- Enter to send");

        ImGui.Dummy(size);
    }
}
