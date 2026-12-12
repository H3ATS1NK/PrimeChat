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
        Assert.Equal("SomeHelper took this link but ran into an error; Dalamud's log (/xllog) has it.", PluginLinks.Failed("SomeHelper"));
    }

    [Fact]
    public void Capture_and_click_go_through_Dalamuds_link_handlers()
    {
        var capture = Src("Game", "ChatCapture.cs");
        Assert.Contains("case DalamudLinkPayload dl:", capture);
        Assert.Contains("builder.BeginLink(LinkInfo.ForPlugin(", capture);
        var actions = Src("Game", "LinkActions.cs");
        Assert.Contains("Svc.Chat.RegisteredLinkHandlers.TryGetValue((link.PluginName, link.RowId), out handler)", actions);
        // a handler that took the link and threw is not "did not take it" (Refuter 2, N4)
        var run = TestSource.Body(actions, "public PluginLinkResult RunPluginLink(LinkInfo? link, string text)");
        Assert.Contains("            handler(link.RowId, new SeStringBuilder().AddText(text ?? \"\").Build());\n            return PluginLinkResult.Ran;\n        }\n        catch (Exception ex)\n        {\n            BridgeLog.Warn(ex, \"plugin link handler of \" + link.PluginName);\n            return PluginLinkResult.Failed;", run.Replace("\r\n", "\n"));
        var ui = Src("UI", "LinkInteraction.cs");
        Assert.Contains("case LinkKind.Plugin:", ui);
        Assert.Contains("if (result == PluginLinkResult.NotTaken) ui.SetStatus(PluginLinks.NoAnswer(link.PluginName), StatusKind.Warning);", ui);
        Assert.Contains("else if (result == PluginLinkResult.Failed) ui.SetStatus(PluginLinks.Failed(link.PluginName), StatusKind.Warning);", ui);
        Assert.Contains("PluginLinks.Tip(link.PluginName)", ui);
        // the README no longer lists it as not supported
        Assert.DoesNotContain("Other plugins' clickable chat links are shown as plain text.", Src("README.md"));
    }

    [Fact]
    public void Only_the_players_click_or_menu_pick_runs_a_plugins_handler()
    {
        // Refuter 2, N3: one call into the host in the whole UI, reached from Click and the menu item, never from hover
        static int Count(string s, string what) { var n = 0; for (var i = s.IndexOf(what, StringComparison.Ordinal); i >= 0; i = s.IndexOf(what, i + 1, StringComparison.Ordinal)) n++; return n; }
        var uiDir = Path.Combine(TestSource.Root(), "UI");
        var all = string.Concat(Directory.GetFiles(uiDir, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.Equal(1, Count(all, "RunPluginLink("));
        Assert.Equal(3, Count(all, "UsePluginLink("));   // the method, Click, the menu item
        var ui = Src("UI", "LinkInteraction.cs");
        Assert.Contains("var result = ui.Host.RunPluginLink(link, text);", TestSource.Body(ui, "private void UsePluginLink(LinkInfo link, string text)"));
        Assert.Contains("UsePluginLink(link, LinkText(link, m));", TestSource.Body(ui, "public void Click(LinkInfo link, ChatMessage m)"));
        Assert.Contains("if (ImGui.MenuItem(\"Use the link (\" + link.PluginName + \")\"))\n                {\n                    UsePluginLink(link, text);",
            TestSource.Body(ui, "private void LinkMenu(LinkInfo link, ChatMessage m)").Replace("\r\n", "\n"));
        Assert.DoesNotContain("PluginLink(", TestSource.Body(ui, "public void Tooltip(LinkInfo link, ChatMessage m, bool fromPad = false)"));
        // in the game side, only the host's pass-through and the action itself
        foreach (var f in Directory.GetFiles(Path.Combine(TestSource.Root(), "Game"), "*.cs"))
            if (Path.GetFileName(f) is not ("ChatHost.cs" or "LinkActions.cs"))
                Assert.DoesNotContain("RunPluginLink(", File.ReadAllText(f));
    }
}
