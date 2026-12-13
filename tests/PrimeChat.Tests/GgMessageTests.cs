// Optional after-duty message (Core/GgMessage.cs; off by default in public builds, opt-in via Settings > Input & Pad).
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

public class GgMessageTests
{
    private const uint Duty = 1036;
    private const uint City = 129;

    private static GgFacts InDuty(int others = 3, bool typing = false, bool alliance = false) =>
        new(true, Duty, true, false, others, alliance, typing);

    private static GgSettings On(string text = "GGWP", float delay = 3f, GgChannel channel = GgChannel.Party) =>
        new() { Enabled = true, Messages = text, DelaySeconds = delay, Channel = channel };

    /// <summary>Runs ticks every 100 ms from <paramref name="from"/> to <paramref name="to"/>; returns every Send, marking each sent.</summary>
    private static List<GgDecision> Run(GgMessage g, GgSettings s, long from, long to, Func<long, GgFacts> facts)
    {
        var sends = new List<GgDecision>();
        for (var t = from; t <= to; t += 100)
        {
            var d = g.Tick(facts(t), t, s);
            if (d.Step == GgStep.Send) { sends.Add(d); g.MarkSent(d.Text); }
        }
        return sends;
    }

    [Fact]
    public void Defaults_AreOff_GGWP_ThreeSeconds_Party()
    {
        var s = new GgSettings();
        Assert.False(s.Enabled);
        Assert.Equal("GGWP", s.Messages);
        Assert.Equal(3f, s.DelaySeconds);
        Assert.Equal(GgChannel.Party, s.Channel);
        Assert.NotNull(new ChatSettings().Gg);
        Assert.False(new ChatSettings().Gg.Enabled);
    }

    [Fact]
    public void PartyOfPlayers_SendsExactlyOnce_AfterTheDelay()
    {
        var g = new GgMessage();
        var s = On();
        Assert.True(g.OnCompleted(Duty, 3, 1000, s));
        Assert.Empty(Run(g, s, 1000, 3900, _ => InDuty())); // before 4000: waiting
        var sends = Run(g, s, 4000, 60_000, _ => InDuty());
        var one = Assert.Single(sends);
        Assert.Equal("GGWP", one.Text);
        Assert.Equal(SendChannel.Party, one.Channel);
        Assert.False(g.Pending);
        // a second completion event in the same stay sends nothing
        Assert.False(g.OnCompleted(Duty, 3, 61_000, s));
        Assert.Empty(Run(g, s, 61_000, 90_000, _ => InDuty()));
    }

    [Fact]
    public void TheMessage_GoesThroughTheSameBuilderAsTypedLines()
    {
        var g = new GgMessage();
        var s = On();
        g.OnCompleted(Duty, 1, 0, s);
        var d = Assert.Single(Run(g, s, 0, 10_000, _ => InDuty(1)));
        var line = OutgoingBuilder.Build(d.Text, d.Channel, null, null);
        Assert.True(line.Ok);
        Assert.Equal("/p GGWP", string.Concat(line.Parts.Select(p => p.Text)));
    }

    [Fact]
    public void Alone_OrWithNpcsOnly_SendsNothing()
    {
        var g = new GgMessage();
        var s = On();
        Assert.False(g.OnCompleted(Duty, 0, 0, s));
        Assert.Empty(Run(g, s, 0, 30_000, _ => InDuty(0)));
        // Trust / Duty Support: NPC party members have no content id; only the player has one
        const ulong me = 0x0040_0000_1234_5678;
        var party = new ulong[] { me, 0, 0, 0 };
        Assert.Equal(0, party.Count(c => GgMessage.IsOtherPlayer(c, me)));
        Assert.Equal(1, new ulong[] { me, 0x0040_0000_9999_0000, 0 }.Count(c => GgMessage.IsOtherPlayer(c, me)));
    }

    [Fact]
    public void PlayersLeaveBeforeTheDelay_SendsNothing()
    {
        var g = new GgMessage();
        var s = On();
        g.OnCompleted(Duty, 3, 0, s);
        Assert.Empty(Run(g, s, 0, 30_000, t => InDuty(t < 1500 ? 3 : 0)));
    }

    [Fact]
    public void LeftTheDuty_BeforeTheDelay_SendsNothing()
    {
        // a loading screen, then another area
        var g = new GgMessage();
        var s = On();
        g.OnCompleted(Duty, 3, 0, s);
        var sends = Run(g, s, 0, 30_000, t => t < 1000 ? InDuty()
            : t < 2000 ? new GgFacts(true, Duty, true, true, 3, false, false)
            : new GgFacts(true, City, false, false, 3, false, false));
        Assert.Empty(sends);

        // no longer bound by duty in the same area (the duty closed around the player)
        g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        Assert.Empty(Run(g, s, 0, 30_000, t => t < 2000 ? InDuty() : new GgFacts(true, Duty, false, false, 3, false, false)));

        // logged out
        g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        Assert.Empty(Run(g, s, 0, 30_000, t => t < 2000 ? InDuty() : default));
    }

    [Fact]
    public void SwitchedOff_SendsNothing()
    {
        var off = new GgSettings { Enabled = false };
        var g = new GgMessage();
        Assert.False(g.OnCompleted(Duty, 3, 0, off));
        Assert.Empty(Run(g, off, 0, 30_000, _ => InDuty()));

        // switched off while it waits
        var s = On();
        g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        Run(g, s, 0, 1000, _ => InDuty());
        s.Enabled = false;
        Assert.Empty(Run(g, s, 1100, 30_000, _ => InDuty()));
        Assert.False(g.Pending);
    }

    [Fact]
    public void Typing_Waits_ThenSends_OrDropsWhenTooLate()
    {
        var s = On();
        var g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        // typing from 2 s to 8 s: nothing until the box is free, then one message
        var sends = Run(g, s, 0, 30_000, t => InDuty(typing: t >= 2000 && t < 8000));
        Assert.Single(sends);

        g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        var stamps = new List<long>();
        for (long t = 0; t <= 30_000; t += 100)
        {
            var d = g.Tick(InDuty(typing: t < 9000), t, s);
            if (d.Step == GgStep.Send) { stamps.Add(t); g.MarkSent(d.Text); }
        }
        Assert.Equal(new long[] { 9000 }, stamps);

        // still typing 15 s past the delay: dropped, never sent later
        g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        Assert.Empty(Run(g, s, 0, 60_000, t => InDuty(typing: t < 3000 + GgMessage.LateMs + 200)));
    }

    [Fact]
    public void NextRunOfTheSameDuty_SendsAgain()
    {
        var s = On();
        var g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        Assert.Single(Run(g, s, 0, 10_000, _ => InDuty()));
        Run(g, s, 10_100, 11_000, _ => new GgFacts(true, City, false, false, 3, false, false)); // back in town
        Assert.True(g.OnCompleted(Duty, 3, 20_000, s));
        Assert.Single(Run(g, s, 20_000, 30_000, _ => InDuty()));
    }

    [Fact]
    public void Commands_AreNeverSent_AndSeveralMessages_DoNotRepeat()
    {
        Assert.Empty(GgMessage.Usable("/leave\n  /p hi \n\n"));
        Assert.Equal(new[] { "GGWP", "ty all" }, GgMessage.Usable(" GGWP \r\n/leave\nty all\nGGWP"));
        var g0 = new GgMessage();
        Assert.False(g0.OnCompleted(Duty, 3, 0, On("/leave")));

        var s = On("a\nb\nc", 0f);
        var g = new GgMessage(n => 0); // always the first of what is left
        var texts = new List<string>();
        uint terr = 1;
        for (var i = 0; i < 6; i++, terr++)
        {
            g.OnCompleted(terr, 3, 0, s);
            var d = g.Tick(new GgFacts(true, terr, true, false, 3, false, false), 0, s);
            Assert.Equal(GgStep.Send, d.Step);
            texts.Add(d.Text);
            g.MarkSent(d.Text);
            g.Tick(new GgFacts(true, 9999, false, false, 3, false, false), 0, s); // leave
        }
        for (var i = 1; i < texts.Count; i++) Assert.NotEqual(texts[i - 1], texts[i]);
    }

    [Fact]
    public void Channel_AllianceOnlyInAnAlliance_ElseParty_AndSay()
    {
        var s = On(delay: 0, channel: GgChannel.Alliance);
        var g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        Assert.Equal(SendChannel.Party, g.Tick(InDuty(), 0, s).Channel);
        g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        Assert.Equal(SendChannel.Alliance, g.Tick(InDuty(alliance: true), 0, s).Channel);
        s.Channel = GgChannel.Say;
        g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        Assert.Equal(SendChannel.Say, g.Tick(InDuty(), 0, s).Channel);
    }

    [Fact]
    public void Delay_IsClampedTo30Seconds()
    {
        var s = On(delay: 999f);
        var g = new GgMessage();
        g.OnCompleted(Duty, 3, 0, s);
        Assert.Equal(GgStep.Waiting, g.Tick(InDuty(), 29_900, s).Step);
        Assert.Equal(GgStep.Send, g.Tick(InDuty(), 30_000, s).Step);
    }

    [Fact]
    public void DefaultSettings_AreOptInOff_AndCommandsAreRejected()
    {
        var cs = new ChatSettings();
        Assert.False(cs.Gg.Enabled);
        Assert.Empty(GgMessage.Usable("/say hello\n/shutdown"));
    }
}
