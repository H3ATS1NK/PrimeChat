namespace PrimeChat.Core;

/// <summary>
/// The words for another plugin's link (LinkKind.Plugin), for the tooltip and the status line. The owner,
/// 2026-12-11, of the "Not supported" list: "Can we fix this before launch?"
/// </summary>
public static class PluginLinks
{
    public static string Tip(string plugin) => "A link from " + plugin + ". Click: " + plugin + " acts on it.";

    public static string NoAnswer(string plugin) => plugin + " did not take this link; it may be off or reloaded since.";
}
