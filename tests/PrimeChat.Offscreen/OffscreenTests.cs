using System.Collections;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.GamePad;
using Dalamud.Interface.Windowing;
using PrimeChat.Core;
using PrimeChat.UI;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PrimeChat.Offscreen;

// Each case has a private ImGui context. No platform backend, OS window, game process,
// plugin entry point, input device or clipboard is used. Draw data stays in memory.
public unsafe partial class OffscreenTests : IDisposable
{
    private readonly ImGuiContextPtr context = ImGui.CreateContext();
    private readonly TestHost host = new();
    private readonly List<string> errors = [];
    private readonly ChatUi ui;
    private readonly IWindow main;
    private int width = 640;

    public OffscreenTests()
    {
        var io = ImGui.GetIO();
        io.DisplaySize = new(1600, 900);
        io.DeltaTime = 1f / 60;
        io.IniFilename = null;
        io.Fonts.AddFontDefault();
        io.Fonts.Build();
        ChatUi.ErrorLog = errors.Add;
        var windows = new WindowSystem("Isolated");
        ui = new ChatUi(host, windows);
        main = windows.Windows.First();
    }

    public void Dispose()
    {
        try { ui.Dispose(); host.History.Dispose(); }
        finally { ChatUi.ErrorLog = null; ImGui.DestroyContext(context); }
    }

    private static object? Read(object instance, string name)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var type = instance.GetType();
        if (type.GetField(name, flags) is { } field) return field.GetValue(instance);
        if (type.GetProperty(name, flags) is { } property) return property.GetValue(instance);
        throw new MissingMemberException(type.Name, name);
    }

    private object Feed => Read(main, "feed")!;
    private object Input => Read(ui, "Input")!;
    private TabDefinition Current => (TabDefinition)Read(ui, "CurrentTab")!;
    private bool menu, modal;
    private void Frames(int count = 1, string? capture = null)
    {
        for (var i = 0; i < count; i++)
        {
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(new(10, 10));
            ImGui.SetNextWindowSize(new(width, 380));
            main.PreDraw();
            ImGui.Begin("Chat");
            if (capture != null) ImGui.LogToFile(10, capture);
            if (host.Settings.Aesthetic == ChatAesthetic.Legacy)
            {
                // Legacy's tab strip waits for the game's UiBuilder.IconFont. Draw its actual feed
                // directly with the sandbox font, leaving that game-only strip out of this check.
                const BindingFlags local = BindingFlags.Instance | BindingFlags.NonPublic;
                ui.GetType().GetMethod("BeginFrame", local)!.Invoke(ui, null);
                main.GetType().GetMethod("GatherFonts", local)!.Invoke(main, null);
                Feed.GetType().GetMethod("Draw")!.Invoke(Feed,
                    [host.Settings.Tabs[0], new System.Numerics.Vector2(0, 280), Read(ui, "Fonts"), 1f]);
            }
            else main.Draw();
            menu = ImGui.IsPopupOpen("##pc_linkmenu");
            modal = ImGui.IsPopupOpen("Open link?##pc_url");
            if (capture != null) ImGui.LogFinish();
            ImGui.End();
            main.PostDraw();
            ImGui.Render();
            Assert.True(errors.Count == 0, string.Join("\n", errors));
            Assert.True(ImGui.GetDrawData().TotalVtxCount > 100);
        }
    }

    private void Add(LinkInfo link, string text)
    {
        host.Store.Add(new ChatMessage
        {
            Channel = ChatChannel.Say, Time = DateTimeOffset.UtcNow,
            Segments = [new Segment { Link = link, Text = text }]
        });
        Frames(4);
    }

    [Theory]
    [InlineData("*waves*", "waves", true, true)]
    [InlineData("*waves*", "*waves*", false, false)]
    [InlineData("**bold**", "bold", true, false)]
    [InlineData("**", "**", true, false)]
    public void OnlyStyledRpActionsHideTheSenderWhenTogglingModes(string original, string visible, bool marks, bool hideInRp)
    {
        host.Settings.Aesthetic = ChatAesthetic.AetherGlass;
        host.Settings.TextMarks = marks;
        host.Store.Add(new ChatMessage
        {
            Channel = ChatChannel.Say, Time = DateTimeOffset.UtcNow, SenderName = "Test Sender",
            Segments = [new Segment { Text = original }]
        });

        void Check(bool expectSender)
        {
            Frames(4);
            var lines = ((IEnumerable)Read(Feed, "lines")!).Cast<object>();
            var layout = lines.Select(line => Read(line, "Layout")).First(l => l != null)!;
            var runs = ((IEnumerable)Read(layout, "Runs")!).Cast<object>();
            var text = string.Concat(runs.Select(r => (string?)Read(r, "Text")));
            Assert.Contains(visible, text);
            Assert.Equal(expectSender, text.Contains("Test Sender"));
        }

        Check(true);
        Assert.True(ui.ToggleRpMode());
        Check(!hideInRp);
        Assert.False(ui.ToggleRpMode());
        Check(true);
    }

    [Theory]
    [InlineData(ChatAesthetic.Legacy)]
    [InlineData(ChatAesthetic.AetherGlass)]
    [InlineData(ChatAesthetic.Chronicle)]
    [InlineData(ChatAesthetic.TomestoneHud)]
    [InlineData(ChatAesthetic.Storybook)]
    public void ResizeReflowsLinkedText(ChatAesthetic aesthetic)
    {
        host.Settings.Aesthetic = aesthetic;
        var map = LinkInfo.ForMap(128, 12, 1000, 2000, 5, 6, "Test map");
        width = 360;
        Add(map, string.Concat(Enumerable.Repeat("Location marker ", 30)));
        int CountLines()
        {
            var lines = ((IEnumerable)Read(Feed, "lines")!).Cast<object>().ToArray();
            var messages = lines.Where(l => Read(l, "Layout") != null).ToList();
            Assert.NotEmpty(messages);
            var layout = Read(messages[0], "Layout")!;
            var runs = ((IEnumerable)Read(layout, "Runs")!).Cast<object>();
            var linked = runs.Where(r => Read(r, "Link") is LinkInfo { Kind: LinkKind.Map }).ToArray();
            Assert.NotEmpty(linked);
            foreach (var run in linked)
            {
                Assert.Equal(12u, ((LinkInfo)Read(run, "Link")!).MapId);
                var x = (float)Read(run, "X")!;
                var w = (float)Read(run, "W")!;
                Assert.InRange(x, 0, width);
                Assert.InRange(x + w, x, width);
            }
            return messages.Count;
        }
        var narrow = CountLines();
        width = 1080;
        Frames(4);
        Assert.True(CountLines() < narrow);
        Assert.Empty(host.Calls);
    }

    // Find a genuine hovered span, then press and release through this context's input queue.
    private void Click(LinkInfo link)
    {
        var painter = Read(Feed, "painter")!;
        var top = (float)Read(painter, "feedTopY")!;
        var bottom = (float)Read(painter, "feedBottomY")!;
        var io = ImGui.GetIO();
        for (var y = top + 5; y < bottom; y += 9)
        for (var x = 25; x < width; x += 32)
        {
            io.AddMousePosEvent(x, y);
            Frames();
            if (Read(painter, "hoveredLink") is not LinkInfo hit || !HistoryCodec.LinkEquals(link, hit)) continue;
            io.AddMouseButtonEvent(0, true);
            Frames();
            io.AddMouseButtonEvent(0, false);
            Frames(3);
            return;
        }
        Assert.Fail("Link never became hoverable.");
    }

    [Fact]
    public void MapClickDispatchesOnce()
    {
        var link = LinkInfo.ForMap(128, 12, 1000, 2000, 5, 6, "Test map");
        Add(link, "Test map (5, 6)");
        Click(link);
        Assert.Equal("map:12", Assert.Single(host.Calls));
    }

    [Fact]
    public void UrlNeedsConfirmationAndEscapeCancels()
    {
        var link = LinkInfo.ForUrl("https://example.org/test");
        Add(link, link.Url);
        Click(link);
        Assert.True(modal);
        ImGui.GetIO().AddKeyEvent(ImGuiKey.Escape, true);
        Frames();
        Assert.False(modal);
        Assert.Empty(host.Calls);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PlayerMenuRechecksActionsDuringPvpOrZoning(bool pvp, bool zoning)
    {
        var link = LinkInfo.ForPlayer("Test Sender", 36, "Lich");
        Add(link, "Test Sender@Lich");
        Click(link);
        Assert.True(menu);
        string MenuLabels()
        {
            var capture = Path.GetTempFileName();
            try
            {
                Frames(capture: capture);
                Assert.True(menu);
                return File.ReadAllText(capture);
            }
            finally { File.Delete(capture); }
        }
        var normal = MenuLabels();
        string[] actions = ["Game player menu...", "Invite to party", "Examine",
            "View Adventurer Plate", "View search info", "Target"];
        foreach (var action in actions) Assert.Contains(action, normal);
        var gate = typeof(ChatStore).Assembly.GetType("PrimeChat.Core.PlayerActionTarget")!
            .GetMethod("Available", BindingFlags.Static | BindingFlags.NonPublic)!;
        host.PlayerActionsAvailable = (bool)gate.Invoke(null, [true, true, pvp, zoning])!;
        var restricted = MenuLabels();
        foreach (var action in actions) Assert.DoesNotContain(action, restricted);
        Assert.Contains("Send a tell", restricted);
        Assert.Contains("Copy name", restricted);
        Assert.Empty(host.Calls);
    }

    [Theory]
    [InlineData("Game player menu...", "Menu")]
    [InlineData("Invite to party", "Invite")]
    [InlineData("Examine", "Examine")]
    [InlineData("View Adventurer Plate", "Plate")]
    [InlineData("View search info", "SearchInfo")]
    [InlineData("Target", "Target")]
    public void PlayerActionRequestsOnlyTheClickedWorld(string label, string expected)
    {
        var link = LinkInfo.ForPlayer("Test Sender", 36, "Lich");
        Add(link, "Test Sender@Lich");
        Click(link);
        Assert.True(menu);
        Assert.Equal(1, context.OpenPopupStack.Size);
        var popup = new ImGuiWindowPtr(context.OpenPopupStack[0].Window);
        Assert.False(popup.IsNull);
        var menuId = popup.GetID(label);
        var io = ImGui.GetIO();
        for (var y = 4; y < popup.Size.Y; y += 6)
        {
            io.AddMousePosEvent(popup.Pos.X + popup.Size.X * 0.5f, popup.Pos.Y + y);
            Frames();
            if (context.HoveredId != menuId) continue;
            Assert.Empty(host.Calls);
            io.AddMouseButtonEvent(0, true);
            Frames();
            io.AddMouseButtonEvent(0, false);
            Frames(2);
            break;
        }
        Assert.Equal($"{expected}:Test Sender:36", Assert.Single(host.Calls));
        Assert.False(menu);
    }

    [Theory]
    [InlineData("/dice", "/dice fc")]
    [InlineData("/dice 20", "/dice fc 20")]
    [InlineData("/me waves", "/fc *waves*")]
    [InlineData("/dice l2 20", "/dice l2 20")]
    [InlineData("/p hello", "/p hello")]
    [InlineData("ordinary", "/l1 ordinary")]
    public void FocusedCompanyTabWithLinkshellPicker(string typed, string expected)
    {
        Frames(3);
        var fc = host.Settings.Tabs.First(t => t.PresetKey == TabPresets.FreeCompany);
        var tabs = Read(main, "Tabs")!;
        tabs.GetType().GetMethod("Select")!.Invoke(tabs, [fc.Id]);
        Frames(4);
        Assert.Equal(fc.Id, Current.Id);
        Input.GetType().GetMethod("SetChannel")!.Invoke(Input, [SendChannel.Ls1, null, true]);
        Frames(3);
        var io = ImGui.GetIO();
        foreach (var c in typed) io.AddInputCharacter(c);
        Frames(3);
        Assert.Empty(host.Calls);
        io.AddKeyEvent(ImGuiKey.Enter, true);
        Frames(3);
        io.AddKeyEvent(ImGuiKey.Enter, false);
        Frames(2);
        Assert.Equal(expected, Assert.Single(host.Calls));
        Assert.Equal(SendChannel.Ls1, (SendChannel)Read(Input, "Channel")!);
    }

    [Fact]
    public void KeyboardTellRoutesOnceToSelectedWorld()
    {
        Frames(3);
        ui.StartTellFromGame("Test Sender@Lich");
        Frames(4);
        Assert.True((bool)Read(Input, "Active")!);
        var io = ImGui.GetIO();
        foreach (var c in "hello") io.AddInputCharacter(c);
        Frames(2);
        Assert.Empty(host.Calls);
        io.AddKeyEvent(ImGuiKey.Enter, true);
        Frames(40);
        io.AddKeyEvent(ImGuiKey.Enter, false);
        Frames(2);
        Assert.Equal("/t Test Sender@Lich hello", Assert.Single(host.Calls));
    }

    [Fact]
    public void PadChangesTabAndStartReturnsControl()
    {
        Frames(3);
        var initial = Current.Id;
        host.Pad = new(true, GamepadButtons.R1, GamepadButtons.R1, default, default);
        Frames();
        host.Pad = host.Pad with { Pressed = 0 };
        Frames(4);
        Assert.NotEqual(initial, Current.Id);
        host.Pad = new(true, GamepadButtons.L1, GamepadButtons.L1, default, default);
        Frames();
        Assert.Equal(initial, Current.Id);
        host.Pad = new(true, GamepadButtons.Start, GamepadButtons.Start, default, default);
        Frames();
        Assert.False(host.Pad.PadMode);
        Assert.Empty(host.Calls);
    }
}
