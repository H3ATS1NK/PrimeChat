namespace PrimeChat.Core;

// Other plugins' links (the owner, 2026-12-11, of the "Not supported" list: "Can we fix this before launch?").

/// <summary>What came of handing a link to its plugin: no handler took it, it ran, or the handler took it and threw.</summary>
public enum PluginLinkResult : byte { NotTaken, Ran, Failed }

/// <summary>The words for another plugin's link (LinkKind.Plugin), for the tooltip and the status line.</summary>
public static class PluginLinks
{
    public static string Tip(string plugin) => "A link from " + plugin + ". Click: " + plugin + " acts on it.";

    public static string NoAnswer(string plugin) => plugin + " did not take this link; it may be off or reloaded since.";

    public static string Failed(string plugin) => plugin + " took this link but ran into an error; Dalamud's log (/xllog) has it.";
}
