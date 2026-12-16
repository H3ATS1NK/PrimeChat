// Root cause 8 (2026-12-09): a line keeps its sender's world from the moment it arrives, through history and a reload.
using PrimeChat.Core;
using Xunit;
using static TestUtil;

public sealed class SenderWorldTests : IDisposable
{
    private const uint Phoenix = 56, Lich = 36;
    private static string Name(uint id) => id == Phoenix ? "Phoenix" : id == Lich ? "Lich" : "";

    private readonly string dir = TempDir();
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    [Fact]
    public void AtArrival_OwnWorldSender_KeepsTheWorldId_WithoutAName()
    {
        // you are on Phoenix, the sender's home world is Phoenix: the id stays with the line, the name stays hidden
        Assert.Equal((Phoenix, ""), SenderWorlds.AtArrival(Phoenix, Phoenix, Name));
    }

    [Fact]
    public void AtArrival_OtherWorldSender_KeepsIdAndName()
    {
        Assert.Equal((Lich, "Lich"), SenderWorlds.AtArrival(Lich, Phoenix, Name));
    }

    [Fact]
    public void AtArrival_LinkWithoutAWorld_StaysUnknown_NeverAStoredGuess()
    {
        Assert.Equal((0u, ""), SenderWorlds.AtArrival(0, Phoenix, Name));
        Assert.Equal((0u, ""), SenderWorlds.AtArrival(0, 0, Name));
    }

    private static string Source(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(path).ToArray()));
    }

    [Fact]
    public void Source_CaptureStoresTheWorldThroughAtArrival_AndNeverDropsYourOwnWorld()
    {
        var capture = Source("Game", "ChatCapture.cs");
        Assert.Contains("SenderWorlds.AtArrival(wid, host.LocalWorldId, WorldName);", capture);
        // the old rule that threw the id away for senders from the world you are on
        Assert.DoesNotContain("wid == host.LocalWorldId) return (0, \"\")", capture);
    }

    [Fact]
    public void Source_NearbyMatchAndInvite_AskSenderWorldsWhichWorldToUse()
    {
        var host = Source("Game", "ChatHost.cs");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(host, @"SenderWorlds\.ToMatch\(worldId, seenAt, localWorldId, worldSince\)").Count);
        Assert.DoesNotContain("worldId != 0 ? worldId : localWorldId", host);
    }

    [Fact]
    public void AtArrival_NeverThrows_OnABadLookup()
    {
        Assert.Equal((Lich, ""), SenderWorlds.AtArrival(Lich, Phoenix, _ => throw new InvalidOperationException()));
        Assert.Equal((Lich, ""), SenderWorlds.AtArrival(Lich, Phoenix, null));
    }

    [Fact]
    public void ToMatch_LineWithAWorld_IsTrustedAfterAReloadAndAWorldVisit()
    {
        var arrived = T0;
        var reloadedLater = T0.AddHours(3); // "on this world since" restarts on every plugin load
        Assert.Equal(Phoenix, SenderWorlds.ToMatch(Phoenix, arrived, Phoenix, reloadedLater));
        Assert.Equal(Phoenix, SenderWorlds.ToMatch(Phoenix, arrived, Lich, reloadedLater)); // you visit Lich now: still their home world
    }

    [Fact]
    public void ToMatch_LineWithoutAWorld_OnlyWhenItArrivedOnThisWorld()
    {
        Assert.Equal(0u, SenderWorlds.ToMatch(0, T0, Phoenix, T0.AddMinutes(1)));        // before you got here: cannot tell
        Assert.Equal(Phoenix, SenderWorlds.ToMatch(0, T0.AddMinutes(2), Phoenix, T0.AddMinutes(1)));
        Assert.Equal(0u, SenderWorlds.ToMatch(0, T0, Phoenix, DateTimeOffset.MaxValue)); // world not known yet
    }

    [Fact]
    public void History_KeepsAnOwnWorldSendersWorld_ThroughAReload()
    {
        // what capture stores for an own-world sender: the id, no name
        var (id, world) = SenderWorlds.AtArrival(Phoenix, Phoenix, Name);
        var line = Msg(ChatChannel.Say, "Alice Doe", "hello", T0, id, world);

        var json = HistoryCodec.Encode(line);
        Assert.Contains("\"w\":56", json);
        Assert.DoesNotContain("\"W\"", json);

        var options = new HistoryOptions { Directory = dir, Enabled = true };
        using (var first = new JsonlHistoryStore(options, () => T0))
        {
            first.Append(line);
            Assert.Equal(1, first.Flush());
        }
        // a new store = the plugin loaded again
        using var second = new JsonlHistoryStore(options, () => T0.AddHours(3));
        var back = Assert.Single(second.ReadRecent(10));
        Assert.Equal(Phoenix, back.SenderWorldId);
        Assert.Equal("", back.SenderWorld);
        Assert.Equal("Alice Doe", back.SenderDisplay); // shown as before: no "@World" for your own world
        // the restored line still names the world to match for Add to Friend List / the nearby lookup
        Assert.Equal(Phoenix, SenderWorlds.ToMatch(back.SenderWorldId, back.Time, Phoenix, T0.AddHours(3)));
    }

    [Fact]
    public void History_OldLineWithoutAWorld_StaysUnknownAfterAReload()
    {
        var back = HistoryCodec.Decode(HistoryCodec.Encode(Msg(ChatChannel.Say, "Bob Roe", "old line", T0)));
        Assert.NotNull(back);
        Assert.Equal(0u, back!.SenderWorldId);
        Assert.Equal(0u, SenderWorlds.ToMatch(back.SenderWorldId, back.Time, Phoenix, T0.AddHours(3)));
    }

    [Theory]
    [InlineData("Alex Example", 0u, 0u, true)]    // your own line: no player link
    [InlineData("Alex Example", 73u, 73u, true)]  // linked, same home world
    [InlineData("Alex Example", 73u, 0u, true)]   // home world not known yet: name only
    [InlineData("Alex Example", 40u, 73u, false)] // same name, another world: someone else
    [InlineData("Other Name", 0u, 73u, false)]
    [InlineData("", 0u, 73u, false)]
    public void SameNameFromAnotherWorldIsNotYou(string name, uint linkWorld, uint homeWorld, bool expected) =>
        Assert.Equal(expected, SenderWorlds.IsLocalName(name, linkWorld, "Alex Example", homeWorld));
}
