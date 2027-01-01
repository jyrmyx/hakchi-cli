using System.IO.Compression;
using System.Text.Json;
using Xunit;

namespace Hakchi.Cli.Tests;

public class GamePackagerTests
{
    [Fact]
    public void Crc32_MatchesTheStandardCheckValue()
    {
        var crc = GamePackager.Crc32("123456789"u8);
        Assert.Equal(0xCBF43926u, crc);
    }

    [Fact]
    public void GenerateCode_IsStableForSameCrc()
    {
        var a = GamePackager.GenerateCode(0xEFB09075u, 'H');
        var b = GamePackager.GenerateCode(0xEFB09075u, 'H');
        Assert.Equal(a, b);
        Assert.StartsWith("CLV-H-", a);
        Assert.Equal(11, a.Length); // CLV-H-XXXXX
    }

    [Fact]
    public void GenerateCode_PrefixChangesCode()
    {
        var nes = GamePackager.GenerateCode(0x12345678u, 'H');
        var snes = GamePackager.GenerateCode(0x12345678u, 'U');
        Assert.StartsWith("CLV-H-", nes);
        Assert.StartsWith("CLV-U-", snes);
        Assert.NotEqual(nes, snes);
    }

    [Theory]
    [InlineData("DuckTales (USA)", "DuckTales")]
    [InlineData("Mortal_Kombat_II (USA) (Rev 1)", "Mortal Kombat II")]
    [InlineData("  foo  [!]", "foo")]
    [InlineData("Game (Proto) (USA)", "Game")]
    [InlineData("(USA)", "Unknown Game")]
    public void CleanDisplayName_StripsRegionTags(string input, string expected)
    {
        Assert.Equal(expected, GamePackager.CleanDisplayName(input));
    }

    [Theory]
    [InlineData("DuckTales (USA).nes", "DuckTales.nes")]
    [InlineData("Mortal Kombat!!.sfc", "Mortal_Kombat!!.sfc")]
    [InlineData(" .nes", "game.nes")]
    [InlineData("Foo.SFC", "Foo.sfc")]
    public void SanitizeFileName_CleansAndLowercasesExtension(string input, string expected)
    {
        Assert.Equal(expected, GamePackager.SanitizeFileName(input));
    }

    [Fact]
    public void SanitizeFileName_TruncatesTheStemAt48Characters()
    {
        var stem = new string('A', 60);
        Assert.Equal(new string('A', 48) + ".nes", GamePackager.SanitizeFileName(stem + ".nes"));
    }

    [Fact]
    public void Package_NesRom_CreatesDesktopAndRom()
    {
        using var tmp = new TempDir();
        var nesPath = Path.Combine(tmp.Path, "Demo (USA).nes");
        File.WriteAllBytes(nesPath, RomFixtures.Ines());

        var pkg = GamePackager.Package(nesPath, outputRoot: tmp.Path);
        Assert.Equal(GamePackager.GameSystem.Nes, pkg.System);
        Assert.StartsWith("CLV-H-", pkg.Code);
        Assert.Equal("Demo", pkg.Name);
        Assert.True(File.Exists(Path.Combine(pkg.LocalDirectory, pkg.RomFileName)));
        Assert.True(File.Exists(Path.Combine(pkg.LocalDirectory, pkg.DesktopFileName)));
        var desktop = File.ReadAllText(Path.Combine(pkg.LocalDirectory, pkg.DesktopFileName));
        Assert.Contains("Name=Demo", desktop);
        Assert.Contains("clover-kachikachi-wr", desktop);
    }

    [Fact]
    public void Package_Nes_IgnoresHeaderForCode_AndHonorsBatteryFlag()
    {
        using var tmp = new TempDir();
        var plainPath = Path.Combine(tmp.Path, "plain.nes");
        var junkPath = Path.Combine(tmp.Path, "junk.nes");
        var batteryPath = Path.Combine(tmp.Path, "battery.nes");
        File.WriteAllBytes(plainPath, RomFixtures.Ines(seed: 7));
        File.WriteAllBytes(junkPath, RomFixtures.Ines(seed: 7, headerJunk: 0x9C));
        File.WriteAllBytes(batteryPath, RomFixtures.Ines(seed: 7, battery: true, headerJunk: 0x9C));

        var plain = GamePackager.Package(plainPath, outputRoot: Path.Combine(tmp.Path, "out-plain"));
        var junk = GamePackager.Package(junkPath, outputRoot: Path.Combine(tmp.Path, "out-junk"));
        var battery = GamePackager.Package(batteryPath, outputRoot: Path.Combine(tmp.Path, "out-battery"));

        var prg = RomFixtures.Ines(seed: 7).AsSpan(16);
        var expected = GamePackager.GenerateCode(GamePackager.Crc32(prg), 'H');
        Assert.Equal(expected, plain.Code);
        Assert.Equal(plain.Code, junk.Code);
        Assert.Equal(plain.Code, battery.Code);
        Assert.Equal(GamePackager.Crc32(prg), plain.Crc32);

        var plainDesktop = File.ReadAllText(Path.Combine(plain.LocalDirectory, plain.DesktopFileName));
        var batteryDesktop = File.ReadAllText(Path.Combine(battery.LocalDirectory, battery.DesktopFileName));
        Assert.Contains("SaveCount=0", plainDesktop);
        Assert.Contains("SaveCount=3", batteryDesktop);
        Assert.Contains("Players=1", plainDesktop);
        Assert.Contains("Simultaneous=0", plainDesktop);
    }

    [Fact]
    public void Package_WritesMetadataIconsAndPngSignature()
    {
        using var tmp = new TempDir();
        var nesPath = Path.Combine(tmp.Path, "Demo (USA).nes");
        var bytes = RomFixtures.Ines();
        File.WriteAllBytes(nesPath, bytes);

        var pkg = GamePackager.Package(nesPath, outputRoot: tmp.Path);
        var metaPath = Path.Combine(pkg.LocalDirectory, "metadata.json");
        using var meta = JsonDocument.Parse(File.ReadAllText(metaPath));
        Assert.Equal("kachikachi", meta.RootElement.GetProperty("core").GetString());
        Assert.Equal("Demo (USA).nes", meta.RootElement.GetProperty("originalFilename").GetString());
        Assert.Equal(pkg.Code, meta.RootElement.GetProperty("code").GetString());
        Assert.Equal(pkg.Crc32, meta.RootElement.GetProperty("originalCrc32").GetUInt32());

        var icon = File.ReadAllBytes(Path.Combine(pkg.LocalDirectory, pkg.Code + ".png"));
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, icon.Take(4));
        Assert.True(File.Exists(Path.Combine(pkg.LocalDirectory, pkg.Code + "_small.png")));
    }

    [Fact]
    public void Package_SnesRom_ConvertsToSfrom()
    {
        using var tmp = new TempDir();
        var sfcPath = Path.Combine(tmp.Path, "Fighter (USA).sfc");
        File.WriteAllBytes(sfcPath, RomFixtures.LoRom());

        var pkg = GamePackager.Package(sfcPath, outputRoot: tmp.Path);
        Assert.Equal(GamePackager.GameSystem.Snes, pkg.System);
        Assert.StartsWith("CLV-U-", pkg.Code);
        Assert.EndsWith(".sfrom", pkg.RomFileName);
        Assert.True(new FileInfo(Path.Combine(pkg.LocalDirectory, pkg.RomFileName)).Length >
                    new FileInfo(sfcPath).Length);
        var desktop = File.ReadAllText(Path.Combine(pkg.LocalDirectory, pkg.DesktopFileName));
        Assert.Contains("clover-canoe-shvc-wr", desktop);
        Assert.Contains("-rom", desktop);
        Assert.Contains("Players=2", desktop);
        Assert.Contains("Simultaneous=1", desktop);
    }

    [Fact]
    public void Package_SmcCopierHeader_UsesTheSameCodeAsTheBareRom()
    {
        using var tmp = new TempDir();
        var body = RomFixtures.LoRom();
        var sfcPath = Path.Combine(tmp.Path, "bare.sfc");
        var smcPath = Path.Combine(tmp.Path, "header.smc");
        File.WriteAllBytes(sfcPath, body);
        File.WriteAllBytes(smcPath, RomFixtures.WithCopierHeader(body));

        var bare = GamePackager.Package(sfcPath, outputRoot: Path.Combine(tmp.Path, "bare-out"));
        var smc = GamePackager.Package(smcPath, outputRoot: Path.Combine(tmp.Path, "smc-out"));
        Assert.Equal(bare.Code, smc.Code);
        Assert.Equal(bare.Crc32, smc.Crc32);
        Assert.EndsWith(".sfrom", smc.RomFileName);
    }

    [Fact]
    public void Package_ExistingSfrom_IsCopiedUnchanged()
    {
        using var tmp = new TempDir();
        var sfrom = SnesSfrom.ConvertToSfrom(RomFixtures.LoRom(), out _);
        var path = Path.Combine(tmp.Path, "already.sfrom");
        File.WriteAllBytes(path, sfrom);

        var pkg = GamePackager.Package(path, outputRoot: tmp.Path);
        var written = File.ReadAllBytes(Path.Combine(pkg.LocalDirectory, pkg.RomFileName));
        Assert.Equal(sfrom, written);
        Assert.Equal(GamePackager.GenerateCode(GamePackager.Crc32(sfrom), 'U'), pkg.Code);
    }

    [Fact]
    public void Package_EmulatorOverride_AppendsRomFlagOnlyForCanoe()
    {
        using var tmp = new TempDir();
        var snes = Path.Combine(tmp.Path, "game.sfc");
        File.WriteAllBytes(snes, RomFixtures.LoRom());

        var canoe = GamePackager.Package(snes, Path.Combine(tmp.Path, "canoe"), "/opt/canoe");
        var snes9x = GamePackager.Package(snes, Path.Combine(tmp.Path, "snes9x"), "/bin/snes9x");

        var canoeExec = ExecLine(canoe);
        var snes9xExec = ExecLine(snes9x);
        Assert.StartsWith("/opt/canoe -rom ", canoeExec);
        Assert.StartsWith("/bin/snes9x ", snes9xExec);
        Assert.DoesNotContain("-rom", snes9xExec);
    }

    [Fact]
    public void RewriteDesktopPaths_RewritesExecAndIcon()
    {
        using var tmp = new TempDir();
        var nesPath = Path.Combine(tmp.Path, "Demo.nes");
        File.WriteAllBytes(nesPath, RomFixtures.Ines());
        var pkg = GamePackager.Package(nesPath, outputRoot: tmp.Path);

        GamePackager.RewriteDesktopPaths(pkg, "/bin/fceumm", "/var/lib/hakchi/games/.storage");

        var desktop = File.ReadAllText(Path.Combine(pkg.LocalDirectory, pkg.DesktopFileName));
        Assert.Contains($"Exec=/bin/fceumm /var/lib/hakchi/games/.storage/{pkg.Code}/{pkg.RomFileName} ", desktop);
        Assert.Contains($"Icon=/var/lib/hakchi/games/.storage/{pkg.Code}/{pkg.Code}.png", desktop);
        Assert.DoesNotContain("/var/games/", desktop);
    }

    [Fact]
    public void Package_ZipWithSingleNes_Works()
    {
        using var tmp = new TempDir();
        var zip = ZipWith(tmp, ("Cool Game (USA).nes", RomFixtures.Ines(seed: 42)));

        var pkg = GamePackager.Package(zip, outputRoot: tmp.Path);
        Assert.Equal("Cool Game", pkg.Name);
        Assert.Equal(GamePackager.GameSystem.Nes, pkg.System);
    }

    [Fact]
    public void Package_ZipWithRomInSubdirectory_UsesTheFileName()
    {
        using var tmp = new TempDir();
        var zip = ZipWith(tmp, ("folder/Cool Game (USA).nes", RomFixtures.Ines(seed: 3)));

        var pkg = GamePackager.Package(zip, outputRoot: tmp.Path);
        Assert.Equal("Cool Game", pkg.Name);
        Assert.Equal("Cool_Game.nes", pkg.RomFileName);
    }

    [Fact]
    public void Package_ZipWithTwoRoms_Throws()
    {
        using var tmp = new TempDir();
        var zip = ZipWith(tmp,
            ("a.nes", RomFixtures.Ines(seed: 1)),
            ("b.nes", RomFixtures.Ines(seed: 2)));

        var ex = Assert.Throws<InvalidOperationException>(() => GamePackager.Package(zip, outputRoot: tmp.Path));
        Assert.Contains("Multiple ROMs", ex.Message);
    }

    [Fact]
    public void Package_ZipWithoutARom_Throws()
    {
        using var tmp = new TempDir();
        var empty = ZipWith(tmp);
        var readme = ZipWith(tmp, ("readme.txt", "hi"u8.ToArray()));

        Assert.Throws<InvalidOperationException>(() => GamePackager.Package(empty, outputRoot: tmp.Path));
        var ex = Assert.Throws<NotSupportedException>(() => GamePackager.Package(readme, outputRoot: tmp.Path));
        Assert.Contains("readme.txt", ex.Message);
    }

    [Fact]
    public void Package_UnsupportedExtension_Throws()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "game.gb");
        File.WriteAllBytes(path, [0, 1, 2]);

        var ex = Assert.Throws<NotSupportedException>(() => GamePackager.Package(path, outputRoot: tmp.Path));
        Assert.Contains(".gb", ex.Message);
    }

    private static string ExecLine(GamePackage package)
    {
        var desktop = File.ReadAllText(Path.Combine(package.LocalDirectory, package.DesktopFileName));
        return desktop.Split('\n').Single(l => l.StartsWith("Exec=", StringComparison.Ordinal))["Exec=".Length..];
    }

    private static string ZipWith(TempDir tmp, params (string Name, byte[] Data)[] entries)
    {
        var zip = Path.Combine(tmp.Path, Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var stream = entry.Open();
            stream.Write(data);
        }
        return zip;
    }
}
