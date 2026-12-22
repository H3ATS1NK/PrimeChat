using PrimeChat.Core;
using PrimeChat.Game;
using Xunit;
using static PrimeChat.Playtests.SessionTests;

namespace PrimeChat.Playtests;

public sealed class WriterTests : IDisposable
{
    private readonly Sandbox temp = new();
    private readonly ChatStore chat = new(500, TabPresets.Defaults());
    private readonly ChatSettings settings = new();

    public WriterTests() => Fake.Reset();
    public void Dispose()
    {
        temp.Dispose();
        Assert.Empty(Fake.Warnings);
    }

    private HistoryWriter Start(int count = 100)
    {
        var writer = new HistoryWriter(new JsonlHistoryStore(settings.ToHistoryOptions(temp.Path)), o => new JsonlHistoryStore(o));
        writer.Start(chat, count);
        return writer;
    }

    private static async Task WaitFor(Func<bool> ready)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!ready()) await Task.Delay(10, deadline.Token);
    }

    [Fact]
    public async Task UnloadFlushesPendingMessagesAndRestartDeduplicatesLiveLines()
    {
        var live = Line(ChatChannel.Party, "second");
        using (var first = Start())
        {
            await WaitFor(() => first.RestoreDone);
            first.Append(Line(ChatChannel.Party, "first"));
            first.Append(live);
        }
        chat.Add(live);
        using var second = Start();
        await WaitFor(() => second.RestoreDone);
        var all = new List<ChatMessage>();
        chat.CopyAll(all);
        Assert.Equal(new[] { "first", "second" }, all.Select(m => m.PlainText));
        Assert.Equal(2, second.Current.ReadRecent(50).Count);
    }

    [Fact]
    public async Task BackgroundFlushExcludesBattleChannelsWithOldSaveEverythingSettings()
    {
        settings.HistoryExcludedChannels.Clear();
        using var writer = Start();
        await WaitFor(() => writer.RestoreDone);
        for (var i = 0; i < 10_000; i++) writer.Append(Line((ChatChannel)(41 + i % 9), "battle"));
        writer.Append(Line(ChatChannel.SystemError, "battle system"));
        writer.Append(Line(ChatChannel.Party, "after"));
        await WaitFor(() => writer.Current.GetStats().Files > 0 && writer.Current.GetStats().Pending == 0);
        Assert.Equal("after", Assert.Single(writer.Current.ReadRecent(100)).PlainText);
        Assert.Null(writer.Current.LastError);
    }

    [Fact]
    public void PrivacyChangesProtectMessagesEvenBeforeTheWriterStarts()
    {
        using (var writer = new HistoryWriter(new JsonlHistoryStore(settings.ToHistoryOptions(temp.Path)),
            o => new JsonlHistoryStore(o)))
        {
            writer.Append(Line(ChatChannel.Party, "before"));
            settings.HistoryEnabled = false;
            writer.ApplyOptions(settings.ToHistoryOptions(temp.Path));
            writer.Append(Line(ChatChannel.Party, "disabled"));
            settings.HistoryEnabled = true;
            settings.HistoryExcludedChannels.UnionWith([ChatChannel.TellIncoming, ChatChannel.TellOutgoing, ChatChannel.GmTell]);
            writer.ApplyOptions(settings.ToHistoryOptions(temp.Path));
            foreach (var channel in new[] { ChatChannel.TellIncoming, ChatChannel.TellOutgoing, ChatChannel.GmTell })
                writer.Append(Line(channel, "private"));
            writer.Append(Line(ChatChannel.Party, "after"));
            Assert.Equal(2, writer.Current.GetStats().Pending);
        }
        using var reader = new JsonlHistoryStore(settings.ToHistoryOptions(temp.Path));
        Assert.Equal(new[] { "before", "after" }, reader.ReadRecent(20).Select(m => m.PlainText));
    }

    [Fact]
    public async Task PrivacyChangeAndRapidReversalWhileStoreReplacementIsBlocked()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var writer = new HistoryWriter(new JsonlHistoryStore(settings.ToHistoryOptions(temp.Path)), options =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return new JsonlHistoryStore(options);
        });
        writer.Start(chat, 0);
        await WaitFor(() => writer.RestoreDone);
        settings.HistoryEnabled = false;
        writer.ApplyOptions(settings.ToHistoryOptions(temp.Path));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            writer.Append(Line(ChatChannel.Party, "disabled"));
            Assert.Equal(0, writer.Current.GetStats().Pending);
            settings.HistoryEnabled = true;
            writer.ApplyOptions(settings.ToHistoryOptions(temp.Path));
        }
        finally { release.Set(); }
        writer.RequestDeleteAll();
        await WaitFor(() => !writer.DeletePending);
        Assert.True(writer.Current.Options.Enabled);
        writer.Append(Line(ChatChannel.Party, "resumed"));
        await WaitFor(() => writer.Current.GetStats().Files > 0 && writer.Current.GetStats().Pending == 0);
        Assert.Equal("resumed", Assert.Single(writer.Current.ReadRecent(10)).PlainText);
    }

    [Fact]
    public async Task ChangingPrivacyOptionsDoesNotResurrectDisabledMessages()
    {
        using (var writer = Start())
        {
            await WaitFor(() => writer.RestoreDone);
            writer.Append(Line(ChatChannel.Party, "before"));
            settings.HistoryEnabled = false;
            writer.ApplyOptions(settings.ToHistoryOptions(temp.Path));
            await WaitFor(() => !writer.Current.Options.Enabled);
            writer.Append(Line(ChatChannel.Party, "disabled"));
            settings.HistoryEnabled = true;
            settings.HistoryExcludedChannels.Add(ChatChannel.TellIncoming);
            writer.ApplyOptions(settings.ToHistoryOptions(temp.Path));
            await WaitFor(() => writer.Current.Options.Enabled);
            writer.Append(Line(ChatChannel.TellIncoming, "private"));
            writer.Append(Line(ChatChannel.Party, "after"));
        }
        using var reader = new JsonlHistoryStore(settings.ToHistoryOptions(temp.Path));
        Assert.Equal(new[] { "before", "after" }, reader.ReadRecent(20).Select(m => m.PlainText));
    }

    [Fact]
    public async Task DeleteClearsQueueAndDiskButKeepsLiveChatAndIndependentFiles()
    {
        var keep = Path.Combine(temp.Path, "unrelated.txt");
        File.WriteAllText(keep, "keep");
        using var writer = Start();
        await WaitFor(() => writer.RestoreDone);
        var line = Line(ChatChannel.Party, "visible");
        chat.Add(line);
        writer.Append(line);
        await WaitFor(() => writer.Current.GetStats().Files > 0);
        writer.Append(Line(ChatChannel.Party, "pending"));
        writer.RequestDeleteAll();
        await WaitFor(() => !writer.DeletePending && writer.Current.GetStats().Files == 0);
        Assert.Equal(1, chat.Count);
        Assert.Empty(writer.Current.ReadRecent(50));
        Assert.Equal("keep", File.ReadAllText(keep));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.jsonl"));
    }
}
