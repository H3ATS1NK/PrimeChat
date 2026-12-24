// 2026-12-12 a player: "can't link stuff with pchat, enters the link in vanilla". The game's Link writes a placeholder
// ("<item>", "<flag>" ...) into the game's own chat box; with Prime Chat in use it sat there (hidden, or in the other box).
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class GameBoxTests
{
    private static readonly PendingItemLink Ingot = new("[Iron Ingot]", 5057, false, "Iron Ingot");

    [Fact]
    public void Reproduction_TheOldReaderLeftALinkInTheHiddenBox()
    {
        // the reader before this fix kept only a tell or a lone '/' and left every other text in the game's box
        static bool OldTakes(string raw) => raw.Trim() == "/" || raw.Trim().StartsWith("/tell ") || raw.Trim().StartsWith("/t ");
        Assert.False(OldTakes("<item>"));
        // now: it is text, and text moves to Prime Chat's input
        Assert.Equal(GameBoxKind.Text, GameBox.Read("<item>").Kind);
        Assert.Equal("<item>", GameBox.Read(" <item> ").Text);
    }

    [Theory]
    [InlineData("", GameBoxKind.Empty, "")]
    [InlineData("   ", GameBoxKind.Empty, "")]
    [InlineData("/", GameBoxKind.Slash, "")]
    [InlineData(" / ", GameBoxKind.Slash, "")]
    [InlineData("/tell Ab Cd@Ragnarok", GameBoxKind.Tell, "Ab Cd@Ragnarok")]
    [InlineData("/t Ab Cd", GameBoxKind.Tell, "Ab Cd")]
    [InlineData("/TELL Ab Cd ", GameBoxKind.Tell, "Ab Cd")]
    [InlineData("/tell Ab Cd hello", GameBoxKind.Text, "/tell Ab Cd hello")] // text after the name: not what Send Tell writes
    [InlineData("/p", GameBoxKind.Text, "/p")]
    [InlineData("<flag>", GameBoxKind.Text, "<flag>")]
    [InlineData("look <item>", GameBoxKind.Text, "look <item>")]
    public void EveryKindOfBoxIsRead(string raw, GameBoxKind kind, string text)
    {
        var r = GameBox.Read(raw);
        Assert.Equal(kind, r.Kind);
        Assert.Equal(text, r.Text);
    }

    [Fact]
    public void ReadNeverThrows() => Assert.Equal(GameBoxKind.Empty, GameBox.Read(null).Kind);

    [Theory]
    [InlineData("<item>", true)]
    [InlineData("<ITEM>", true)]
    [InlineData("<flag> <item>", true)]
    [InlineData(" <pfinder> ", true)]
    [InlineData("<quest><status>", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("<item> hi", false)]   // the player's own words: never the Link alone
    [InlineData("<t>", false)]         // a placeholder that is no link
    [InlineData("<ite", false)]        // half typed
    public void OnlyLinks_IsWhatTheLinkWritesAndNothingTyped(string text, bool only) =>
        Assert.Equal(only, GameBox.OnlyLinks(text, GameBox.EnglishLinks));

    [Fact]
    public void OnlyLinks_NeedsPlaceholders() => Assert.False(GameBox.OnlyLinks("<item>", Array.Empty<string>()));

    [Fact]
    public void ItemPlaceholderBecomesAnItemLink_OtherPlaceholdersStay()
    {
        var added = new List<PendingItemLink>();
        var t = GameBox.WithItemLinks("<item> at <flag>", GameBox.EnglishItem, Ingot, 10, added);
        Assert.Equal("[Iron Ingot] at <flag>", t);
        Assert.Equal(new[] { Ingot }, added);
        // the input sends the token as a real item link, and "<flag>" as text the game fills in
        var line = OutgoingBuilder.Build(t, SendChannel.Party, null, added);
        Assert.True(line.Ok);
        Assert.Equal(3, line.Parts.Count);
        Assert.Equal(Ingot, line.Parts[1].Item);
        Assert.Equal(" at <flag>", line.Parts[2].Text);
    }

    [Fact]
    public void EachItemPlaceholderGetsItsOwnLink_UpToTheRoomLeft()
    {
        var added = new List<PendingItemLink>();
        Assert.Equal("[Iron Ingot] [Iron Ingot] <item>", GameBox.WithItemLinks("<item> <ITEM> <item>", GameBox.EnglishItem, Ingot, 2, added));
        Assert.Equal(2, added.Count);
        var line = OutgoingBuilder.Build("[Iron Ingot] [Iron Ingot] <item>", SendChannel.Say, null, added);
        Assert.Equal(2, line.Parts.Count(p => p.Item != null));
    }

    [Fact]
    public void NoItemOrNoRoom_ThePlaceholderStaysForTheGame()
    {
        var added = new List<PendingItemLink>();
        Assert.Equal("<item>", GameBox.WithItemLinks("<item>", GameBox.EnglishItem, null, 10, added));
        Assert.Equal("<item>", GameBox.WithItemLinks("<item>", GameBox.EnglishItem, Ingot, 0, added));
        Assert.Empty(added);
        Assert.Equal("plain", GameBox.WithItemLinks("plain", GameBox.EnglishItem, Ingot, 10, added));
    }

    [Fact]
    public void Contains_FindsAPlaceholderAnywhere()
    {
        Assert.True(GameBox.Contains("see <ITEM>!", GameBox.EnglishItem));
        Assert.False(GameBox.Contains("see <flag>", GameBox.EnglishItem));
        Assert.True(GameBox.Contains("see <flag>", GameBox.EnglishLinks));
        Assert.False(GameBox.Contains(null, GameBox.EnglishLinks));
    }

    [Theory]
    [InlineData(5057u, 0, 5057u, false)]
    [InlineData(5057u, 1, 5057u, true)]           // base id with the HQ flag (ClientStructs InventoryItem.ItemFlags)
    [InlineData(1_005_057u, 0, 5057u, true)]      // the HQ kind offset (how Chat 2 reads LinkedItem)
    public void LinkedItem_ReadsBothForms(uint raw, byte flags, uint id, bool hq)
    {
        var li = GameBox.LinkedItem(raw, flags);
        Assert.NotNull(li);
        Assert.Equal(id, li!.Value.ItemId);
        Assert.Equal(hq, li.Value.Hq);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(500_000u)]
    [InlineData(1_000_000u)]
    [InlineData(1_500_001u)]
    public void LinkedItem_NoneWhenPrimeChatCannotBuildIt(uint raw) => Assert.Null(GameBox.LinkedItem(raw, 0));

    [Fact]
    public void TheSettingIsOnByDefaultAndSaved()
    {
        Assert.True(new ChatSettings().GameLinksToPrimeChat);
        var json = JsonConvert.SerializeObject(new ChatSettings { GameLinksToPrimeChat = false });
        Assert.False(JsonConvert.DeserializeObject<ChatSettings>(json)!.GameLinksToPrimeChat);
    }

    // ---- wiring the offline tests cannot run (read from the plugin's source)

    private static string Code(params string[] parts)
    {
        var code = Regex.Replace(TestSource.Read(parts), @"//.*?$", "", RegexOptions.Multiline);
        return Regex.Replace(code, @"/\*.*?\*/", "", RegexOptions.Singleline);
    }

    [Fact]
    public void WhilePrimeChatOwnsTheInput_NothingStaysInTheHiddenBox()
    {
        var code = Code("Game", "InputFocus.cs");
        var redirect = TestSource.Body(code, "public void UpdateRedirect(");
        // focused: every kind that holds something is emptied, and text goes to Prime Chat's input
        Assert.Contains("if (box.Kind != GameBoxKind.Empty) EmptyBox(chat);", redirect);
        Assert.Contains("HandOver(box.Text, ui, makeLink, focus: true);", redirect);
        // not focused: the idle box is taken too
        Assert.Contains("TakeIdleBox(chat, ui, makeLink);", redirect);
        var idle = TestSource.Body(code, "private void TakeIdleBox(");
        Assert.Contains("EmptyBox(chat);", idle);
        Assert.Contains("HandOver(text, ui, makeLink, focus: link);", idle);
    }

    [Fact]
    public void TheShownBoxGivesUpOnlyAFreshLink_AndOnlyWithTheSettingOn()
    {
        var body = TestSource.Body(Code("Game", "InputFocus.cs"), "public void UpdateGameLinks(");
        Assert.Contains("!wasEmpty", body);
        Assert.Contains("!s.GameLinksToPrimeChat", body);
        Assert.Contains("GameBox.OnlyLinks(raw, GameLinkWords.Links)", body);
        // it runs before the tick shows or hides the game's chat, so a Link into the hidden box never flashes it up
        var host = Code("Game", "ChatHost.cs");
        Assert.True(host.IndexOf("focus.UpdateGameLinks(", StringComparison.Ordinal) < host.IndexOf("hider.Update(", StringComparison.Ordinal));
    }

    [Fact]
    public void TheLinkedItemIsReadOnlyForAnItemPlaceholder_AndPassesThePolicy()
    {
        var focus = Code("Game", "InputFocus.cs");
        var handOver = TestSource.Body(focus, "private void HandOver(");
        Assert.Contains("if (GameBox.Contains(text, GameLinkWords.Item))", handOver);
        var check = TestSource.Body(focus, "public bool NeedsNativeInput(");
        Assert.True(check.IndexOf("GameBox.Contains(raw, GameLinkWords.Item)", StringComparison.Ordinal) >= 0);
        Assert.True(check.IndexOf("GameBox.Contains(raw, GameLinkWords.Item)", StringComparison.Ordinal)
            < check.IndexOf("->LinkedItem", StringComparison.Ordinal));
        Assert.Equal(Regex.Matches(handOver + check, @"->LinkedItem\b").Count, Regex.Matches(focus, @"->LinkedItem\b").Count);
        var bar = TestSource.Body(Code("UI", "InputBar.cs"), "public void TakeFromGameBox(");
        Assert.Contains("ItemLinkPolicy.Allowed(ItemLinkSource.GameChatLink)", bar);
    }

    // 2026-12-17 a tester: Ctrl+right-click on the map "works only after a 5th or 6th click", "chat gets focused".
    [Theory]
    [InlineData("", "<flag>", false)]
    [InlineData("<flag> ", "<flag>", true)]
    [InlineData("meet here <FLAG>", "<flag>", true)]
    [InlineData("<flag> then", "<flag>", false)]
    [InlineData("<item>", "<flag>", false)]
    [InlineData("<flag>", "", false)]
    public void EndsWithSame_ARepeatedLinkIsNotAddedTwice(string line, string links, bool same) =>
        Assert.Equal(same, GameBox.EndsWithSame(line, links));

    [Fact]
    public void AMapFlagMovesWithoutTakingTheKeyboardFromTheGame()
    {
        var handOver = TestSource.Body(Code("Game", "InputFocus.cs"), "private void HandOver(");
        Assert.Contains("if (focus && GameBox.OnlyLinks(text, GameLinkWords.Flag)) { focus = false;", handOver);
        Assert.True(GameBox.OnlyLinks("<flag>", GameBox.EnglishFlag));
        Assert.False(GameBox.OnlyLinks("<flag> <item>", GameBox.EnglishFlag));
        var bar = TestSource.Body(Code("UI", "InputBar.cs"), "public void TakeFromGameBox(");
        Assert.Contains("GameBox.EndsWithSame(current, t)) return;", bar);
    }
}
