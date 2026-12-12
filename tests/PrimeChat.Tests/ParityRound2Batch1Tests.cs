using System.Collections.Generic;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class ParityRound2Batch1Tests
{
    [Fact]
    public void ChannelCommand_BareLinkshellUsesActiveShell()
    {
        Assert.True(ChannelCommand.TryAlone("/l", out var c, out _, SendChannel.Ls4, SendChannel.Cwls3));
        Assert.Equal(SendChannel.Ls4, c);
        Assert.True(ChannelCommand.TryAlone("/cwlinkshell", out c, out _, SendChannel.Ls4, SendChannel.Cwls3));
        Assert.Equal(SendChannel.Cwls3, c);
        Assert.True(ChannelCommand.TryAlone("/l9", out _, out _) == false);
    }

    [Fact]
    public void TellErrors_RoutesErrorMessageIntoMatchingTellTab()
    {
        var tellTab = TabPresets.TellTab("Remy Quill@Lamia");
        var sysTab = TabPresets.Create("sys");
        var store = new ChatStore(500, new[] { sysTab, tellTab });
        store.SetTellErrors(TellErrorTemplates.From(new[]
        {
            new[] { "Unable to send tell. ", "'s online status is set to Busy." },
            new[] { "Message to ", " could not be sent." },
        }));

        store.NoteOutgoingTell("Remy Quill@Lamia", 10_000);
        store.Add(new ChatMessage
        {
            Channel = ChatChannel.ErrorMessage,
            Segments = new[] { Segment.Plain("Unable to send tell. Remy Quill's online status is set to Busy.") },
        }, 11_200);

        var feed = new List<ChatMessage>();
        long v = 0, e = 0;
        store.SyncFeed(tellTab.Id, feed, ref v, ref e);
        Assert.Single(feed);
        Assert.Contains("Busy", feed[0].PlainText);
    }

    [Fact]
    public void TellErrors_DoesNotRouteIntoOtherPartnersTabOrAfterTimeout()
    {
        var otherTab = TabPresets.TellTab("Someone Else@Lamia");
        var remyTab = TabPresets.TellTab("Remy Quill@Lamia");
        var store = new ChatStore(500, new[] { otherTab, remyTab });
        store.SetTellErrors(TellErrorTemplates.From(new[] { new[] { "Unable to find PC." } }));

        store.NoteOutgoingTell("Remy Quill@Lamia", 10_000);
        store.Add(new ChatMessage
        {
            Channel = ChatChannel.ErrorMessage,
            Segments = new[] { Segment.Plain("Unable to find PC.") },
        }, 16_000); // > 5000 ms later

        var feed = new List<ChatMessage>();
        long v = 0, e = 0;
        store.SyncFeed(otherTab.Id, feed, ref v, ref e);
        Assert.Empty(feed);
        v = 0; e = 0;
        store.SyncFeed(remyTab.Id, feed, ref v, ref e);
        Assert.Empty(feed);
    }

    [Fact]
    public void CompletionIndex_ExposesOrderedGroupsAndPhrasesInGroup()
    {
        var idx = new CompletionIndex(new[]
        {
            new CompletionEntry(2, 1, "Thank you!", "Greetings"),
            new CompletionEntry(1, 1, "Good game!", "Replies"),
            new CompletionEntry(2, 2, "Hello!", "Greetings"),
        });

        Assert.Equal(2, idx.Groups.Count);
        Assert.Equal((1u, "Replies", 1), idx.Groups[0]);
        Assert.Equal((2u, "Greetings", 2), idx.Groups[1]);

        var list = new List<CompletionEntry>();
        idx.InGroup(2, list);
        Assert.Equal(2, list.Count);
        Assert.Equal("Thank you!", list[0].Text);
        Assert.Equal("Hello!", list[1].Text);
    }

    [Fact]
    public void TabDefinition_CopiesFontSizeOverrideOnClone()
    {
        var t = TabPresets.Create("general");
        t.FontSizePx = 22f;
        var clone = t.Clone();
        Assert.Equal(22f, clone.FontSizePx);
    }
}
