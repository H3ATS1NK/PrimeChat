using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Offscreen;

public unsafe partial class OffscreenTests
{
    private void DrawUtility(IWindow window, string? capture = null)
    {
        ImGui.NewFrame();
        ImGui.SetNextWindowPos(new(10, 10));
        ImGui.SetNextWindowSize(new(1110, 800));
        window.PreDraw();
        ImGui.Begin("Utility");
        if (capture != null) ImGui.LogToFile(10, capture);
        window.Draw();
        if (capture != null) ImGui.LogFinish();
        ImGui.End();
        window.PostDraw();
        ImGui.Render();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        Assert.True(ImGui.GetDrawData().TotalVtxCount > 100);
    }

    private string CaptureUtility(IWindow window)
    {
        DrawUtility(window);
        var path = Path.GetTempFileName();
        try
        {
            DrawUtility(window, path);
            return File.ReadAllText(path);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("SettingsWin")]
    [InlineData("SetupWin")]
    public void ConfigurationInheritsStyleAndCanRecoverFromCustomColours(string field)
    {
        host.Settings.Aesthetic = ChatAesthetic.Storybook;
        Frames(2);
        var window = (IWindow)Read(ui, field)!;
        var style = ImGui.GetStyle();
        var original = style.WindowPadding;
        var sentinel = new System.Numerics.Vector2(17, 25);
        style.WindowPadding = sentinel;
        try
        {
            foreach (bool themed in new[] { false, true })
            {
                host.Settings.StyleSettingsLikeChat = themed;
                ImGui.NewFrame();
                window.PreDraw();
                var during = style.WindowPadding;
                host.Settings.StyleSettingsLikeChat = !themed;
                window.PostDraw();
                ImGui.Render();
                Assert.Equal(!themed, during == sentinel);
                Assert.Equal(sentinel, style.WindowPadding);
            }
            host.Settings.StyleSettingsLikeChat = true;
            Assert.Contains("Use chat theme in settings", CaptureUtility(window));
            ui.UseDalamudSettings();
            Assert.False(host.Settings.StyleSettingsLikeChat);
            Assert.Equal(ChatAesthetic.Storybook, host.Settings.Aesthetic);
            Assert.Empty(host.Calls);
        }
        finally { style.WindowPadding = original; }
    }

    [Fact]
    public void SetupOpensOnceAndCanBeReopenedManually()
    {
        Frames(2);
        var wizard = (IWindow)Read(ui, "SetupWin")!;
        Assert.True(wizard.IsOpen);
        Assert.Contains("Choose your chat layout", CaptureUtility(wizard));
        wizard.IsOpen = false;
        wizard.OnClose();
        Assert.True(host.Settings.SetupCompleted);
        Frames(3);
        Assert.False(wizard.IsOpen);
        ui.OpenSetupWizard();
        Assert.True(wizard.IsOpen);
        Assert.Contains("Apply & Start Chatting", CaptureUtility(wizard));
        Assert.Empty(host.Calls);
    }

    [Theory]
    [InlineData("Style", "Recolour Studio")]
    [InlineData("Appearance", "Font")]
    [InlineData("Colours", "Only show player chat channels")]
    [InlineData("Tabs", "Add a tab")]
    [InlineData("Spam", "Fold")]
    [InlineData("Input", "Outside duties")]
    [InlineData("History", "Don't save tells")]
    [InlineData("About", "/pchat settings")]
    public void SettingsPagesRenderWithoutSideEffects(string page, string expected)
    {
        host.Settings.SetupCompleted = true;
        Frames(2);
        ui.OpenSettings();
        var window = (IWindow)Read(ui, "SettingsWin")!;
        Assert.True(window.IsOpen);
        var section = window.GetType().GetField("section", BindingFlags.Instance | BindingFlags.NonPublic)!;
        section.SetValue(window, Enum.Parse(section.FieldType, page));
        var labels = CaptureUtility(window);
        Assert.Contains(expected, labels);
        Assert.DoesNotContain("Last error:", labels);
        Assert.Empty(host.Calls);
    }

    // Locate the actual ImGui widget by its ID, including the current child window's ID seed.
    // Send press and release only after a hit. Everything stays inside the test context.
    private void ClickControl(IWindow window, string label)
    {
        DrawUtility(window);
        DrawUtility(window);
        var io = ImGui.GetIO();
        for (var y = 35; y < 800; y += 8)
        foreach (var x in new[] { 214, 271, 65, 367, 458, 569, 700, 810 })
        {
            io.AddMousePosEvent(x, y);
            DrawUtility(window);
            var hovered = context.HoveredWindow;
            if (hovered.IsNull || context.HoveredId == 0 || context.HoveredId != hovered.GetID(label)) continue;
            io.AddMouseButtonEvent(0, true);
            DrawUtility(window);
            io.AddMouseButtonEvent(0, false);
            DrawUtility(window);
            return;
        }
        Assert.Fail("Control was not clickable: " + label);
    }

    private IWindow HistoryPage()
    {
        host.Settings.SetupCompleted = true;
        Frames(2);
        ui.OpenSettings();
        var window = (IWindow)Read(ui, "SettingsWin")!;
        var field = window.GetType().GetField("section", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(window, Enum.Parse(field.FieldType, "History"));
        return window;
    }

    [Fact]
    public void HistorySwitchesExcludeTellsPauseAndRememberExclusions()
    {
        var window = HistoryPage();
        var settings = host.Settings;
        Assert.Contains("share local history", CaptureUtility(window));
        ClickControl(window, "Don't save tells");
        foreach (var channel in new[] { ChatChannel.TellIncoming, ChatChannel.TellOutgoing, ChatChannel.GmTell })
            Assert.Contains(channel, settings.HistoryExcludedChannels);
        Assert.DoesNotContain(ChatChannel.Party, settings.HistoryExcludedChannels);
        ClickControl(window, "Pause for this session");
        Assert.True(host.HistoryPaused);
        ClickControl(window, "Pause for this session");
        Assert.False(host.HistoryPaused);
        ClickControl(window, "Save chat history");
        Assert.False(settings.HistoryEnabled);
        Assert.DoesNotContain("Don't save tells", CaptureUtility(window));
        ClickControl(window, "Save chat history");
        Assert.True(settings.HistoryEnabled);
        Assert.Contains(ChatChannel.TellIncoming, settings.HistoryExcludedChannels);
        Assert.Empty(host.Calls);
    }

    [Fact]
    public void DeletingSharedHistoryCanBeCancelledAndNeedsConfirmation()
    {
        var window = HistoryPage();
        ClickControl(window, "Delete all history...");
        var prompt = CaptureUtility(window);
        Assert.Contains("Delete shared history", prompt);
        Assert.Contains("exported scenes will remain", prompt);
        Assert.Empty(host.Calls);
        ImGui.GetIO().AddKeyEvent(ImGuiKey.Escape, true);
        DrawUtility(window);
        ImGui.GetIO().AddKeyEvent(ImGuiKey.Escape, false);
        DrawUtility(window);
        Assert.Empty(host.Calls);
        Assert.DoesNotContain("Delete shared history", CaptureUtility(window));
        ClickControl(window, "Delete all history...");
        Assert.Empty(host.Calls);
        ClickControl(window, "Delete");
        Assert.Equal("delete test history", Assert.Single(host.Calls));
    }

    [Fact]
    public void CompletingWizardOpensChatWithoutSending()
    {
        Frames(2);
        var wizard = (IWindow)Read(ui, "SetupWin")!;
        Assert.True(wizard.IsOpen);
        ClickControl(wizard, "Apply & Start Chatting");
        Assert.True(host.Settings.SetupCompleted);
        Assert.False(wizard.IsOpen);
        Assert.True(main.IsOpen);
        Assert.Empty(host.Calls);
    }

    [Fact]
    public void DetachedTabReopensWithoutDuplicatingOrLosingTheOriginal()
    {
        host.Settings.SetupCompleted = true;
        host.Settings.HideTitleBar = false;
        Frames(2);
        var tab = host.Settings.Tabs[0];
        var open = ui.GetType().GetMethod("OpenExtraWindow", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Detach() => open.Invoke(ui, [tab.Id]);
        var windows = (WindowSystem)Read(ui, "windows")!;
        var count = windows.Windows.Count();
        Detach();
        Detach();
        Assert.Equal(tab.Id, Assert.Single(host.Settings.ExtraWindows).TabId);
        Assert.Equal(count + 1, windows.Windows.Count());
        var detached = windows.Windows.Single(w => w.GetType().Name == "ExtraChatWindow");
        DrawUtility(detached);
        detached.IsOpen = false;
        detached.OnClose();
        Assert.Empty(host.Settings.ExtraWindows);
        Assert.Equal(count, windows.Windows.Count());
        Assert.Contains(tab, host.Settings.Tabs);
        Detach();
        Assert.Equal(count + 1, windows.Windows.Count());
        Assert.Equal(tab.Id, Assert.Single(host.Settings.ExtraWindows).TabId);
        Assert.Empty(host.Calls);
    }
}
