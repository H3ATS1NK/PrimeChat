// 2026-12-12 tester report: the '/' key lost its '/' ("/pchat" went out as "pchat"), and battle lines showed as errors.
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

public class SlashKeyTests
{
    // One run of the input box as InputBar drives it: the '/' key, the box getting the keyboard, the box's callback, Enter.
    private static string? EnterAfter(SlashIntent s, string typedBeforeCallback, string typedAfter, bool callbackRuns = true)
    {
        s.Request(0, boxEmptyAtKey: true);
        Assert.False(s.Step(5, active: false, boxText: ""));   // the box has not got the keyboard yet
        Assert.True(s.Step(20, active: true, boxText: ""));    // now it has: a '/' is queued
        var box = typedBeforeCallback;                         // letters that land before the callback runs
        if (callbackRuns) box = s.Apply(box);
        box += typedAfter;
        var held = s.Guard(box);
        return held ?? box; // what reaches the send path (held lines are put back in the box, never sent)
    }

    [Fact]
    public void SlashThenPchat_NeverReachesSendAsPlainText()
    {
        // fast typing: "p" landed between the queued '/' and the callback (9f1e694 dropped the '/' then)
        Assert.Equal("/pchat", EnterAfter(new SlashIntent(), "p", "chat"));
        // slow typing: nothing typed before the callback
        Assert.Equal("/pchat", EnterAfter(new SlashIntent(), "", "pchat"));
    }

    [Fact]
    public void SlashLostBeforeEnter_IsHeldWithItsSlash_NotSent()
    {
        var s = new SlashIntent();
        // the callback never ran (the box lost the keyboard and got it back): the line has no '/' at Enter
        Assert.Equal("/pchat", EnterAfter(s, "pchat", "", callbackRuns: false));
        // the held line, now with its '/', goes out as a command on the next Enter
        Assert.Null(s.Guard("/pchat"));
    }

    [Fact]
    public void SlashLetterAlreadyInBox_InsertsFrontOnce_NeverDoubled()
    {
        var s = new SlashIntent();
        s.Request(0, boxEmptyAtKey: true);
        Assert.True(s.Step(10, active: true, boxText: "p")); // a letter got there first
        Assert.Equal("/p", s.Apply("p"));
        Assert.Equal("/p", s.Apply("/p"));                   // nothing pending any more
        var t = new SlashIntent();
        t.Request(0, boxEmptyAtKey: true);
        Assert.False(t.Step(10, active: true, boxText: "/")); // the typed '/' reached the box itself
        Assert.False(t.PendingInsert);
        Assert.Equal("/", t.Apply("/"));
    }

    [Fact]
    public void GuardHoldsOnce_SoChatMeantAsChatStillGoesOut()
    {
        var s = new SlashIntent();
        s.Request(0, boxEmptyAtKey: true);
        s.Step(10, active: true, boxText: "/");
        Assert.Equal("/pchat", s.Guard("pchat")); // the player deleted the '/': held once
        Assert.Null(s.Guard("pchat"));            // takes it out again and presses Enter: their call, it goes out
    }

    [Fact]
    public void NoSlashKey_OrdinaryLinesGoOutAsTyped_NoWordGuessing()
    {
        var s = new SlashIntent();
        Assert.Null(s.Guard("pchat"));
        Assert.Null(s.Guard("say hi"));
        Assert.Null(s.Guard("random thought"));
    }

    [Fact]
    public void DraftFromBeforeTheKey_IsLeftAsItIs()
    {
        var s = new SlashIntent();
        s.Request(0, boxEmptyAtKey: false);
        Assert.False(s.Step(10, active: true, boxText: "hello"));
        Assert.False(s.PendingInsert);
        Assert.Null(s.Guard("hello"));
    }

    [Fact]
    public void WaitIsTimed_AndLeavingTheBoxEndsIt()
    {
        var s = new SlashIntent();
        s.Request(0, boxEmptyAtKey: true);
        Assert.False(s.Step(SlashIntent.WaitMs - 1, active: false, boxText: ""));
        Assert.True(s.Waiting);                               // a slow frame rate does not end it early
        Assert.False(s.Step(SlashIntent.WaitMs + 1, active: false, boxText: ""));
        Assert.False(s.Waiting);
        var t = new SlashIntent();
        t.Request(0, boxEmptyAtKey: true);
        t.Step(10, active: true, boxText: "");
        t.Reset();                                            // Esc: the '/' key is over
        Assert.False(t.PendingInsert);
        Assert.Null(t.Guard("hello"));
    }
}

public class BattleSystemKindTests
{
    // Kind 58 as the owner's local history recorded it (12 Dec 2026, counts only): defeat lines, revive lines,
    // "calls for help! ... join the battle" (enemies entering combat), "You sense a hostile presence!". The game's LogFilter
    // sheet names kind 58 "Own / Others' Battle System Messages"; kind 60 is "Error Messages".
    [Fact]
    public void Kind58_IsBattleSystem_NotError()
    {
        var c = (ChatChannel)58;
        Assert.Equal(ChannelGroup.Combat, Channels.GroupOf(c));
        Assert.NotEqual("Err", Channels.ShortTag(c));
        Assert.DoesNotContain("error", Channels.DisplayName(c), StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(Channels.DefaultColor(ChatChannel.ErrorMessage), Channels.DefaultColor(c));
    }

    [Fact]
    public void Kind60_StaysError()
    {
        Assert.Equal(ChannelGroup.Error, Channels.GroupOf(ChatChannel.ErrorMessage));
        Assert.Equal("Err", Channels.ShortTag(ChatChannel.ErrorMessage));
    }

    [Fact]
    public void SavedColourOverrideForKind58_StillLoads()
    {
        // Newtonsoft writes enum dictionary keys by name: the member keeps its saved name so an override survives.
        var json = JsonConvert.SerializeObject(new Dictionary<ChatChannel, uint> { [(ChatChannel)58] = 0x11223344u });
        Assert.Contains("SystemError", json);
        var back = JsonConvert.DeserializeObject<Dictionary<ChatChannel, uint>>(json)!;
        Assert.Equal(0x11223344u, back[(ChatChannel)58]);
    }
}
