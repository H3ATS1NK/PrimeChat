using System.Numerics;
using Dalamud.Bindings.ImGui;
using PrimeChat.Contracts;
using PrimeChat.Core;

namespace PrimeChat.Offscreen;

// No game services. All actions terminate here, including Enter and link clicks.
internal sealed class TestHost : IChatHost
{
    public ChatStore Store { get; }
    public TestHost()
    {
        Settings.Tabs.AddRange(TabPresets.Defaults());
        Store = new ChatStore(500, Settings.Tabs);
    }
    public ChatSettings Settings { get; } = new() { WindowOpen = true };
    public bool IsLoggedIn => true;
    public string LocalPlayerName => "Test Player";
    public string LocalWorldName => "Phoenix";
    public string? SimulatedWorld;
    public string? KnownWorld(string name) => name == "Test Sender" ? SimulatedWorld : null;
    public AutoChannelDriver AutoChannel { get; } = new();
    public void SettingsChanged(bool tabsChanged) { }
    public bool NativeChatHidden => true;
    public long DeliveryRevision { get; set; } = 1;
    public bool HistoryPaused { get; set; }
    public IHistoryStore History { get; } = new JsonlHistoryStore(new HistoryOptions
    {
        Enabled = false,
        Directory = Path.Combine(Path.GetTempPath(), "PrimeChat-offscreen-" + Guid.NewGuid().ToString("N")),
    });
    public bool HistoryDeletePending => false;
    public void DeleteAllHistory() => Calls.Add("delete test history");
    public void OpenHistoryFolder() => throw new NotSupportedException();
    public void PreviewSound(int seId) => throw new NotSupportedException();
    public bool FontsReady => false;
    public int FontGeneration => 1;
    public IDisposable PushFont(FontRole role) => null!;
    public Vector4 ChannelColour(ChatChannel channel) => Vector4.One;
    public Vector4 GameChannelColour(ChatChannel channel) => Vector4.One;
    public PadFrame Pad { get; set; }
    public void SetPadMode(bool on) => Pad = Pad with { PadMode = on };
    public ItemTooltip? GetItemTooltip(uint itemId, bool hq) => null;
    public string? GetRowName(LinkKind kind, uint rowId) => null;
    public bool TryGetIcon(uint iconId, bool hq, out ImTextureID texture, out Vector2 size)
    { texture = default; size = default; return false; }
    public PendingItemLink MakeItemLink(uint itemId, bool hq, bool collectible = false) => new("[Item]", itemId, hq, "Item", collectible);
    public readonly List<string> Calls = [];
    public void OpenUrl(string url) => Calls.Add(url);
    public bool OpenMap(LinkInfo map) { Calls.Add($"map:{map.MapId}"); return true; }
    public bool PlayerActionsAvailable { get; set; } = true;
    public void RunPlayerAction(PlayerAction action, string name, uint worldId, DateTimeOffset seenAt)
        => Calls.Add($"{action}:{name}:{worldId}");
    public SendResult Send(OutgoingLine line)
    {
        Calls.Add(line.PreviewText);
        return new(SendStatus.Queued, default, "");
    }
}
