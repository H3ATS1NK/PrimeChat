// 2026-12-20, round 3: editing the input box around auto-translate phrases. A phrase is one unit.
using PrimeChat.Core;
using Xunit;

public class AutoTranslateEditTests
{
    private const char O = SegmentBuilder.AutoTranslateOpen;
    private const char C = SegmentBuilder.AutoTranslateClose;
    private static readonly string Hello = CompletionIndex.FormatToken("Hello!");
    private static readonly string Pld = CompletionIndex.FormatToken("paladin");
    private static PendingAutoTranslate AtHello => new(Hello, 2, 201, "Hello!");
    private static PendingAutoTranslate AtPld => new(Pld, 50, 19, "paladin");

    private static (string Text, int Cursor) Edit(string before, string after, int cursor, params PendingAutoTranslate[] pending)
    {
        var c = cursor;
        var text = CompletionIndex.RepairEdit(before, after, pending, ref c);
        return (text, c);
    }

    [Fact]
    public void BackspaceOnTheClosingBracket_RemovesThePhrase()
    {
        var before = "hi " + Hello;
        var after = before.Substring(0, before.Length - 1);
        Assert.Equal(("hi ", 3), Edit(before, after, after.Length, AtHello));
    }

    [Fact]
    public void DeleteOnTheOpeningBracket_RemovesThePhrase()
    {
        var before = "hi " + Hello + " there";
        var after = "hi " + Hello.Substring(1) + " there";
        Assert.Equal(("hi  there", 3), Edit(before, after, 3, AtHello));
    }

    [Fact]
    public void BackspaceInTheMiddle_RemovesThePhrase()
    {
        var before = "a " + Hello + " b";
        var after = "a " + O + "Helo!" + C + " b"; // one 'l' deleted, cursor after "Hel"
        Assert.Equal(("a  b", 2), Edit(before, after, 6, AtHello));
    }

    [Fact]
    public void TypingInsideAPhrase_RemovesItAndKeepsWhatWasTyped()
    {
        var before = Hello;
        var after = O + "HelXlo!" + C;
        Assert.Equal(("X", 1), Edit(before, after, 5, AtHello));
    }

    [Fact]
    public void TypingNextToAPhrase_LeavesItAlone()
    {
        Assert.Equal((Hello + "x", Hello.Length + 1), Edit(Hello, Hello + "x", Hello.Length + 1, AtHello));
        Assert.Equal(("x" + Hello, 1), Edit(Hello, "x" + Hello, 1, AtHello));
        Assert.Equal((Hello + "x" + Pld, Hello.Length + 1), Edit(Hello + Pld, Hello + "x" + Pld, Hello.Length + 1, AtHello, AtPld));
    }

    [Fact]
    public void DeletingTheSpaceAfterAPhrase_LeavesItAlone()
    {
        Assert.Equal((Hello, Hello.Length), Edit(Hello + " ", Hello, Hello.Length, AtHello));
    }

    [Fact]
    public void OnlyTheBrokenPhraseGoes()
    {
        var before = Hello + " " + Pld + " " + Hello;
        // Backspace on the first phrase's closing bracket
        var after = Hello.Substring(0, Hello.Length - 1) + " " + Pld + " " + Hello;
        Assert.Equal((" " + Pld + " " + Hello, 0), Edit(before, after, Hello.Length - 1, AtHello, AtPld, AtHello));
        // Backspace on the last one's
        after = before.Substring(0, before.Length - 1);
        Assert.Equal((Hello + " " + Pld + " ", Hello.Length + Pld.Length + 2), Edit(before, after, after.Length, AtHello, AtPld, AtHello));
        // Backspace on the middle one's
        after = Hello + " " + Pld.Substring(0, Pld.Length - 1) + " " + Hello;
        Assert.Equal((Hello + "  " + Hello, Hello.Length + 1), Edit(before, after, Hello.Length + Pld.Length, AtHello, AtPld, AtHello));
    }

    [Fact]
    public void TwoEqualPhrasesSideBySide_OneGoes()
    {
        var before = Hello + Hello;
        var after = Hello + Hello.Substring(0, Hello.Length - 1);
        Assert.Equal((Hello, Hello.Length), Edit(before, after, after.Length, AtHello, AtHello));
        after = Hello.Substring(1) + Hello; // Delete at the very start
        Assert.Equal((Hello, 0), Edit(before, after, 0, AtHello, AtHello));
    }

    [Fact]
    public void ASelectionCoveringPartOfAPhrase_TakesAllOfIt()
    {
        var before = "one " + Hello + " two";
        // "e " + the phrase's first three chars selected and deleted
        var after = "on" + Hello.Substring(3) + " two";
        Assert.Equal(("on two", 2), Edit(before, after, 2, AtHello));
        // the same selection typed over with "X"
        after = "onX" + Hello.Substring(3) + " two";
        Assert.Equal(("onX two", 3), Edit(before, after, 3, AtHello));
    }

    [Fact]
    public void ASelectionCoveringPartsOfTwoPhrases_TakesBoth()
    {
        var before = Hello + " and " + Pld;
        var after = Hello.Substring(0, 3) + Pld.Substring(4);
        Assert.Equal(("", 0), Edit(before, after, 3, AtHello, AtPld));
    }

    [Fact]
    public void DeletingAWholePhraseOrEverything_ChangesNothingElse()
    {
        Assert.Equal(("a  b", 2), Edit("a " + Hello + " b", "a  b", 2, AtHello));
        Assert.Equal(("", 0), Edit("a " + Hello + " b", "", 0, AtHello));
    }

    [Fact]
    public void AnEditAwayFromEveryPhrase_ChangesNothing()
    {
        var before = "hello " + Hello + " world";
        Assert.Equal(("hllo " + Hello + " world", 1), Edit(before, "hllo " + Hello + " world", 1, AtHello));
        Assert.Equal(("hello " + Hello + " worl", before.Length - 1), Edit(before, "hello " + Hello + " worl", before.Length - 1, AtHello));
    }

    [Fact]
    public void NothingPending_OrALineReplacedAsAWhole_IsLeftAsItIs()
    {
        var c = 3;
        Assert.Equal(O + "He", CompletionIndex.RepairEdit(Hello, O + "He", null, ref c));
        Assert.Equal(O + "He", CompletionIndex.RepairEdit(Hello, O + "He", Array.Empty<PendingAutoTranslate>(), ref c));
        // nothing in common with the old line: nothing of a phrase is left to take out
        Assert.Equal(("something else", 14), Edit("x " + Hello, "something else", 14, AtHello));
        // a stale entry whose token is not in the box
        Assert.Equal(("ab", 2), Edit("abc", "ab", 2, AtHello));
    }

    [Fact]
    public void RepairedLine_SendsNoStrayBracket()
    {
        var before = "lf " + Pld + " " + Hello;
        var after = before.Substring(0, before.Length - 1);
        var (text, _) = Edit(before, after, after.Length, AtPld, AtHello);
        var pending = new List<PendingAutoTranslate> { AtPld, AtHello };
        CompletionIndex.Prune(text, pending);
        Assert.Single(pending);
        var line = OutgoingBuilder.Build(text, SendChannel.Party, null, null, pending);
        Assert.True(line.Ok);
        Assert.DoesNotContain(line.Parts, p => p.AutoTranslate == null && (p.Text.Contains(O) || p.Text.Contains(C)));
    }

    [Fact]
    public void Prune_KeepsAsManyAsTheTextHolds()
    {
        var pending = new List<PendingAutoTranslate> { AtHello, AtPld, AtHello };
        CompletionIndex.Prune(Hello + " " + Pld + " " + Hello, pending);
        Assert.Equal(3, pending.Count);

        CompletionIndex.Prune(Hello + " " + Pld, pending);
        Assert.Equal(new[] { Hello, Pld }, pending.Select(p => p.Token).ToArray());

        CompletionIndex.Prune("plain", pending);
        Assert.Empty(pending);

        CompletionIndex.Prune(null, pending);
        Assert.Empty(pending);
    }

    /// <summary>Random edits: the repaired box never holds a piece of a broken phrase, and never loses a typed character.</summary>
    [Fact]
    public void RandomEdits_NeverLeaveAHalfPhrase()
    {
        var rng = new Random(20261220);
        var words = new[] { "hi", "lf", "x", " ", "omw ", "!" };
        var phrases = new[] { AtHello, AtPld };
        for (var round = 0; round < 4000; round++)
        {
            var pending = new List<PendingAutoTranslate>();
            var sb = new System.Text.StringBuilder();
            for (var i = rng.Next(1, 6); i > 0; i--)
            {
                if (rng.Next(2) == 0) sb.Append(words[rng.Next(words.Length)]);
                else { var ph = phrases[rng.Next(2)]; sb.Append(ph.Token); pending.Add(ph); }
            }
            var before = sb.ToString();
            var a = rng.Next(before.Length + 1);
            var b = Math.Min(before.Length, a + rng.Next(4));
            var typed = rng.Next(3) == 0 ? "" : rng.Next(2) == 0 ? "Z" : "ZZ";
            if (a == b && typed.Length == 0) continue;
            var after = before.Substring(0, a) + typed + before.Substring(b);
            var cursor = a + typed.Length;
            var text = CompletionIndex.RepairEdit(before, after, pending, ref cursor);

            Assert.InRange(cursor, 0, text.Length);
            // every bracket left belongs to a whole phrase
            var rest = text.Replace(Hello, "").Replace(Pld, "");
            Assert.False(rest.Contains(O) || rest.Contains(C), $"half phrase left: before=[{before}] after=[{after}] got=[{text}]");
            // nothing typed was lost
            Assert.Equal(after.Count(ch => ch == 'Z'), text.Count(ch => ch == 'Z'));
            // text outside phrases that the edit did not touch is still there
            var keptPlain = (before.Substring(0, a) + before.Substring(b)).Replace(Hello, "").Replace(Pld, "");
            keptPlain = new string(keptPlain.Where(ch => ch != O && ch != C).ToArray());
            Assert.True(rest.Replace("Z", "").Length <= keptPlain.Length, "grew");
        }
    }

    private static string Src(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(path).ToArray()));
    }

    /// <summary>The input box repairs the buffer in ImGui's edit callback, against the text as it was before the edit.</summary>
    [Fact]
    public void InputBar_RepairsInTheEditCallback()
    {
        var src = Src("UI", "InputBar.cs");
        var edit = src.IndexOf("case ImGuiInputTextFlags.CallbackEdit:", StringComparison.Ordinal);
        var next = src.IndexOf("case ImGuiInputTextFlags.CallbackCompletion:", StringComparison.Ordinal);
        Assert.True(edit > 0 && next > edit);
        var body = src.Substring(edit, next - edit);
        Assert.Contains("CompletionIndex.RepairEdit(text, cur, pendingAt, ref cursorChars)", body);
        Assert.Contains("data.InsertChars(0, repaired)", body);
        Assert.Contains("CompletionIndex.Prune(text, pendingAt)", src);
    }
}
