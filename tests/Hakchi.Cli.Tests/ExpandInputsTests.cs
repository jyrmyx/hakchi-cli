using Xunit;

namespace Hakchi.Cli.Tests;

public class ExpandInputsTests
{
    [Fact]
    public void ExpandInputs_MultipleFiles()
    {
        using var tmp = new TempDir();
        var a = Path.Combine(tmp.Path, "a.nes");
        var b = Path.Combine(tmp.Path, "b.sfc");
        File.WriteAllText(a, "a");
        File.WriteAllText(b, "b");

        var result = AddGameCommand.ExpandInputs(new[] { a, b }).ToList();
        Assert.Equal(2, result.Count);
        Assert.Contains(Path.GetFullPath(a), result);
        Assert.Contains(Path.GetFullPath(b), result);
    }

    [Fact]
    public void ExpandInputs_Glob()
    {
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "one.zip"), "1");
        File.WriteAllText(Path.Combine(tmp.Path, "two.zip"), "2");
        File.WriteAllText(Path.Combine(tmp.Path, "skip.txt"), "x");

        var pattern = Path.Combine(tmp.Path, "*.zip");
        var result = AddGameCommand.ExpandInputs(new[] { pattern }).ToList();
        Assert.Equal(2, result.Count);
        Assert.All(result, p => Assert.EndsWith(".zip", p, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExpandInputs_QuestionMarkMatchesOneCharacter()
    {
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "a.nes"), "a");
        File.WriteAllText(Path.Combine(tmp.Path, "a1.nes"), "1");
        File.WriteAllText(Path.Combine(tmp.Path, "abc.nes"), "abc");

        var result = AddGameCommand.ExpandInputs(new[] { Path.Combine(tmp.Path, "a?.nes") })
            .Select(Path.GetFileName)
            .ToList();
        // '?' is one character, and a trailing '?' also matches the shorter stem (a.nes).
        Assert.Equal(new[] { "a.nes", "a1.nes" }, result);
        Assert.DoesNotContain("abc.nes", result);
    }

    [Fact]
    public void ExpandInputs_DedupesFileAndGlob()
    {
        using var tmp = new TempDir();
        var a = Path.Combine(tmp.Path, "a.nes");
        File.WriteAllText(a, "a");

        var result = AddGameCommand.ExpandInputs(new[] { a, a, Path.Combine(tmp.Path, "*.nes") }).ToList();
        Assert.Equal(new[] { Path.GetFullPath(a) }, result);
    }

    [Fact]
    public void ExpandInputs_SkipsBlankEntries()
    {
        using var tmp = new TempDir();
        var a = Path.Combine(tmp.Path, "a.nes");
        File.WriteAllText(a, "a");

        var result = AddGameCommand.ExpandInputs(new[] { "  ", "", a }).ToList();
        Assert.Equal(new[] { Path.GetFullPath(a) }, result);
    }

    [Fact]
    public void ExpandInputs_ExpandsTildeToHome()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dir = Path.Combine(home, ".hakchi-cli-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "a.nes");
            File.WriteAllText(file, "a");
            var tilde = "~/" + Path.GetFileName(dir) + "/a.nes";

            var result = AddGameCommand.ExpandInputs(new[] { tilde }).Single();
            Assert.Equal(Path.GetFullPath(file), result);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ExpandInputs_MissingFile_Throws()
    {
        Assert.Throws<FileNotFoundException>(() =>
            AddGameCommand.ExpandInputs(new[] { "/no/such/file.nes" }).ToList());
    }

    [Fact]
    public void ExpandInputs_DirectoryIsNotARom()
    {
        using var tmp = new TempDir();
        Assert.Throws<FileNotFoundException>(() =>
            AddGameCommand.ExpandInputs(new[] { tmp.Path }).ToList());
    }

    [Fact]
    public void ExpandInputs_GlobWithNoMatches_Throws()
    {
        using var tmp = new TempDir();
        var ex = Assert.Throws<FileNotFoundException>(() =>
            AddGameCommand.ExpandInputs(new[] { Path.Combine(tmp.Path, "*.nes") }).ToList());
        Assert.Contains("No files matched", ex.Message);
    }

    [Fact]
    public void ExpandInputs_GlobDirectoryMissing_Throws()
    {
        using var tmp = new TempDir();
        Assert.Throws<DirectoryNotFoundException>(() =>
            AddGameCommand.ExpandInputs(new[] { Path.Combine(tmp.Path, "missing", "*.nes") }).ToList());
    }
}
