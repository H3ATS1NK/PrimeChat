using System.Collections.Generic;
using PrimeChat.Core;
using Xunit;

public class CommandCompleterTests
{
    [Fact]
    public void Search_RanksExactThenPrefixThenContains()
    {
        var completer = new CommandCompleter(new[]
        {
            new CommandEntry("/sayp", "", "", "Contains p", true),
            new CommandEntry("/party", "/p", "", "Send party chat", false),
            new CommandEntry("/partylist", "", "", "Open party list", false),
            new CommandEntry("/clearlog", "", "", "Clear chat", false),
        });
        var results = new List<CommandEntry>();
        completer.Search("/p", results, 10);

        Assert.Equal(new[] { "/party", "/partylist", "/sayp" }, new[] { results[0].Command, results[1].Command, results[2].Command });
    }

    [Fact]
    public void ExtractLeadingCommand_OnlyOnFirstWord()
    {
        var (ok1, s1, l1, q1) = CommandCompleter.ExtractLeadingCommand("/pch", 4);
        Assert.True(ok1);
        Assert.Equal(0, s1);
        Assert.Equal(4, l1);
        Assert.Equal("/pch", q1);

        var (ok2, _, _, _) = CommandCompleter.ExtractLeadingCommand("/p hello", 8);
        Assert.False(ok2);

        var (ok3, _, _, _) = CommandCompleter.ExtractLeadingCommand("hello /p", 8);
        Assert.False(ok3);

        var (ok4, _, _, _) = CommandCompleter.ExtractLeadingCommand(" /pch", 5);
        Assert.False(ok4);
    }
}
