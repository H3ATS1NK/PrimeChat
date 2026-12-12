// Scoots game HUD elements appearing beneath Prime Chat's settled in-game window to the other side of the screen.
using System;
using System.Collections.Generic;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PrimeChat.Core;

namespace PrimeChat.Game;

internal sealed unsafe class HudScooter : IDisposable
{
    private static readonly AddonEvent[] DynamicEvents =
    {
        AddonEvent.PostSetup, AddonEvent.PostShow, AddonEvent.PostRequestedUpdate, AddonEvent.PostRefresh, AddonEvent.PostUpdate, AddonEvent.PreDraw,
    };

    private readonly HudScootTracker tracker = new();
    private readonly List<HudAddonSnapshot> snapshot = new(64);
    private readonly List<HudMoveCommand> commands = new(16);
    private readonly HashSet<ushort> hudInitIds = new();
    private readonly List<(ushort Id, string Name, int X, int Y)> liveScratch = new(16);
    private readonly Dictionary<ushort, (nint Ptr, string Name)> nameCache = new(64);

    private IAddonLifecycle.AddonEventDelegate? onDynamic;
    private bool active;
    private bool scootHud;
    private bool scootTooltips;
    private HudRect lastChatRect;
    private int screenW;
    private int screenH;

    public bool IsActive => active;
    public bool ScootsTooltips => active && scootTooltips;
    public bool EventsActive => onDynamic != null;
    public int ActiveCount => tracker.ActiveCount;
    public int ObstacleCount => tracker.ObstacleCount;
    public int TotalScoots => tracker.TotalScoots;
    public int TotalRestores => tracker.TotalRestores;

    // diag only: which game HUD parts were moved last (the game's own addon names, newest last), and how often a move was written
    private readonly List<string> movedNames = new(8);
    public int MovesWritten { get; private set; }
    public int RestoresWritten { get; private set; }
    public string MovedNames { get { lock (movedNames) return string.Join(", ", movedNames); } }

    // diag only: visible game parts that overlap the chat window and are not ours to move (a framed window the player opened,
    // or a part the policy leaves alone). Names only, at most 12, so a covered tooltip we do not handle yet shows up by name.
    private readonly List<string> overlapNames = new(12);
    public string OverlapNames { get { lock (overlapNames) return string.Join(", ", overlapNames); } }

    private void NoteOverlaps()
    {
        for (var i = 0; i < snapshot.Count; i++)
        {
            var a = snapshot[i];
            if (!a.Visible || a.Width <= 0 || a.Height <= 0 || tracker.IsTracked(a.Id)) continue;
            if (new HudRect(a.X, a.Y, a.Width, a.Height).OverlapArea(lastChatRect) <= 0) continue;
            if (a.IsFramedWindow || HudScootPolicy.IsDenied(a.Name) || HudScootPolicy.IsEligible(a, screenW, screenH)) continue; // handled, or not a candidate
            lock (overlapNames)
            {
                if (overlapNames.Contains(a.Name) || overlapNames.Count >= 12) continue;
                overlapNames.Add(a.Name);
            }
        }
    }

    private void NoteMove(in HudMoveCommand c)
    {
        if (c.IsRestore) { RestoresWritten++; return; }
        MovesWritten++;
        lock (movedNames)
        {
            movedNames.Remove(c.Name);
            if (movedNames.Count >= 8) movedNames.RemoveAt(0);
            movedNames.Add(c.Name);
        }
    }

    public void Start()
    {
        if (onDynamic != null) return;
        try
        {
            onDynamic = OnDynamic;
            foreach (var e in DynamicEvents)
                Svc.AddonLifecycle.RegisterListener(e, HudScootPolicy.DynamicAddonNames, onDynamic);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "hud scoot lifecycle listeners");
            onDynamic = null;
        }
    }

    public void Update(bool wantHud, bool wantTooltips, HudRect? chatRect, IReadOnlyList<HudRect>? extraObstacles = null)
    {
        var dev = Device.Instance();
        if (dev != null)
        {
            screenW = (int)dev->Width;
            screenH = (int)dev->Height;
        }
        lastChatRect = chatRect ?? default;
        if (IsHudLayoutOpen()) { wantHud = false; wantTooltips = false; }
        scootHud = wantHud;
        scootTooltips = wantTooltips;
        active = (wantHud || wantTooltips) && lastChatRect.IsValid && screenW > 0 && screenH > 0;
        if (!active && tracker.ActiveCount == 0) return;

        var mgr = StageUnitManager();
        if (mgr == null) return;

        hudInitIds.Clear();
        var ids = mgr->HudInitAddonIds;
        var initCount = Math.Min(ids.Length, (int)mgr->NumHudInitAddonIds);
        for (var i = 0; i < initCount; i++)
            if (ids[i] != 0) hudInitIds.Add(ids[i]);

        snapshot.Clear();
        foreach (var ptr in mgr->AllLoadedUnitsList.Entries)
        {
            var a = ptr.Value;
            if (a == null || a->Id == 0) continue;
            if (!a->IsVisible && !tracker.IsTracked(a->Id)) continue;
            snapshot.Add(ReadSnapshot(a));
        }

        if (active) NoteOverlaps(); else if (overlapNames.Count > 0) lock (overlapNames) overlapNames.Clear();
        tracker.Update(active, lastChatRect, screenW, screenH, snapshot, commands, scootHud, scootTooltips, extraObstacles);
        ApplyCommands(mgr);
    }

    public void RestoreAll()
    {
        active = false;
        if (tracker.ActiveCount == 0) return;
        try
        {
            var mgr = StageUnitManager();
            if (mgr == null)
            {
                tracker.BuildRestoreAll(Array.Empty<(ushort, string, int, int)>(), commands);
                return;
            }
            liveScratch.Clear();
            foreach (var ptr in mgr->AllLoadedUnitsList.Entries)
            {
                var a = ptr.Value;
                if (a == null || a->Id == 0 || !tracker.IsTracked(a->Id)) continue;
                liveScratch.Add((a->Id, CachedName(a->Id, a), a->X, a->Y));
            }
            tracker.BuildRestoreAll(liveScratch, commands);
            ApplyCommands(mgr);
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "restore scooted hud"); }
    }

    public void Dispose()
    {
        active = false;
        try
        {
            if (onDynamic != null)
                foreach (var e in DynamicEvents)
                    Svc.AddonLifecycle.UnregisterListener(e, HudScootPolicy.DynamicAddonNames, onDynamic);
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "hud scoot lifecycle unregister"); }
        onDynamic = null;
        RestoreAll();
    }

    private void OnDynamic(AddonEvent type, AddonArgs args)
    {
        if (!active || !lastChatRect.IsValid || screenW <= 0 || screenH <= 0) return;
        try
        {
            var a = (AtkUnitBase*)args.Addon.Address;
            if (a == null || a->Id == 0) return;
            if (!a->IsVisible && !tracker.IsTracked(a->Id)) return; // cheap early out before the name lookups
            if (IsHudLayoutOpen()) return;
            var snap = ReadSnapshot(a);
            var cmd = tracker.UpdateSingleDynamic(active, lastChatRect, screenW, screenH, snap, scootHud, scootTooltips);
            if (cmd is { } c) { a->SetPosition(c.X, c.Y); NoteMove(c); }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "hud scoot (event)"); }
    }

    private HudAddonSnapshot ReadSnapshot(AtkUnitBase* a)
    {
        var id = a->Id;
        var name = CachedName(id, a);
        var root = a->RootNode;
        var vis = HudScootPolicy.IsTooltip(name)
            ? a->IsVisible && root != null
            : a->IsVisible && a->IsReady && a->Alpha > 0 && root != null && root->Alpha_2 > 0;
        var scale = a->Scale > 0 && float.IsFinite(a->Scale) ? a->Scale : 1f;
        var w = (int)MathF.Round(a->GetScaledWidth(true));
        var h = (int)MathF.Round(a->GetScaledHeight(true));
        if ((w <= 0 || h <= 0) && root != null)
        {
            if (w <= 0) w = (int)MathF.Round(root->Width * scale);
            if (h <= 0) h = (int)MathF.Round(root->Height * scale);
        }
        var isFramed = a->WindowNode != null || a->WindowHeaderCollisionNode != null;
        var isHudInit = hudInitIds.Contains(id);
        return new HudAddonSnapshot(id, name, vis, isFramed, isHudInit, a->X, a->Y, w, h);
    }

    private string CachedName(ushort id, AtkUnitBase* a)
    {
        var addr = (nint)a;
        if (nameCache.TryGetValue(id, out var cached) && cached.Ptr == addr)
            return cached.Name;
        if (nameCache.Count > 256) nameCache.Clear();
        var name = a->NameString;
        nameCache[id] = (addr, name);
        return name;
    }

    private void ApplyCommands(RaptureAtkUnitManager* mgr)
    {
        for (var i = 0; i < commands.Count; i++)
        {
            var cmd = commands[i];
            var target = mgr->GetAddonById(cmd.Id);
            if (target == null) continue;
            target->SetPosition(cmd.X, cmd.Y);
            NoteMove(cmd);
        }
    }

    private static RaptureAtkUnitManager* StageUnitManager()
    {
        var stage = AtkStage.Instance();
        return stage != null ? stage->RaptureAtkUnitManager : null;
    }

    private static bool IsHudLayoutOpen() =>
        IsAddonVisible("HudLayoutScreen") || IsAddonVisible("HudLayoutWindow");

    private static bool IsAddonVisible(string name)
    {
        var p = Svc.GameGui.GetAddonByName(name);
        if (p.IsNull) return false;
        var a = (AtkUnitBase*)p.Address;
        return a != null && a->IsVisible;
    }
}
