using System;
using System.Globalization;

namespace PrimeChat.Core;

/// <summary>
/// Party Finder links (LinkKind.PartyFinder). A click opens the listing in the game's Party Finder, as the game's chat
/// does (the owner, 2026-12-11: "Add all of them"). The full listing id is the one the game's own chat builds from the
/// link (ffxiv_dx11.exe 2026.11.25, its only call of AgentLookingForGroup.OpenListing): parameter 1 + (parameter 5 &lt;&lt; 24)
/// + (parameter 6 &lt;&lt; 48). LinkInfo keeps the low 32 bits in RowId and the high 32 bits in ListingHigh.
/// </summary>
public static class PartyFinderLinks
{
    /// <summary>The listing id from the link's parameters 1, 5 and 6, exactly as the game adds them up.</summary>
    public static ulong Compose(uint p1, uint p5, uint p6) => unchecked(((((ulong)p6 << 24) + p5) << 24) + p1);

    public static LinkInfo ForListing(ulong listingId) => new()
    {
        Kind = LinkKind.PartyFinder,
        RowId = unchecked((uint)listingId),
        ListingHigh = (uint)(listingId >> 32),
    };

    /// <summary>The listing a Party Finder link names; 0 for any other link or a link with no listing.</summary>
    public static ulong ListingOf(LinkInfo? link) =>
        link is { Kind: LinkKind.PartyFinder } ? ((ulong)link.ListingHigh << 32) | link.RowId : 0;

    public static string Title(LinkInfo link) => "Party Finder listing #" + ListingOf(link).ToString(CultureInfo.InvariantCulture);

    public static string Tip(LinkInfo link) =>
        ListingOf(link) == 0 ? "This link names no listing." : "Click: open it in the game's Party Finder.";

    public const string Asked = "Opening the listing in the Party Finder.";
    public const string NoListing = "This Party Finder link names no listing.";

    /// <summary>
    /// The player's click on a Party Finder link (the only caller of the host's open). open is the host call: "" when the
    /// game was asked, else why not. Returns the status line to show.
    /// </summary>
    public static (string Text, StatusKind Kind) Click(LinkInfo link, Func<ulong, string> open)
    {
        var id = ListingOf(link);
        if (id == 0) return (NoListing, StatusKind.Warning);
        string why;
        try { why = open(id) ?? ""; }
        catch (Exception) { why = "The game did not open this listing."; }
        return why.Length == 0 ? (Asked, StatusKind.Info) : (why, StatusKind.Warning);
    }
}
