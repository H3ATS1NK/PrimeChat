// Pure. Which lines "mention" the player (highlight, optional sound).
using System;
using System.Collections.Generic;
using System.Text;

namespace PrimeChat.Core;

/// <summary>
/// Whole-word, case-insensitive mention matching: the player's first name, optionally the last name, and any extra
/// keywords (nicknames). Only player chat counts, and never the player's own lines. Immutable and thread-safe; build a
/// new one when the name or the settings change (<see cref="Key"/> tells whether two matchers are the same).
/// </summary>
public sealed class MentionMatcher
{
    public static readonly MentionMatcher None = new(Array.Empty<string>());

    private readonly string[] words;

    public MentionMatcher(IEnumerable<string>? words)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (words != null)
            foreach (var w in words)
            {
                var t = (w ?? "").Trim();
                if (t.Length >= 2 && seen.Add(t)) list.Add(t);
            }
        this.words = list.ToArray();
        var sb = new StringBuilder();
        foreach (var w in this.words) sb.Append(w.ToLowerInvariant()).Append('\u0001');
        Key = sb.ToString();
    }

    /// <summary>
    /// The matcher for a player ("First Last"): the first name when firstName, the last name when lastName, plus the
    /// keywords. An empty player name gives a keywords-only matcher.
    /// </summary>
    public static MentionMatcher For(string? localPlayerName, bool firstName, bool lastName, IEnumerable<string>? keywords)
    {
        var list = new List<string>();
        var name = (localPlayerName ?? "").Trim();
        if (name.Length > 0)
        {
            var sp = name.IndexOf(' ');
            var first = sp > 0 ? name.Substring(0, sp) : name;
            var last = sp > 0 ? name.Substring(sp + 1).Trim() : "";
            if (firstName) list.Add(first);
            if (lastName && last.Length > 0) list.Add(last);
        }
        if (keywords != null) list.AddRange(keywords);
        return list.Count == 0 ? None : new MentionMatcher(list);
    }

    /// <summary>Identity of the word list (lower-cased); equal keys match the same lines.</summary>
    public string Key { get; }

    public bool IsEmpty => words.Length == 0;

    /// <summary>True for another player's chat line containing one of the words as a whole word. Never throws.</summary>
    public bool Matches(ChatMessage? m)
    {
        if (m == null || words.Length == 0 || m.FromLocalPlayer || !Channels.IsPlayerChat(m.Channel)) return false;
        var text = m.PlainText ?? "";
        foreach (var w in words)
            if (ContainsWord(text, w)) return true;
        return false;
    }

    /// <summary>Case-insensitive, and the match must not touch a letter or digit on either side.</summary>
    public static bool ContainsWord(string text, string word)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word)) return false;
        var i = 0;
        while ((i = text.IndexOf(word, i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var before = i == 0 || !char.IsLetterOrDigit(text[i - 1]);
            var end = i + word.Length;
            var after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (before && after) return true;
            i++;
        }
        return false;
    }
}
