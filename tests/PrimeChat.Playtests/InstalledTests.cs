using System.Reflection;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Playtests;

// Reflection is confined to the copied assembly's managed, game-independent methods.
// These internal types are intentionally not made public for testing.
public sealed class InstalledTests
{
    private static Type PluginType(string name) =>
        typeof(ChatStore).Assembly.GetType("PrimeChat." + name, throwOnError: true)!;

    [Fact]
    public void ReleaseHasNoDeveloperEntryPoints()
    {
        var asm = typeof(ChatStore).Assembly;
        Assert.Equal("PrimeChat", asm.GetName().Name);
        Assert.Null(asm.GetType("PrimeChat.Game.CompanionServer"));
        Assert.Null(asm.GetType("PrimeChat.Game.WpfSpike"));
        Assert.Equal(5, asm.GetManifestResourceNames().Count(s => s.Contains(".Icons.icons_") && s.EndsWith(".png")));
    }

    [Theory]
    [InlineData(true, true, false, false, true)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(true, false, false, false, false)]
    public void InstalledActionGate(bool loggedIn, bool loaded, bool pvp, bool zoning, bool allowed)
    {
        var method = PluginType("Core.PlayerActionTarget").GetMethod("Available", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(allowed, (bool)method.Invoke(null, [loggedIn, loaded, pvp, zoning])!);
    }

    [Fact]
    public void InstalledWriterFlushesOnUnloadAndRestoresWithoutDuplicates()
    {
        using var sandbox = new Sandbox();
        var type = PluginType("Game.HistoryWriter");
        var settings = new ChatSettings();
        settings.HistoryExcludedChannels.Clear();
        var options = settings.ToHistoryOptions(sandbox.Path);
        Func<HistoryOptions, IHistoryStore> create = o => new JsonlHistoryStore(o);
        var live = SessionTests.Line(ChatChannel.Party, "restore marker");
        var store = new ChatStore(500, TabPresets.Defaults());
        IDisposable Start()
        {
            var writer = (IDisposable)Activator.CreateInstance(type, create(options), create)!;
            try
            {
                type.GetMethod("Start")!.Invoke(writer, [store, 100]);
                Assert.True(SpinWait.SpinUntil(() => (bool)type.GetProperty("RestoreDone")!.GetValue(writer)!,
                    TimeSpan.FromSeconds(5)));
                return writer;
            }
            catch { writer.Dispose(); throw; }
        }

        using (var first = Start())
        {
            var append = type.GetMethod("Append")!;
            append.Invoke(first, [SessionTests.Line(ChatChannel.Party, "first")]);
            append.Invoke(first, [SessionTests.Line(ChatChannel.Healing, "unsaved")]);
            append.Invoke(first, [live]);
        }
        store.Add(live);
        using var next = Start();
        var lines = new List<ChatMessage>();
        store.CopyAll(lines);
        Assert.Equal(new[] { "first", "restore marker" }, lines.Select(m => m.PlainText));
        using var disk = create(options);
        Assert.Equal(2, disk.ReadRecent(50).Count);
    }
}
