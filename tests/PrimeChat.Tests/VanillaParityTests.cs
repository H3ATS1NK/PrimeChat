using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

public class VanillaParityTests
{
    [Fact]
    public void ClockFormat_FormatsLocalServerAndEorzea()
    {
        var utc = new DateTimeOffset(2026, 12, 12, 12, 30, 45, TimeSpan.Zero);

        var st = ClockFormat.Format(utc, TimestampClock.ServerUtc, h24: true, seconds: false, longDate: false);
        Assert.Equal("12:30 ST", st);

        var stSec = ClockFormat.Format(utc, TimestampClock.ServerUtc, h24: true, seconds: true, longDate: false);
        Assert.Equal("12:30:45 ST", stSec);

        // At Unix epoch 0, Eorzea Time is 00:00 ET; after 175 real seconds, 1 Eorzea hour (01:00 ET).
        var ez = ClockFormat.Format(DateTimeOffset.FromUnixTimeSeconds(175), TimestampClock.Eorzea, h24: true, seconds: false, longDate: false);
        Assert.Equal("01:00 ET", ez);
    }

    [Fact]
    public void NameFormat_AppliesModesAndFollowsGame()
    {
        Assert.Equal("Alice Doe", NameFormat.Apply("Alice Doe", NameDisplayMode.Full));
        Assert.Equal("A. Doe", NameFormat.Apply("Alice Doe", NameDisplayMode.FirstInitial));
        Assert.Equal("Alice D.", NameFormat.Apply("Alice Doe", NameDisplayMode.LastInitial));
        Assert.Equal("A. D.", NameFormat.Apply("Alice Doe", NameDisplayMode.Initials));

        // Cross-world suffix stays intact
        Assert.Equal("A. Doe@Phoenix", NameFormat.Apply("Alice Doe@Phoenix", NameDisplayMode.FirstInitial));

        // FollowGame maps FFXIV LogNameType 0..3
        Assert.Equal("Alice D.", NameFormat.Apply("Alice Doe", NameDisplayMode.FollowGame, gameLogNameType: 1));
        Assert.Equal("A. Doe", NameFormat.Apply("Alice Doe", NameDisplayMode.FollowGame, gameLogNameType: 2));
        Assert.Equal("A. D.", NameFormat.Apply("Alice Doe", NameDisplayMode.FollowGame, gameLogNameType: 3));
    }

    [Fact]
    public void ReplyCycle_CyclesWithinWindowAndResetsAfterPause()
    {
        var cycle = new ReplyCycle();
        var partners = new[] { "First Person@World", "Second Person@World" };

        Assert.Equal("First Person@World", cycle.Next(partners, 1000));
        Assert.Equal("Second Person@World", cycle.Next(partners, 2000));
        Assert.Equal("First Person@World", cycle.Next(partners, 3000));

        // After > CycleWindowMs pause, resets to index 0
        Assert.Equal("First Person@World", cycle.Next(partners, 3000 + ReplyCycle.CycleWindowMs + 1));
    }

    [Fact]
    public void ChatStore_ClearTab_ClearsOnlyTargetTabFeed()
    {
        var tabs = TabPresets.Defaults();
        var store = new ChatStore(500, tabs);
        store.Add(new ChatMessage
        {
            Time = DateTimeOffset.UtcNow,
            Channel = ChatChannel.Party,
            SenderName = "Bob Smith",
            Segments = new[] { Segment.Plain("ready?") },
        });

        var generalId = tabs[0].Id;
        var partyId = tabs[1].Id;
        var genFeed = new List<ChatMessage>();
        var partyFeed = new List<ChatMessage>();
        long gv = -1, pv = -1;
        store.CopyFeed(generalId, genFeed, ref gv);
        store.CopyFeed(partyId, partyFeed, ref pv);
        Assert.Single(genFeed);
        Assert.Single(partyFeed);

        Assert.True(store.ClearTab(partyId));

        store.CopyFeed(generalId, genFeed, ref gv);
        store.CopyFeed(partyId, partyFeed, ref pv);
        Assert.Single(genFeed);
        Assert.Empty(partyFeed);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void TabMatcher_FiltersByAllowedSourcesWhenNonEmpty()
    {
        var tab = TabPresets.Create(TabPresets.General);
        tab.AllowedSources.Add(RelationKind.PartyMember);
        var matcher = new TabMatcher(tab);

        var partyMsg = new ChatMessage { Channel = ChatChannel.Say, Source = RelationKind.PartyMember, Segments = new[] { Segment.Plain("hi") } };
        var otherMsg = new ChatMessage { Channel = ChatChannel.Say, Source = RelationKind.OtherPlayer, Segments = new[] { Segment.Plain("hi") } };

        Assert.True(matcher.Matches(partyMsg));
        Assert.False(matcher.Matches(otherMsg));
    }

    [Fact]
    public void ChatSettings_NewParityFieldsRoundTripJson()
    {
        var s = new ChatSettings
        {
            TimestampClock = TimestampClock.Eorzea,
            NameDisplay = NameDisplayMode.FirstInitial,
            LockWindow = true,
            ClickThrough = true,
        };
        s.ChannelSoundIds[ChannelGroup.Party] = 5;

        var json = JsonConvert.SerializeObject(s);
        var loaded = JsonConvert.DeserializeObject<ChatSettings>(json)!;

        Assert.Equal(TimestampClock.Eorzea, loaded.TimestampClock);
        Assert.Equal(NameDisplayMode.FirstInitial, loaded.NameDisplay);
        Assert.True(loaded.LockWindow);
        Assert.True(loaded.ClickThrough);
        Assert.Equal(5, loaded.ChannelSoundIds[ChannelGroup.Party]);
    }
}
