using Dalamud.Bindings.ImGui;

namespace PrimeChat.UI;

// API 15 has no ImRaii scope for a top-level window. Even a collapsed window needs End.
// Ordinary plugin windows are owned by WindowSystem. Only the two transient overlays need this.
internal readonly ref struct OverlayWindow
{
    public bool Visible { get; }

    public OverlayWindow(string name, ImGuiWindowFlags flags) => Visible = ImGui.Begin(name, flags);

    public void Dispose() => ImGui.End();
}
