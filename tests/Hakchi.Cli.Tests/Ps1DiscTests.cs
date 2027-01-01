using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace Hakchi.Cli.Tests;

public class Ps1DiscTests
{
    [Fact]
    public void Package_Pbp_UsesThePs1PrefixExecAndMetadata()
    {
        using var tmp = new TempDir();
        var bytes = "PBP-DATA"u8.ToArray();
        var path = Path.Combine(tmp.Path, "Ridge Racer (USA).pbp");
        File.WriteAllBytes(path, bytes);

        var pkg = GamePackager.Package(path, outputRoot: tmp.Path);
        var packed = File.ReadAllBytes(Path.Combine(pkg.LocalDirectory, pkg.RomFileName));
        var desktop = File.ReadAllText(Path.Combine(pkg.LocalDirectory, pkg.DesktopFileName));
        var meta = File.ReadAllText(Path.Combine(pkg.LocalDirectory, "metadata.json"));

        Assert.Equal(GamePackager.GameSystem.Ps1, pkg.System);
        Assert.StartsWith("CLV-Z-", pkg.Code);
        Assert.Equal(bytes, packed);
        Assert.Contains("Players=1", desktop);
        Assert.Contains("Simultaneous=0", desktop);
        Assert.Contains("SaveCount=0", desktop);
        Assert.Contains($"Exec=/bin/km_pcsx_rearmed /var/games/{pkg.Code}/{pkg.RomFileName}", desktop);
        Assert.Contains("\"System\": \"Sony - PlayStation\"", meta);
        Assert.Contains("\"Core\": \"km_pcsx_rearmed\"", meta);
        Assert.DoesNotContain("kachikachi", desktop);

        GamePackager.RewriteDesktopPaths(pkg, "/bin/km_pcsx_rearmed_neon", "/var/lib/hakchi/games/nes-usa/.storage");
        GamePackager.RewritePs1Core(pkg, "/bin/km_pcsx_rearmed_neon");
        desktop = File.ReadAllText(Path.Combine(pkg.LocalDirectory, pkg.DesktopFileName));
        meta = File.ReadAllText(Path.Combine(pkg.LocalDirectory, "metadata.json"));
        Assert.Contains(
            $"Exec=/bin/km_pcsx_rearmed_neon /var/lib/hakchi/games/nes-usa/.storage/{pkg.Code}/{pkg.RomFileName}",
            desktop);
        Assert.Contains("\"Core\": \"km_pcsx_rearmed_neon\"", meta);
    }

    [Fact]
    public void Package_SameBytesKeepTheSameCode()
    {
        using var tmp = new TempDir();
        var a = WritePbp(tmp.Path, "one.pbp", [1, 2, 3, 4]);
        var b = WritePbp(tmp.Path, "two.pbp", [1, 2, 3, 4]);
        var c = WritePbp(tmp.Path, "three.pbp", [1, 2, 3, 5]);

        var first = GamePackager.Package(a, outputRoot: Path.Combine(tmp.Path, "out-a"));
        var second = GamePackager.Package(b, outputRoot: Path.Combine(tmp.Path, "out-b"));
        var third = GamePackager.Package(c, outputRoot: Path.Combine(tmp.Path, "out-c"));

        Assert.Equal(first.Code, second.Code);
        Assert.NotEqual(first.Code, third.Code);
        Assert.Equal(GamePackager.Crc32([1, 2, 3, 4]), first.Crc32);
    }

    [Fact]
    public void Package_CueRewritesBinaryTracksAndRejectsTheRest()
    {
        using var tmp = new TempDir();
        File.WriteAllBytes(Path.Combine(tmp.Path, "Game.bin"), "BIN1"u8.ToArray());
        File.WriteAllBytes(Path.Combine(tmp.Path, "Track 02.bin"), "BIN2"u8.ToArray());
        var cue = Path.Combine(tmp.Path, "Game.cue");
        File.WriteAllText(cue,
            """
            FILE "Game.bin" BINARY
              TRACK 01 MODE1/2352
                INDEX 01 00:00:00
            FILE "Track 02.bin" BINARY
              TRACK 02 AUDIO
                INDEX 01 00:00:00
            """);

        var pkg = GamePackager.Package(cue, outputRoot: Path.Combine(tmp.Path, "out"));
        var rewritten = File.ReadAllText(Path.Combine(pkg.LocalDirectory, pkg.RomFileName));
        Assert.Contains("FILE \"Game.bin\" BINARY", rewritten);
        Assert.Contains("FILE \"Track_02.bin\" BINARY", rewritten);
        Assert.Contains("TRACK 02 AUDIO", rewritten);
        Assert.Equal("BIN1", File.ReadAllText(Path.Combine(pkg.LocalDirectory, "Game.bin")));
        Assert.Equal("BIN2", File.ReadAllText(Path.Combine(pkg.LocalDirectory, "Track_02.bin")));
        Assert.StartsWith("CLV-Z-", pkg.Code);

        File.WriteAllText(Path.Combine(tmp.Path, "bad.cue"), "FILE \"missing.bin\" BINARY\n");
        Assert.Throws<FileNotFoundException>(() => GamePackager.Package(Path.Combine(tmp.Path, "bad.cue"), outputRoot: tmp.Path));

        File.WriteAllText(Path.Combine(tmp.Path, "wave.cue"), "FILE \"Game.bin\" WAVE\n");
        var wave = Assert.Throws<InvalidDataException>(() =>
            GamePackager.Package(Path.Combine(tmp.Path, "wave.cue"), outputRoot: tmp.Path));
        Assert.Contains("BINARY", wave.Message);

        File.WriteAllText(Path.Combine(tmp.Path, "escape.cue"), "FILE \"../Game.bin\" BINARY\n");
        Assert.Throws<InvalidDataException>(() =>
            GamePackager.Package(Path.Combine(tmp.Path, "escape.cue"), outputRoot: tmp.Path));
    }

    [Fact]
    public void Package_ZipPbpMatchesTheLooseFile_AndRejectsTwoCues()
    {
        using var tmp = new TempDir();
        var bytes = new byte[] { 9, 8, 7 };
        var loose = WritePbp(tmp.Path, "disc.pbp", bytes);
        var zip = Zip(tmp.Path, ("disc.pbp", bytes), ("readme.txt", "hi"u8.ToArray()));

        var fromFile = GamePackager.Package(loose, outputRoot: Path.Combine(tmp.Path, "file"));
        var fromZip = GamePackager.Package(zip, outputRoot: Path.Combine(tmp.Path, "zip"));

        Assert.Equal(fromFile.Code, fromZip.Code);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(fromZip.LocalDirectory, fromZip.RomFileName)));

        var two = Zip(tmp.Path,
            ("a.cue", "FILE \"a.bin\" BINARY\n"u8.ToArray()),
            ("b.cue", "FILE \"b.bin\" BINARY\n"u8.ToArray()),
            ("a.bin", [1]),
            ("b.bin", [2]));
        var ex = Assert.Throws<InvalidOperationException>(() => GamePackager.Package(two, outputRoot: tmp.Path));
        Assert.Contains("one .cue", ex.Message);

        var slip = Zip(tmp.Path, ("../evil.pbp", [1]));
        Assert.Throws<InvalidDataException>(() => GamePackager.Package(slip, outputRoot: tmp.Path));

        var playlist = Path.Combine(tmp.Path, "discs.m3u");
        File.WriteAllText(playlist, "a.cue\nb.cue\n");
        Assert.Throws<NotSupportedException>(() => GamePackager.Package(playlist, outputRoot: tmp.Path));
    }

    [Fact]
    public void Package_StreamsAMultiMegabytePbp()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "large.pbp");
        const int size = 8 * 1024 * 1024;
        using (var output = File.Create(path))
        {
            var block = new byte[64 * 1024];
            Array.Fill(block, (byte)0x5A);
            var left = size;
            while (left > 0)
            {
                var n = Math.Min(block.Length, left);
                output.Write(block, 0, n);
                left -= n;
            }
        }

        var pkg = GamePackager.Package(path, outputRoot: Path.Combine(tmp.Path, "out"));
        var packed = new FileInfo(Path.Combine(pkg.LocalDirectory, pkg.RomFileName));
        Assert.Equal(size, packed.Length);
        using var fs = File.OpenRead(packed.FullName);
        Assert.Equal(0x5A, fs.ReadByte());
        fs.Seek(-1, SeekOrigin.End);
        Assert.Equal(0x5A, fs.ReadByte());
    }

    [Fact]
    public void StreamingCrc_MatchesTheBufferCrc()
    {
        var data = Encoding.ASCII.GetBytes("hakchi-cli");
        using var source = new MemoryStream(data);
        var crc = ~GamePackager.CopyAndCrc(source, Stream.Null);
        Assert.Equal(GamePackager.Crc32(data), crc);
    }

    [Fact]
    public void WritePackageTar_WritesATempFileInsteadOfAMemoryStream()
    {
        using var tmp = new TempDir();
        var path = WritePbp(tmp.Path, "tiny.pbp", [1, 2, 3]);
        var pkg = GamePackager.Package(path, outputRoot: Path.Combine(tmp.Path, "out"));

        var tar = DeviceSession.WritePackageTar(pkg.LocalDirectory, pkg.Code);
        try
        {
            Assert.True(new FileInfo(tar).Length > 0);
            using var fs = File.OpenRead(tar);
            using var reader = new TarReader(fs);
            var entry = reader.GetNextEntry();
            Assert.NotNull(entry);
            Assert.StartsWith(pkg.Code + "/", entry.Name);
            Assert.Equal(0, entry.Uid);
        }
        finally
        {
            File.Delete(tar);
        }
    }

    [Fact]
    public void UploadGuards_ScaleTimeoutAndRejectAFullDisk()
    {
        Assert.Equal(180_000, DeviceSession.GameUploadTimeoutMs(1));
        Assert.True(DeviceSession.GameUploadTimeoutMs(50L * 1024 * 1024) > 180_000);
        Assert.Equal(21_600_000, DeviceSession.GameUploadTimeoutMs(10L * 1024 * 1024 * 1024));

        Assert.Throws<IOException>(() => DeviceSession.EnsureFreeSpace(0, 100));
        DeviceSession.EnsureFreeSpace(null, 100);
        DeviceSession.EnsureFreeSpace(1024, 100);
    }

    [Fact]
    public void Probe_PrefersTheKmWrapperAndNamesEveryMissingPiece()
    {
        var probe = Ps1Runtime.Parse(
            """
            PS1 checked_retroarch=/bin/retroarch /bin/retroarch-clover
            PS1 retroarch=/bin/retroarch
            PS1 retroarch=/bin/retroarch-clover
            PS1 wrapper=/bin/km_pcsx_rearmed_neon
            PS1 wrapper=/bin/km_pcsx_rearmed
            PS1 core=/etc/libretro/core/km_pcsx_rearmed_libretro.so
            PS1 bios=/etc/libretro/system/scph5501.bin
            PS1_DONE
            """);

        Assert.Equal("/bin/km_pcsx_rearmed", Ps1Runtime.PickCommand(probe));
        Ps1Runtime.Ensure(probe);

        var missing = Ps1Runtime.Parse("PS1 checked_bios=/etc/libretro/system/scph5501.bin\nPS1_DONE\n");
        var ex = Assert.Throws<InvalidOperationException>(() => Ps1Runtime.Ensure(missing));
        Assert.Contains("/bin/retroarch", ex.Message);
        Assert.Contains("pcsx", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("scph5501.bin", ex.Message);

        var coreOnly = Ps1Runtime.Parse(
            """
            PS1 retroarch=/bin/retroarch-clover
            PS1 core=/etc/libretro/core/km_pcsx_rearmed_neon_libretro.so
            PS1 bios=/etc/libretro/system/scph5500.bin
            """);
        Assert.Equal("/bin/retroarch-clover km_pcsx_rearmed_neon", Ps1Runtime.PickCommand(coreOnly));
    }

    [Fact]
    public void PickEmulator_UsesTheProbedWrapperAndRefusesKachikachi()
    {
        using var session = new DeviceSession();
        var layout = new ConsoleGamesLayout
        {
            PlayStation = Ps1Runtime.Parse(
                """
                PS1 retroarch=/bin/retroarch-clover
                PS1 wrapper=/bin/km_pcsx_rearmed_neon
                PS1 bios=/etc/libretro/system/scph5501.bin
                """),
        };
        var package = new GamePackage(
            Code: "CLV-Z-AAAAA",
            Name: "Disc",
            LocalDirectory: ".",
            RomFileName: "disc.pbp",
            DesktopFileName: "CLV-Z-AAAAA.desktop",
            Crc32: 0,
            Emulator: GamePackager.DefaultPs1Emulator,
            EmulatorArgs: "",
            System: GamePackager.GameSystem.Ps1,
            SourcePath: "disc.pbp");

        Assert.Equal("/bin/km_pcsx_rearmed_neon", session.PickEmulator(layout, package));
        Assert.Throws<InvalidOperationException>(() =>
            session.PickPs1Emulator(layout, "/bin/clover-kachikachi-wr"));
    }

    private static string WritePbp(string directory, string name, byte[] bytes)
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
