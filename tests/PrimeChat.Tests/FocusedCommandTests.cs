using PrimeChat.Core;
using Xunit;

public class FocusedCommandTests
{
    private static FocusedCommand Route(TabDefinition tab, string text, SendChannel selected = SendChannel.Ls1)
        => FocusedCommand.Resolve(text, selected, "Other Person@Phoenix", tab, SendChannel.Ls5, SendChannel.Cwls6);

    private static string Sent(TabDefinition tab, string text, SendChannel selected = SendChannel.Ls1)
    {
        var route = Route(tab, text, selected);
        Assert.Null(route.Error);
        var line = OutgoingBuilder.Prepare(route.Text, route.Channel, route.Target, null, null, "Phoenix");
        Assert.True(line.Ok, line.RejectMessage);
        return line.PreviewText;
    }

    [Theory]
    [InlineData(TabPresets.FreeCompany, "/dice", "/dice fc")]
    [InlineData(TabPresets.FreeCompany, "/dé 20", "/dice fc 20")]
    [InlineData(TabPresets.FreeCompany, "/zufall", "/dice fc")]
    [InlineData(TabPresets.Party, "/dice 16", "/dice p 16")]
    [InlineData(TabPresets.Alliance, "/dice 20", "/dice al 20")]
    [InlineData(TabPresets.Party, "/me waves", "/p *waves*")]
    public void FocusUsesTheActualConversation(string preset, string text, string expected)
    {
        var tab = TabPresets.Create(preset);
        tab.Name = "LS1";
        tab.LastSendChannel = SendChannel.Ls1;
        Assert.Equal(expected, Sent(tab, text));
    }

    [Fact]
    public void EditedTabsUseActualChannelsRatherThanOldPresetOrSlot()
    {
        var tab = TabPresets.Create(TabPresets.FreeCompany);
        tab.Channels = [ChatChannel.Ls4, ChatChannel.RandomNumber];
        Assert.Equal("/dice l4 20", Sent(tab, "/dice 20"));
        Assert.Equal("/l4 hello", Sent(tab, "/linkshell hello"));
        Assert.Equal("/l4 hello", Sent(tab, "/l hello"));
        Assert.Equal("/l4", Sent(tab, "/l"));
        tab.Channels = [ChatChannel.CrossLinkShell7];
        Assert.Equal("/cwl7 hello", Sent(tab, "/cwl hello"));
        Assert.Equal("/cwl7 hello", Sent(tab, "/cwlinkshell hello"));
        Assert.Equal("/dice cwl7", Sent(tab, "/dice"));
    }

    [Fact]
    public void MultipleGroupsUseOnlyADestinationInTheTab()
    {
        var tab = TabPresets.Create(TabPresets.Raid);
        Assert.Equal("/dice al", Sent(tab, "/dice", SendChannel.Alliance));
        Assert.Equal("/p *waves*", Sent(tab, "/me waves", SendChannel.Party));
        Assert.NotNull(Route(tab, "/dice").Error);
        Assert.NotNull(Route(tab, "/me waves").Error);
        tab.Channels = [ChatChannel.Ls2, ChatChannel.Ls3];
        Assert.NotNull(Route(tab, "/l hello").Error);
        Assert.Equal("/l3 hello", Sent(tab, "/l hello", SendChannel.Ls3));
        var all = TabPresets.Create(TabPresets.General);
        Assert.Equal("/dice fc", Sent(all, "/dice", SendChannel.FreeCompany));
        Assert.Equal("/cwl6 hello", Sent(all, "/cwl hello", SendChannel.Party));
    }

    [Fact]
    public void TellActionsStayPrivateAndNoImplicitDiceEscapesATell()
    {
        var tab = TabPresets.TellTab("Test Person@Lich");
        Assert.Equal("/t Test Person@Lich *waves*", Sent(tab, "/me waves"));
        Assert.NotNull(Route(tab, "/dice", SendChannel.FreeCompany).Error);
        Assert.Equal("/dice p 20", Sent(tab, "/dice p 20"));
    }

    [Fact]
    public void AutomaticTabRemovalPreservesTheDraftAudienceUntilThePlayerPicks()
    {
        var keep = new AimKeep();
        var party = TabPresets.Create(TabPresets.Party);
        var fc = TabPresets.Create(TabPresets.FreeCompany);
        keep.TabChanged(true, party);
        keep.TabChanged(false, fc);
        Assert.Equal("/dice p", Sent(keep.CommandTab(fc)!, "/dice"));
        keep.HandPick();
        Assert.Equal("/dice fc", Sent(keep.CommandTab(fc)!, "/dice"));
    }

    [Theory]
    [InlineData("/l2 hello")]
    [InlineData("/cwl3 hello")]
    [InlineData("/dice l1 20")]
    [InlineData("/tell Other Person@Phoenix hello")]
    [InlineData("/p hello")]
    [InlineData("/r hello")]
    [InlineData("/random 20")]
    [InlineData("/me motion")]
    [InlineData("/meow")]
    [InlineData("/echo hello")]
    [InlineData("/pchat settings")]
    [InlineData("/unknownplugin arg")]
    public void ExplicitTargetsAndUnrelatedCommandsAreUnchanged(string command)
        => Assert.Equal(command, Sent(TabPresets.Create(TabPresets.FreeCompany), command));
}
