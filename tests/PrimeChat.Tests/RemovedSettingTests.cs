// 0.3.0.4: the optional after-duty message was removed. A config saved by 0.3.0.0-0.3.0.3 still holds its "Gg" block;
// it must load without errors (no ".unreadable" copy) and keep every other setting.
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

public class RemovedSettingTests
{
    private sealed class Stored
    {
        public int Version { get; set; } = ConfigMigration.CurrentVersion;
        public ChatSettings Settings { get; set; } = new();
    }

    private const string Saved =
        "{\"$type\":\"PrimeChat.Configuration, PrimeChat\",\"Version\":4,\"Settings\":{\"$type\":\"PrimeChat.Core.ChatSettings, PrimeChat\"," +
        "\"AutoChannel\":false," +
        "\"Gg\":{\"$type\":\"PrimeChat.Core.GgSettings, PrimeChat\",\"Enabled\":true,\"Messages\":\"GGWP\\nty all\",\"DelaySeconds\":5.0,\"Channel\":1}," +
        "\"CompactMode\":true}}";

    [Fact]
    public void OldConfigWithGgBlock_LoadsWithoutErrors_LikeConfigurationLoad()
    {
        // the settings Configuration.Load reads the file with
        var errors = 0;
        var cfg = JsonConvert.DeserializeObject<Stored>(Saved, new JsonSerializerSettings
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            TypeNameHandling = TypeNameHandling.None,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            MetadataPropertyHandling = MetadataPropertyHandling.Default,
            Error = (_, e) => { e.ErrorContext.Handled = true; errors++; },
        })!;
        Assert.Equal(0, errors);
        Assert.False(cfg.Settings.AutoChannel);
        Assert.True(cfg.Settings.CompactMode);
        Assert.DoesNotContain("\"Gg\":", JsonConvert.SerializeObject(cfg.Settings));
    }

    [Fact]
    public void OldConfigWithGgBlock_LoadsWithoutErrors_WithDalamudsFallbackLoader()
    {
        // Dalamud's own loader (the fallback in Configuration.Load) uses TypeNameHandling.Objects; the unknown member's
        // value is skipped, so its "$type" naming a type that no longer exists is never resolved
        var cfg = JsonConvert.DeserializeObject<Stored>(Saved, new JsonSerializerSettings
        {
            TypeNameHandling = TypeNameHandling.Objects,
            SerializationBinder = new SameAssemblyBinder(),
        })!;
        Assert.False(cfg.Settings.AutoChannel);
        Assert.True(cfg.Settings.CompactMode);
    }

    [Fact]
    public void ConfigurationLoad_StillIgnoresUnknownMembers()
    {
        var src = TestSource.Read("Configuration.cs");
        var load = TestSource.Body(src, "public static Configuration Load(");
        Assert.Contains("MissingMemberHandling = MissingMemberHandling.Ignore", load);
        Assert.Contains("TypeNameHandling = TypeNameHandling.None", load);
        Assert.DoesNotContain("GgSettings", TestSource.Read("Core", "ChatSettings.cs"));
    }

    // "PrimeChat.Core.ChatSettings, PrimeChat" names the plugin's assembly; in the tests the Core sources are compiled
    // into the test assembly, so the binder maps PrimeChat's types to this one (an unknown type still fails here).
    private sealed class SameAssemblyBinder : Newtonsoft.Json.Serialization.DefaultSerializationBinder
    {
        public override Type BindToType(string? assemblyName, string typeName)
        {
            if (typeName == "PrimeChat.Configuration") return typeof(Stored);
            var t = typeof(ChatSettings).Assembly.GetType(typeName);
            return t ?? throw new JsonSerializationException("unknown type " + typeName);
        }
    }
}
