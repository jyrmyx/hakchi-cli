using Xunit;

namespace Hakchi.Cli.Tests;

public class HmodCommandTests
{
    [Fact]
    public void ExitOk_UsesTheLastExitLine()
    {
        Assert.True(HmodInstaller.ExitOk("installing\nHMOD_EXIT:0\n"));
        Assert.True(HmodInstaller.ExitOk("HMOD_EXIT:1\nHMOD_EXIT:0\n"));
        Assert.False(HmodInstaller.ExitOk("HMOD_EXIT:0\nHMOD_EXIT:1\n"));
        Assert.False(HmodInstaller.ExitOk("HMOD_EXIT:0 extra\n"));
        Assert.False(HmodInstaller.ExitOk("installed\n"));
    }

    [Fact]
    public void ListScript_AsksHakchiForNamesBeforeListingTheDirectory()
    {
        var pack = HmodInstaller.ListScript.IndexOf("hakchi pack_list", StringComparison.Ordinal);
        var ls = HmodInstaller.ListScript.IndexOf("ls -1 /var/lib/hakchi/hmod", StringComparison.Ordinal);
        Assert.True(pack >= 0 && ls > pack);
    }

    [Fact]
    public void Expand_AcceptsFilesDirectoriesAndGlobs()
    {
        using var tmp = new TempDir();
        var file = Path.Combine(tmp.Path, "a.hmod");
        File.WriteAllBytes(file, new byte[] { 1 });
        var dir = Path.Combine(tmp.Path, "b.hmod");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(tmp.Path, "note.txt"), "x");

        var expanded = HmodPaths.Expand(new[] { file, dir, Path.Combine(tmp.Path, "*.hmod"), file });

        Assert.Equal(
            new[] { Path.GetFullPath(file), Path.GetFullPath(dir) },
            expanded);

        var missing = Assert.Throws<FileNotFoundException>(() =>
            HmodPaths.Expand(new[] { Path.Combine(tmp.Path, "missing.hmod") }));
        Assert.Contains("Hmod not found", missing.Message);

        var none = Assert.Throws<FileNotFoundException>(() =>
            HmodPaths.Expand(new[] { Path.Combine(tmp.Path, "*.zip") }));
        Assert.Contains("No hmods matched", none.Message);
    }

    [Fact]
    public void ExpandHome_RewritesATildeAndLeavesOtherPaths()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(home, CliPaths.ExpandHome("~"));
        Assert.Equal(Path.Combine(home, "hakchi-backups", "x"), CliPaths.ExpandHome("~/hakchi-backups/x"));
        Assert.Equal("/tmp/x", CliPaths.ExpandHome("/tmp/x"));
    }

    [Theory]
    [InlineData("rm -rf /")]
    [InlineData("reboot")]
    [InlineData("hakchi sync")]
    [InlineData("fdisk -l")]
    public void RejectDestructive_BlocksTheBannedCommands(string command)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DeviceSession.RejectDestructive(command, false));
        Assert.Contains("Refusing", ex.Message);
        DeviceSession.RejectDestructive(command, true);
    }

    [Fact]
    public void RejectDestructive_AllowsAReadOnlyCommand()
    {
        DeviceSession.RejectDestructive("df -k", false);
        DeviceSession.RejectDestructive("hakchi pack_list", false);
    }
}
