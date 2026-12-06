// Shared helpers for the offline Core tests.
using PrimeChat.Core;

internal static class TestUtil
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public static ChatMessage Msg(ChatChannel channel, string sender, string text, DateTimeOffset? time = null,
        uint worldId = 0, string world = "", bool me = false) => new()
    {
        Channel = channel,
        SenderName = sender,
        SenderWorldId = worldId,
        SenderWorld = world,
        FromLocalPlayer = me,
        Time = time ?? T0,
        Segments = text.Length == 0 ? Array.Empty<Segment>() : new[] { Segment.Plain(text) },
    };

    public static ChatMessage At(int seconds, ChatChannel channel, string sender, string text) =>
        Msg(channel, sender, text, T0.AddSeconds(seconds));

    /// <summary>Assigns increasing ids (tests that bypass ChatStore).</summary>
    public static List<ChatMessage> WithIds(params ChatMessage[] msgs)
    {
        for (var i = 0; i < msgs.Length; i++) msgs[i].Id = i + 1;
        return msgs.ToList();
    }

    public static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "PrimeChatTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }
}
