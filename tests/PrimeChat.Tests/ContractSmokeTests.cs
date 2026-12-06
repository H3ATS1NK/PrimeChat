// Smoke tests that only pin the contract (types exist, stubs do not throw). A adds the real suites
// listed in docs/dev/DESIGN.md §4.11 in separate files (TabRuleTests.cs, SearchTests.cs, HistoryStoreTests.cs, ...).
using PrimeChat.Core;
using Xunit;

public class ContractSmokeTests
{
    [Fact]
    public void CoreTypesConstructWithoutGame()
    {
        var settings = new ChatSettings();
        var store = new ChatStore(settings.MaxMessagesInMemory, TabPresets.Defaults());
        store.Add(new ChatMessage { Channel = ChatChannel.Say, SenderName = "Test Player", Segments = new[] { Segment.Plain("hello") } });
        Assert.Equal(1, store.Count);
        Assert.Equal("hello", new ChatMessage { Segments = new[] { Segment.Plain("hello") } }.PlainText);
    }

    [Fact]
    public void ChannelMirrorMatchesXivChatTypeValues()
    {
        // Values copied from Dalamud.Game.Text.XivChatType (API 15); the bridge casts (ushort) between them.
        Assert.Equal(14, (int)ChatChannel.Party);
        Assert.Equal(24, (int)ChatChannel.FreeCompany);
        Assert.Equal(37, (int)ChatChannel.CrossLinkShell1);
        Assert.Equal(101, (int)ChatChannel.CrossLinkShell2);
        Assert.Equal(62, (int)ChatChannel.LootNotice);
    }

    [Fact]
    public void OnlyHttpUrlsAreSafe()
    {
        Assert.True(UrlDetector.IsSafeToOpen("https://eu.finalfantasyxiv.com/lodestone/"));
        Assert.False(UrlDetector.IsSafeToOpen("file:///C:/Windows/system32/cmd.exe"));
        Assert.False(UrlDetector.IsSafeToOpen("javascript:alert(1)"));
    }
}
