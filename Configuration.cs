// See docs/dev/DESIGN.md §6.1.
using System;
using System.Collections.Generic;
using System.IO;
using Dalamud.Configuration;
using Dalamud.Plugin;
using Newtonsoft.Json;
using PrimeChat.Core;

namespace PrimeChat;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    /// <summary>Config version (see Core ConfigMigration). A file without one counts as current.</summary>
    public int Version { get; set; } = ConfigMigration.CurrentVersion;

    /// <summary>Everything the player can change. Edited in place by the UI (C); persisted here.</summary>
    public ChatSettings Settings { get; set; } = new();

    /// <summary>First run done (default tabs created).</summary>
    public bool Initialised { get; set; }

    /// <summary>A one-time migration ran while loading: Plugin saves once so it does not run again.</summary>
    [JsonIgnore]
    public bool MigratedThisLoad { get; private set; }

    public void Save() => Svc.PluginInterface.SavePluginConfig(this);

    /// <summary>
    /// Loads the config. Reads the file itself with ObjectCreationHandling.Replace: with Dalamud's default loader
    /// Newtonsoft APPENDS saved list/set items onto the defaults in ChatSettings (LootKeywords would grow on every load,
    /// and a combat channel the player removed from HistoryExcludedChannels would come back). Falls back to Dalamud's
    /// loader, then to defaults. Never throws.
    /// </summary>
    public static Configuration Load(IDalamudPluginInterface pi)
    {
        Configuration? cfg = null;
        try
        {
            var file = pi.ConfigFile;
            if (file.Exists)
            {
                var json = File.ReadAllText(file.FullName);
                cfg = JsonConvert.DeserializeObject<Configuration>(json, new JsonSerializerSettings
                {
                    ObjectCreationHandling = ObjectCreationHandling.Replace,
                    TypeNameHandling = TypeNameHandling.None,
                    MissingMemberHandling = MissingMemberHandling.Ignore,
                    MetadataPropertyHandling = MetadataPropertyHandling.Default, // "$type" is read as metadata and ignored (TypeNameHandling.None)
                    Error = (_, e) => e.ErrorContext.Handled = true, // a bad field keeps its default, not the whole file
                });
            }
        }
        catch (Exception ex)
        {
            try { Svc.Log.Warning(ex, "PrimeChat: config file could not be read, trying Dalamud's loader"); } catch { }
            cfg = null;
        }
        if (cfg == null)
        {
            try { cfg = pi.GetPluginConfig() as Configuration; }
            catch (Exception ex) { try { Svc.Log.Warning(ex, "PrimeChat: config not loaded, using defaults"); } catch { } }
        }
        cfg ??= new Configuration();
        cfg.Repair();
        var version = cfg.Version;
        cfg.MigratedThisLoad = ConfigMigration.Apply(ref version, cfg.Settings);
        cfg.Version = version;
        return cfg;
    }

    /// <summary>Nulls from old/edited files become defaults; duplicates are dropped.</summary>
    private void Repair()
    {
        var d = new ChatSettings();
        Settings ??= d;
        var s = Settings;
        s.ColourOverrides ??= new Dictionary<ChatChannel, uint>();
        s.Spam ??= d.Spam;
        foreach (var kv in d.Spam)
            if (!s.Spam.ContainsKey(kv.Key)) s.Spam[kv.Key] = kv.Value;
        s.LootKeywords ??= d.LootKeywords;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        s.LootKeywords.RemoveAll(k => string.IsNullOrEmpty(k) || !seen.Add(k));
        s.Tabs ??= new List<TabDefinition>();
        s.Tabs.RemoveAll(t => t == null);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in s.Tabs)
        {
            if (string.IsNullOrEmpty(t.Id) || !ids.Add(t.Id)) { t.Id = Guid.NewGuid().ToString("N"); ids.Add(t.Id); }
            t.Name ??= "Tab";
            t.Channels ??= new HashSet<ChatChannel>();
            t.Rules ??= new List<FilterRule>();
            t.Rules.RemoveAll(r => r == null);
            foreach (var r in t.Rules) r.Pattern ??= "";
        }
        s.HistoryExcludedChannels ??= d.HistoryExcludedChannels;
        s.HighlightKeywords ??= new List<string>();
        var kw = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        s.HighlightKeywords.RemoveAll(k => string.IsNullOrWhiteSpace(k) || !kw.Add(k.Trim()));
        s.MentionSoundId = Math.Clamp(s.MentionSoundId, 1, 16);
        s.TellSoundId = Math.Clamp(s.TellSoundId, 1, 16);
        if (!float.IsFinite(s.PopOutX + s.PopOutY + s.PopOutW + s.PopOutH + s.InGameX + s.InGameY + s.InGameW + s.InGameH))
            s.PopOutX = s.PopOutY = s.PopOutW = s.PopOutH = s.InGameX = s.InGameY = s.InGameW = s.InGameH = 0;
        if (!float.IsFinite(s.FontSizePx)) s.FontSizePx = d.FontSizePx;
        s.FontSizePx = Math.Clamp(s.FontSizePx, 12f, 40f);
    }
}
