// 2026-12-17: a tester's game crashed in the graphics driver a moment after /pchat closed the main window while a
// detached tab window stayed open. The detached window drew icons from texture handles only the main window refreshed.
// The UI parts are not compiled offline, so these read the source for the wiring.
using Xunit;

public class DetachedWindowFrameTests
{
    [Fact]
    public void IconTextureHandlesCountOnlyInTheFrameTheyWereRead()
    {
        var src = TestSource.Read("UI", "ChatIcons.cs");
        var sync = TestSource.Body(src, "public static void SyncAtlases(");
        Assert.Contains("atlasFrame = frame;", sync);
        var draw = TestSource.Body(src, "public static void Draw(");
        Assert.Contains("AtlasReady[packIdx] && atlasFrame == ImGui.GetFrameCount()", draw);
    }

    [Fact]
    public void ADetachedWindowDoesThePerFrameSetupItself()
    {
        var draw = TestSource.Body(TestSource.Read("UI", "ExtraChatWindow.cs"), "public override void Draw()");
        Assert.Contains("ui.BeginFrame();", draw);
        Assert.Contains("ui.FontsFrame != ImGui.GetFrameCount()", draw);
        Assert.Contains("ui.Main.GatherFonts();", draw);
        Assert.DoesNotContain("ui.Fonts.RegularSize <= 0f", draw); // fonts read once and kept for later frames
        Assert.True(draw.IndexOf("ui.BeginFrame();", System.StringComparison.Ordinal) < draw.IndexOf("feed.Draw(", System.StringComparison.Ordinal));
    }

    [Fact]
    public void ADetachedWindowIsHiddenWhileTheMainWindowIsClosed()
    {
        var src = TestSource.Read("UI", "ExtraChatWindow.cs");
        Assert.Contains("public override bool DrawConditions() => ui.Host.IsLoggedIn && ui.Main.IsOpen;", src);
        Assert.Contains("InGameHudRect => IsOpen && ui.Main.IsOpen &&", src); // a hidden window moves no game HUD
    }

    [Fact]
    public void ThePerFrameSetupRunsOncePerFrameWhicheverWindowAsks()
    {
        var begin = TestSource.Body(TestSource.Read("UI", "ChatUi.cs"), "internal void BeginFrame()");
        Assert.Contains("if (imFrame == begunFrame) return;", begin);
        Assert.Contains("ChatIcons.SyncAtlases(Host);", begin);
        var gather = TestSource.Body(TestSource.Read("UI", "ChatWindow.cs"), "internal void GatherFonts()");
        Assert.Contains("ui.FontsFrame = ImGui.GetFrameCount();", gather);
    }
}
