using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using Dalamud.Plugin;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Offscreen;

public class LifecycleTests
{
    // Configuration.Load reads a FileInfo and falls back to GetPluginConfig on first run.
    // No calls to the user's real Dalamud instance, plugin configuration or history.
    public class FakePluginInterface : DispatchProxy
    {
        public FileInfo File = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_ConfigFile" => File,
            "GetPluginConfig" => null,
            _ => throw new NotSupportedException(method?.Name),
        };
    }

    private static Configuration Load(string file)
    {
        var pi = DispatchProxy.Create<IDalamudPluginInterface, FakePluginInterface>();
        ((FakePluginInterface)pi).File = new FileInfo(file);
        return Configuration.Load(pi);
    }

    [Fact]
    public void FreshProfileStartsWithSetupAndDefaultLocalRetention()
    {
        var folder = Directory.CreateTempSubdirectory("PrimeChat-settings-");
        try
        {
            var cfg = Load(Path.Combine(folder.FullName, "PrimeChat.json"));
            Assert.False(cfg.Initialised);
            Assert.False(cfg.Settings.SetupCompleted);
            Assert.True(cfg.Settings.HistoryEnabled);
            Assert.Equal(60, cfg.Settings.HistoryRetentionDays);
            Assert.Equal(256, cfg.Settings.HistoryMaxTotalMb);
            Assert.DoesNotContain(ChatChannel.TellIncoming, cfg.Settings.HistoryExcludedChannels);
            Assert.Empty(folder.GetFiles());
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void UpgradeKeepsCustomTabsAndPrivacyAndOnlyRunsOnce()
    {
        var folder = Directory.CreateTempSubdirectory("PrimeChat-settings-");
        try
        {
            var path = Path.Combine(folder.FullName, "PrimeChat.json");
            File.WriteAllText(path, """
                {"Version":7,"Initialised":true,"Settings":{"SetupCompleted":true,
                "FontSizePx":23,"Tabs":[{"Id":"test","Name":"Social","Channels":[10,14]}],
                "HistoryEnabled":false,"HistoryExcludedChannels":[12,13]}}
                """);
            var cfg = Load(path);
            Assert.True(cfg.MigratedThisLoad);
            Assert.False(cfg.Settings.SetupCompleted);
            Assert.Equal(ConfigMigration.CurrentVersion, cfg.Version);
            cfg.Settings.SetupCompleted = true;
            File.WriteAllText(path, Newtonsoft.Json.JsonConvert.SerializeObject(cfg));
            var restored = Load(path);
            Assert.False(restored.MigratedThisLoad);
            Assert.True(restored.Settings.SetupCompleted);
            Assert.False(restored.Settings.HistoryEnabled);
            Assert.Contains(ChatChannel.TellIncoming, restored.Settings.HistoryExcludedChannels);
            Assert.Equal(23, restored.Settings.FontSizePx);
            Assert.Equal("Social", Assert.Single(restored.Settings.Tabs).Name);
            Assert.False(File.Exists(path + ".unreadable"));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void InvalidSettingPreservesOriginalAndRepairsOnlyBadValues()
    {
        var folder = Directory.CreateTempSubdirectory("PrimeChat-settings-");
        try
        {
            var path = Path.Combine(folder.FullName, "PrimeChat.json");
            const string input = """
                {"Initialised":true,"Settings":{"HistoryEnabled":false,"HistoryMaxTotalMb":"wrong",
                "FontSizePx":200,"Tabs":[{"Id":"same","Name":"First"},{"Id":"same","Name":"Second"}]}}
                """;
            File.WriteAllText(path, input);
            var cfg = Load(path);
            Assert.Equal(input, File.ReadAllText(path + ".unreadable"));
            Assert.Equal(input, File.ReadAllText(path));
            Assert.False(cfg.Settings.HistoryEnabled);
            Assert.Equal(40, cfg.Settings.FontSizePx);
            Assert.Equal(new ChatSettings().HistoryMaxTotalMb, cfg.Settings.HistoryMaxTotalMb);
            Assert.Equal(2, cfg.Settings.Tabs.Select(t => t.Id).Distinct().Count());
        }
        finally { folder.Delete(true); }
    }

    // Create a form on its own STA thread. Never call Open, Show or Application.Run.
    // All keyboard events go directly to one private TextBox. Sends drain into a list.
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void HiddenDesktopFormQueuesOneTellAndPreservesOutstandingEdits(bool success, bool typeAhead)
    {
        OnSta(() => CheckDesktop(success, typeAhead));
    }

    [Fact]
    public void DesktopRollCapturesTheFocusedTabBeforeTheWindowSwitches() => OnSta(() =>
    {
        var assembly = typeof(ChatStore).Assembly;
        var hostType = assembly.GetType("PrimeChat.Game.DesktopWindowHost", true)!;
        var formType = assembly.GetType("PrimeChat.Game.DesktopForm", true)!;
        var tabs = TabPresets.Defaults();
        var store = new ChatStore(500, tabs);
        using var host = (IDisposable)Activator.CreateInstance(hostType, store)!;
        var queue = (DesktopSendQueue)hostType.GetProperty("Sends")!.GetValue(host)!;
        var fc = tabs.First(t => t.PresetKey == TabPresets.FreeCompany);
        using var form = (Form)Activator.CreateInstance(formType, host, store, fc.Id)!;
        const BindingFlags local = BindingFlags.Instance | BindingFlags.NonPublic;
        var input = (TextBox)formType.GetField("input", local)!.GetValue(form)!;
        var channels = (ComboBox)formType.GetField("channelBox", local)!.GetValue(form)!;
        var tabBox = (ComboBox)formType.GetField("tabBox", local)!.GetValue(form)!;
        channels.SelectedIndex = SendChannels.All.ToList().IndexOf(SendChannel.Ls1);
        input.Text = "/dice 20";
        typeof(Control).GetMethod("OnKeyDown", local)!.Invoke(input, [new KeyEventArgs(Keys.Enter)]);
        tabBox.SelectedIndex = 0;
        var sends = new List<DesktopSend>();
        Assert.True(queue.Drain(line => { sends.Add(line); return null; }));
        var captured = Assert.Single(sends);
        Assert.Equal(SendChannel.FreeCompany, captured.Channel);
        Assert.Equal("/dice 20", captured.Text);
        Assert.False(form.Visible);
    });

    private static void OnSta(Action run)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { run(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Hidden desktop window stalled.");
        failure?.Throw();
    }

    private static void CheckDesktop(bool success, bool typeAhead)
    {
        var assembly = typeof(ChatStore).Assembly;
        var hostType = assembly.GetType("PrimeChat.Game.DesktopWindowHost", true)!;
        var formType = assembly.GetType("PrimeChat.Game.DesktopForm", true)!;
        var store = new ChatStore(500, TabPresets.Defaults());
        using var host = (IDisposable)Activator.CreateInstance(hostType, store)!;
        var queue = (DesktopSendQueue)hostType.GetProperty("Sends")!.GetValue(host)!;
        using var form = (Form)Activator.CreateInstance(formType, host, store, null)!;
        const BindingFlags local = BindingFlags.Instance | BindingFlags.NonPublic;
        var input = (TextBox)formType.GetField("input", local)!.GetValue(form)!;
        void Enter(bool down) => typeof(Control).GetMethod(down ? "OnKeyDown" : "OnKeyUp", local)!
            .Invoke(input, [new KeyEventArgs(Keys.Enter)]);
        void Tick() => formType.GetMethod("OnTick", local)!.Invoke(form, null);
        var sends = new List<DesktopSend>();
        bool Drain() => queue.Drain(line => { sends.Add(line); return null; });

        Assert.False(form.Visible);
        input.Text = "/t Test Sender@Lich";
        Enter(true);
        Enter(false);
        Assert.False(Drain());
        input.Text = "first draft";
        Enter(true);
        Assert.True(Drain());
        var line = Assert.Single(sends);
        Assert.Equal(SendChannel.Tell, line.Channel);
        Assert.Equal("Test Sender@Lich", line.Target);
        Assert.Equal("first draft", line.Text);
        if (typeAhead) input.Text = "next draft";
        queue.Complete(line.Id, success, success ? "" : "test rejection");
        Tick();
        Enter(true);
        Enter(false);
        Tick();
        Assert.False(Drain());
        Assert.Equal(typeAhead ? "next draft" : success ? "" : "first draft", input.Text);
        Assert.False(form.Visible);
    }
}
