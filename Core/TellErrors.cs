// Pure. Failed-tell error notices routed into the active Tell tab (2026-12-12).
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>
/// Matches the game's failed-tell error lines (read from LogMessage in the client's language by Game/TellErrorSheet,
/// with English fallbacks) so a failed tell notice appears in that person's Tell tab as well as Sys/General. Never throws.
/// </summary>
public sealed class TellErrorTemplates
{
    /// <summary>LogMessage rows the game prints when a /tell fails.</summary>
    public static readonly uint[] LogMessageIds =
    {
        49, 50, 51, 55, 690, 691, 1642, 3832, 3872, 3873, 3874, 7486, 9743,
    };

    private static readonly string[] EnglishFallbacks =
    {
        "Unable to send tell",
        "Unable to send /tell",
        "could not be sent",
        "Unable to find PC",
        "could not receive /tell",
        "/tell unavailable",
        "Unable to reply to /tells",
    };

    private readonly string[][] rows;

    private TellErrorTemplates(string[][] rows) => this.rows = rows;

    public static TellErrorTemplates Empty { get; } = new(Array.Empty<string[]>());

    /// <summary>Builds from extracted literal runs per LogMessage row (ignoring empty/whitespace runs).</summary>
    public static TellErrorTemplates From(IEnumerable<IReadOnlyList<string>>? templateRuns)
    {
        if (templateRuns == null) return Empty;
        var list = new List<string[]>();
        foreach (var runs in templateRuns)
        {
            if (runs == null) continue;
            var cleaned = new List<string>(runs.Count);
            foreach (var r in runs)
            {
                var trimmed = (r ?? "").Trim();
                if (trimmed.Length >= 3) cleaned.Add(trimmed);
            }
            if (cleaned.Count > 0) list.Add(cleaned.ToArray());
        }
        return list.Count == 0 ? Empty : new TellErrorTemplates(list.ToArray());
    }

    /// <summary>Extracts "First Last[@World]" if <paramref name="previewText"/> is an outgoing /t or /tell message.</summary>
    public static string? ExtractTargetFromOutgoing(string? previewText)
    {
        if (string.IsNullOrWhiteSpace(previewText)) return null;
        var t = previewText.TrimStart();
        var sp1 = t.IndexOf(' ');
        if (sp1 <= 0) return null;
        var cmd = t.Substring(0, sp1);
        if (!string.Equals(cmd, "/t", StringComparison.OrdinalIgnoreCase) && !string.Equals(cmd, "/tell", StringComparison.OrdinalIgnoreCase))
            return null;
        var rest = t.Substring(sp1 + 1).TrimStart();
        var parts = rest.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return null; // needs First, Last, and a message
        var target = parts[0] + " " + parts[1];
        return TellTarget.TryParse(target, out _, out _) ? target : null;
    }

    /// <summary>True when <paramref name="plainText"/> matches one of the loaded templates or English fallbacks.</summary>
    public bool Matches(string? plainText)
    {
        if (string.IsNullOrWhiteSpace(plainText)) return false;
        for (var i = 0; i < rows.Length; i++)
        {
            if (MatchesRuns(plainText, rows[i])) return true;
        }
        for (var i = 0; i < EnglishFallbacks.Length; i++)
        {
            if (plainText.IndexOf(EnglishFallbacks[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }

    private static bool MatchesRuns(string text, string[] runs)
    {
        var pos = 0;
        for (var i = 0; i < runs.Length; i++)
        {
            var idx = text.IndexOf(runs[i], pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            pos = idx + runs[i].Length;
        }
        return true;
    }
}
