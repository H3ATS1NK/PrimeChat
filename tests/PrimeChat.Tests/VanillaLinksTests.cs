using PrimeChat.Core;
using Xunit;

public class VanillaLinksTests
{
    [Fact]
    public void QuestAndStatusAndMapLinkInfo_PreserveFields()
    {
        var quest = LinkInfo.ForRow(LinkKind.Quest, 67890);
        Assert.Equal(LinkKind.Quest, quest.Kind);
        Assert.Equal(67890u, quest.RowId);

        var status = LinkInfo.ForRow(LinkKind.Status, 42);
        Assert.Equal(LinkKind.Status, status.Kind);
        Assert.Equal(42u, status.RowId);

        var map = LinkInfo.ForMap(129, 12, 1000, -2000, 11.5f, 12.3f, "Limsa Lominsa");
        Assert.Equal(LinkKind.Map, map.Kind);
        Assert.Equal(129u, map.TerritoryId);
        Assert.Equal(12u, map.MapId);
        Assert.Equal("Limsa Lominsa", map.PlaceName);
    }

    [Fact]
    public void OutgoingBuilder_SendsFlagPlaceholderCleanly()
    {
        var line = OutgoingBuilder.Build("meet at <flag>", SendChannel.Party, null, null);
        Assert.True(line.Ok);
        Assert.Equal("/p meet at <flag>", line.PreviewText);
    }
}
