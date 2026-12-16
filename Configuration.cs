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

    public void Save()
    {
        lock (stateLock)
        {
            pendingJson = null; // this write is newer than anything queued
            minSeq = ++seq;     // and than a write the background writer has already taken
        }
        lock (ioLock) Svc.PluginInterface.SavePluginConfig(this);
    }

    // ---- saving without stalling the game thread --------------------------------------------------------------
    // The object is serialised on the game thread (cheap once Newtonsoft knows the types, and nothing edits the settings
    // mid-serialise because the UI runs on that same thread); only the file write goes to one background writer, latest
    // write wins. Same format as Dalamud's own save (type names on objects), so its loader still reads the file.
    private static readonly JsonSerializerSettings SaveSettings = new()
    {
        TypeNameHandling = TypeNameHandling.Objects,
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        Formatting = Formatting.Indented,
    };

    private readonly object stateLock = new(); // held for a moment only: the game thread never waits on the file write
    private readonly object ioLock = new();    // held while the file is written
    private string? pendingJson;
    private long pendingSeq, seq, minSeq;
    private bool writerRunning;

    /// <summary>The last background write failed; the caller saves again.</summary>
    [JsonIgnore]
    public volatile bool WriteFailed;

    /// <summary>Slowest background file write in ms (diag).</summary>
    [JsonIgnore]
    public double WriteSlowestMs;

    /// <summary>Runs the serialiser once on a throw-away object (warm-up thread), so the first real save is not cold.</summary>
    public static void WarmSerializer()
    {
        try { JsonConvert.SerializeObject(new Configuration(), SaveSettings); } catch (Exception) { }
    }

    /// <summary>Game thread: serialise now, write in the background. Throws only if serialising fails.</summary>
    public void SaveAsync()
    {
        var json = JsonConvert.SerializeObject(this, SaveSettings);
        var file = Svc.PluginInterface.ConfigFile.FullName;
        lock (stateLock)
        {
            pendingJson = json;
            pendingSeq = ++seq;
            if (writerRunning) return;
            writerRunning = true;
        }
        System.Threading.Tasks.Task.Run(() => WriteLoop(file));
    }

    private void WriteLoop(string file)
    {
        while (true)
        {
            string json;
            long mySeq;
            lock (stateLock)
            {
                if (pendingJson == null) { writerRunning = false; return; }
                json = pendingJson;
                mySeq = pendingSeq;
                pendingJson = null;
            }
            lock (ioLock)
            {
                bool older;
                lock (stateLock) older = mySeq < minSeq;
                if (older) continue; // a synchronous save wrote something newer meanwhile
                var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    var tmp = file + ".tmp";
                    File.WriteAllText(tmp, json);
                    File.Move(tmp, file, true);
                }
                catch (Exception) { WriteFailed = true; }
                var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (ms > WriteSlowestMs) WriteSlowestMs = ms;
            }
        }
    }

    /// <summary>
    /// Loads the config. Reads the file itself with ObjectCreationHandling.Replace: with Dalamud's default loader
    /// Newtonsoft APPENDS saved list/set items onto the defaults in ChatSettings (LootKeywords would grow on every load,
    /// and a combat channel the player removed from HistoryExcludedChannels would come back). Falls back to Dalamud's
    /// loader, then to defaults. Never throws.
    /// </summary>
    public static Configuration Load(IDalamudPluginInterface pi)
    {
        Configuration? cfg = null;
        var damaged = false; // the file is there but (part of) it could not be read: keep a copy before it is saved over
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
                    Error = (_, e) => { e.ErrorContext.Handled = true; damaged = true; }, // a bad field keeps its default, not the whole file
                });
                if (cfg == null && json.Trim().Length > 0) damaged = true;
            }
        }
        catch (Exception ex)
        {
            try { Svc.Log.Warning(ex, "PrimeChat: config file could not be read, trying Dalamud's loader"); } catch { }
            cfg = null;
            damaged = true;
        }
        if (damaged) KeepDamagedCopy(pi.ConfigFile.FullName);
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
    /// <summary>
    /// Copies a config file that could not be read (fully) next to it as "&lt;name&gt;.unreadable", so the tabs and colours
    /// in it are not lost when the repaired settings are saved over it. Replaces an earlier copy. Never throws.
    /// </summary>
    internal static void KeepDamagedCopy(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.Copy(path, path + ".unreadable", true);
            try { Svc.Log.Warning("PrimeChat: part of the config file could not be read; a copy was kept as " + Path.GetFileName(path) + ".unreadable"); } catch { }
        }
        catch (Exception ex)
        {
            try { Svc.Log.Warning(ex, "PrimeChat: copy of the unreadable config file not kept"); } catch { }
        }
    }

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
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        s.LootKeywords.RemoveAll(k => string.IsNullOrWhiteSpace(k) || !seen.Add(k));
        s.Tabs ??= new List<TabDefinition>();
        s.Tabs.RemoveAll(t => t == null);
        s.HiddenTellTabs ??= new List<TabDefinition>();
        s.HiddenTellTabs.RemoveAll(t => t == null);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in System.Linq.Enumerable.Concat(s.Tabs, s.HiddenTellTabs))
        {
            if (string.IsNullOrEmpty(t.Id) || !ids.Add(t.Id)) { t.Id = Guid.NewGuid().ToString("N"); ids.Add(t.Id); }
            t.Name ??= "Tab";
            t.Channels ??= new HashSet<ChatChannel>();
            t.Rules ??= new List<FilterRule>();
            t.Rules.RemoveAll(r => r == null);
            foreach (var r in t.Rules) r.Pattern ??= "";
        }
        TellTabs.Normalise(s.Tabs, s.HiddenTellTabs); // hidden tell tabs in their own list, each marked hidden
        s.HistoryExcludedChannels ??= d.HistoryExcludedChannels;
        s.HighlightKeywords ??= new List<string>();
        var kw = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < s.HighlightKeywords.Count; i++) s.HighlightKeywords[i] = (s.HighlightKeywords[i] ?? "").Trim();
        s.HighlightKeywords.RemoveAll(k => k.Length < 2 || !kw.Add(k));
        s.MentionSoundId = Math.Clamp(s.MentionSoundId, 1, 16);
        s.TellSoundId = Math.Clamp(s.TellSoundId, 1, 16);
        if (!float.IsFinite(s.PopOutX + s.PopOutY + s.PopOutW + s.PopOutH + s.InGameX + s.InGameY + s.InGameW + s.InGameH))
            s.PopOutX = s.PopOutY = s.PopOutW = s.PopOutH = s.InGameX = s.InGameY = s.InGameW = s.InGameH = 0;
        if (!float.IsFinite(s.DesktopX + s.DesktopY + s.DesktopW + s.DesktopH) || s.DesktopW < 0 || s.DesktopH < 0)
            s.DesktopX = s.DesktopY = s.DesktopW = s.DesktopH = 0;
        else if ((s.DesktopW > 0 || s.DesktopH > 0) && (s.DesktopW < 200 || s.DesktopH < 150 || s.DesktopW > 16384 || s.DesktopH > 16384))
            s.DesktopW = s.DesktopH = 0;
        if (!float.IsFinite(s.FontSizePx)) s.FontSizePx = d.FontSizePx;
        s.FontSizePx = Math.Clamp(s.FontSizePx, 12f, 40f);
        if (!float.IsFinite(s.WindowOpacity)) s.WindowOpacity = d.WindowOpacity;
        s.WindowOpacity = Math.Clamp(s.WindowOpacity, 0.2f, 1f);
        if (!float.IsFinite(s.IdleOpacity)) s.IdleOpacity = d.IdleOpacity;
        s.IdleOpacity = Math.Clamp(s.IdleOpacity, 0.05f, 1f);
        s.GroupWindowSeconds = Math.Clamp(s.GroupWindowSeconds, 0, 3600);
        s.IdleSeconds = Math.Clamp(s.IdleSeconds, 1, 3600);
        s.FoldMinRun = Math.Clamp(s.FoldMinRun, 2, 100);
        s.MaxTellTabs = Math.Clamp(s.MaxTellTabs, 0, 30);
        s.MaxMessagesInMemory = Math.Clamp(s.MaxMessagesInMemory, 500, 50_000);
        s.InputHistorySize = Math.Clamp(s.InputHistorySize, 1, 1000);
        s.HistoryRetentionDays = Math.Clamp(s.HistoryRetentionDays, 0, 3650);
        s.HistoryMaxTotalMb = Math.Clamp(s.HistoryMaxTotalMb, 8, 4096);
        s.HistoryMaxFileMb = Math.Clamp(s.HistoryMaxFileMb, 1, 64);
        s.RestoreOnStart = Math.Clamp(s.RestoreOnStart, 0, 20_000);
        if (!Enum.IsDefined(s.Aesthetic)) s.Aesthetic = ChatAesthetic.AetherGlass;
        if (!Enum.IsDefined(s.RpStyle)) s.RpStyle = RpStyle.Casual;
        if (!Enum.IsDefined(s.LastNonRpAesthetic) || s.LastNonRpAesthetic == ChatAesthetic.Storybook) s.LastNonRpAesthetic = ChatAesthetic.AetherGlass;
        if (!Enum.IsDefined(s.IconPack)) s.IconPack = ChatIconPack.FollowStyle;
        if ((s.AccentColor & 0xFF) == 0) s.AccentColor = ChatThemes.DefaultPreset(s.Aesthetic, s.RpStyle).AccentRgba;
        if ((s.SurfaceColor & 0xFF) == 0) s.SurfaceColor = ChatThemes.DefaultPreset(s.Aesthetic, s.RpStyle).SurfaceRgba;
        if ((s.LastNonRpAccentColor & 0xFF) == 0) s.LastNonRpAccentColor = ChatThemes.DefaultPreset(s.LastNonRpAesthetic).AccentRgba;
        if ((s.LastNonRpSurfaceColor & 0xFF) == 0) s.LastNonRpSurfaceColor = ChatThemes.DefaultPreset(s.LastNonRpAesthetic).SurfaceRgba;
        if (!float.IsFinite(s.LastNonRpWindowOpacity)) s.LastNonRpWindowOpacity = ChatThemes.DefaultPreset(s.LastNonRpAesthetic).Opacity;
        s.LastNonRpWindowOpacity = Math.Clamp(s.LastNonRpWindowOpacity, 0.2f, 1f);
        if ((s.RpAccentColor & 0xFF) == 0) s.RpAccentColor = ChatThemes.DefaultPreset(ChatAesthetic.Storybook, s.RpStyle).AccentRgba;
        if ((s.RpSurfaceColor & 0xFF) == 0) s.RpSurfaceColor = ChatThemes.DefaultPreset(ChatAesthetic.Storybook, s.RpStyle).SurfaceRgba;
        if (!float.IsFinite(s.RpWindowOpacity)) s.RpWindowOpacity = ChatThemes.DefaultPreset(ChatAesthetic.Storybook, s.RpStyle).Opacity;
        s.RpWindowOpacity = Math.Clamp(s.RpWindowOpacity, 0.2f, 1f);
        s.RepairLayout();
    }
}
