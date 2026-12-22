// 0.2.0 release cut: what a public build must never reach (the local link, the WPF window, the companion controls),
// what is off for players (HUD scoot, developer diagnostics), and the sending rule as the public text states it.
using PrimeChat.Core;
using Xunit;

public class ReleaseGateTests
{
    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "PrimeChat.csproj"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("repo root not found");
    }

    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

    [Fact]
    public void Gates_AreOff_AndNotSettings()
    {
        Assert.False(ReleaseGates.CompanionLink);
        Assert.False(ReleaseGates.WpfWindow);
        Assert.Equal("diag.on", ReleaseGates.DiagnosticsSwitchFile);
        // read-only fields, not settings: no config file can turn them on
        Assert.DoesNotContain("CompanionLink", Src("Core/ChatSettings.cs"));
        Assert.DoesNotContain("WpfWindow", Src("Core/ChatSettings.cs"));
    }

    [Fact]
    public void Pipe_NeverStarts_WhenTheLinkGateIsOff()
    {
        var src = Src("Game/CompanionServer.cs");
        Assert.Contains("var want = ReleaseGates.CompanionLink && (", src);
        var start = src.IndexOf("private void Start()", StringComparison.Ordinal);
        Assert.True(start > 0);
        var body = src.Substring(start, 200);
        Assert.Contains("if (!ReleaseGates.CompanionLink) return;", body);
    }

    [Fact]
    public void WpfWindow_AndCompanion_AreUnreachable()
    {
        Assert.DoesNotContain("wpf", Src("Plugin.cs"), StringComparison.OrdinalIgnoreCase);
        var host = Src("Game/ChatHost.cs");
        Assert.Contains("if (!ReleaseGates.WpfWindow || !ReleaseGates.CompanionLink) return;", host);
        Assert.Contains("if (!ReleaseGates.CompanionLink) return false; // release build: never starts another program", host);
        Assert.Contains("if (ReleaseGates.CompanionLink) CompanionControls();", Src("UI/SettingsWindow.cs"));
    }

    private static int Count(string text, string what)
    {
        var n = 0;
        for (var i = text.IndexOf(what, StringComparison.Ordinal); i >= 0; i = text.IndexOf(what, i + what.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    private static string AllSources()
    {
        var root = Root();
        var sb = new System.Text.StringBuilder();
        foreach (var dir in new[] { "Core", "Game", "UI", "Desktop", "Contracts", "Shared" })
            foreach (var f in Directory.GetFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
                sb.Append(File.ReadAllText(f)).Append('\n');
        // the root files too (Plugin.cs, Configuration.cs, Services.cs), so a #define there is seen
        foreach (var f in Directory.GetFiles(root, "*.cs", SearchOption.TopDirectoryOnly))
            sb.Append(File.ReadAllText(f)).Append('\n');
        return sb.ToString();
    }

    [Fact]
    public void GatedEntryPoints_HaveNoOtherCallers()
    {
        var all = AllSources();
        // the WPF window is created in one place only, behind the gate
        Assert.Equal(1, Count(all, "new WpfSpike("));
        var host = Src("Game/ChatHost.cs");
        var toggle = host.IndexOf("public void ToggleWpfSpike()", StringComparison.Ordinal);
        Assert.True(toggle > 0 && host.IndexOf("new WpfSpike(", StringComparison.Ordinal) > host.IndexOf("if (!ReleaseGates.WpfWindow", toggle, StringComparison.Ordinal));
        // the companion launcher is called once, after its gate
        Assert.Equal(2, Count(all, "OpenApp(")); // its declaration and one call
        Assert.Equal(1, Count(all, "companion.OpenApp()"));
        // the pipe server starts from one place (Tick), and Start itself is gated
        Assert.Equal(1, Count(Src("Game/CompanionServer.cs"), "Start();"));
        // other programs are started only by the gated launcher and the "open history folder" button
        Assert.Equal(1, Count(Src("Game/CompanionServer.cs"), "Process.Start("));
        Assert.Equal(1, Count(Src("Game/LinkActions.cs"), "Process.Start("));
        Assert.Equal(2, Count(all, "Process.Start("));
        // the pipe is created in one place (CompanionServer.CreatePipe, only reached through the gated Start)
        Assert.Equal(1, Count(all, "NamedPipeServerStreamAcl.Create("));
        Assert.Equal(0, Count(all, "new NamedPipeServerStream("));
    }

    [Fact]
    public void ReleaseBuild_LeavesOutThePipe_TheLauncher_AndTheWpfWindow()
    {
        var proj = Src("PrimeChat.csproj");
        Assert.Contains("<ItemGroup Condition=\"'$(PrimeChatDev)' != 'true'\">", proj);
        Assert.Contains("<Compile Remove=\"Game\\CompanionServer.cs;Game\\WpfSpike.cs;Desktop\\**\" />", proj);
        // WPF is referenced only by the dev build
        var devGroup = proj.IndexOf("<PropertyGroup Condition=\"'$(PrimeChatDev)' == 'true'\">", StringComparison.Ordinal);
        Assert.True(devGroup >= 0);
        var devGroupEnd = proj.IndexOf("</PropertyGroup>", devGroup, StringComparison.Ordinal);
        var wpf = proj.IndexOf("<UseWPF>true</UseWPF>", StringComparison.Ordinal);
        Assert.True(wpf > devGroup && wpf < devGroupEnd);
        Assert.Equal(1, Count(proj, "<UseWPF>"));
        // the constant is defined only there, and no source file defines it itself
        var define = proj.IndexOf("PRIMECHAT_DEV", StringComparison.Ordinal);
        Assert.True(define > devGroup && define < devGroupEnd);
        Assert.Equal(1, Count(proj, "PRIMECHAT_DEV"));
        Assert.Equal(0, Count(AllSources(), "#define PRIMECHAT_DEV"));
        // any spelling C# accepts ("# define", two spaces, a tab, a no-break or other Unicode space), in any .cs file
        // of the plugin, any folder
        Assert.Empty(FilesDefiningTheDevConstant());
        // and no Directory.Build.props/.targets/.rsp (repository or above) or PrimeChat.csproj.user turns the dev build on
        Assert.Empty(BuildFilesTurningOnDev());
        // the host keeps the dev-only members behind the build constant
        // (the release build itself fails if a use of the removed files is left outside #if PRIMECHAT_DEV)
        var host = Src("Game/ChatHost.cs");
        var field = host.IndexOf("private readonly CompanionServer companion", StringComparison.Ordinal);
        var open = host.LastIndexOf("#if PRIMECHAT_DEV", field, StringComparison.Ordinal);
        var close = host.IndexOf("#endif", open, StringComparison.Ordinal);
        Assert.True(open >= 0 && open < field && field < close);
        Assert.Contains("public bool OpenCompanion() => false;", host);
        Assert.Contains("public void ToggleWpfSpike() { }", host);
    }

    private static readonly System.Text.RegularExpressions.Regex DevDefine = new(
        @"^[\p{Zs}\t\f\v]*#[\p{Zs}\t\f\v]*define[\p{Zs}\t\f\v]+PRIMECHAT_DEV\b", System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>Every .cs file the plugin build can see (all folders but tests, bin, obj) that defines the dev constant.</summary>
    internal static List<string> FilesDefiningTheDevConstant(string? root = null)
    {
        root ??= Root();
        var hits = new List<string>();
        foreach (var f in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            var top = rel.Split('/')[0];
            if (top is "tests" or "bin" or "obj" || rel.Contains("/bin/") || rel.Contains("/obj/")) continue;
            if (DevDefine.IsMatch(File.ReadAllText(f))) hits.Add(rel);
        }
        return hits;
    }

    /// <summary>Files MSBuild reads without being asked that mention the dev switch: Directory.Build.props/.targets/.rsp in
    /// the repository (any folder) or a folder above it, and PrimeChat.csproj.user.</summary>
    private static List<string> BuildFilesTurningOnDev()
    {
        var root = Root();
        var files = new List<string>();
        foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Build.rsp" })
        {
            files.AddRange(Directory.GetFiles(root, name, SearchOption.AllDirectories));
            for (var d = Path.GetDirectoryName(root); d != null; d = Path.GetDirectoryName(d))
                if (File.Exists(Path.Combine(d, name))) files.Add(Path.Combine(d, name));
        }
        if (File.Exists(Path.Combine(root, "PrimeChat.csproj.user"))) files.Add(Path.Combine(root, "PrimeChat.csproj.user"));
        return files.Where(f =>
        {
            var t = File.ReadAllText(f);
            return t.Contains("PrimeChatDev", StringComparison.OrdinalIgnoreCase) || t.Contains("PRIMECHAT_DEV", StringComparison.OrdinalIgnoreCase);
        }).ToList();
    }

    [Fact]
    public void DevDefine_IsSeenInEverySpelling()
    {
        foreach (var line in new[] { "#define PRIMECHAT_DEV", "#define  PRIMECHAT_DEV", "# define PRIMECHAT_DEV", "#define\tPRIMECHAT_DEV", "  #define PRIMECHAT_DEV // x", "#define PRIMECHAT_DEV", "# define PRIMECHAT_DEV" })
            Assert.Matches(DevDefine, "using System;\r\n" + line + "\r\n");
        Assert.DoesNotMatch(DevDefine, "#if PRIMECHAT_DEV\r\n#define PRIMECHAT_DEVX\r\n// #define PRIMECHAT_DEV\r\n");
    }

    [Fact]
    public void ReleaseBuild_HasNoLocalPathsInItsDebugFile()
    {
        // ContinuousIntegrationBuild maps the source paths in the embedded debug file to /_/... (see tests/ReleaseCheck)
        var proj = Src("PrimeChat.csproj");
        var group = proj.IndexOf("<PropertyGroup Condition=\"'$(Configuration)' == 'Release'\">", StringComparison.Ordinal);
        Assert.True(group >= 0);
        var end = proj.IndexOf("</PropertyGroup>", group, StringComparison.Ordinal);
        var ci = proj.IndexOf("<ContinuousIntegrationBuild>true</ContinuousIntegrationBuild>", StringComparison.Ordinal);
        Assert.True(ci > group && ci < end);
        Assert.Equal(1, Count(proj, "<ContinuousIntegrationBuild>"));
        Assert.DoesNotContain("<DeterministicSourcePaths>false", proj);
        Assert.DoesNotContain("<PathMap>", proj);
        // A Plogon archive can lack Git metadata. Supply a root so the SDK still maps the source tree.
        Assert.Contains("<SourceRoot Include=\"$(MSBuildProjectDirectory)/\"", proj);
    }

    [Fact]
    public void Diagnostics_OnlyWithTheSwitchFile_AndStallLinesAtDebug()
    {
        var host = Src("Game/ChatHost.cs");
        Assert.Contains("if (DiagnosticsOn) Stalls = new PrimeShared.StallMonitor(msg => { try { Svc.Log.Debug(", host);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(host, @"new PrimeShared\.StallMonitor\("));
        var diag = Src("Game/HideDiag.cs");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(diag, @"if \(!host\.DiagnosticsOn\) return;").Count);
    }

    [Fact]
    public void HudScoot_IsOffForNewAndOldConfigs()
    {
        Assert.False(new ChatSettings().ScootHudUnderChat);
        var s = new ChatSettings { ScootHudUnderChat = true };
        var v = 3;
        ConfigMigration.Apply(ref v, s);
        Assert.False(s.ScootHudUnderChat);
    }

    [Fact]
    public void PublicText_ExplainsNativePlayerMenu()
    {
        var listing = Src("PrimeChat.json");
        Assert.Contains("invite that player", listing);
        Assert.Contains("game's player menu", listing);
        var readme = Src("README.md");
        Assert.Contains("Invite to party", readme);
        Assert.Contains("Game player menu...", readme);
        Assert.DoesNotContain("targets that player for a moment", readme);
    }
}
