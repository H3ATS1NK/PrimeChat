// Shared visual theme for the Prime plugins (PrimeGuide, PrimeChat and our other plugins).
// Linked into each project as source: <Compile Include="..\Shared\PrimeTheme.cs" Link="Shared\PrimeTheme.cs" />
// Style guide and colour sources: PrimeTheme.md next to this file.
// Depends only on Dalamud (Bindings.ImGui, Interface) and System.Numerics, so each plugin compiles its own copy.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;

namespace PrimeShared;

/// <summary>
/// The palette, taken from the game's own "Dark" UI theme: text colours from the UIColor sheet (Dark column) and
/// surface colours sampled from the dark-theme textures in ui/uld/*_hr1.tex. Sources are listed per colour.
/// </summary>
public static class PrimeColors
{
    /// <summary>0xRRGGBB plus alpha (0..1) to an ImGui colour.</summary>
    public static Vector4 Rgb(uint rrggbb, float alpha = 1f) =>
        new(((rrggbb >> 16) & 0xFF) / 255f, ((rrggbb >> 8) & 0xFF) / 255f, (rrggbb & 0xFF) / 255f, alpha);

    public static Vector4 WithAlpha(Vector4 c, float alpha) => new(c.X, c.Y, c.Z, alpha);

    /// <summary>The colour moved toward white (amount &gt; 0) or black (amount &lt; 0), alpha kept.</summary>
    public static Vector4 Shade(Vector4 c, float amount)
    {
        var t = Math.Clamp(Math.Abs(amount), 0f, 1f);
        var to = amount >= 0 ? 1f : 0f;
        return new Vector4(c.X + (to - c.X) * t, c.Y + (to - c.Y) * t, c.Z + (to - c.Z) * t, c.W);
    }

    // ---------------------------------------------------------------- text
    /// <summary>Titles and values that must pop. UIColor 1.</summary>
    public static readonly Vector4 TextBright = Rgb(0xFFFFFF);
    /// <summary>Body text: the game's cream window text. UIColor 8.</summary>
    public static readonly Vector4 Text = Rgb(0xEEE1C5);
    /// <summary>Secondary text: hints, units, "seen 3h ago". UIColor 3.</summary>
    public static readonly Vector4 Muted = Rgb(0xA0A0A0);
    /// <summary>Disabled text and placeholders. UIColor 4.</summary>
    public static readonly Vector4 Faint = Rgb(0x808080);

    // ---------------------------------------------------------------- accents
    /// <summary>Section headers, brand, table headers. UIColor 22 (tan gold).</summary>
    public static readonly Vector4 Gold = Rgb(0xD8BB7D);
    /// <summary>Hover rims, active tab text, check marks' neighbours, the one number that matters. UIColor 31.</summary>
    public static readonly Vector4 GoldBright = Rgb(0xF3CC64);
    /// <summary>The active-tab glow. Sampled: TabButtonA_hr1 selected-tab glow (FFB610).</summary>
    public static readonly Vector4 Amber = Rgb(0xFFB610);
    /// <summary>Gauge and frame rims. Sampled: Parameter_Gauge_hr1 frame (7F6745).</summary>
    public static readonly Vector4 Bronze = Rgb(0x7F6745);
    /// <summary>Links and info text (soft blue that reads on dark panels). UIColor 35.</summary>
    public static readonly Vector4 Accent = Rgb(0x79C7EC);
    /// <summary>Controller / keyboard focus rim (ImGui NavHighlight). UIColor 57.</summary>
    public static readonly Vector4 Focus = Rgb(0x4CBEFF);
    /// <summary>Selected rows and text selection. Sampled: Parameter_Gauge_hr1 blue fill start (0192FF), used translucent.</summary>
    public static readonly Vector4 Selection = Rgb(0x0192FF, 0.30f);
    /// <summary>Good values: profit, done, in range. UIColor 42.</summary>
    public static readonly Vector4 Good = Rgb(0x97DC60);
    /// <summary>Warnings: stale data, check this. UIColor 62 (the game's soft yellow).</summary>
    public static readonly Vector4 Warn = Rgb(0xF5EB67);
    /// <summary>Bad values: loss, error, missing. UIColor 15.</summary>
    public static readonly Vector4 Bad = Rgb(0xE9624C);
    /// <summary>Secondary warm accent (levels, crafting). UIColor 32.</summary>
    public static readonly Vector4 Orange = Rgb(0xF08E37);
    /// <summary>Items and rare things. UIColor 555.</summary>
    public static readonly Vector4 Purple = Rgb(0xB38CFF);

    // ---------------------------------------------------------------- surfaces
    /// <summary>Window background: charcoal with a brown cast, translucent. BgParts_hr1 panel greys (1E1E1E..3C3C3C) warmed toward the gauge-track brown (2B1B13).</summary>
    public static readonly Vector4 Panel = Rgb(0x24211E, 0.94f);
    /// <summary>Cards, stat tiles, child regions: one step lighter than the panel. BgParts_hr1 (3C3C3C) warmed.</summary>
    public static readonly Vector4 PanelRaised = Rgb(0x34302B, 0.80f);
    /// <summary>Popups, tooltips, combo lists. Sampled: TooltipS_hr1 (black, 50%) over the panel, made opaque enough to read.</summary>
    public static readonly Vector4 PanelPopup = Rgb(0x181614, 0.97f);
    /// <summary>The thin light window rim. Sampled: WindowA_Line_hr1 highlight (FFFFFF @ 0x2E = 18%).</summary>
    public static readonly Vector4 PanelBorder = Rgb(0xFFFFFF, 0.18f);
    /// <summary>The dark groove of a divider. Sampled: WindowA_Line_hr1 (000000 @ 0x8C = 55%).</summary>
    public static readonly Vector4 Groove = Rgb(0x000000, 0.55f);
    /// <summary>Input fields and gauge tracks: a dark inset. Sampled: Parameter_Gauge_hr1 track (1A100A @ 0xBD = 74%).</summary>
    public static readonly Vector4 Inset = Rgb(0x1A100A, 0.74f);
    /// <summary>Dark text on bright pills.</summary>
    public static readonly Vector4 Ink = Rgb(0x14110E);

    // ---------------------------------------------------------------- controls
    /// <summary>Button face. Sampled: ButtonA_hr1 (gradient 5B5B5B..383838, mid 494949).</summary>
    public static readonly Vector4 Button = Rgb(0x494949, 0.95f);
    public static readonly Vector4 ButtonHovered = Rgb(0x5B5B5B, 0.95f);
    public static readonly Vector4 ButtonActive = Rgb(0x383838, 0.95f);
    /// <summary>The primary action's warm face. Sampled: TabButtonA_hr1 glow surround (5D411B).</summary>
    public static readonly Vector4 Primary = Rgb(0x5D411B, 0.95f);
    /// <summary>Inactive tab. Sampled: TabButtonA_hr1 top tab (525152).</summary>
    public static readonly Vector4 Tab = Rgb(0x525152, 0.90f);
    /// <summary>Hovered tab. Sampled: TabButtonA_hr1 top tab highlight (636563).</summary>
    public static readonly Vector4 TabHovered = Rgb(0x636563, 0.95f);
    /// <summary>Selected tab: darker, with the amber glow drawn under it by <see cref="PrimeTheme.TabItem"/>. Sampled: TabButtonA_hr1 selected tab (212421).</summary>
    public static readonly Vector4 TabActive = Rgb(0x2A2622, 1f);
    /// <summary>List hover glow. Sampled: ListItemA_hr1 hover (F7BA63 @ 0x43 = 26%).</summary>
    public static readonly Vector4 HoverGlow = Rgb(0xF7BA63, 0.26f);
    /// <summary>Check marks and toggles. Sampled: CheckBoxA_hr1 tick (FFCF31).</summary>
    public static readonly Vector4 Check = Rgb(0xFFCF31);
    /// <summary>Scrollbar grab. Sampled: ScrollBarA_hr1 (C6C7C6 @ 50%), softened.</summary>
    public static readonly Vector4 Scroll = Rgb(0xC6C7C6, 0.30f);

    // ---------------------------------------------------------------- gauges (Parameter_Gauge_hr1 fills, left to right)
    public static readonly Vector4 GaugeBlueFrom = Rgb(0x0192FF);
    public static readonly Vector4 GaugeBlueTo = Rgb(0x27F8FA);
    public static readonly Vector4 GaugeOrangeFrom = Rgb(0xFF5600);
    public static readonly Vector4 GaugeOrangeTo = Rgb(0xFFBF02);
    public static readonly Vector4 GaugeGoldFrom = Rgb(0xC69A41); // UIColor 520
    public static readonly Vector4 GaugeGoldTo = Rgb(0xF3CC64);   // UIColor 31
    public static readonly Vector4 GaugeGreenFrom = Rgb(0x288246); // UIColor 46
    public static readonly Vector4 GaugeGreenTo = Rgb(0x97DC60);   // UIColor 42
}

/// <summary>Font roles. All are the game's own fonts, through Dalamud's font atlas.</summary>
public enum PrimeFont
{
    /// <summary>AXIS 12pt: the game's UI body font.</summary>
    Body,
    /// <summary>AXIS 12pt bold: names, values.</summary>
    Bold,
    /// <summary>AXIS 9.6pt: footnotes, pills.</summary>
    Small,
    /// <summary>AXIS 14pt bold: section headers when a bigger header is wanted.</summary>
    Header,
    /// <summary>Trump Gothic 23pt: the game's window-title font (ASCII only).</summary>
    Title,
}

public enum ButtonKind
{
    /// <summary>The one action that moves the player on: warm face, gold rim.</summary>
    Primary,
    /// <summary>Everything else: the game's grey button with a light rim.</summary>
    Secondary,
    /// <summary>Secondary look, tighter padding; still big enough for the controller cursor.</summary>
    Small,
}

public enum GaugeKind { Blue, Orange, Gold, Green }

/// <summary>
/// Optional game fonts. Create once (outside any draw / build callback), e.g. in the plugin constructor:
/// <c>PrimeTheme.Fonts = new PrimeFonts(pluginInterface.UiBuilder.FontAtlas);</c> and dispose it in the plugin's Dispose
/// (then set <c>PrimeTheme.Fonts = null</c>). Every push falls back to the current font while a handle is still
/// building, failed, or <see cref="Enabled"/> is off, so drawing never waits on fonts.
/// </summary>
public sealed class PrimeFonts : IDisposable
{
    private readonly Dictionary<PrimeFont, IFontHandle> handles = new();
    private bool disposed;

    /// <summary>Player switch ("Use the game font"). Off: every push is a no-op and the Dalamud font is used.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Creates the handles on the plugin's own (globally scaled) atlas. Never throws; a failed role just falls back.</summary>
    public PrimeFonts(IFontAtlas atlas, bool enabled = true)
    {
        Enabled = enabled;
        Add(atlas, PrimeFont.Body, new GameFontStyle(GameFontFamilyAndSize.Axis12));
        Add(atlas, PrimeFont.Bold, new GameFontStyle(GameFontFamilyAndSize.Axis12) { Bold = true });
        Add(atlas, PrimeFont.Small, new GameFontStyle(GameFontFamilyAndSize.Axis96));
        Add(atlas, PrimeFont.Header, new GameFontStyle(GameFontFamilyAndSize.Axis14) { Bold = true });
        Add(atlas, PrimeFont.Title, new GameFontStyle(GameFontFamilyAndSize.TrumpGothic23));
    }

    private void Add(IFontAtlas atlas, PrimeFont role, GameFontStyle style)
    {
        try { handles[role] = atlas.NewGameFontHandle(style); }
        catch { /* no game font for this role: Push falls back */ }
    }

    /// <summary>True when the role's font is built and fonts are enabled.</summary>
    public bool Ready(PrimeFont role) =>
        !disposed && Enabled && handles.TryGetValue(role, out var h) && h.Available && h.LoadException == null;

    /// <summary>Pushes the role's font; dispose to pop. A no-op disposable when not <see cref="Ready"/>.</summary>
    public IDisposable Push(PrimeFont role)
    {
        if (!Ready(role)) return NoopScope.Instance;
        try { return handles[role].Push(); }
        catch { return NoopScope.Instance; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var h in handles.Values)
        {
            try { h.Dispose(); } catch { /* already gone */ }
        }
        handles.Clear();
    }

    internal sealed class NoopScope : IDisposable
    {
        public static readonly NoopScope Instance = new();
        public void Dispose() { }
    }
}

/// <summary>
/// Game-styled ImGui helpers. Typical window:
/// <code>
/// public override void PreDraw()  => PrimeTheme.PushWindow();
/// public override void PostDraw() => PrimeTheme.PopWindow();
/// public override void Draw()
/// {
///     PrimeTheme.GameHeader("Prime Guide", "Lv 42 · Coerthas");
///     PrimeTheme.Section("Next step");
///     if (PrimeTheme.Button("Teleport", ButtonKind.Primary)) { ... }
/// }
/// </code>
/// or, inside a Draw: <c>using (PrimeTheme.Window()) { ImGui.Begin(...) ... }</c>.
/// </summary>
public static class PrimeTheme
{
    // ---------------------------------------------------------------- sizes (unscaled px; multiply by Scale or use Px)
    /// <summary>Minimum height of a normal button: comfortable for the controller cursor and the mouse.</summary>
    public const float MinButtonHeight = 26f;
    /// <summary>Minimum width of a normal / primary button.</summary>
    public const float MinButtonWidth = 72f;
    /// <summary>Minimum height of a small button.</summary>
    public const float MinSmallHeight = 22f;
    /// <summary>Minimum slider / scrollbar grab: big enough to hit with the virtual cursor.</summary>
    public const float MinGrab = 14f;
    /// <summary>Height of the game-like thin gauge.</summary>
    public const float GaugeHeight = 6f;

    /// <summary>The optional game fonts. Null (or not ready): helpers fall back to the current font plus font scale.</summary>
    public static PrimeFonts? Fonts { get; set; }

    public static float Scale => ImGuiHelpers.GlobalScale;
    public static float Px(float unscaled) => unscaled * ImGuiHelpers.GlobalScale;
    public static uint U32(Vector4 c) => ImGui.GetColorU32(c);

    /// <summary>Pushes a font role (see <see cref="PrimeFonts.Push"/>); a no-op when fonts are off or not built.</summary>
    public static IDisposable Font(PrimeFont role) => Fonts?.Push(role) ?? PrimeFonts.NoopScope.Instance;

    // ================================================================ window style

    private static readonly Stack<(int Colors, int Vars)> Pushed = new();

    /// <summary>
    /// Pushes the full game look (vars + colours) for the next window(s). Pair with <see cref="PopWindow"/>
    /// (Dalamud Window: PreDraw / PostDraw). Compact: tighter padding and spacing, same colours.
    /// bgAlpha overrides the panel opacity (overlays that sit on the game all the time can go lower).
    /// </summary>
    public static void PushWindow(bool compact = false, float? bgAlpha = null)
    {
        var s = Scale;
        int v = 0, c = 0;
        void Var(ImGuiStyleVar k, float x) { ImGui.PushStyleVar(k, x); v++; }
        void Var2(ImGuiStyleVar k, Vector2 x) { ImGui.PushStyleVar(k, x * s); v++; }
        void Col(ImGuiCol k, Vector4 x) { ImGui.PushStyleColor(k, x); c++; }

        Var(ImGuiStyleVar.WindowRounding, (compact ? 5 : 6) * s);
        Var2(ImGuiStyleVar.WindowPadding, compact ? new Vector2(8, 6) : new Vector2(12, 10));
        Var(ImGuiStyleVar.WindowBorderSize, 1f);
        Var(ImGuiStyleVar.ChildRounding, 5 * s);
        Var(ImGuiStyleVar.ChildBorderSize, 1f);
        Var(ImGuiStyleVar.PopupRounding, 5 * s);
        Var(ImGuiStyleVar.PopupBorderSize, 1f);
        Var(ImGuiStyleVar.FrameRounding, 4 * s);
        Var2(ImGuiStyleVar.FramePadding, compact ? new Vector2(6, 3) : new Vector2(8, 4));
        Var(ImGuiStyleVar.FrameBorderSize, 1f);
        Var2(ImGuiStyleVar.ItemSpacing, compact ? new Vector2(6, 4) : new Vector2(8, 6));
        Var2(ImGuiStyleVar.ItemInnerSpacing, new Vector2(6, 4));
        Var(ImGuiStyleVar.IndentSpacing, 16 * s);
        Var2(ImGuiStyleVar.CellPadding, compact ? new Vector2(4, 2) : new Vector2(6, 3));
        Var(ImGuiStyleVar.ScrollbarSize, 12 * s);
        Var(ImGuiStyleVar.ScrollbarRounding, 6 * s);
        Var(ImGuiStyleVar.GrabMinSize, MinGrab * s);
        Var(ImGuiStyleVar.GrabRounding, 3 * s);
        Var(ImGuiStyleVar.TabRounding, 4 * s);

        var panel = bgAlpha is { } a ? PrimeColors.WithAlpha(PrimeColors.Panel, Math.Clamp(a, 0f, 1f)) : PrimeColors.Panel;

        // text
        Col(ImGuiCol.Text, PrimeColors.Text);
        Col(ImGuiCol.TextDisabled, PrimeColors.Faint);
        Col(ImGuiCol.TextSelectedBg, PrimeColors.Selection);
        // surfaces
        Col(ImGuiCol.WindowBg, panel);
        Col(ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0));
        Col(ImGuiCol.PopupBg, PrimeColors.PanelPopup);
        Col(ImGuiCol.Border, PrimeColors.PanelBorder);
        Col(ImGuiCol.BorderShadow, new Vector4(0, 0, 0, 0));
        Col(ImGuiCol.TitleBg, PrimeColors.Rgb(0x1A1714, 0.94f));
        Col(ImGuiCol.TitleBgActive, PrimeColors.Rgb(0x2B2520, 0.97f));
        Col(ImGuiCol.TitleBgCollapsed, PrimeColors.Rgb(0x1A1714, 0.80f));
        Col(ImGuiCol.MenuBarBg, PrimeColors.Rgb(0x1E1B18, 0.95f));
        Col(ImGuiCol.ModalWindowDimBg, new Vector4(0, 0, 0, 0.5f));
        // inputs
        Col(ImGuiCol.FrameBg, PrimeColors.Inset);
        Col(ImGuiCol.FrameBgHovered, PrimeColors.Rgb(0x2E2720, 0.85f));
        Col(ImGuiCol.FrameBgActive, PrimeColors.Rgb(0x3A3128, 0.90f));
        Col(ImGuiCol.CheckMark, PrimeColors.Check);
        Col(ImGuiCol.SliderGrab, PrimeColors.Gold);
        Col(ImGuiCol.SliderGrabActive, PrimeColors.GoldBright);
        // buttons
        Col(ImGuiCol.Button, PrimeColors.Button);
        Col(ImGuiCol.ButtonHovered, PrimeColors.ButtonHovered);
        Col(ImGuiCol.ButtonActive, PrimeColors.ButtonActive);
        // selectables, collapsing headers, tree nodes
        Col(ImGuiCol.Header, PrimeColors.Selection);
        Col(ImGuiCol.HeaderHovered, PrimeColors.HoverGlow);
        Col(ImGuiCol.HeaderActive, PrimeColors.WithAlpha(PrimeColors.HoverGlow, 0.40f));
        // separators
        Col(ImGuiCol.Separator, PrimeColors.Rgb(0xFFFFFF, 0.12f));
        Col(ImGuiCol.SeparatorHovered, PrimeColors.WithAlpha(PrimeColors.Gold, 0.6f));
        Col(ImGuiCol.SeparatorActive, PrimeColors.GoldBright);
        Col(ImGuiCol.ResizeGrip, PrimeColors.WithAlpha(PrimeColors.Gold, 0.18f));
        Col(ImGuiCol.ResizeGripHovered, PrimeColors.WithAlpha(PrimeColors.Gold, 0.5f));
        Col(ImGuiCol.ResizeGripActive, PrimeColors.GoldBright);
        // tabs
        Col(ImGuiCol.Tab, PrimeColors.Tab);
        Col(ImGuiCol.TabHovered, PrimeColors.TabHovered);
        Col(ImGuiCol.TabActive, PrimeColors.TabActive);
        Col(ImGuiCol.TabUnfocused, PrimeColors.WithAlpha(PrimeColors.Tab, 0.75f));
        Col(ImGuiCol.TabUnfocusedActive, PrimeColors.TabActive);
        // scrollbars
        Col(ImGuiCol.ScrollbarBg, PrimeColors.Rgb(0x000000, 0.20f));
        Col(ImGuiCol.ScrollbarGrab, PrimeColors.Scroll);
        Col(ImGuiCol.ScrollbarGrabHovered, PrimeColors.WithAlpha(PrimeColors.Scroll, 0.45f));
        Col(ImGuiCol.ScrollbarGrabActive, PrimeColors.WithAlpha(PrimeColors.Scroll, 0.60f));
        // tables
        Col(ImGuiCol.TableHeaderBg, PrimeColors.Rgb(0x2B2620, 0.95f));
        Col(ImGuiCol.TableBorderStrong, PrimeColors.Rgb(0xFFFFFF, 0.15f));
        Col(ImGuiCol.TableBorderLight, PrimeColors.Rgb(0xFFFFFF, 0.07f));
        Col(ImGuiCol.TableRowBg, new Vector4(0, 0, 0, 0));
        Col(ImGuiCol.TableRowBgAlt, PrimeColors.Rgb(0xFFFFFF, 0.03f));
        // plots / ImGui's own progress bar
        Col(ImGuiCol.PlotHistogram, PrimeColors.Gold);
        Col(ImGuiCol.PlotHistogramHovered, PrimeColors.GoldBright);
        Col(ImGuiCol.PlotLines, PrimeColors.Accent);
        // focus
        Col(ImGuiCol.NavHighlight, PrimeColors.Focus);
        Col(ImGuiCol.DragDropTarget, PrimeColors.GoldBright);

        Pushed.Push((c, v));
    }

    /// <summary>Pops what the matching <see cref="PushWindow"/> pushed. Safe to call when nothing is pushed.</summary>
    public static void PopWindow()
    {
        if (Pushed.Count == 0) return;
        var (c, v) = Pushed.Pop();
        ImGui.PopStyleColor(c);
        ImGui.PopStyleVar(v);
    }

    /// <summary><see cref="PushWindow"/> as a scope: <c>using (PrimeTheme.Window()) { ... }</c>.</summary>
    public static IDisposable Window(bool compact = false, float? bgAlpha = null)
    {
        PushWindow(compact, bgAlpha);
        return new WindowScope();
    }

    private sealed class WindowScope : IDisposable
    {
        private bool done;
        public void Dispose()
        {
            if (done) return;
            done = true;
            PopWindow();
        }
    }

    // ================================================================ headers and text

    /// <summary>
    /// The window's brand header, like a game window title: the name in the game's title font (Trump Gothic, or a
    /// larger body font as fallback), an optional muted subtitle on the same line, and a gold rule fading to the right.
    /// </summary>
    public static void GameHeader(string title, string? subtitle = null)
    {
        var s = Scale;
        var start = ImGui.GetCursorScreenPos();
        var titleReady = Fonts?.Ready(PrimeFont.Title) == true;
        using (Font(PrimeFont.Title))
        {
            if (!titleReady) ImGui.SetWindowFontScale(1.3f);
            ImGui.TextColored(PrimeColors.TextBright, title);
            if (!titleReady) ImGui.SetWindowFontScale(1f);
        }
        var titleMax = ImGui.GetItemRectMax();
        if (!string.IsNullOrEmpty(subtitle))
        {
            ImGui.SameLine(0, 10 * s);
            // sit the subtitle on the title's baseline
            var y = titleMax.Y - ImGui.GetTextLineHeight() - 1 * s;
            ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, y));
            ImGui.TextColored(PrimeColors.Muted, subtitle);
        }
        var w = ImGui.GetContentRegionMax().X - ImGui.GetWindowContentRegionMin().X;
        var y0 = Math.Max(titleMax.Y, ImGui.GetItemRectMax().Y) + 3 * s;
        FadeRule(new Vector2(start.X, y0), w, PrimeColors.Gold, 0.85f, 1.5f * s);
        ImGui.SetCursorScreenPos(new Vector2(start.X, y0 + 2 * s));
        ImGui.Dummy(new Vector2(0, 4 * s));
    }

    /// <summary>A gold section header with a thin rule fading out to the right (the game's in-window headings).</summary>
    public static void Section(string label, bool rule = true)
    {
        var s = Scale;
        ImGui.Dummy(new Vector2(0, 2 * s));
        // the rule ends at the current column or cell, not the window edge (inside a table it used to cross the columns)
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var header = Fonts?.Ready(PrimeFont.Bold) == true;
        using (Font(PrimeFont.Bold))
            ImGui.TextColored(PrimeColors.Gold, label);
        if (!rule) return;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var x = max.X + 8 * s;
        if (right - x > 16 * s)
            FadeRule(new Vector2(x, (min.Y + max.Y) / 2 + (header ? 1 : 0) * s), right - x, PrimeColors.Gold, 0.45f, 1f * s);
    }

    /// <summary>Muted secondary text, wrapped to the window by default.</summary>
    public static void Muted(string text, bool wrap = true)
    {
        if (!wrap) { ImGui.TextColored(PrimeColors.Muted, text); return; }
        ImGui.PushStyleColor(ImGuiCol.Text, PrimeColors.Muted);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    /// <summary>Wrapped text in a colour (warnings and notes that must not be cut).</summary>
    public static void Wrapped(string text, Vector4? color = null)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color ?? PrimeColors.Text);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    /// <summary>Small text (the Small game font, or 0.9 scale), muted by default.</summary>
    public static void Small(string text, Vector4? color = null)
    {
        var ready = Fonts?.Ready(PrimeFont.Small) == true;
        using (Font(PrimeFont.Small))
        {
            if (!ready) ImGui.SetWindowFontScale(0.9f);
            ImGui.TextColored(color ?? PrimeColors.Muted, text);
            if (!ready) ImGui.SetWindowFontScale(1f);
        }
    }

    /// <summary>The game's divider: a dark groove with a faint light edge under it, full content width.</summary>
    public static void Divider(float spacing = 4f)
    {
        var s = Scale;
        ImGui.Dummy(new Vector2(0, spacing * s * 0.5f));
        var p = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var dl = ImGui.GetWindowDrawList();
        dl.AddLine(p, p + new Vector2(w, 0), U32(PrimeColors.Groove), 1f);
        dl.AddLine(p + new Vector2(0, 1), p + new Vector2(w, 1), U32(PrimeColors.PanelBorder), 1f);
        ImGui.Dummy(new Vector2(w, 2 + spacing * s * 0.5f));
    }

    // ================================================================ chips, tiles, gauges

    /// <summary>A rounded label chip ("MSQ", "HQ") on the text line; follow with SameLine to put text after it.</summary>
    public static void Pill(string label, Vector4 bg, Vector4? fg = null, float scale = 0.82f)
    {
        var s = Scale;
        var lineH = ImGui.GetTextLineHeight();
        var ready = Fonts?.Ready(PrimeFont.Small) == true;
        Vector2 size;
        Vector2 top;
        using (Font(PrimeFont.Small))
        {
            if (!ready) ImGui.SetWindowFontScale(scale);
            var ts = ImGui.CalcTextSize(label);
            var pad = new Vector2(6, 1) * s;
            var pos = ImGui.GetCursorScreenPos();
            size = new Vector2(ts.X + pad.X * 2, ts.Y + pad.Y * 2);
            top = pos + new Vector2(0, (lineH - size.Y) / 2);
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(top, top + size, U32(bg), 4 * s);
            dl.AddRect(top, top + size, U32(PrimeColors.Shade(bg, -0.35f)), 4 * s, ImDrawFlags.None, 1f);
            dl.AddText(top + pad, U32(fg ?? PrimeColors.Ink), label);
            if (!ready) ImGui.SetWindowFontScale(1f);
        }
        ImGui.Dummy(new Vector2(size.X, lineH));
    }

    /// <summary>
    /// A compact card: small muted label over a bright value ("Profit / day" over "12,400"). Width 0 = fit the text.
    /// Lay several side by side with SameLine.
    /// </summary>
    public static void StatTile(string label, string value, Vector4? valueColor = null, float width = 0f)
    {
        var s = Scale;
        var pad = new Vector2(8, 5) * s;
        var smallReady = Fonts?.Ready(PrimeFont.Small) == true;

        Vector2 ls, vs;
        using (Font(PrimeFont.Small))
        {
            if (!smallReady) ImGui.SetWindowFontScale(0.85f);
            ls = ImGui.CalcTextSize(label);
            if (!smallReady) ImGui.SetWindowFontScale(1f);
        }
        using (Font(PrimeFont.Bold)) vs = ImGui.CalcTextSize(value);

        var size = new Vector2(Math.Max(width, Math.Max(ls.X, vs.X) + pad.X * 2), ls.Y + vs.Y + pad.Y * 2 + 1 * s);
        var pos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(pos, pos + size, U32(PrimeColors.PanelRaised), 5 * s);
        dl.AddRect(pos, pos + size, U32(PrimeColors.PanelBorder), 5 * s, ImDrawFlags.None, 1f);

        ImGui.SetCursorScreenPos(pos + pad);
        using (Font(PrimeFont.Small))
        {
            if (!smallReady) ImGui.SetWindowFontScale(0.85f);
            ImGui.TextColored(PrimeColors.Muted, label);
            if (!smallReady) ImGui.SetWindowFontScale(1f);
        }
        ImGui.SetCursorScreenPos(pos + new Vector2(pad.X, pad.Y + ls.Y + 1 * s));
        using (Font(PrimeFont.Bold))
            ImGui.TextColored(valueColor ?? PrimeColors.TextBright, value);
        ImGui.SetCursorScreenPos(pos);
        // an item a controller or keyboard can focus (Dummy can't), so hover tooltips after it work with the pad too
        // the id counts tiles per frame, so two tiles with the same label never share an id
        var frame = ImGui.GetFrameCount();
        if (frame != statFrame) { statFrame = frame; statIndex = 0; }
        ImGui.InvisibleButton("##stat_" + label + "_" + statIndex++, size);
    }

    private static int statFrame = -1, statIndex;

    /// <summary>The game's thin gauge: dark inset track, bronze rim, gradient fill. Width 0 = the rest of the line.</summary>
    public static void ProgressBar(float fraction, float width = 0f, GaugeKind kind = GaugeKind.Blue, float height = 0f)
    {
        var s = Scale;
        var w = width > 0 ? width : ImGui.GetContentRegionAvail().X;
        var h = (height > 0 ? height : GaugeHeight) * s;
        var lineH = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        var min = pos + new Vector2(0, (lineH - h) / 2);
        var max = min + new Vector2(w, h);
        var r = h / 2;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, max, U32(PrimeColors.Inset), r);
        var f = float.IsFinite(fraction) ? Math.Clamp(fraction, 0f, 1f) : 0f;
        if (f > 0)
        {
            var (from, to) = kind switch
            {
                GaugeKind.Orange => (PrimeColors.GaugeOrangeFrom, PrimeColors.GaugeOrangeTo),
                GaugeKind.Gold => (PrimeColors.GaugeGoldFrom, PrimeColors.GaugeGoldTo),
                GaugeKind.Green => (PrimeColors.GaugeGreenFrom, PrimeColors.GaugeGreenTo),
                _ => (PrimeColors.GaugeBlueFrom, PrimeColors.GaugeBlueTo),
            };
            var end = Vector4.Lerp(from, to, f);
            var inner0 = min + new Vector2(1, 1);
            var inner1 = new Vector2(min.X + 1 + (w - 2) * f, max.Y - 1);
            dl.AddRectFilledMultiColor(inner0, inner1, U32(from), U32(end), U32(end), U32(from));
            // a soft highlight on the upper half, like the game's glossy fill
            dl.AddRectFilled(inner0, new Vector2(inner1.X, (inner0.Y + inner1.Y) / 2), U32(new Vector4(1, 1, 1, 0.18f)));
        }
        dl.AddRect(min, max, U32(PrimeColors.Bronze), r, ImDrawFlags.None, 1f);
        ImGui.Dummy(new Vector2(w, lineH));
    }

    // ================================================================ buttons

    /// <summary>
    /// A game-styled button: dark face, light rim, gold rim on hover (and on controller focus, which ImGui reports as
    /// hover). Never smaller than the controller minimum. Width 0 = fit the label.
    /// </summary>
    public static bool Button(string label, ButtonKind kind = ButtonKind.Secondary, float width = 0f, bool disabled = false)
    {
        var s = Scale;
        var small = kind == ButtonKind.Small;
        var primary = kind == ButtonKind.Primary;
        int c = 0, v = 0;

        if (disabled) ImGui.BeginDisabled(true);
        if (small) { ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6, 2) * s); v++; }
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f); v++;
        if (primary)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, PrimeColors.Primary); c++;
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, PrimeColors.Shade(PrimeColors.Primary, 0.15f)); c++;
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, PrimeColors.Shade(PrimeColors.Primary, -0.2f)); c++;
            ImGui.PushStyleColor(ImGuiCol.Text, PrimeColors.TextBright); c++;
            ImGui.PushStyleColor(ImGuiCol.Border, PrimeColors.WithAlpha(PrimeColors.Gold, 0.55f)); c++;
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, PrimeColors.Button); c++;
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, PrimeColors.ButtonHovered); c++;
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, PrimeColors.ButtonActive); c++;
            ImGui.PushStyleColor(ImGuiCol.Border, PrimeColors.Rgb(0xFFFFFF, 0.22f)); c++;
        }

        var size = ButtonSize(label, kind, width);
        var pressed = ImGui.Button(label, size);
        var hovered = ImGui.IsItemHovered();
        ImGui.PopStyleColor(c);
        ImGui.PopStyleVar(v);
        if (disabled) ImGui.EndDisabled();

        if (hovered && !disabled)
        {
            var r = ImGui.GetStyle().FrameRounding;
            ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), U32(PrimeColors.GoldBright), r, ImDrawFlags.None, 1.5f * s);
        }
        return pressed && !disabled;
    }

    public static bool PrimaryButton(string label, float width = 0f, bool disabled = false) => Button(label, ButtonKind.Primary, width, disabled);
    public static bool SecondaryButton(string label, float width = 0f, bool disabled = false) => Button(label, ButtonKind.Secondary, width, disabled);
    public static bool SmallButton(string label, float width = 0f, bool disabled = false) => Button(label, ButtonKind.Small, width, disabled);

    /// <summary>The size <see cref="Button"/> will use (for AlignRight and rows of buttons).</summary>
    public static Vector2 ButtonSize(string label, ButtonKind kind = ButtonKind.Secondary, float width = 0f)
    {
        var s = Scale;
        var small = kind == ButtonKind.Small;
        var padX = (small ? 6 : ImGui.GetStyle().FramePadding.X / s) * s;
        var padY = (small ? 2 : ImGui.GetStyle().FramePadding.Y / s) * s;
        var ts = ImGui.CalcTextSize(VisibleLabel(label));
        var h = Math.Max(ts.Y + padY * 2, (small ? MinSmallHeight : MinButtonHeight) * s);
        var w = width > 0 ? width : Math.Max(ts.X + padX * 2, small ? h : MinButtonWidth * s);
        return new Vector2(w, h);
    }

    // ================================================================ tabs, tables, tooltips

    /// <summary>
    /// <c>ImGui.BeginTabItem</c> plus the game's amber glow under the selected tab. Call <c>ImGui.EndTabItem()</c> when
    /// it returns true, as usual.
    /// </summary>
    public static bool TabItem(string label, ImGuiTabItemFlags flags = ImGuiTabItemFlags.None)
    {
        var open = ImGui.BeginTabItem(label, flags);
        if (open) TabGlow();
        return open;
    }

    /// <summary>
    /// The closable variant of <see cref="TabItem(string, ImGuiTabItemFlags)"/> (the tab shows a close button; open turns
    /// false when it is clicked). Same amber glow under the selected tab; call <c>ImGui.EndTabItem()</c> when it returns true.
    /// </summary>
    public static bool TabItem(string label, ref bool open, ImGuiTabItemFlags flags = ImGuiTabItemFlags.None)
    {
        var selected = ImGui.BeginTabItem(label, ref open, flags);
        if (selected) TabGlow();
        return selected;
    }

    /// <summary>The amber underline and glow under the last item (the selected tab).</summary>
    private static void TabGlow()
    {
        var s = Scale;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var dl = ImGui.GetWindowDrawList();
        var inset = 4 * s;
        dl.AddRectFilled(new Vector2(min.X + inset, max.Y - 2 * s), new Vector2(max.X - inset, max.Y), U32(PrimeColors.Amber), 1 * s);
        dl.AddRectFilledMultiColor(new Vector2(min.X + inset, max.Y - 7 * s), new Vector2(max.X - inset, max.Y - 2 * s),
            U32(PrimeColors.WithAlpha(PrimeColors.Amber, 0f)), U32(PrimeColors.WithAlpha(PrimeColors.Amber, 0f)),
            U32(PrimeColors.WithAlpha(PrimeColors.Amber, 0.28f)), U32(PrimeColors.WithAlpha(PrimeColors.Amber, 0.28f)));
    }

    /// <summary><c>ImGui.TableHeadersRow()</c> with gold header text, like the game's list headers.</summary>
    public static void TableHeadersRow()
    {
        ImGui.PushStyleColor(ImGuiCol.Text, PrimeColors.Gold);
        ImGui.TableHeadersRow();
        ImGui.PopStyleColor();
    }

    /// <summary>A wrapped tooltip on the last item; shows on mouse hover and on controller / keyboard focus.</summary>
    public static void Tooltip(string text, float wrapEm = 22f)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        ImGui.PushStyleColor(ImGuiCol.PopupBg, PrimeColors.PanelPopup);
        ImGui.PushStyleColor(ImGuiCol.Border, PrimeColors.WithAlpha(PrimeColors.Bronze, 0.8f));
        ImGui.PushStyleColor(ImGuiCol.Text, PrimeColors.Text);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 6) * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * wrapEm);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(3);
    }

    /// <summary>
    /// Starts a game-styled tooltip for custom content (icons, several colours): <c>PanelPopup</c> background, bronze
    /// rim, cream text. Always pair with <see cref="EndTooltip"/> (also when nothing was drawn in between).
    /// </summary>
    public static void BeginTooltip()
    {
        ImGui.PushStyleColor(ImGuiCol.PopupBg, PrimeColors.PanelPopup);
        ImGui.PushStyleColor(ImGuiCol.Border, PrimeColors.WithAlpha(PrimeColors.Bronze, 0.8f));
        ImGui.PushStyleColor(ImGuiCol.Text, PrimeColors.Text);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 6) * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.BeginTooltip();
    }

    /// <summary>Ends what <see cref="BeginTooltip"/> started.</summary>
    public static void EndTooltip()
    {
        ImGui.EndTooltip();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(3);
    }

    /// <summary>A muted "(?)" that shows a tooltip; for settings that need a sentence of explanation.</summary>
    public static void Help(string text)
    {
        ImGui.SameLine();
        ImGui.TextColored(PrimeColors.Faint, "(?)");
        Tooltip(text);
    }

    // ================================================================ layout helpers

    /// <summary>Starts a block with a thin coloured bar on its left (notes, detours). End with <see cref="EndAccent"/>.</summary>
    public static void BeginAccent()
    {
        ImGui.Indent(9 * Scale);
        ImGui.BeginGroup();
    }

    public static void EndAccent(Vector4 color)
    {
        ImGui.EndGroup();
        var s = Scale;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var x = min.X - 8 * s;
        ImGui.GetWindowDrawList().AddRectFilled(new Vector2(x, min.Y), new Vector2(x + 2 * s, max.Y), U32(color), 1f);
        ImGui.Unindent(9 * s);
    }

    /// <summary>Moves the cursor so the next item(s) of the given width end at the right edge of the content area.</summary>
    public static void AlignRight(float width)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail > width) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - width);
    }

    /// <summary>The text cut with "..." to fit maxW at the current font (secondary text only: titles and warnings wrap).</summary>
    public static string Fit(string text, float maxW)
    {
        if (text.Length == 0 || ImGui.CalcTextSize(text).X <= maxW) return text;
        const string dots = "..."; // ASCII: the game font may not have the single-glyph ellipsis
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid].TrimEnd() + dots).X <= maxW) lo = mid;
            else hi = mid - 1;
        }
        return lo == 0 ? dots : text[..lo].TrimEnd() + dots;
    }

    /// <summary>The label without its "##id" part.</summary>
    public static string VisibleLabel(string label)
    {
        var i = label.IndexOf("##", StringComparison.Ordinal);
        return i < 0 ? label : label[..i];
    }

    /// <summary>A horizontal rule that fades from color (at alpha) on the left to transparent on the right.</summary>
    public static void FadeRule(Vector2 start, float width, Vector4 color, float alpha = 0.6f, float thickness = 1f)
    {
        if (width <= 0) return;
        var dl = ImGui.GetWindowDrawList();
        var a = U32(PrimeColors.WithAlpha(color, alpha));
        var b = U32(PrimeColors.WithAlpha(color, 0f));
        var end = start + new Vector2(width, Math.Max(1f, thickness));
        dl.AddRectFilledMultiColor(start, end, a, b, b, a);
    }
}
