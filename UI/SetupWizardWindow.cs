// First-run style, recolour, and custom-icon onboarding wizard.
// Shown once on first launch (or v4 -> v5 upgrade), and reopenable anytime from Settings or "/pchat setup".
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

internal sealed class SetupWizardWindow : Window
{
    private static readonly ChatAesthetic[] Aesthetics =
    {
        ChatAesthetic.AetherGlass,
        ChatAesthetic.Chronicle,
        ChatAesthetic.TomestoneHud,
        ChatAesthetic.Storybook,
        ChatAesthetic.Legacy,
    };

    private static readonly ChatIconId[] SampleIcons =
    {
        ChatIconId.ChParty,
        ChatIconId.MentorBattle,
        ChatIconId.Sprout,
        ChatIconId.Hq,
        ChatIconId.MapFlag,
        ChatIconId.ChLinkshell,
    };

    private readonly ChatUi ui;
    private bool pushed;

    public SetupWizardWindow(ChatUi ui) : base("Welcome to Prime Chat###PrimeChatSetup")
    {
        this.ui = ui;
        Size = new Vector2(880, 610);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(680, 500), MaximumSize = new Vector2(2000, 1400) };
    }

    public override bool DrawConditions() => ui.Host.IsLoggedIn;

    public override void PreDraw()
    {
        try
        {
            var s = ui.Host.Settings;
            ui.Theme.PushWindow(s, Math.Max(0.95f, s.WindowOpacity), isChatWindow: false);
            pushed = true;
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "setup pre-draw");
        }
    }

    public override void PostDraw()
    {
        if (!pushed) return;
        pushed = false;
        try { ui.Theme.PopWindow(); }
        catch (Exception ex) { ui.ReportError(ex, "setup post-draw"); }
    }

    public override void OnClose()
    {
        var s = ui.Host.Settings;
        if (!s.SetupCompleted)
        {
            s.SetupCompleted = true;
            ui.Changed(false, layout: false);
        }
    }

    public override void Draw()
    {
        try
        {
            DrawInner();
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "setup wizard draw");
        }
    }

    private void DrawInner()
    {
        var s = ui.Host.Settings;
        var pal = ui.Theme.Palette;
        var sc = Theme.Scale;
        ChatIcons.SyncAtlases(ui.Host);

        using (PrimeTheme.Font(PrimeFont.Header))
            ImGui.TextColored(ui.Theme.AccentCol, "Choose Your Chat Aesthetic");
        ui.Theme.Muted("Pick a layout style, recolour it with two pickers or a preset, and toggle optional style-matched icons. You can change anything anytime in Settings.");
        ImGui.Spacing();

        // 1. Aesthetic Cards (5 across)
        var cardGap = 8f * sc;
        var availW = ImGui.GetContentRegionAvail().X;
        var cardW = Math.Max(118f, (availW - cardGap * 4) / 5f);
        var cardH = 104f * sc;
        var dl = ImGui.GetWindowDrawList();

        for (var i = 0; i < Aesthetics.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0, cardGap);
            var a = Aesthetics[i];
            var def = ChatThemes.DefaultPreset(a, s.RpStyle);
            var cPal = ChatThemes.Derive(a, a == s.Aesthetic ? s.AccentColor : def.AccentRgba, a == s.Aesthetic ? s.SurfaceColor : def.SurfaceRgba, def.Opacity);
            var selected = s.Aesthetic == a;
            var p0 = ImGui.GetCursorScreenPos();
            var p1 = p0 + new Vector2(cardW, cardH);

            ImGui.PushID((int)a);
            var clicked = ImGui.InvisibleButton("##aes", new Vector2(cardW, cardH));
            var hov = ImGui.IsItemHovered();
            ImGui.PopID();

            if (clicked)
            {
                s.Aesthetic = a;
                s.AccentColor = def.AccentRgba;
                s.SurfaceColor = def.SurfaceRgba;
                s.WindowOpacity = def.Opacity;
                ui.Changed(false, layout: true);
            }

            var bg = Theme.Pack(selected ? pal.AccentSoft : hov ? pal.BgHover : pal.BgInset);
            var rim = Theme.Pack(selected ? pal.Accent : hov ? pal.AccentBorder : pal.Border);
            dl.AddRectFilled(p0, p1, bg, 8f * sc);
            dl.AddRect(p0, p1, rim, 8f * sc, ImDrawFlags.None, selected ? 2f : 1f);

            // Mini layout thumbnail inside card
            var t0 = p0 + new Vector2(8f * sc, 8f * sc);
            var t1 = new Vector2(p1.X - 8f * sc, p0.Y + 54f * sc);
            var tr = a == ChatAesthetic.AetherGlass ? 6f * sc : 2f * sc;
            if (a == ChatAesthetic.TomestoneHud)
                ThemeEngine.ChamferRectFilled(dl, t0, t1, 5f * sc, Theme.Pack(cPal.BgSolid));
            else
                dl.AddRectFilled(t0, t1, Theme.Pack(cPal.BgSolid), tr);
            dl.AddRect(t0, t1, Theme.Pack(cPal.AccentBorder), tr);

            if (a == ChatAesthetic.TomestoneHud)
            {
                dl.AddRectFilled(t0 + new Vector2(2, 5 * sc), new Vector2(t0.X + 26 * sc, t1.Y - 5 * sc), Theme.Pack(cPal.BgRail));
                dl.AddRectFilled(t0 + new Vector2(3, 8 * sc), t0 + new Vector2(6 * sc, 16 * sc), Theme.Pack(cPal.Accent));
            }
            else if (a == ChatAesthetic.Storybook)
            {
                dl.AddRectFilled(t0, new Vector2(t0.X + 3.5f * sc, t1.Y), Theme.Pack(cPal.Accent), tr, ImDrawFlags.RoundCornersLeft);
                dl.AddLine(t0 + new Vector2(9 * sc, 10 * sc), new Vector2(t0.X + 46 * sc, t0.Y + 10 * sc), Theme.Pack(cPal.TextSecondary), 2f);
                dl.AddLine(t0 + new Vector2(50 * sc, 10 * sc), new Vector2(t1.X - 10 * sc, t0.Y + 10 * sc), Theme.Pack(cPal.Accent), 2f);
                dl.AddLine(t0 + new Vector2(9 * sc, 18 * sc), new Vector2(t1.X - 28 * sc, t0.Y + 18 * sc), Theme.Pack(cPal.TextMuted), 2f);
                dl.AddRectFilled(new Vector2(t0.X + 9 * sc, t1.Y - 12 * sc), new Vector2(t1.X - 6 * sc, t1.Y - 5 * sc), Theme.Pack(cPal.BgInset), 3f * sc);
            }
            else
            {
                dl.AddRectFilled(t0 + new Vector2(6 * sc, 6 * sc), t0 + new Vector2(36 * sc, 13 * sc), Theme.Pack(cPal.Accent), 3f * sc);
                dl.AddLine(t0 + new Vector2(6 * sc, 21 * sc), new Vector2(t1.X - 10 * sc, t0.Y + 21 * sc), Theme.Pack(cPal.TextSecondary), 2f);
                dl.AddLine(t0 + new Vector2(6 * sc, 28 * sc), new Vector2(t1.X - 24 * sc, t0.Y + 28 * sc), Theme.Pack(cPal.TextMuted), 2f);
                dl.AddRectFilled(new Vector2(t0.X + 6 * sc, t1.Y - 12 * sc), new Vector2(t1.X - 6 * sc, t1.Y - 5 * sc), Theme.Pack(cPal.BgInset), 3f * sc);
            }

            var name = ChatThemes.DisplayName(a);
            dl.AddText(new Vector2(p0.X + 8f * sc, p0.Y + 60f * sc), Theme.Pack(selected ? pal.Accent : pal.TextPrimary), name);
            var badge = a == ChatAesthetic.AetherGlass ? "Recommended"
                : a == ChatAesthetic.Storybook ? "For Roleplay"
                : a == ChatAesthetic.Legacy ? "Original"
                : "New Style";
            dl.AddText(new Vector2(p0.X + 8f * sc, p0.Y + 78f * sc), Theme.Pack(pal.TextMuted), badge);
        }

        ImGui.Spacing();
        ui.Theme.Muted(ChatThemes.Tagline(s.Aesthetic));
        if (s.Aesthetic == ChatAesthetic.Storybook)
        {
            ImGui.Spacing();
            ui.Theme.Muted("RP Mood:");
            var moods = new[] { RpStyle.Casual, RpStyle.Formal, RpStyle.Romantic };
            for (var i = 0; i < moods.Length; i++)
            {
                ImGui.SameLine(0, 6f * sc);
                var m = moods[i];
                var mAct = s.RpStyle == m;
                if (mAct) ImGui.PushStyleColor(ImGuiCol.Button, pal.AccentMed);
                if (ui.Theme.SmallButton(ChatThemes.DisplayName(m) + "##wiz_mood_" + (int)m))
                {
                    ChatThemes.ApplyRpStyle(s, m);
                    ui.Changed(false, layout: true);
                }
                if (mAct) ImGui.PopStyleColor();
            }
        }
        ImGui.Spacing();

        // 2. Presets + 2-Colour Picker + Custom Icons side by side
        var leftW = availW * 0.50f - 6f * sc;
        if (ImGui.BeginChild("##wiz_left", new Vector2(leftW, 250f * sc), false, ImGuiWindowFlags.NavFlattened))
        {
            ui.Theme.Section("Quick Colour Presets");
            var presets = ChatThemes.PresetsFor(s.Aesthetic, s.RpStyle);
            for (var i = 0; i < presets.Count; i++)
            {
                var p = presets[i];
                if (i > 0 && i % 2 != 0) ImGui.SameLine();
                ImGui.PushID(i);
                var accV = ChatThemes.ToVec4(p.AccentRgba);
                var surfV = ChatThemes.ToVec4(p.SurfaceRgba);
                ImGui.ColorButton("##p", accV, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoAlpha, new Vector2(16 * sc, 16 * sc));
                ImGui.SameLine(0, 3 * sc);
                ImGui.ColorButton("##s", surfV, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoAlpha, new Vector2(16 * sc, 16 * sc));
                ImGui.SameLine(0, 5 * sc);
                if (ui.Theme.SmallButton(p.Name))
                {
                    s.AccentColor = p.AccentRgba;
                    s.SurfaceColor = p.SurfaceRgba;
                    s.WindowOpacity = p.Opacity;
                    ui.Changed(false, layout: true);
                }
                ImGui.PopID();
            }

            ImGui.Spacing();
            var acc = ChatThemes.ToVec4(s.AccentColor);
            var acc3 = new Vector3(acc.X, acc.Y, acc.Z);
            ImGui.SetNextItemWidth(160f * sc);
            if (ImGui.ColorEdit3("Accent colour##wiz_acc", ref acc3, ImGuiColorEditFlags.NoInputs))
            {
                s.AccentColor = ChatThemes.ToRgba(new Vector4(acc3, 1f), 1f);
                ui.Changed(false, layout: true);
            }
            ImGui.SameLine(0, 12f * sc);
            var surf = ChatThemes.ToVec4(s.SurfaceColor);
            var surf3 = new Vector3(surf.X, surf.Y, surf.Z);
            ImGui.SetNextItemWidth(160f * sc);
            if (ImGui.ColorEdit3("Surface tint##wiz_surf", ref surf3, ImGuiColorEditFlags.NoInputs))
            {
                s.SurfaceColor = ChatThemes.ToRgba(new Vector4(surf3, 1f), 1f);
                ui.Changed(false, layout: true);
            }

            var op = s.WindowOpacity;
            ImGui.SetNextItemWidth(160f * sc);
            if (ImGui.SliderFloat("Opacity##wiz_op", ref op, 0.25f, 1f, "%.2f")) s.WindowOpacity = Math.Clamp(op, 0.2f, 1f);
            if (ImGui.IsItemDeactivatedAfterEdit()) ui.Changed(false, layout: false);

            ImGui.Spacing();
            ui.Theme.Section("Custom Chat Icons");
            var useIcons = s.UseCustomIcons;
            if (ImGui.Checkbox("Replace game default icons with style-matched icons", ref useIcons))
            {
                s.UseCustomIcons = useIcons;
                ui.Changed(false, layout: true);
            }
            var pack = ChatThemes.ResolveIconPack(s.IconPack, s.Aesthetic, s.UseCustomIcons);
            var rowP = ImGui.GetCursorScreenPos();
            var rdl = ImGui.GetWindowDrawList();
            for (var k = 0; k < SampleIcons.Length; k++)
            {
                var ic = SampleIcons[k];
                var col = ChatIcons.DefaultSemanticColor(ic, pal.IsLight, Theme.Pack(pal.Accent));
                ChatIcons.Draw(rdl, ic, pack, rowP + new Vector2(k * 24f * sc, 2f * sc), 18f * sc, col);
            }
            ImGui.Dummy(new Vector2(SampleIcons.Length * 24f * sc, 24f * sc));
            if (s.Aesthetic == ChatAesthetic.Storybook)
            {
                ImGui.Spacing();
                if (ui.Theme.SmallButton("+ Add Dedicated Roleplay Tab##wiz_rp"))
                    ui.AddRoleplayTab();
            }
        }
        ImGui.EndChild();

        ImGui.SameLine(0, 12f * sc);

        // 3. Live Preview Pane
        if (ImGui.BeginChild("##wiz_right", new Vector2(0, 250f * sc), false, ImGuiWindowFlags.NavFlattened))
        {
            ui.Theme.Section("Live Preview");
            ui.Theme.DrawMiniPreview(s, ImGui.GetContentRegionAvail().X, 200f * sc);
        }
        ImGui.EndChild();

        ui.Theme.Divider(4f);
        if (ui.Theme.PrimaryButton("Apply & Start Chatting"))
        {
            s.SetupCompleted = true;
            ui.Changed(false, layout: true);
            IsOpen = false;
            ui.Open();
        }
        ImGui.SameLine();
        if (ui.Theme.SecondaryButton("Keep Original Legacy Look"))
        {
            var leg = ChatThemes.DefaultPreset(ChatAesthetic.Legacy);
            s.Aesthetic = ChatAesthetic.Legacy;
            s.AccentColor = leg.AccentRgba;
            s.SurfaceColor = leg.SurfaceRgba;
            s.WindowOpacity = leg.Opacity;
            s.UseCustomIcons = false;
            s.SetupCompleted = true;
            ui.Changed(false, layout: true);
            IsOpen = false;
            ui.Open();
        }
        ImGui.SameLine();
        if (ui.Theme.SecondaryButton("Open Full Settings..."))
        {
            s.SetupCompleted = true;
            ui.Changed(false, layout: false);
            IsOpen = false;
            ui.OpenSettings();
        }
    }
}
