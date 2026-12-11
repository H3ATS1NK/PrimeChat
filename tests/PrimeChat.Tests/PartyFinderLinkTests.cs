using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

/// <summary>
/// 2026-12-11 (the owner: "Add all of them"): a click on a Party Finder link opens that listing in the game's Party
/// Finder, as the game's chat does. The listing id is the one the game's own chat click builds from the link
/// (parameters 1, 5 and 6), and the game is asked only from the player's click.
/// </summary>
public class PartyFinderLinkTests
{
    private static string Src(params string[] parts) => TestSource.Read(parts);
    private static string NoComments(string code) => Regex.Replace(code, @"//.*?$", "", RegexOptions.Multiline);

    [Fact]
    public void A_click_on_a_listing_asks_the_game_for_that_listing()
    {
        var asked = new List<ulong>();
        var (text, kind) = PartyFinderLinks.Click(PartyFinderLinks.ForListing(4_000_123_456UL), id => { asked.Add(id); return ""; });
        Assert.Equal(new[] { 4_000_123_456UL }, asked);
        Assert.Equal(StatusKind.Info, kind);
        Assert.Equal(PartyFinderLinks.Asked, text);
    }

    [Fact]
    public void A_refusal_or_a_failure_is_a_warning_status_line()
    {
        var (why, kind) = PartyFinderLinks.Click(PartyFinderLinks.ForListing(77), _ => "The Party Finder can't be opened here.");
        Assert.Equal(("The Party Finder can't be opened here.", StatusKind.Warning), (why, kind));
        var (boom, kind2) = PartyFinderLinks.Click(PartyFinderLinks.ForListing(77), _ => throw new InvalidOperationException("x"));
        Assert.Equal(StatusKind.Warning, kind2);
        Assert.Equal("The game did not open this listing.", boom);
    }

    [Fact]
    public void A_link_with_no_listing_or_another_kind_never_asks_the_game()
    {
        var asked = 0;
        Func<ulong, string> open = _ => { asked++; return ""; };
        Assert.Equal((PartyFinderLinks.NoListing, StatusKind.Warning), PartyFinderLinks.Click(PartyFinderLinks.ForListing(0), open));
        Assert.Equal((PartyFinderLinks.NoListing, StatusKind.Warning), PartyFinderLinks.Click(LinkInfo.ForRow(LinkKind.Quest, 65000), open));
        Assert.Equal(0, asked);
    }

    [Fact]
    public void The_id_is_built_as_the_game_builds_it()
    {
        // ffxiv_dx11.exe 2026.11.25, the chat click: ((p6 << 24) + p5) << 24 + p1, 64-bit
        Assert.Equal(12345UL, PartyFinderLinks.Compose(12345, 0, 0));
        Assert.Equal((2UL << 48) + (1UL << 24) + 12345UL, PartyFinderLinks.Compose(12345, 1, 2));
        Assert.Equal(4_000_000_000UL, PartyFinderLinks.Compose(4_000_000_000, 0, 0));
        var l = PartyFinderLinks.ForListing(PartyFinderLinks.Compose(uint.MaxValue, 7, 3));
        Assert.Equal(PartyFinderLinks.Compose(uint.MaxValue, 7, 3), PartyFinderLinks.ListingOf(l));
        // the "parties currently recruiting" notice has no parameter 1: no listing, whatever else it carries
        Assert.Equal(0UL, PartyFinderLinks.Compose(0, 5, 3));
    }

    [Fact]
    public void History_keeps_the_whole_listing_id()
    {
        var pf = PartyFinderLinks.ForListing((3UL << 48) + 99UL);
        var m = new ChatMessage
        {
            Time = TestUtil.T0,
            Channel = ChatChannel.Say,
            SenderName = "Test Sender",
            Segments = new[] { new Segment { Text = "Looking for Party", Link = pf } },
        };
        var d = HistoryCodec.Decode(HistoryCodec.Encode(m))!;
        Assert.Equal((3UL << 48) + 99UL, PartyFinderLinks.ListingOf(d.Segments[0].Link));
        Assert.False(HistoryCodec.LinkEquals(pf, PartyFinderLinks.ForListing(99UL)));
    }

    [Fact]
    public void A_line_saved_before_the_whole_id_was_kept_is_text_only()
    {
        // a history line as f31e7be and earlier wrote it: the link has "r" (parameter 1) and no "lh"
        var old = HistoryCodec.Encode(new ChatMessage
        {
            Time = TestUtil.T0,
            Channel = ChatChannel.Say,
            SenderName = "Test Sender",
            Segments = new[] { new Segment { Text = "Looking for Party", Link = LinkInfo.ForRow(LinkKind.PartyFinder, 3546) } },
        });
        Assert.DoesNotContain("\"lh\"", old);
        var link = HistoryCodec.Decode(old)!.Segments[0].Link!;
        Assert.Equal(LinkKind.PartyFinder, link.Kind);
        Assert.Equal(3546u, link.RowId);
        var asked = 0;
        var (text, kind) = PartyFinderLinks.Click(link, _ => { asked++; return ""; });
        Assert.Equal(0, asked);
        Assert.Equal(StatusKind.Warning, kind);
        Assert.Contains("can't be opened from this line", text);
        Assert.Equal(0UL, PartyFinderLinks.ListingOf(link));
        // a line saved from now on keeps "lh" even when the high part is 0, and opens
        var fresh = HistoryCodec.Decode(HistoryCodec.Encode(new ChatMessage
        {
            Time = TestUtil.T0,
            Channel = ChatChannel.Say,
            SenderName = "Test Sender",
            Segments = new[] { new Segment { Text = "Looking for Party", Link = PartyFinderLinks.ForListing(3546) } },
        }))!.Segments[0].Link!;
        Assert.Equal(3546UL, PartyFinderLinks.ListingOf(fresh));
        Assert.Contains("can't be opened from this line", PartyFinderLinks.Tip(link));
    }

    [Fact]
    public void Source_the_click_opens_the_listing_and_only_the_click_does()
    {
        var ui = NoComments(Src("UI", "LinkInteraction.cs"));
        var click = TestSource.Body(ui, "public void Click(");
        Assert.Matches(new Regex(@"case LinkKind\.PartyFinder:\s*if \(PartyFinderLinks\.IsOldLine\(link\)\) break;\s*var \(said, kind\) = PartyFinderLinks\.Click\(link, ui\.Host\.OpenPartyFinderListing\);\s*ui\.SetStatus\(said, kind\);\s*break;"), click);
        // the host's open is reached only through PartyFinderLinks.Click: once in Click, once in the menu item
        var files = Directory.GetFiles(TestSource.Root(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "tests" + Path.DirectorySeparatorChar));
        var uses = 0;
        var gameCalls = 0;
        foreach (var f in files)
        {
            var code = NoComments(File.ReadAllText(f));
            foreach (Match mm in Regex.Matches(code, @"\bOpenPartyFinderListing\b"))
            {
                var line = code.Substring(code.LastIndexOf('\n', mm.Index) + 1);
                line = line.Substring(0, line.IndexOf('\n') < 0 ? line.Length : line.IndexOf('\n'));
                if (f.EndsWith("LinkInteraction.cs"))
                {
                    uses++;
                    Assert.Contains("PartyFinderLinks.Click(link, ui.Host.OpenPartyFinderListing)", line);
                }
                else
                    Assert.True(f.EndsWith("Contracts.cs") || f.EndsWith("ChatHost.cs") || f.EndsWith("LinkActions.cs"), f);
            }
            gameCalls += Regex.Matches(code, @"->OpenListing\(").Count;
            Assert.DoesNotContain("OpenListingByContentId", code);
        }
        Assert.Equal(2, uses);
        Assert.Equal(1, gameCalls);
        var menu = TestSource.Body(ui, "private void LinkMenu(");
        Assert.Contains("if (!PartyFinderLinks.IsOldLine(link) && ImGui.MenuItem(\"Open in Party Finder\", \"\", false, PartyFinderLinks.CanOpen(link)))", menu);
    }

    [Fact]
    public void Source_the_game_call_is_guarded_and_on_the_game_thread()
    {
        var actions = NoComments(Src("Game", "LinkActions.cs"));
        var open = TestSource.Body(actions, "public string OpenPartyFinderListing(");
        Assert.Contains("Svc.Framework.RunOnFrameworkThread(() => OpenListingOnGameThread(listingId))", open);
        Assert.Contains("catch (Exception ex)", open);
        var game = TestSource.Body(actions, "private static unsafe string OpenListingOnGameThread(");
        Assert.Contains("if (!Svc.ClientState.IsLoggedIn)", game);
        Assert.Contains("c[ConditionFlag.BoundByDuty]", game);
        Assert.Contains("Svc.ClientState.IsPvP", game);
        Assert.Contains("c[ConditionFlag.BetweenAreas]", game);
        Assert.Matches(new Regex(@"var agent = AgentLookingForGroup\.Instance\(\);\s*if \(agent == null\) return "), game);
        Assert.Contains("agent->OpenListing(listingId)", game);
        Assert.Contains("catch (Exception ex)", game);
        // the id the capture keeps is built from the raw link, checked against Dalamud's own reading
        var capture = NoComments(Src("Game", "ChatCapture.cs"));
        Assert.Contains("builder.BeginLink(PartyFinderLinks.ForListing(PartyFinderListingId(pf)));", capture);
        Assert.Contains("return a == p1 ? PartyFinderLinks.Compose(a, b, c) : p1;", capture);
    }
}
