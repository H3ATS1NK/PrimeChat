// See docs/dev/DESIGN.md §6.5.
using System;
using System.Collections.Generic;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace PrimeChat.Game;

/// <summary>
/// Hides the game's chat log while PrimeChat is open, by clearing AtkUnitBase.IsVisible on "ChatLog" and
/// "ChatLogPanel_0..3" (no Hide/Close calls: no close callbacks, no layout change).
/// Two layers:
///  - addon lifecycle events (PostSetup / PostShow / PostUpdate): when the game shows or rebuilds the chat, it is hidden
///    again in the same frame, before it is drawn (no one-frame flash after zone changes, HUD changes, cutscenes);
///  - the per-frame <see cref="Update"/> from the framework tick, as a safety net.
/// Only addons PrimeChat hid itself are restored, and they are ALWAYS restored: on hide-off, window close, logout,
/// plugin disable/unload. Framework thread only. Counters feed diag.txt (names, counts and times only).
/// </summary>
internal sealed unsafe class NativeChatHider
{
    internal const string ChatLogAddon = "ChatLog";
    internal static readonly string[] Names = { ChatLogAddon, "ChatLogPanel_0", "ChatLogPanel_1", "ChatLogPanel_2", "ChatLogPanel_3" };

    private static readonly AddonEvent[] ShowEvents = { AddonEvent.PostSetup, AddonEvent.PostShow, AddonEvent.PostUpdate };

    /// <summary>Per-addon counters for the diag file.</summary>
    internal sealed class AddonStats
    {
        public int ByEvent;
        public int ByUpdate;
        public long LastRehideAt;
        public string LastEvent = "";
    }

    private readonly HashSet<string> hidden = new();
    private readonly Dictionary<string, AddonStats> stats = new();
    private IAddonLifecycle.AddonEventDelegate? onShow;
    private IAddonLifecycle.AddonEventDelegate? onFinalize;
    private bool active;

    public NativeChatHider()
    {
        foreach (var n in Names) stats[n] = new AddonStats();
    }

    /// <summary>True while PrimeChat is currently keeping the native chat hidden.</summary>
    public bool Hiding { get; private set; }

    /// <summary>The lifecycle listeners are registered.</summary>
    public bool EventsActive => onShow != null;

    public int Restores { get; private set; }
    public string LastRestoreReason { get; private set; } = "";
    public long LastRestoreAt { get; private set; }

    internal IReadOnlyDictionary<string, AddonStats> Stats => stats;
    internal bool IsHiddenByUs(string name) => hidden.Contains(name);

    /// <summary>Registers the lifecycle listeners (framework thread). Safe to call once; failures leave the per-frame path.</summary>
    public void Start()
    {
        if (onShow != null) return;
        try
        {
            onShow = OnShow;
            onFinalize = OnFinalize;
            foreach (var e in ShowEvents) Svc.AddonLifecycle.RegisterListener(e, Names, onShow);
            Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, Names, onFinalize);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "native chat lifecycle listeners");
            onShow = null;
            onFinalize = null;
        }
    }

    /// <summary>
    /// The per-frame decision. want: hide now. reason: why not (for the diag file) when want is false.
    /// </summary>
    public void Update(bool want, string reason = "")
    {
        active = want;
        if (!want)
        {
            if (hidden.Count > 0 || Hiding) RestoreAll(reason);
            return;
        }
        Hiding = true;
        foreach (var name in Names)
        {
            try
            {
                var ptr = Svc.GameGui.GetAddonByName(name);
                if (ptr.IsNull) continue;
                var addon = (AtkUnitBase*)ptr.Address;
                if (addon == null) continue;
                if (addon->IsVisible)
                {
                    addon->IsVisible = false;
                    hidden.Add(name);
                    Count(name, "frame");
                }
            }
            catch (Exception ex) { BridgeLog.Warn(ex, "hide native chat"); }
        }
    }

    private void OnShow(AddonEvent type, AddonArgs args)
    {
        if (!active) return; // a bool check: PostUpdate fires every frame
        try
        {
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon == null || !addon->IsVisible) return;
            addon->IsVisible = false;
            var name = args.AddonName;
            hidden.Add(name);
            Count(name, type.ToString());
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "hide native chat (event)"); }
    }

    private void OnFinalize(AddonEvent type, AddonArgs args)
    {
        try { hidden.Remove(args.AddonName); }
        catch (Exception ex) { BridgeLog.Warn(ex, "native chat finalize"); }
    }

    private void Count(string name, string source)
    {
        if (!stats.TryGetValue(name, out var s)) return;
        if (source == "frame") s.ByUpdate++; else s.ByEvent++;
        s.LastRehideAt = Environment.TickCount64;
        s.LastEvent = source;
    }

    /// <summary>Shows every addon PrimeChat hid. Must run on the framework thread.</summary>
    public void RestoreAll(string reason = "")
    {
        active = false;
        Hiding = false;
        if (hidden.Count == 0) return;
        Restores++;
        LastRestoreReason = reason.Length > 0 ? reason : "other";
        LastRestoreAt = Environment.TickCount64;
        foreach (var name in hidden)
        {
            try
            {
                var ptr = Svc.GameGui.GetAddonByName(name);
                if (ptr.IsNull) continue;
                var addon = (AtkUnitBase*)ptr.Address;
                if (addon != null && !addon->IsVisible) addon->IsVisible = true;
            }
            catch (Exception ex) { BridgeLog.Warn(ex, "restore native chat"); }
        }
        hidden.Clear();
    }

    /// <summary>
    /// Unload: stop re-hiding first (so the listeners cannot hide what is being restored), unregister, then restore.
    /// Framework thread.
    /// </summary>
    public void Dispose()
    {
        active = false;
        try
        {
            if (onShow != null)
                foreach (var e in ShowEvents) Svc.AddonLifecycle.UnregisterListener(e, Names, onShow);
            if (onFinalize != null) Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, Names, onFinalize);
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "native chat lifecycle unregister"); }
        onShow = null;
        onFinalize = null;
        RestoreAll("unload");
    }
}
