// See docs/dev/DESIGN.md §6.4.
using System;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Prime Chat's own inventory entry for putting an item link into PrimeChat's input (never sent until they press Enter):
/// "Link in chat (Prime Chat)", only with the InventoryLinkMenu setting on. The game's own "Link" reaches the input
/// through the game's chat box instead (Game/InputFocus.cs, Core/GameBox.cs).
/// 2026-12-06: the old watch on IChatGui.LastLinkedItemId is gone. Dalamud sets that value from a hook on
/// InventoryItem.Copy, which the game calls for every item it copies (moving, sorting, loot, shops, hand-ins), so it put
/// items into the input the player never chose. Nothing here reacts to hover or to the game's own chat input.
/// </summary>
internal sealed class ItemLinkOffers : IDisposable
{
    private readonly ChatHost host;
    private bool subscribed;

    public ItemLinkOffers(ChatHost host) => this.host = host;

    public void Start()
    {
        if (subscribed) return;
        Svc.ContextMenu.OnMenuOpened += OnMenuOpened;
        subscribed = true;
    }

    public void Dispose()
    {
        if (!subscribed) return;
        Svc.ContextMenu.OnMenuOpened -= OnMenuOpened;
        subscribed = false;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        try
        {
            if (args.MenuType != ContextMenuType.Inventory) return;
            if (!host.Settings.InventoryLinkMenu) return; // 2026-12-06: opt-in (accidental picks sent links)
            if (args.Target is not MenuTargetInventory target || target.TargetItem is not { } item || item.IsEmpty) return;
            var id = item.BaseItemId;
            var hq = item.IsHq;
            var collectible = item.IsCollectable;
            if (id == 0) return;
            args.AddMenuItem(new MenuItem
            {
                Name = new SeStringBuilder().AddText("Link in chat (Prime Chat)").Build(),
                UseDefaultPrefix = true,
                OnClicked = _ => Offer(id, hq, collectible),
            });
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "inventory context menu"); }
    }

    private void Offer(uint itemId, bool hq, bool collectible)
    {
        try
        {
            var ui = host.Ui;
            if (ui == null) return;
            if (host.MakeItemLink(itemId, hq, collectible) is { } link)
                ui.OfferItemLink(link, ItemLinkSource.InventoryLinkInChat);
            else ui.ReportNotSent("This item variant could not be verified. Use the game's Link action.");
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "offer item link"); }
    }
}
