// The game's own item tooltip for a hovered item link (2026-12-12). Policy and state: Core/GameItemTip.cs.
using System;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Shows the game's own item tooltip (the ItemDetail window and its agent) for the item link the player hovers in Prime
/// Chat, the way the game's chat log shows it: an item kind tooltip for the item's chat id (HQ and collectable included).
/// Dalamud follows that agent for IGameGui.HoveredItem, so plugins that add to the game's tooltip (prices and the like)
/// add to this one too. Closing hides the window first (no close sound), then tells the agent the hover ended (-1), which
/// clears IGameGui.HoveredItem. The window is placed beside Prime Chat when it would be under it. Game thread only: the
/// draw and Framework.Update (measured the same thread; the host checks it per draw before calling in here).
/// </summary>
internal sealed unsafe class GameItemTooltip : IDisposable
{
    internal const string AddonName = "ItemDetail";

    private readonly GameItemTipGate gate = new();
    private IAddonLifecycle.AddonEventDelegate? onUpdate;
    private HudRect linkRect;
    private HudRect chatRect;
    private bool fromPad;
    private bool placeAllowed;
    private int screenW;
    private int screenH;

    // diag
    internal int Opens { get; private set; }
    internal int Misses => gate.TotalMisses;
    internal int Moves { get; private set; }
    internal bool Broken => gate.Broken;
    internal bool IsShown => gate.IsShown;

    public void Start()
    {
        if (onUpdate != null) return;
        try
        {
            onUpdate = OnItemDetailUpdate;
            Svc.AddonLifecycle.RegisterListener(AddonEvent.PostUpdate, AddonName, onUpdate);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "item tooltip listener");
            onUpdate = null;
        }
    }

    /// <summary>The draw: an item link is hovered this frame. canUse: the host's checks passed. True: the game shows it.</summary>
    public bool Hover(LinkInfo item, HudRect link, HudRect chat, bool pad, long frame, bool canUse, int screenWidth, int screenHeight)
    {
        var rawId = GameItemTip.RawId(item.ItemId, item.Hq, item.Collectible);
        if (canUse && Addon() == null) canUse = false; // the game has no item tooltip window right now
        var h = gate.Hover(rawId, frame, canUse);
        if (h.Step == TipStep.Close) Close();
        else if (h.Step == TipStep.Open)
        {
            try { Open(rawId); Opens++; }
            catch (Exception ex)
            {
                BridgeLog.Warn(ex, "open the game's item tooltip");
                if (gate.Fail() == TipStep.Close) Close();
                return false;
            }
        }
        if (h.DrawOwn) return false;
        linkRect = link;
        chatRect = chat;
        fromPad = pad;
        screenW = screenWidth;
        screenH = screenHeight;
        return true;
    }

    /// <summary>Framework update: is it shown, and close it once no item link is hovered. placeOk: the scooter does not move
    /// the game's tooltips right now (it would fight this placement).</summary>
    public void Tick(long frame, bool placeOk)
    {
        placeAllowed = placeOk;
        if (gate.IsIdle) return;
        if (gate.Tick(frame, gate.IsOpen && Shown()) == TipStep.Close) Close();
    }

    /// <summary>Logout, unload: close what is open.</summary>
    public void Reset()
    {
        if (gate.Reset() == TipStep.Close) Close();
    }

    public void Dispose()
    {
        try
        {
            if (onUpdate != null) Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostUpdate, AddonName, onUpdate);
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "item tooltip listener unregister"); }
        onUpdate = null;
        try { Reset(); } catch (Exception ex) { BridgeLog.Warn(ex, "close the game's item tooltip"); }
    }

    private static AtkUnitBase* Addon()
    {
        var p = Svc.GameGui.GetAddonByName(AddonName);
        return p.IsNull ? null : (AtkUnitBase*)p.Address;
    }

    private static void Open(uint rawId)
    {
        var agent = AgentItemDetail.Instance();
        var addon = Addon();
        var stage = AtkStage.Instance();
        if (agent == null || addon == null || stage == null) throw new InvalidOperationException("no item tooltip window");
        // what the game's chat log sets for an item link (FFXIVClientStructs AgentItemDetail; the same fields Chat 2 sets)
        agent->DetailKind = GameItemTip.IsKeyItem(rawId) ? DetailKind.KeyItem : DetailKind.Item;
        agent->TypeOrId = rawId;
        agent->Index = 0;
        agent->Flag1 &= 0xEF;
        agent->ItemId = rawId;
        agent->Flag2 = 1;
        agent->Flag3 = 0;
        agent->AddonId = addon->Id;
        // AtkTooltipType is a set of flags (Item = 2): with Item set the window does not skip its update for a missing tooltip
        stage->TooltipManager.TooltipType |= (byte)AtkTooltipType.Item;
        addon->Show(false, 15);
    }

    private static bool Shown()
    {
        var addon = Addon();
        var agent = AgentItemDetail.Instance();
        return addon != null && addon->IsVisible && agent != null && agent->IsAgentActive();
    }

    private static void Close()
    {
        try
        {
            var addon = Addon();
            if (addon != null) addon->Hide(true, false, 0); // first: no close sound
            var agent = AgentItemDetail.Instance();
            if (agent == null) return;
            var ret = default(AtkValue);
            var arg = default(AtkValue);
            arg.Type = AtkValueType.Int;
            arg.Int = -1;
            agent->ReceiveEvent(&ret, &arg, 1, 1);
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "close the game's item tooltip"); }
    }

    /// <summary>After the game's own update of its tooltip window: beside Prime Chat when it would be under it.</summary>
    private void OnItemDetailUpdate(AddonEvent type, AddonArgs args)
    {
        if (!gate.IsOpen || !placeAllowed || !chatRect.IsValid) return;
        try
        {
            var a = (AtkUnitBase*)args.Addon.Address;
            if (a == null || !a->IsVisible) return;
            var w = (int)MathF.Round(a->GetScaledWidth(true));
            var h = (int)MathF.Round(a->GetScaledHeight(true));
            var at = GameItemTip.Place(new HudRect(a->X, a->Y, w, h), chatRect, linkRect, screenW, screenH, fromPad);
            if (at is not { } p) return;
            a->SetPosition(p.X, p.Y);
            Moves++;
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "place the game's item tooltip"); }
    }
}
