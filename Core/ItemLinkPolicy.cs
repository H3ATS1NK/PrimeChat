// Pure. Which actions may put an item link into the input box. See docs/dev/DESIGN.md §6.4.
namespace PrimeChat.Core;

/// <summary>Where an item link for the input box came from.</summary>
public enum ItemLinkSource : byte
{
    /// <summary>Hovering an item, an unset value, or anything else the player did not choose as "Link in chat". Never
    /// allowed. First, so default(ItemLinkSource) is never allowed.</summary>
    Other = 0,
    /// <summary>The player picked "Link in chat" on an item in a PrimeChat chat line.</summary>
    LinkInChatMenu,
    /// <summary>The player picked "Link in chat (Prime Chat)" in the game's inventory right-click menu (opt-in setting).</summary>
    InventoryLinkInChat,
    /// <summary>
    /// The game copied an inventory item (Dalamud's IChatGui.LastLinkedItemId comes from a hook on InventoryItem.Copy:
    /// it changes when items are moved, sorted, looted, bought, sold or handed in, not only on the game's "Link").
    /// Never allowed: until 2026-12-06 this put items into the input the player never asked for.
    /// </summary>
    GameItemCopy,
    /// <summary>
    /// The player picked the game's own "Link" on an item: the game wrote its item placeholder ("&lt;item&gt;") into its own
    /// chat box, and Prime Chat moved it to its input (Core/GameBox.cs). Only the placeholder in the game's box counts,
    /// never the item copy above.
    /// </summary>
    GameChatLink,
}

public static class ItemLinkPolicy
{
    /// <summary>An item reaches the input only from an explicit "Link" the player chose.</summary>
    public static bool Allowed(ItemLinkSource source) =>
        source is ItemLinkSource.LinkInChatMenu or ItemLinkSource.InventoryLinkInChat or ItemLinkSource.GameChatLink;
}
