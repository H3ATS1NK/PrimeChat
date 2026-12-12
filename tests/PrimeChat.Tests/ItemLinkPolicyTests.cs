// 2026-12-06 user report "PrimeChat is still adding items I'm not asking it to".
// Cause: ItemLinkOffers watched IChatGui.LastLinkedItemId while the game's chat was hidden. Dalamud sets that value in a
// hook on InventoryItem.Copy (ChatGui.InventoryItemCopyDetour), which the game calls for every item it copies (moving,
// sorting, loot, shops, hand-ins), so each of those put the item into PrimeChat's input box.
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class ItemLinkPolicyTests
{
    /// <summary>The removed watcher, as it was: offer whenever (id, flags) changed while the native chat was hidden.</summary>
    private static List<uint> OldWatcher(IEnumerable<(uint Id, byte Flags)> perTick, uint startId = 0)
    {
        var offers = new List<uint>();
        uint lastId = startId;
        byte lastFlags = 0;
        foreach (var (id, flags) in perTick)
        {
            if (id == lastId && flags == lastFlags) continue;
            lastId = id;
            lastFlags = flags;
            if (id != 0) offers.Add(id);
        }
        return offers;
    }

    [Fact]
    // A replica of the removed watcher: it documents the bug; the guards below are what keep it from coming back.
    public void Reproduction_SortingTheInventoryUsedToFillTheInput()
    {
        // what Dalamud's InventoryItem.Copy hook records while the player sorts bags and sells to a vendor: no "Link"
        var copies = new (uint, byte)[] { (4551, 0), (4551, 0), (5057, 1), (2, 0), (12345, 0), (5057, 1) };
        var oldOffers = OldWatcher(copies);
        Assert.Equal(5, oldOffers.Count); // five items the player never asked for went into the input box

        // now: every one of them would come from the game copying an item, which never reaches the input
        var reachInput = oldOffers.Count(_ => ItemLinkPolicy.Allowed(ItemLinkSource.GameItemCopy));
        Assert.Equal(0, reachInput);
    }

    [Theory]
    [InlineData(ItemLinkSource.LinkInChatMenu, true)]
    [InlineData(ItemLinkSource.InventoryLinkInChat, true)]
    [InlineData(ItemLinkSource.GameChatLink, true)]
    [InlineData(ItemLinkSource.GameItemCopy, false)]
    [InlineData(ItemLinkSource.Other, false)]
    public void OnlyAnExplicitLinkInChatIsAllowed(ItemLinkSource source, bool allowed) =>
        Assert.Equal(allowed, ItemLinkPolicy.Allowed(source));

    [Fact]
    public void ExactlyThreeSourcesAreAllowed() =>
        Assert.Equal(3, Enum.GetValues<ItemLinkSource>().Count(ItemLinkPolicy.Allowed));

    // ---- source guards: no path in the plugin can add an item by itself

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static IEnumerable<(string File, string Code)> PluginSources()
    {
        var root = Root();
        foreach (var sub in new[] { "Game", "UI", "Core", "Contracts" })
            foreach (var f in Directory.GetFiles(Path.Combine(root, sub), "*.cs"))
            {
                // drop comments so explanations do not count
                var code = Regex.Replace(File.ReadAllText(f), @"//.*?$", "", RegexOptions.Multiline);
                code = Regex.Replace(code, @"/\*.*?\*/", "", RegexOptions.Singleline);
                yield return (Path.GetFileName(f), code);
            }
    }

    [Theory]
    [InlineData("LastLinkedItemId")]     // the game's item copy (the 2026-12-06 bug)
    [InlineData("LastLinkedItemFlags")]
    [InlineData("HoveredItem")]          // what the mouse is over
    [InlineData("GetClipboardText")]     // nothing is pasted in by itself
    [InlineData("InventoryItem.Copy")]
    public void NothingWatchesAnItemSourceThePlayerDidNotPick(string api)
    {
        foreach (var (file, code) in PluginSources())
            Assert.False(code.Contains(api), file + " uses " + api);
    }

    [Fact]
    public void AnUnsetSourceIsNotAllowed() => Assert.False(ItemLinkPolicy.Allowed(default));

    [Fact]
    public void InventoryMenuEntryIsOffUnlessTurnedOn() => Assert.False(new ChatSettings().InventoryLinkMenu);

    /// <summary>Every call (qualified or not) of InsertItemLink / OfferItemLink, declarations excluded.</summary>
    private static IEnumerable<(string File, string Call, string Args)> InsertCalls()
    {
        foreach (var (file, code) in PluginSources())
            foreach (Match m in Regex.Matches(code, @"(?<!void\s+)\b(?<name>InsertItemLink|OfferItemLink)\s*\((?<args>[^;{}]*?)\)\s*\)?\s*;"))
                yield return (file, m.Value, m.Groups["args"].Value);
    }

    [Fact]
    public void EveryInsertNamesAnExplicitLinkInChatSource()
    {
        var calls = InsertCalls().ToList();
        foreach (var (file, call, args) in calls)
        {
            var explicitPick = args.Contains("ItemLinkSource.LinkInChatMenu") || args.Contains("ItemLinkSource.InventoryLinkInChat");
            // ChatUi only queues OfferItemLink's own (link, source) for the draw thread; InsertItemLink checks it again
            var passThrough = file == "ChatUi.cs" && Regex.IsMatch(args, @"^\s*link\s*,\s*source\s*$");
            Assert.True(explicitPick || passThrough, file + ": " + call);
        }
        Assert.Equal(3, calls.Count); // the chat menu, the inventory menu and ChatUi's queue: a new caller needs a look
    }

    [Fact]
    public void TheChatMenuInsertsOnlyInsideItsLinkInChatItem()
    {
        var code = PluginSources().Single(s => s.File == "LinkInteraction.cs").Code;
        var at = code.IndexOf("InsertItemLink", StringComparison.Ordinal);
        Assert.True(at > 0);
        var before = code.Substring(Math.Max(0, at - 200), Math.Min(200, at));
        Assert.Contains("ImGui.MenuItem(\"Link in chat\")", before);
    }

    [Fact]
    public void TheInventoryMenuInsertsOnlyFromItsClick()
    {
        var code = PluginSources().Single(s => s.File == "ItemLinkOffers.cs").Code;
        Assert.Contains("\"Link in chat (Prime Chat)\"", code);
        Assert.Contains("OnClicked = _ => Offer(", code);
        // one call of Offer, and it is the click handler above (the other match is its declaration)
        Assert.Single(Regex.Matches(code, @"\bOffer\(").Cast<Match>(), m => !code.Substring(Math.Max(0, m.Index - 20), Math.Min(20, m.Index)).Contains("void"));
    }
}
