using System.Collections.Generic;
using PrimeChat.Core;
using Xunit;

public class AutoTranslateTests
{
    [Fact]
    public void SegmentBuilder_AutoTranslate_GreenOpenAndRedClose()
    {
        var b = new SegmentBuilder();
        b.Text("Hi ");
        b.AutoTranslate("Hello!");
        b.Text(" there");
        var segs = b.Build();

        Assert.Equal(5, segs.Count);
        Assert.Equal("Hi ", segs[0].Text);
        Assert.Null(segs[0].Color);
        Assert.Equal(SegmentBuilder.AutoTranslateOpen.ToString(), segs[1].Text);
        Assert.Equal(SegmentBuilder.AutoTranslateOpenColor, segs[1].Color);
        Assert.Equal("Hello!", segs[2].Text);
        Assert.Null(segs[2].Color);
        Assert.Equal(SegmentBuilder.AutoTranslateClose.ToString(), segs[3].Text);
        Assert.Equal(SegmentBuilder.AutoTranslateCloseColor, segs[3].Color);
        Assert.Equal(" there", segs[4].Text);
        Assert.Null(segs[4].Color);
    }

    [Fact]
    public void SegmentBuilder_AutoTranslate_DoesNotDoubleBrackets()
    {
        var b = new SegmentBuilder();
        b.AutoTranslate(SegmentBuilder.AutoTranslateOpen + "Good game!" + SegmentBuilder.AutoTranslateClose);
        var segs = b.Build();

        Assert.Equal(3, segs.Count);
        Assert.Equal("Good game!", segs[1].Text);
        Assert.Equal(SegmentBuilder.AutoTranslateOpen + "Good game!" + SegmentBuilder.AutoTranslateClose, new ChatMessage { Segments = segs }.PlainText);
    }

    [Fact]
    public void CompletionIndex_RanksExactPrefixContains()
    {
        var idx = new CompletionIndex(new[]
        {
            new CompletionEntry(1, 1, "Say hello", "Greetings"),
            new CompletionEntry(1, 2, "Hello!", "Greetings"),
            new CompletionEntry(1, 3, "Hello", "Greetings"),
        });
        var results = new List<CompletionEntry>();
        idx.Search("hello", results, 10);

        Assert.Equal(new[] { "Hello", "Hello!", "Say hello" }, new[] { results[0].Text, results[1].Text, results[2].Text });
    }

    [Fact]
    public void CompletionIndex_ExtractWordBeforeCursor()
    {
        var (s1, l1, w1) = CompletionIndex.ExtractWord("hi hel", 6);
        Assert.Equal((3, 3, "hel"), (s1, l1, w1));

        var (s2, l2, w2) = CompletionIndex.ExtractWord("hi " + SegmentBuilder.AutoTranslateClose + "thx", 7);
        Assert.Equal((4, 3, "thx"), (s2, l2, w2));
    }

    [Fact]
    public void OutgoingBuilder_ClaimsAutoTranslateToken()
    {
        var token = CompletionIndex.FormatToken("Hello!");
        var at = new PendingAutoTranslate(token, 1, 10, "Hello!");
        var line = OutgoingBuilder.Build("hi " + token + " friend", SendChannel.Say, null, null, new[] { at });

        Assert.True(line.Ok);
        Assert.True(line.HasPayloads);
        Assert.False(line.HasItemLinks);
        Assert.Equal(3, line.Parts.Count);
        Assert.Equal("/s hi ", line.Parts[0].Text);
        Assert.Same(at, line.Parts[1].AutoTranslate);
        Assert.Equal(" friend", line.Parts[2].Text);
    }

    [Fact]
    public void OutgoingBuilder_AutoTranslateCountsTowardByteLimit()
    {
        var token = CompletionIndex.FormatToken("X");
        var at = new PendingAutoTranslate(token, 1, 1, "X");
        var filler = new string('a', 500 - 3 - OutgoingBuilder.AutoTranslateByteCost - 1);
        var ok = OutgoingBuilder.Build(filler + " " + token, SendChannel.Say, null, null, new[] { at });
        Assert.True(ok.Ok);
        Assert.Equal(500, OutgoingBuilder.ByteCount(ok));

        var tooLong = OutgoingBuilder.Build(filler + "a " + token, SendChannel.Say, null, null, new[] { at });
        Assert.Equal(SendRejectReason.TooLong, tooLong.Reject);
    }

    // ---- 2026-12-20: "translate is broken" ----

    private static string Src(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(path).ToArray()));
    }

    /// <summary>
    /// The cause: the phrase the game shows for (group, key) is the Completion row whose ROW ID is key. The sheet's Key
    /// column is the order inside the category ("Please use the auto-translate function." is row 101, Key 1), so
    /// sending it named another phrase or none.
    /// </summary>
    [Fact]
    public void CompletionSheet_SendsTheRowIdNotTheSortKey()
    {
        var src = Src("Game", "CompletionSheet.cs");
        Assert.Contains("new CompletionEntry(group, row.RowId, text, title)", src);
        Assert.DoesNotContain("new CompletionEntry(row.Group, row.Key", src);
    }

    [Fact]
    public void CompletionLookup_PlainRowsAndHeadingsAreNotTables()
    {
        Assert.Null(CompletionLookup.Parse(null));
        Assert.Null(CompletionLookup.Parse(""));
        Assert.Null(CompletionLookup.Parse(" @ "));
        Assert.Null(CompletionLookup.Parse("[1-2]"));
        Assert.Null(CompletionLookup.Parse("not a sheet!"));
    }

    [Fact]
    public void CompletionLookup_ReadsSheetColumnsAndRanges()
    {
        var jobs = CompletionLookup.Parse("ClassJob[1-43]")!;
        Assert.Equal("ClassJob", jobs.Sheet);
        Assert.Equal(new[] { 0 }, jobs.Columns);
        Assert.Equal(new[] { (1u, 43u) }, jobs.Ranges);
        Assert.False(jobs.AllRows);

        var race = CompletionLookup.Parse("Race")!;
        Assert.Equal("Race", race.Sheet);
        Assert.True(race.AllRows);
        Assert.Equal(new[] { 0 }, race.Columns);

        var cmds = CompletionLookup.Parse("TextCommand[col-8,col-5,1-31,33-271, 729-733]")!;
        Assert.Equal(new[] { 8, 5 }, cmds.Columns);
        Assert.Equal(new[] { (1u, 31u), (33u, 271u), (729u, 733u) }, cmds.Ranges);

        var minions = CompletionLookup.Parse("Companion[noun,1-67,71-152, 587-591, 593-593]")!;
        Assert.Equal(new[] { 0 }, minions.Columns);
        Assert.Equal(new[] { (1u, 67u), (71u, 152u), (587u, 591u), (593u, 593u) }, minions.Ranges);

        var pets = CompletionLookup.Parse("Pet[0,1-2,6-8]")!;
        Assert.Equal(new[] { (0u, 0u), (1u, 2u), (6u, 8u) }, pets.Ranges);

        var egi = CompletionLookup.Parse("PetMirage[col-2]")!;
        Assert.Equal(new[] { 2 }, egi.Columns);
        Assert.True(egi.AllRows);
    }

    [Fact]
    public void CompletionLookup_DropsMalformedRanges()
    {
        foreach (var rule in new[] { "Action[9-1,5-x,0-4000000000,7-7", "Action[9-1]", "Action[5-x]",
                     "Action[unknown]", "Action[col-?]", "Action[]", "Action[0-4000000000,7-7]" })
            Assert.Null(CompletionLookup.Parse(rule));
    }

    [Fact]
    public void CompletionIndex_GroupName_DropsTheFullStopAndBrackets()
    {
        Assert.Equal("Greetings", CompletionIndex.GroupName("Greetings.", "\u3010Greetings\u3011"));
        Assert.Equal("Mounts", CompletionIndex.GroupName("Mounts", "\u3010Mounts\u3011"));
        Assert.Equal("Duty", CompletionIndex.GroupName("-", "\u3010Duty\u3011"));
        Assert.Equal("", CompletionIndex.GroupName(null, null));
    }

    [Fact]
    public void CompletionIndex_FindIsExact()
    {
        var idx = new CompletionIndex(new[]
        {
            new CompletionEntry(2, 201, "Hello!", "Greetings"),
            new CompletionEntry(50, 19, "Paladin", "Classes & Jobs"),
        });
        Assert.Equal(19u, idx.Find("Paladin")!.Key);
        Assert.Null(idx.Find("paladin"));
        Assert.Null(idx.Find("Hello"));
        Assert.Null(idx.Find(null));
    }

    [Fact]
    public void Reclaim_FindsPhrasesFromHistoryAndLeavesCoveredOnes()
    {
        var idx = new CompletionIndex(new[]
        {
            new CompletionEntry(2, 201, "Hello!", "Greetings"),
            new CompletionEntry(50, 19, "Paladin", "Classes & Jobs"),
        });
        var hello = CompletionIndex.FormatToken("Hello!");
        var pld = CompletionIndex.FormatToken("Paladin");
        var fake = CompletionIndex.FormatToken("not a phrase");

        // nothing pending (a line recalled from history): both real phrases come back, the made-up one stays text
        var found = CompletionIndex.Reclaim(hello + " lf " + pld + " " + fake, null, idx.Find);
        Assert.Equal(2, found.Count);
        Assert.Equal((2u, 201u, hello), (found[0].Group, found[0].Key, found[0].Token));
        Assert.Equal((50u, 19u, pld), (found[1].Group, found[1].Key, found[1].Token));

        // one Hello! already pending: only the second Hello! and the job are added
        var pending = new[] { new PendingAutoTranslate(hello, 2, 201, "Hello!") };
        found = CompletionIndex.Reclaim(hello + " " + hello + " " + pld, pending, idx.Find);
        Assert.Equal(new[] { hello, pld }, found.Select(f => f.Token).ToArray());

        // and the reclaimed line goes out as payloads
        var all = pending.Concat(found).ToList();
        var line = OutgoingBuilder.Build(hello + " " + hello + " " + pld, SendChannel.Party, null, null, all);
        Assert.Equal(3, line.Parts.Count(p => p.AutoTranslate != null));
    }

    [Fact]
    public void Reclaim_HandlesStrayBrackets()
    {
        var idx = new CompletionIndex(new[] { new CompletionEntry(2, 201, "Hello!", "Greetings") });
        var open = SegmentBuilder.AutoTranslateOpen.ToString();
        var close = SegmentBuilder.AutoTranslateClose.ToString();
        Assert.Empty(CompletionIndex.Reclaim(open + "Hello!", null, idx.Find));
        Assert.Empty(CompletionIndex.Reclaim(close + "Hello!" + open, null, idx.Find));
        Assert.Single(CompletionIndex.Reclaim(open + " x " + open + "Hello!" + close, null, idx.Find));
        Assert.Empty(CompletionIndex.Reclaim("", null, idx.Find));
    }

    /// <summary>Dalamud gives a received phrase as "open, space, text, space, close": the spaces are not shown.</summary>
    [Fact]
    public void SegmentBuilder_AutoTranslate_DropsDalamudsPaddingSpaces()
    {
        var b = new SegmentBuilder();
        b.AutoTranslate(SegmentBuilder.AutoTranslateOpen + " Good game! " + SegmentBuilder.AutoTranslateClose);
        Assert.Equal(SegmentBuilder.AutoTranslateOpen + "Good game!" + SegmentBuilder.AutoTranslateClose,
            new ChatMessage { Segments = b.Build() }.PlainText);
    }

    [Fact]
    public void InputBar_ReclaimsPhrasesBeforeSending()
    {
        var src = Src("UI", "InputBar.cs");
        var reclaim = src.IndexOf("CompletionIndex.Reclaim(typed, pendingAt, host.FindCompletion)", StringComparison.Ordinal);
        var prepare = src.IndexOf("OutgoingBuilder.Prepare(route.Text, route.Channel, route.Target, pending, host.KnownWorld, host.LocalWorldName, pendingAt)", StringComparison.Ordinal);
        Assert.True(reclaim > 0 && prepare > reclaim);
    }

    // ---- round 2 ----

    [Fact]
    public void CompletionIndex_SearchInsideOneCategory()
    {
        var idx = new CompletionIndex(new[]
        {
            new CompletionEntry(2, 201, "Hello!", "Greetings"),
            new CompletionEntry(50, 19, "paladin", "Classes & Jobs"),
            new CompletionEntry(50, 20, "monk", "Classes & Jobs"),
            new CompletionEntry(56, 7, "Paladin Stance", "Actions"),
        });
        var r = new List<CompletionEntry>();

        idx.Search("pal", r, 10);
        Assert.Equal(new[] { 19u, 7u }, r.Select(e => e.Key).ToArray());

        idx.Search("pal", r, 10, 50);
        Assert.Equal(new[] { 19u }, r.Select(e => e.Key).ToArray());

        idx.Search("", r, 10, 50);
        Assert.Equal(new[] { 19u, 20u }, r.Select(e => e.Key).ToArray());

        idx.Search("pal", r, 10, 2);
        Assert.Empty(r);

        idx.Search("o", r, 1, 50); // the cap counts matches in the category, not entries walked
        Assert.Single(r);
        Assert.Equal(20u, r[0].Key);
    }

    [Fact]
    public void Picker_SearchesInsideTheOpenCategoryAndKeepsTheSelectionInView()
    {
        var src = Src("UI", "InputBar.cs");
        Assert.Contains("ui.Host.SearchCompletions(compQuery, compResults, 200, grp)", src);
        Assert.DoesNotContain("if (!string.IsNullOrWhiteSpace(compQuery)) compGroup = null;", src); // typing no longer leaves the category
        Assert.Contains("ImGui.SetScrollHereY(0.5f)", src);
        Assert.Contains("queryWasEmpty && compQuery.Length == 0 && ImGui.IsKeyPressed(ImGuiKey.Backspace, false)", src);
    }

    /// <summary>The category sheets are read in the client's language like the Completion sheet, and a LookupTable that
    /// holds a macro this cannot read drops that category instead of being misread.</summary>
    [Fact]
    public void CompletionSheet_ReadsCategorySheetsCarefully()
    {
        var src = Src("Game", "CompletionSheet.cs");
        Assert.Contains("Svc.Data.GetExcelSheet<RawRow>(name: spec.Sheet)", src);
        Assert.Contains("else return \"#\";", src);
        Assert.Null(CompletionLookup.Parse("#"));
    }

    /// <summary>
    /// A received phrase from another sheet (a job name) is wrapped by Dalamud in the game's bracket icons 54 and 55,
    /// which can arrive spelled out. They must not show as text.
    /// </summary>
    [Theory]
    [InlineData("\uE040 <icon(54)>paladin<icon(55)> \uE041")]
    [InlineData("<icon(54)>paladin<icon(55)>")]
    [InlineData("\uE040 paladin \uE041")]
    [InlineData("paladin")]
    public void SegmentBuilder_AutoTranslate_DropsSpelledOutBracketIcons(string received)
    {
        var b = new SegmentBuilder();
        b.AutoTranslate(received);
        Assert.Equal("\uE040paladin\uE041", new ChatMessage { Segments = b.Build() }.PlainText);
    }

    [Fact]
    public void SegmentBuilder_AutoTranslate_OnlyIconsIsNothing()
    {
        var b = new SegmentBuilder();
        b.AutoTranslate("\uE040 <icon(54)><icon(55)> \uE041");
        Assert.Empty(b.Build());
    }
}
