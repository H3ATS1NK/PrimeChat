// First-run style, recolour, and custom-icon onboarding wizard.
// Shown once on first launch (or v4 -> v5 upgrade), and reopenable anytime from Settings or "/pchat setup".
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

internal sealed class SetupWizardWindow : ConfigurationWindow
{

    private static readonly ChatIconId[] SampleIcons =
    {
        ChatIconId.ChParty,
        ChatIconId.MentorBattle,
        ChatIconId.Sprout,
        ChatIconId.Hq,
        ChatIconId.MapFlag,
        ChatIconId.ChLinkshell,
    };


    public SetupWizardWindow(ChatUi ui) : base(ui, "Welcome to Prime Chat###PrimeChatSetup")
    {
        Size = new Vector2(880, 610);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(680, 500), MaximumSize = new Vector2(2000, 1400) };
    }

    public override bool DrawConditions() => ui.Host.IsLoggedIn;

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
        ChatStyleControls.MenuStyle(ui);

        ChatStyleControls.Heading("Choose your chat layout");
        ChatStyleControls.ChooseLayout(ui);
        ImGui.Spacing();
        var availW = ImGui.GetContentRegionAvail().X;
        // 2. Presets + 2-Colour Picker + Custom Icons side by side
        var leftW = availW * 0.50f - 6f * sc;
        using (var childScope = ImRaii.Child("##wiz_left", new Vector2(leftW, 250f * sc), false, ImGuiWindowFlags.NavFlattened))
        {
            if (childScope.Success)
            {
                ChatStyleControls.Heading("Quick Colour Presets");
                var presets = ChatThemes.PresetsFor(s.Aesthetic, s.RpStyle);
                for (var i = 0; i < presets.Count; i++)
                {
                    var p = presets[i];
                    using var idScope = ImRaii.PushId(i);
                    var accV = ChatThemes.ToVec4(p.AccentRgba);
                    var surfV = ChatThemes.ToVec4(p.SurfaceRgba);
                    ImGui.ColorButton("##p", accV, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoAlpha, new Vector2(16 * sc, 16 * sc));
                    ImGui.SameLine(0, 3 * sc);
                    ImGui.ColorButton("##s", surfV, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoAlpha, new Vector2(16 * sc, 16 * sc));
                    ImGui.SameLine(0, 5 * sc);
                    if (ImGui.SmallButton(p.Name))
                    {
                        s.AccentColor = p.AccentRgba;
                        s.SurfaceColor = p.SurfaceRgba;
                        s.WindowOpacity = p.Opacity;
                        ui.Changed(false, layout: true);
                    }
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
                ChatStyleControls.Heading("Custom Chat Icons");
                var useIcons = s.UseCustomIcons;
                if (ImGui.Checkbox("Use custom chat icons", ref useIcons))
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
                    if (ImGui.SmallButton("+ Add Dedicated Roleplay Tab##wiz_rp"))
                        ui.AddRoleplayTab();
                }
            }
        }

        ImGui.SameLine(0, 12f * sc);

        // 3. Live Preview Pane
        using (var childScope2 = ImRaii.Child("##wiz_right", new Vector2(0, 250f * sc), false, ImGuiWindowFlags.NavFlattened))
        {
            if (childScope2.Success)
            {
                ChatStyleControls.Heading("Live Preview");
                ui.Theme.DrawMiniPreview(s, ImGui.GetContentRegionAvail().X, 200f * sc);
            }
        }

        ImGui.Separator();
        if (ImGui.Button("Apply & Start Chatting"))
        {
            s.SetupCompleted = true;
            ui.Changed(false, layout: true);
            IsOpen = false;
            ui.Open();
        }
        ImGui.SameLine();
        if (ImGui.Button("Keep Original Legacy Look"))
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
        if (ImGui.Button("Open Full Settings..."))
        {
            s.SetupCompleted = true;
            ui.Changed(false, layout: false);
            IsOpen = false;
            ui.OpenSettings();
        }
    }
}
