namespace PrimeChat.Core;

/// <summary>
/// Release switches (0.2.0). Parts that are not in a public build stay in the source but cannot be reached. Read-only
/// fields, not settings: no config file can turn them on.
/// </summary>
public static class ReleaseGates
{
    /// <summary>The local link (a named pipe) used by the companion app and the WPF window. Off: Prime Chat never opens it,
    /// so no other program can hand it a line to send.</summary>
    public static readonly bool CompanionLink = false;

    /// <summary>The WPF chat window (/pchat popout wpf). It needs <see cref="CompanionLink"/>; never opened in game yet.</summary>
    public static readonly bool WpfWindow = false;

    /// <summary>Developer diagnostics (diag.txt, diag.prev.txt, the stall monitor and its garbage-collection listener) run only
    /// when this empty file exists in the plugin's config folder at load: %APPDATA%\XIVLauncher\pluginConfigs\PrimeChat\diag.on.
    /// Off for players; a developer creates the file, then reloads the plugin or restarts the game.</summary>
    public const string DiagnosticsSwitchFile = "diag.on";
}
