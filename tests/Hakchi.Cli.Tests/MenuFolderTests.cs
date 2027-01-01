using Xunit;

namespace Hakchi.Cli.Tests;

public class MenuFolderTests
{
    [Theory]
    [InlineData("DuckTales", "001")]
    [InlineData("Nintendo", "001")]
    [InlineData("Mega Man 2", "001")]
    [InlineData("Pokemon", "002")]
    public void PickMenuFolder_MatchesLetterRangeOnTheSortKey(string name, string page)
    {
        var layout = LetterLayout();
        Assert.Equal(page, DeviceSession.PickMenuFolderForGame(layout, name));
    }

    [Fact]
    public void PickMenuFolder_SkipsOriginalGamesAndPage000()
    {
        var layout = new ConsoleGamesLayout
        {
            MenuFolders = ["000", "001", "002"],
            FolderLabels = new Dictionary<string, string>
            {
                ["000"] = "A - C",
                ["001"] = "Original games",
                ["002"] = "A - M",
            },
        };

        Assert.Equal("002", DeviceSession.PickMenuFolderForGame(layout, "DuckTales"));
    }

    [Theory]
    [InlineData("Alpha", "001")]
    [InlineData("Zelda", "002")]
    public void PickMenuFolder_MoreGamesSplitsTheAlphabet(string name, string page)
    {
        var layout = new ConsoleGamesLayout
        {
            MenuFolders = ["000", "001", "002"],
            FolderLabels = new Dictionary<string, string>
            {
                ["001"] = "More games",
                ["002"] = "Back",
            },
        };

        Assert.Equal(page, DeviceSession.PickMenuFolderForGame(layout, name));
    }

    [Fact]
    public void PickMenuFolder_FallsBackToFirstOrLastCustomPage()
    {
        var layout = new ConsoleGamesLayout { MenuFolders = ["000", "001", "003"] };

        Assert.Equal("001", DeviceSession.PickMenuFolderForGame(layout, "Alpha"));
        Assert.Equal("003", DeviceSession.PickMenuFolderForGame(layout, "Zelda"));
    }

    [Fact]
    public void PickMenuFolder_WithOnlyTheRootPage_ReturnsThatPage()
    {
        var layout = new ConsoleGamesLayout { MenuFolders = ["000"] };
        Assert.Equal("000", DeviceSession.PickMenuFolderForGame(layout, "Zelda"));
    }

    [Fact]
    public void PickMenuFolder_WithNoPages_ReturnsNull()
    {
        Assert.Null(DeviceSession.PickMenuFolderForGame(new ConsoleGamesLayout(), "Zelda"));
    }

    private static ConsoleGamesLayout LetterLayout() => new()
    {
        MenuFolders = ["000", "001", "002"],
        FolderLabels = new Dictionary<string, string>
        {
            ["000"] = "Original games",
            ["001"] = "AKU - NIN",
            ["002"] = "POC - TOE",
        },
    };
}
