// Pure. See docs/dev/DESIGN.md §4.8.
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace PrimeChat.Core;

public sealed class SearchQuery
{
    /// <summary>Text to find in PlainText (and in SenderDisplay when SearchSenderToo). Empty = match all (filters only).</summary>
    public string Text { get; init; } = "";
    public bool MatchCase { get; init; }
    public bool UseRegex { get; init; }
    public bool SearchSenderToo { get; init; } = true;
    /// <summary>Null or empty = all channels.</summary>
    public IReadOnlySet<ChatChannel>? Channels { get; init; }
    /// <summary>Case-insensitive substring of SenderDisplay; null/empty = anyone.</summary>
    public string? Sender { get; init; }
    /// <summary>Inclusive UTC bounds; null = open.</summary>
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public int MaxResults { get; init; } = 500;
}

/// <summary>A hit; MatchStart/MatchLength locate the first match in Message.PlainText (-1/0 when it matched only by sender or filters).</summary>
public readonly record struct SearchHit(ChatMessage Message, int MatchStart, int MatchLength);

public static class SearchEngine
{
    /// <summary>Regex match timeout for searches; a timeout on one message counts as "no match" for that message.</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>Upper bound for MaxResults (values &lt;= 0 mean the default 500).</summary>
    public const int ResultLimit = 100_000;

    /// <summary>Validates a query (regex compiles with a 100 ms match timeout). Error is a short human message.</summary>
    public static bool Validate(SearchQuery q, out string? error)
    {
        error = null;
        if (q == null) { error = "No query."; return false; }
        if (!q.UseRegex || string.IsNullOrEmpty(q.Text)) return true;
        if (TryCompile(q, out _)) return true;
        error = "Invalid regular expression.";
        try { _ = new Regex(q.Text, RegexOptions.CultureInvariant); }
        catch (ArgumentException ex) { error = "Invalid regular expression: " + ex.Message; }
        return false;
    }

    private static bool TryCompile(SearchQuery q, out Regex? regex)
    {
        regex = null;
        try
        {
            var opts = RegexOptions.CultureInvariant | (q.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
            regex = new Regex(q.Text, opts, RegexTimeout);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Searches 'source' in the order given (callers pass newest first) and stops at MaxResults or cancellation.
    /// Results are de-duplicated by (Time to the millisecond, Channel, SenderDisplay, PlainText) so the session copy
    /// and the history copy of the same line count once. Invalid query -> empty list. Never throws except
    /// OperationCanceledException when ct is cancelled.
    /// </summary>
    public static List<SearchHit> Run(IEnumerable<ChatMessage> source, SearchQuery q, CancellationToken ct)
    {
        var results = new List<SearchHit>();
        ct.ThrowIfCancellationRequested();
        if (source == null || q == null) return results;

        var text = q.Text ?? "";
        Regex? regex = null;
        if (q.UseRegex && text.Length > 0 && !TryCompile(q, out regex)) return results;
        var cmp = q.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var max = q.MaxResults <= 0 ? 500 : Math.Min(q.MaxResults, ResultLimit);
        var sender = string.IsNullOrWhiteSpace(q.Sender) ? null : q.Sender.Trim();
        var channels = q.Channels is { Count: > 0 } ? q.Channels : null;
        var seen = new HashSet<(long, ChatChannel, string, string)>();

        try
        {
            foreach (var m in source)
            {
                ct.ThrowIfCancellationRequested();
                if (m == null) continue;
                if (channels != null && !channels.Contains(m.Channel)) continue;
                if (q.From.HasValue && m.Time < q.From.Value) continue;
                if (q.To.HasValue && m.Time > q.To.Value) continue;
                if (sender != null && m.SenderDisplay.IndexOf(sender, StringComparison.OrdinalIgnoreCase) < 0) continue;

                int start = -1, length = 0;
                if (text.Length > 0)
                {
                    var plain = m.PlainText ?? "";
                    if (!Find(plain, text, regex, cmp, out start, out length))
                    {
                        start = -1; length = 0;
                        if (!q.SearchSenderToo || m.SenderName.Length == 0) continue;
                        if (!Find(m.SenderDisplay, text, regex, cmp, out _, out _)) continue;
                    }
                }

                if (!seen.Add((m.Time.ToUnixTimeMilliseconds(), m.Channel, m.SenderDisplay, m.PlainText ?? ""))) continue;
                results.Add(new SearchHit(m, start, length));
                if (results.Count >= max) break;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // A failing source (I/O) ends the search with what was found.
        }
        return results;
    }

    private static bool Find(string haystack, string needle, Regex? regex, StringComparison cmp, out int start, out int length)
    {
        start = -1; length = 0;
        if (regex != null)
        {
            try
            {
                var m = regex.Match(haystack);
                if (!m.Success) return false;
                start = m.Index; length = m.Length;
                return true;
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
        var at = haystack.IndexOf(needle, cmp);
        if (at < 0) return false;
        start = at; length = needle.Length;
        return true;
    }
}
