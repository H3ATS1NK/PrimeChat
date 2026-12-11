// 0.2.1 chat format, part 4: colours you pick for your own screen (the owner, 2026-12-11). Invented names only.
using PrimeChat.Core;
using Xunit;

public class OwnColourTests
{
    private const uint Pink = 0xF096BEFF, Gold = 0xE6C478FF;

    private static OwnColours Sample() => new(Pink, new Dictionary<string, uint> { ["Ann Fenwick@Brightmoor"] = Gold });

    [Fact]
    public void YourSayAndTellLinesTakeYourOneColour()
    {
        var o = Sample();
        Assert.Equal(Pink, o.For(TestUtil.Msg(ChatChannel.Say, "Me Myself", "hi", me: true)));
        Assert.Null(o.For(TestUtil.Msg(ChatChannel.Say, "Bo Tarrow", "hi")));             // someone else's say
        Assert.Equal(Pink, o.For(TestUtil.Msg(ChatChannel.TellOutgoing, "Bo Tarrow", "hi", me: true)));
        Assert.Null(o.For(TestUtil.Msg(ChatChannel.Party, "Me Myself", "hi", me: true)));   // only say and tells
        // a partner colour is separate from yours: it never colours your own lines
        var onlyPartner = new OwnColours(null, new Dictionary<string, uint> { ["Ann Fenwick"] = Gold });
        Assert.Null(onlyPartner.For(TestUtil.Msg(ChatChannel.TellOutgoing, "Ann Fenwick", "hi", me: true)));
        Assert.Equal(Gold, onlyPartner.For(TestUtil.Msg(ChatChannel.TellIncoming, "Ann Fenwick", "hi")));
    }

    [Fact]
    public void ATellPartnersTellsTakeTheirColourByNameWithoutWorld()
    {
        var o = Sample();
        Assert.Equal(Gold, o.For(TestUtil.Msg(ChatChannel.TellIncoming, "Ann Fenwick", "hey", world: "Brightmoor")));
        Assert.Equal(Gold, o.For(TestUtil.Msg(ChatChannel.TellIncoming, "ann fenwick", "hey")));
        Assert.Null(o.For(TestUtil.Msg(ChatChannel.TellIncoming, "Bo Tarrow", "hey")));
        Assert.Null(o.For(TestUtil.Msg(ChatChannel.Say, "Ann Fenwick", "hey")));           // their say keeps the channel colour
        Assert.Equal("Ann Fenwick", OwnColours.PartnerKey(" Ann Fenwick@Brightmoor "));
    }

    [Fact]
    public void NoColoursChosenMeansChannelColours()
    {
        var s = new ChatSettings();
        Assert.Same(OwnColours.None, s.OwnColoursSnapshot());
        Assert.Null(OwnColours.None.For(TestUtil.Msg(ChatChannel.Say, "Me Myself", "hi", me: true)));
    }

    [Fact]
    public void ColoursStayInTheLocalSettings()
    {
        var s = new ChatSettings { MyColour = Pink };
        s.TellPartnerColours["Ann Fenwick"] = Gold;
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(s);
        var back = Newtonsoft.Json.JsonConvert.DeserializeObject<ChatSettings>(json)!;
        Assert.Equal(Pink, back.MyColour);
        Assert.Equal(Gold, back.TellPartnerColours["Ann Fenwick"]);
        // an old config without them loads with none
        var old = Newtonsoft.Json.JsonConvert.DeserializeObject<ChatSettings>("{}")!;
        Assert.Null(old.MyColour);
        Assert.Empty(old.TellPartnerColours);
        // the snapshot is a copy: later edits do not reach a window that holds it
        var snap = s.OwnColoursSnapshot();
        s.TellPartnerColours["Ann Fenwick"] = Pink;
        Assert.Equal(Gold, snap.For(TestUtil.Msg(ChatChannel.TellIncoming, "Ann Fenwick", "x")));
    }

    [Fact]
    public void NothingAboutColoursIsInWhatIsSent()
    {
        // the outgoing line has no colour parts: a colour is never sent to the game or to other players
        var line = OutgoingBuilder.Prepare("hello", SendChannel.Say, null, null, null, null);
        Assert.Equal("/s hello", string.Concat(line.Parts.Select(p => p.Text)));
        Assert.All(line.Parts, p => Assert.Null(p.Item));
    }

    [Fact]
    public void DesktopFeedUsesYourColourForYourLines()
    {
        var m = TestUtil.Msg(ChatChannel.Say, "Me Myself", "hi there", me: true);
        m.Id = 1;
        var msgs = new List<ChatMessage> { m };
        var rows = new List<DisplayRow>();
        RowBuilder.Build(msgs, new DisplayOptions(), 0, new HashSet<long>(), rows);
        var with = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle { Own = new OwnColours(0x112233FF, null) });
        Assert.Contains(@"\red17\green34\blue51", with);
        var without = DesktopRtf.BuildFeed(msgs, rows, 0, new DesktopFeedStyle());
        Assert.DoesNotContain(@"\red17\green34\blue51", without);
    }
}
