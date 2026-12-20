// 2026-12-06 user report "Where did my chat go?".
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class CloseGateTests
{
    [Fact]
    public void Reproduction_ControllerBClosedTheWindow_NowUndone()
    {
        // Dalamud's WindowHost sets IsOpen = false on GamepadFaceRight while the window is focused: nobody asked
        var gate = new CloseGate(openNow: true);
        var open = true;
        Assert.False(gate.Check(ref open));
        open = false;                       // the B press
        Assert.True(gate.Check(ref open));  // undone before OnClose could save WindowOpen = false
        Assert.True(open);
    }

    [Fact]
    public void ThePlayersOwnCloseIsKept()
    {
        var gate = new CloseGate(true);
        var open = true;
        gate.Asked();
        open = false;
        Assert.False(gate.Check(ref open));
        Assert.False(open);
        Assert.False(gate.Check(ref open)); // stays closed
        Assert.False(open);
    }

    [Fact]
    public void OpeningAfterAClose_ThenAnUnaskedClose_IsUndone()
    {
        var gate = new CloseGate(true);
        var open = true;
        gate.Asked(); open = false; gate.Check(ref open);
        open = true; gate.Check(ref open);  // opened again (/pchat)
        open = false;                        // B press
        Assert.True(gate.Check(ref open));
        Assert.True(open);
    }

    [Fact]
    public void AskedThenReopenedBeforeTheCheck_DoesNotExcuseALaterClose()
    {
        var gate = new CloseGate(true);
        var open = true;
        gate.Asked();                        // close asked ...
        Assert.False(gate.Check(ref open));  // ... but open again before the check
        open = false;                        // later B press
        Assert.True(gate.Check(ref open));
    }

    [Fact]
    public void StartingClosed_StaysClosed() // the player closed it last time: a load does not reopen it
    {
        var gate = new CloseGate(false);
        var open = false;
        Assert.False(gate.Check(ref open));
        Assert.False(open);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void Source_TheWindowHasNoDalamudCloseButton_AndClosesOnlyThroughRequestClose()
    {
        var win = File.ReadAllText(Path.Combine(Root(), "UI", "ChatWindow.cs"));
        Assert.Contains("ShowCloseButton = false;", win);
        Assert.Contains("closeGate.Check(ref open)", win);
        Assert.Contains("public override void PreOpenCheck()", win);
        foreach (var f in Directory.GetFiles(Path.Combine(Root(), "UI"), "*.cs").Concat(Directory.GetFiles(Path.Combine(Root(), "Game"), "*.cs")))
        {
            var code = Regex.Replace(File.ReadAllText(f), @"//.*?$", "", RegexOptions.Multiline);
            Assert.False(Regex.IsMatch(code, @"\bMain\.IsOpen\s*=\s*false"), Path.GetFileName(f) + " closes the window without RequestClose");
        }
    }
}

public class ChatVisibilityTests
{
    private static AddonLook Log(int x = 20, int y = 900, int w = 400, int h = 200, float scale = 1f, byte alpha = 255, bool visible = true) =>
        new(true, visible, x, y, w, h, scale, alpha);

    [Fact]
    public void Normal_IsOnScreen() => Assert.True(ChatVisibility.OnScreen(Log(), 2560, 1440));

    [Theory]
    [InlineData(false, 255, 20, 900)]   // hidden
    [InlineData(true, 0, 20, 900)]      // fully transparent
    [InlineData(true, 255, 3000, 900)]  // right of the screen
    [InlineData(true, 255, 20, 1430)]   // only 10 px left at the bottom
    [InlineData(true, 255, -390, 900)]  // only 10 px left at the left
    public void NotReallySeen(bool visible, byte alpha, int x, int y) =>
        Assert.False(ChatVisibility.OnScreen(Log(x, y, visible: visible, alpha: alpha), 2560, 1440));

    [Fact]
    public void Scale_CountsForTheSize()
    {
        // 400x200 at scale 0.1 = 40x20: small but there; at the very edge only the scaled size counts
        Assert.True(ChatVisibility.OnScreen(Log(x: 2530, w: 400, h: 200, scale: 0.1f), 2560, 1440));
        Assert.False(ChatVisibility.OnScreen(Log(x: 2550, w: 400, h: 200, scale: 0.1f), 2560, 1440));
    }

    [Fact]
    public void NotFoundOrNoScreen_IsNotSeen()
    {
        Assert.False(ChatVisibility.OnScreen(default, 2560, 1440));
        Assert.False(ChatVisibility.OnScreen(Log(), 0, 0));
        Assert.Equal("not found", ChatVisibility.Describe(default, 2560, 1440));
        Assert.Contains("on screen True", ChatVisibility.Describe(Log(), 2560, 1440));
    }
}

public class NoChatGuardTests
{
    [Fact]
    public void NoChatForThreeSeconds_ShowsTheBox()
    {
        var g = new NoChatGuard();
        Assert.False(g.Update(true, false, false, false, 1000));
        Assert.False(g.Update(true, false, false, false, 1000 + NoChatGuard.AfterMs - 1));
        Assert.True(g.Update(true, false, false, false, 1000 + NoChatGuard.AfterMs));
        Assert.Equal(1, g.TimesShown);
    }

    [Theory]
    //          hide UI, cutscene, keep in cutscenes -> Prime Chat hidden, game UI off
    [InlineData(false, false, true, false, false)]  // normal play
    [InlineData(false, false, false, false, false)]
    [InlineData(false, true, true, false, true)]    // cutscene, kept: drawn, but nothing of the game's is expected
    [InlineData(false, true, false, true, true)]    // cutscene, not kept: hidden as before
    [InlineData(true, false, true, true, true)]     // the hide UI key always hides it
    [InlineData(true, true, true, true, true)]      // also in a cutscene Prime Chat is kept in
    public void CutsceneKeepsPrimeChatOnlyWhenAsked(bool uiHidden, bool cutscene, bool keep, bool primeHidden, bool gameUiOff)
    {
        Assert.Equal(primeHidden, ChatVisibility.PrimeChatHiddenByGame(uiHidden, cutscene, keep));
        Assert.Equal(gameUiOff, ChatVisibility.GameUiOff(uiHidden, cutscene));
    }

    [Fact]
    public void PrimeChatClosedInAKeptCutscene_NoOpenChatButton()
    {
        // Prime Chat closed, the game hides its own chat for the cutscene: the "Open chat" button must not pop up
        var g = new NoChatGuard();
        var off = ChatVisibility.GameUiOff(false, true);
        g.Update(true, off, false, false, 1000);
        Assert.False(g.Update(true, off, false, false, 1000 + 60_000));
    }

    [Theory]
    [InlineData(false, false, false, false)] // logged out
    [InlineData(true, true, false, false)]   // cutscene / group pose / hide UI
    [InlineData(true, false, true, false)]   // PrimeChat on screen
    [InlineData(true, false, false, true)]   // the game's chat on screen
    public void AnyChatOrNothingExpected_NoBox(bool loggedIn, bool hidesUi, bool prime, bool native)
    {
        var g = new NoChatGuard();
        g.Update(loggedIn, hidesUi, prime, native, 1000);
        Assert.False(g.Update(loggedIn, hidesUi, prime, native, 1000 + 60_000));
    }

    [Fact]
    public void NotNow_HidesForTheRestOfTheLoad()
    {
        var g = new NoChatGuard();
        g.Update(true, false, false, false, 1000);
        Assert.True(g.Update(true, false, false, false, 5000));
        g.Dismiss();
        Assert.False(g.Update(true, false, false, false, 60_000));
        g.Update(true, false, false, true, 61_000);               // the game's chat came back
        g.Update(true, false, false, false, 62_000);              // and went again
        Assert.False(g.Update(true, false, false, false, 62_000 + NoChatGuard.AfterMs));
        Assert.Equal(1, g.TimesShown);
    }

    [Fact]
    public void ChatBackThenGone_ShowsAgain_WhenNotDismissed()
    {
        var g = new NoChatGuard();
        g.Update(true, false, false, false, 1000);
        Assert.True(g.Update(true, false, false, false, 5000));
        g.Update(true, false, true, false, 6000);                 // PrimeChat opened
        g.Update(true, false, false, false, 7000);                // closed again
        Assert.False(g.Update(true, false, false, false, 7000 + NoChatGuard.AfterMs - 1));
        Assert.True(g.Update(true, false, false, false, 7000 + NoChatGuard.AfterMs));
        Assert.Equal(2, g.TimesShown);
    }
}
