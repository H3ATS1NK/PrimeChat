using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PrimeChat.Core;

namespace PrimeChat.UI;

// Native controls inherit Dalamud colours unless the user opts into the chat palette.
internal static class ChatStyleControls
{
    private static readonly ChatAesthetic[] Layouts =
        [ChatAesthetic.AetherGlass, ChatAesthetic.Chronicle, ChatAesthetic.TomestoneHud, ChatAesthetic.Storybook, ChatAesthetic.Legacy];

    public static void MenuStyle(ChatUi ui)
    {
        bool useStyle = ui.Host.Settings.StyleSettingsLikeChat;
        if (ImGui.Checkbox("Use chat theme in settings and setup", ref useStyle))
        {
            ui.Host.Settings.StyleSettingsLikeChat = useStyle;
            ui.Changed(false, layout: false);
        }
        Tooltip("Off uses your Dalamud style. Type /pchat accessible to restore it without changing chat.");
    }

    public static void Heading(string text)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted(text);
        ImGui.Separator();
    }

    public static void ChooseLayout(ChatUi ui)
    {
        var s = ui.Host.Settings;
        using (var layout = ImRaii.Combo("Chat layout", ChatThemes.DisplayName(s.Aesthetic)))
        {
            if (layout.Success)
            {
                foreach (var option in Layouts)
                {
                    bool current = option == s.Aesthetic;
                    if (ImGui.Selectable(ChatThemes.DisplayName(option), current) && !current)
                    {
                        var preset = ChatThemes.DefaultPreset(option, s.RpStyle);
                        s.Aesthetic = option;
                        s.AccentColor = preset.AccentRgba;
                        s.SurfaceColor = preset.SurfaceRgba;
                        s.WindowOpacity = preset.Opacity;
                        ui.Changed(false, layout: true);
                    }
                    if (current) ImGui.SetItemDefaultFocus();
                }
            }
        }
        ImGui.TextWrapped(ChatThemes.Tagline(s.Aesthetic));
        if (s.Aesthetic != ChatAesthetic.Storybook) return;
        using (var mood = ImRaii.Combo("Roleplay mood", ChatThemes.DisplayName(s.RpStyle)))
        {
            if (mood.Success)
            {
                foreach (var option in System.Enum.GetValues<RpStyle>())
                {
                    bool current = s.RpStyle == option;
                    if (ImGui.Selectable(ChatThemes.DisplayName(option), current) && !current)
                    {
                        ChatThemes.ApplyRpStyle(s, option);
                        ui.Changed(false, layout: true);
                    }
                    if (current) ImGui.SetItemDefaultFocus();
                }
            }
        }
        ImGui.TextWrapped(ChatThemes.Tagline(s.RpStyle));
    }

    public static void Tooltip(string text)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        using var tip = ImRaii.Tooltip();
        using var wrap = ImRaii.TextWrapPos(ImGui.GetFontSize() * 26);
        ImGui.TextUnformatted(text);
    }
}
