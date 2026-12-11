using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

/// <summary>
/// 2026-12-11 (the owner, reading the "Not supported" list: "Can we fix this before launch?"): another plugin's
/// clickable chat link (DalamudLinkPayload) is a link in Prime Chat too. A click hands it to the plugin that made it,
/// through Dalamud's own table of link handlers (IChatGui.RegisteredLinkHandlers), as the game's chat does. Such a link
/// lives for this session only: history keeps its text, never the command, so a later session cannot run an old one.
/// </summary>
public class PluginLinkTests
{
    private static string Src(params string[] parts) => TestSource.Read(parts);

    [Fact]
    public void A_plugin_link_keeps_its_plugin_and_command()
    {
        var l = LinkInfo.ForPlugin("SomeHelper", 7);
        Assert.Equal(LinkKind.Plugin, l.Kind);
        Assert.Equal("SomeHelper", l.PluginName);
        Assert.Equal(7u, l.RowId);
        Assert.Equal(LinkKind.None, LinkInfo.ForPlugin("", 7).Kind); // no plugin name: plain text, as before
        Assert.False(HistoryCodec.LinkEquals(LinkInfo.ForPlugin("SomeHelper", 7), LinkInfo.ForPlugin("OtherHelper", 7)));
        Assert.True(HistoryCodec.LinkEquals(LinkInfo.ForPlugin("SomeHelper", 7), LinkInfo.ForPlugin("SomeHelper", 7)));
    }

    [Fact]
    public void A_plugin_link_becomes_a_link_while_capturing()
    {
        var b = new SegmentBuilder();
        b.Text("see ");
        b.BeginLink(LinkInfo.ForPlugin("SomeHelper", 7));
        b.Text("[open]");
        b.EndLink();
        var segs = b.Build();
        var link = segs.Single(s => s.Text == "[open]").Link;
        Assert.NotNull(link);
        Assert.Equal(LinkKind.Plugin, link!.Kind);
    }

    [Fact]
    public void History_keeps_a_plugin_links_text_but_never_its_command()
    {
        {
            var m = new ChatMessage
            {
                Channel = ChatChannel.Echo, SenderName = "", Time = TestUtil.T0,
                Segments = new[]
                {
                    Segment.Plain("Ready: "),
                    new Segment { Text = "[open]", Link = LinkInfo.ForPlugin("SomeHelper", 7) },
                    Segment.Plain(" and "),
                    new Segment { Text = "Potion", Link = LinkInfo.ForItem(4551, false) },
                },
            };
            var line = HistoryCodec.Encode(m);
            Assert.DoesNotContain("SomeHelper", line);
            Assert.DoesNotContain("\"k\":8", line);                              // the writer leaves the link out
            var back = HistoryCodec.Decode(line)!;
            Assert.Equal(m.PlainText, back.PlainText);
            Assert.Null(back.Segments.Single(s => s.Text == "[open]").Link);       // plain text after a restart
            Assert.Equal(LinkKind.Item, back.Segments.Single(s => s.Text == "Potion").Link!.Kind); // other links stay
        }
    }

    [Fact]
    public void A_saved_plugin_link_is_never_read_back_as_a_link()
    {
        // the reader drops it too, whatever wrote it: a later session never runs an old command
        var m = new ChatMessage { Channel = ChatChannel.Echo, SenderName = "", Time = TestUtil.T0, Segments = new[] { new Segment { Text = "[open]", Link = LinkInfo.ForItem(4551, false) } } };
        var line = HistoryCodec.Encode(m).Replace("\"k\":1,\"i\":4551", "\"k\":8,\"r\":7");
        Assert.Contains("\"k\":8", line);
        var back = HistoryCodec.Decode(line)!;
        Assert.Equal("[open]", back.PlainText);
        Assert.Null(back.Segments[0].Link);
    }

    [Fact]
    public void The_words_name_the_plugin()
    {
        Assert.Equal("A link from SomeHelper. Click: SomeHelper acts on it.", PluginLinks.Tip("SomeHelper"));
        Assert.Equal("SomeHelper did not take this link; it may be off or reloaded since.", PluginLinks.NoAnswer("SomeHelper"));
    }

    [Fact]
    public void Capture_and_click_go_through_Dalamuds_link_handlers()
    {
        var capture = Src("Game", "ChatCapture.cs");
        Assert.Contains("case DalamudLinkPayload dl:", capture);
        Assert.Contains("builder.BeginLink(LinkInfo.ForPlugin(", capture);
        var actions = Src("Game", "LinkActions.cs");
        Assert.Contains("Svc.Chat.RegisteredLinkHandlers.TryGetValue((link.PluginName, link.RowId), out var handler)", actions);
        var ui = Src("UI", "LinkInteraction.cs");
        Assert.Contains("case LinkKind.Plugin:", ui);
        Assert.Contains("if (!ui.Host.RunPluginLink(link, LinkText(link, m))) ui.SetStatus(PluginLinks.NoAnswer(link.PluginName), StatusKind.Warning);", ui);
        Assert.Contains("PluginLinks.Tip(link.PluginName)", ui);
        // the README no longer lists it as not supported
        Assert.DoesNotContain("Other plugins' clickable chat links are shown as plain text.", Src("README.md"));
    }
}
