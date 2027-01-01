using System.IO.Compression;
using Xunit;

namespace Hakchi.Cli.Tests;

public class MegaDriveTests
{
    [Fact]
    public void Package_Md_UsesTheGenesisPrefixExecAndMetadata()
    {
        using var tmp = new TempDir();
        var bytes = "MD-ROM"u8.ToArray();
        var path = Path.Combine(tmp.Path, "Gunstar Heroes (Europe).md");
        File.WriteAllBytes(path, bytes);

        var pkg = GamePackager.Package(path, outputRoot: tmp.Path);
        var packed = File.ReadAllBytes(Path.Combine(pkg.LocalDirectory, pkg.RomFileName));
        var desktop = File.ReadAllText(Path.Combine(pkg.LocalDirectory, pkg.DesktopFileName));
        var meta = File.ReadAllText(Path.Combine(pkg.LocalDirectory, "metadata.json"));

        Assert.Equal(GamePackager.GameSystem.MegaDrive, pkg.System);
        Assert.Equal("Gunstar Heroes", pkg.Name);
        Assert.StartsWith("CLV-G-", pkg.Code);
        Assert.Equal("Gunstar_Heroes.md", pkg.RomFileName);
        Assert.Equal(bytes, packed);
        Assert.Contains("Players=1", desktop);
        Assert.Contains("Simultaneous=0", desktop);
        Assert.Contains("SaveCount=0", desktop);
        Assert.Contains($"Exec=/bin/m2engage /var/games/{pkg.Code}/{pkg.RomFileName}", desktop);
        Assert.Contains("\"System\": \"Sega - Mega Drive - Genesis\"", meta);
        Assert.Contains("\"Core\": \"m2engage\"", meta);
        Assert.Contains("\"OriginalFilename\": \"Gunstar Heroes (Europe).md\"", meta);
        Assert.Contains($"\"OriginalCrc32\": {GamePackager.Crc32(bytes)}", meta);
        Assert.DoesNotContain("kachikachi", desktop);
        Assert.True(File.Exists(Path.Combine(pkg.LocalDirectory, pkg.Code + "_mdmini.png")));

        GamePackager.RewriteDesktopPaths(pkg, "/bin/km_genesis_plus_gx", "/var/lib/hakchi/games/nes-usa/.storage");
        GamePackager.RewriteMdCore(pkg, "/bin/km_genesis_plus_gx");
        desktop = File.ReadAllText(Path.Combine(pkg.LocalDirectory, pkg.DesktopFileName));
        meta = File.ReadAllText(Path.Combine(pkg.LocalDirectory, "metadata.json"));
        Assert.Contains(
            $"Exec=/bin/km_genesis_plus_gx /var/lib/hakchi/games/nes-usa/.storage/{pkg.Code}/{pkg.RomFileName}",
            desktop);
        Assert.Contains("\"Core\": \"km_genesis_plus_gx\"", meta);
    }

    [Fact]
    public void Package_SameBytesKeepTheSameCode()
    {
        using var tmp = new TempDir();
        var a = Write(tmp.Path, "one.md", [1, 2, 3, 4]);
        var b = Write(tmp.Path, "two.gen", [1, 2, 3, 4]);
        var c = Write(tmp.Path, "three.smd", [9]);

        var first = GamePackager.Package(a, outputRoot: Path.Combine(tmp.Path, "out-a"));
        var second = GamePackager.Package(b, outputRoot: Path.Combine(tmp.Path, "out-b"));
        var third = GamePackager.Package(c, outputRoot: Path.Combine(tmp.Path, "out-c"));

        Assert.Equal(first.Code, second.Code);
        Assert.NotEqual(first.Code, third.Code);
        Assert.Equal(GamePackager.GameSystem.MegaDrive, third.System);
        Assert.EndsWith(".smd", third.RomFileName);
        Assert.Equal(GamePackager.Crc32([1, 2, 3, 4]), first.Crc32);
    }

    [Fact]
    public void Package_BinAndPacked7zAreMegaDrive_Nes7zIsNot()
    {
        using var tmp = new TempDir();
        var bin = Write(tmp.Path, "Sonic.bin", "BIN"u8.ToArray());
        var packed = GamePackager.Package(bin, outputRoot: Path.Combine(tmp.Path, "bin"));
        Assert.Equal(GamePackager.GameSystem.MegaDrive, packed.System);
        Assert.Equal("Sonic.bin", packed.RomFileName);

        var seven = Write(tmp.Path, "Sonic.md.7z", "7Z"u8.ToArray());
        var archive = GamePackager.Package(seven, outputRoot: Path.Combine(tmp.Path, "seven"));
        Assert.Equal("Sonic", archive.Name);
        Assert.Equal("Sonic.md.7z", archive.RomFileName);
        Assert.Equal("7Z"u8.ToArray(), File.ReadAllBytes(Path.Combine(archive.LocalDirectory, archive.RomFileName)));
        Assert.Contains($"Exec=/bin/m2engage /var/games/{archive.Code}/Sonic.md.7z",
            File.ReadAllText(Path.Combine(archive.LocalDirectory, archive.DesktopFileName)));

        var nes = Write(tmp.Path, "Tetris.nes.7z", "NES"u8.ToArray());
        var ex = Assert.Throws<NotSupportedException>(() =>
            GamePackager.Package(nes, outputRoot: Path.Combine(tmp.Path, "nes")));
        Assert.Contains(".7z", ex.Message);
    }

    [Fact]
    public void Package_ZipOfOneRomMatchesTheLooseCode_AndRejectsAMix()
    {
        using var tmp = new TempDir();
        var bytes = new byte[] { 4, 5, 6 };
        var loose = Write(tmp.Path, "Streets of Rage 2.md", bytes);
        var zip = Zip(tmp.Path, ("Streets of Rage 2.md", bytes));

        var fromFile = GamePackager.Package(loose, outputRoot: Path.Combine(tmp.Path, "file"));
        var fromZip = GamePackager.Package(zip, outputRoot: Path.Combine(tmp.Path, "zip"));
        Assert.Equal(fromFile.Code, fromZip.Code);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(fromZip.LocalDirectory, fromZip.RomFileName)));

        var two = Zip(tmp.Path, ("a.md", bytes), ("b.gen", bytes));
        Assert.Throws<InvalidOperationException>(() =>
            GamePackager.Package(two, outputRoot: Path.Combine(tmp.Path, "two")));

        var mixed = Zip(tmp.Path, ("a.md", bytes), ("b.nes", bytes));
        var ex = Assert.Throws<InvalidOperationException>(() =>
            GamePackager.Package(mixed, outputRoot: Path.Combine(tmp.Path, "mix")));
        Assert.Contains("Mega Drive", ex.Message);
    }

    [Fact]
    public void Probe_PrefersM2engageAndNamesTheMissingCommand()
    {
        var probe = MdRuntime.Parse(
            """
            MD checked_launcher=/bin/m2engage
            MD launcher=/bin/m2engage
            MD wrapper=/bin/km_genesis_plus_gx_ws
            MD wrapper=/bin/km_genesis_plus_gx
            MD core=/etc/libretro/core/km_genesis_plus_gx_libretro.so
            MD retroarch=/bin/retroarch-clover
            MD_DONE
            """);

        Assert.Equal("/bin/m2engage", MdRuntime.PickCommand(probe));
        MdRuntime.Ensure(probe);

        var wrapperOnly = MdRuntime.Parse(
            """
            MD wrapper=/bin/km_genesis_xtreme_gx
            MD wrapper=/bin/km_genesis_plus_gx
            """);
        Assert.Equal("/bin/km_genesis_plus_gx", MdRuntime.PickCommand(wrapperOnly));

        var coreOnly = MdRuntime.Parse(
            """
            MD retroarch=/bin/retroarch-clover
            MD core=/etc/libretro/core/km_genesis_plus_gx_ws_libretro.so
            """);
        Assert.Equal("/bin/retroarch-clover km_genesis_plus_gx_ws", MdRuntime.PickCommand(coreOnly));

        var missing = MdRuntime.Parse("MD checked_launcher=/bin/m2engage\nMD checked_core=/etc/libretro/core/*genesis*\nMD_DONE\n");
        var ex = Assert.Throws<InvalidOperationException>(() => MdRuntime.Ensure(missing));
        Assert.Contains("/bin/m2engage", ex.Message);
        Assert.Contains("genesis", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PickEmulator_UsesTheProbedLauncherAndRefusesKachikachi()
    {
        using var session = new DeviceSession();
        var layout = new ConsoleGamesLayout
        {
            MegaDrive = MdRuntime.Parse(
                """
                MD launcher=/bin/m2engage
                MD wrapper=/bin/km_genesis_plus_gx
                """),
        };
        var package = new GamePackage(
            Code: "CLV-G-AAAAA",
            Name: "Cart",
            LocalDirectory: ".",
            RomFileName: "cart.md",
            DesktopFileName: "CLV-G-AAAAA.desktop",
            Crc32: 0,
            Emulator: GamePackager.DefaultMdEmulator,
            EmulatorArgs: "",
            System: GamePackager.GameSystem.MegaDrive,
            SourcePath: "cart.md");

        Assert.Equal("/bin/m2engage", session.PickEmulator(layout, package));
        Assert.Throws<InvalidOperationException>(() =>
            session.PickMdEmulator(layout, "/bin/clover-kachikachi-wr"));
    }

    private static string Write(string directory, string name, byte[] bytes)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string Zip(string directory, params (string Name, byte[] Data)[] files)
    {
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in files)
        {
            var entry = zip.CreateEntry(name);
            using var stream = entry.Open();
            stream.Write(data);
        }
        return path;
    }
}
