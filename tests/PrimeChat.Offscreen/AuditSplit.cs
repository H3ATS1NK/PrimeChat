using System.Reflection;
using Dalamud.Bindings.ImGui;
using PrimeChat.Core;
using Xunit;
namespace PrimeChat.Offscreen;

public unsafe partial class OffscreenTests
{
    // Invoke the actual ImGui controls in an isolated window so the clicks are reproducible.
    // The test host's Send only appends to a list. TrySend models a confirmation.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void SplitKeepsTheOriginalRecipientAndRequiresSeparateConfirmations(bool command, bool changedGroup)
    {
        host.Settings.Aesthetic = ChatAesthetic.Storybook;
        host.Settings.RpQuickChannelBar = true;
        Frames(4);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        void Call(string name, params object?[] args) =>
            Input.GetType().GetMethod(name, flags)!.Invoke(Input, args);
        const string address = "Test Sender@Phoenix";
        const string prefix = "/t " + address + " ";
        var channel = command ? SendChannel.Party : SendChannel.Tell;
        Call("SetChannel", channel, command ? null : address, false);
        var original = (command ? prefix : "") + new string('a', 443) + ". " + new string('b', 80);
        Input.GetType().GetField("text", flags)!.SetValue(Input, original);
        var size = OutgoingBuilder.PreparedBytes(original, channel, address, null, null, "Phoenix");
        Assert.True(size > 500);
        void Draw(bool split)
        {
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(new(10, 10));
            ImGui.SetNextWindowSize(new(640, 180));
            ImGui.Begin("Audit");
            ImGui.SetCursorScreenPos(new(30, 60));
            if (split) Call("DrawRpQuickBar", size);
            else Call("DrawStagedRemainderChip");
            ImGui.End();
            ImGui.Render();
        }
        void Tap(bool split, float x)
        {
            var io = ImGui.GetIO();
            Draw(split);
            io.AddMousePosEvent(x, 68);
            Draw(split); Draw(split);
            io.AddMouseButtonEvent(0, true);
            Draw(split);
            io.AddMouseButtonEvent(0, false);
            Draw(split);
        }
        Tap(true, 518);
        Assert.Empty(host.Calls);
        if (command)
        {
            Assert.Null(Read(Input, "stagedRemainder"));
            Assert.Equal(original, Read(Input, "text"));
            return;
        }

        Assert.Equal(prefix + new string('b', 80), Read(Input, "stagedRemainder"));
        Tap(false, 265);
        Assert.Equal(prefix + new string('a', 443) + ".", Read(Input, "text"));
        Assert.Empty(host.Calls);
        Call("TrySend");
        Assert.StartsWith("/t Test Sender@Phoenix ", Assert.Single(host.Calls));
        Call("SetChannel", SendChannel.Party, null, false);
        if (changedGroup) host.DeliveryRevision++;
        Tap(false, 265);
        Assert.Single(host.Calls);
        Assert.Null(Read(Input, "stagedRemainder"));
        if (changedGroup)
        {
            Call("TrySend");
            Assert.Single(host.Calls);
            Assert.Equal(prefix + new string('b', 80), Read(Input, "text"));
        }
        Call("TrySend");
        Assert.Equal(2, host.Calls.Count);
        Assert.Equal("/t Test Sender@Phoenix " + new string('b', 80), host.Calls[1]);
    }
}
