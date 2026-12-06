// The confirm popup shown before a URL is opened. See docs/dev/DESIGN.md §7.4.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using PrimeChat.Contracts;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

/// <summary>
/// Modal "Open this link?" popup. The only path to IChatHost.OpenUrl: the player clicked a URL and then pressed
/// "Open in browser" here. Only http/https URLs with a host are offered (UrlDetector.IsSafeToOpen); the bridge
/// re-checks. Default focus is Cancel; Esc cancels.
/// </summary>
internal sealed class UrlConfirm
{
    private const string PopupId = "Open link?##pc_url";

    private readonly ChatUi ui;
    private string? url;
    private string host = "";
    private string unicodeHost = "";
    private bool international;
    private bool openRequested;

    public UrlConfirm(ChatUi ui) => this.ui = ui;

    public void Ask(string candidate)
    {
        // url = the normalised URL with the punycode host: exactly what will be opened, shown in full below.
        if (!UrlDetector.TryPrepare(candidate, out var normalised, out var ascii, out var uni))
        {
            ui.SetStatus("Only web links (http/https) can be opened.", StatusKind.Warning);
            return;
        }
        url = normalised;
        host = ascii;
        unicodeHost = uni;
        international = UrlDetector.IsInternational(ascii, uni);
        openRequested = true;
    }

    public void Draw()
    {
        if (openRequested)
        {
            openRequested = false;
            ImGui.OpenPopup(PopupId);
        }
        if (!ImGui.BeginPopupModal(PopupId, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings)) return;
        try
        {
            var u = url;
            if (u == null) { ImGui.CloseCurrentPopup(); return; }

            ImGui.TextUnformatted("Open this link in your browser?");
            using (ui.Host.PushFont(FontRole.Bold)) ImGui.TextUnformatted(host); // punycode: what the browser visits
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 30f);
            if (international)
                ImGui.TextColored(Theme.Warning, "This address uses international characters (in chat it looked like \"" + unicodeHost
                                                 + "\"). Lookalike letters can imitate a real site: check the address above.");
            ImGui.TextColored(Theme.Muted, u);
            ImGui.PopTextWrapPos();
            ImGui.Spacing();
            PrimeTheme.Muted("Links come from other players. Only open ones you trust.");
            ImGui.Spacing();

            if (PrimeTheme.SecondaryButton("Open in browser"))
            {
                if (UrlDetector.IsSafeToOpen(u)) ui.Host.OpenUrl(u);
                url = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (PrimeTheme.SecondaryButton("Copy"))
            {
                ImGui.SetClipboardText(u);
                ui.SetStatus("Link copied.", StatusKind.Info);
                url = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            var cancel = PrimeTheme.SecondaryButton("Cancel");
            ImGui.SetItemDefaultFocus();
            if (cancel || ImGui.IsKeyPressed(ImGuiKey.Escape) || (ui.PadMode && ui.PadBackPressed))
            {
                url = null;
                ImGui.CloseCurrentPopup();
            }
        }
        finally
        {
            ImGui.EndPopup();
        }
    }
}
