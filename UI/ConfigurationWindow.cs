using System;
using Dalamud.Interface.Windowing;

namespace PrimeChat.UI;

internal abstract class ConfigurationWindow(ChatUi ui, string title) : Window(title)
{
    protected readonly ChatUi ui = ui;
    private IDisposable? windowStyle;

    public override void PreDraw()
    {
        var settings = ui.Host.Settings;
        ui.Theme.Sync(settings);
        if (!settings.StyleSettingsLikeChat) return;
        windowStyle = ui.Theme.Window(settings, Math.Max(0.95f, settings.WindowOpacity), isChatWindow: false);
    }

    public override void PostDraw()
    {
        // The user can change the setting during Draw.
        using var release = windowStyle;
        windowStyle = null;
    }
}
