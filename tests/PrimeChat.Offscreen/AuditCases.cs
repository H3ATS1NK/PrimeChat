using Dalamud.Bindings.ImGui;
using PrimeChat.Core;
using Xunit;
namespace PrimeChat.Offscreen;

public unsafe partial class OffscreenTests
{
    // Character and destination are fictional. TestHost.Send records text in a list.
    [Theory]
    [InlineData("Test Sender@Phoenix", "Lich", "Phoenix")]
    [InlineData("Test Sender@Lich", "Phoenix", "Lich")]
    public void AuditObservedTellDestination(string fromNative, string? seen, string actualWorld)
    {
        host.SimulatedWorld = seen;
        Frames(4);
        ui.StartTellFromGame(fromNative);
        Frames(4);
        var visible = (string)Read(Input, "tellTarget")!;
        var io = ImGui.GetIO();
        foreach (var c in "test") io.AddInputCharacter(c);
        Frames(3);
        Assert.Empty(host.Calls);
        io.AddKeyEvent(ImGuiKey.Enter, true);
        Frames(4);
        io.AddKeyEvent(ImGuiKey.Enter, false);
        Frames(3);
        Assert.Equal("Test Sender@" + actualWorld, visible);
        Assert.Equal("/t Test Sender@" + actualWorld + " test", Assert.Single(host.Calls));
    }
    [Fact]
    public void AuditSafetyExpectationSameWorldNativeClick()
    {
        host.SimulatedWorld = "Lich";
        Frames(4);
        ui.StartTellFromGame(TellTarget.FromNative("Test Sender", 56, id => id == 56 ? "Phoenix" : ""));
        Frames(4);
        var io = ImGui.GetIO();
        foreach (var c in "test") io.AddInputCharacter(c);
        Frames(3);
        Assert.Empty(host.Calls);
        io.AddKeyEvent(ImGuiKey.Enter, true);
        Frames(4);
        io.AddKeyEvent(ImGuiKey.Enter, false);
        Frames(3);
        Assert.Equal("/t Test Sender@Phoenix test", Assert.Single(host.Calls));
    }

    [Theory]
    [InlineData("Lich")]
    [InlineData(null)]
    public void AuditUnknownWorldPreservesDraftAndRequiresSelection(string? seen)
    {
        host.SimulatedWorld = seen;
        Frames(4);
        ui.StartTellFromGame("Test Sender");
        Frames(4);
        var io = ImGui.GetIO();
        foreach (var c in "test") io.AddInputCharacter(c);
        Frames(3);
        io.AddKeyEvent(ImGuiKey.Enter, true);
        Frames(4);
        io.AddKeyEvent(ImGuiKey.Enter, false);
        Frames(3);
        Assert.Empty(host.Calls);
        Assert.Equal("Test Sender", Read(Input, "tellTarget"));
        Assert.Equal("test", Read(Input, "text"));
    }
}
