using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace Hakchi.Cli.Tests;

public class HmodArchiveTests
{
    [Fact]
    public void Inspect_ReadsAGzipHmodAndSkipsParentPaths()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "retroarch.hmod");
        WriteGzip(path,
            ("install", "#!/bin/sh\n"u8.ToArray()),
            ("usr/bin/retroarch", "bin"u8.ToArray()));

        var inspection = HmodArchive.Inspect(path);

        Assert.Equal("retroarch", inspection.Name);
        Assert.Equal(HmodSourceKind.Gzip, inspection.Kind);
        Assert.Contains("install", inspection.Entries);
        Assert.Contains("usr/bin/retroarch", inspection.Entries);
        Assert.True(inspection.HasInstallScript);
        Assert.False(inspection.IsKernelModule);
        HmodArchive.EnsureUserModule(inspection);
    }

    [Fact]
    public void Inspect_RejectsAnEntryThatLeavesTheModuleDirectory()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "evil.hmod");
        File.WriteAllBytes(path, Gzip(Ustar(("../evil", "x"u8.ToArray()))));

        var ex = Assert.Throws<InvalidDataException>(() => HmodArchive.Inspect(path));
        Assert.Contains("escapes", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Inspect_RejectsAnAbsoluteEntry()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "evil.hmod");
        File.WriteAllBytes(path, Gzip(Ustar(("/etc/passwd", "x"u8.ToArray()))));

        var ex = Assert.Throws<InvalidDataException>(() => HmodArchive.Inspect(path));
        Assert.Contains("absolute", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Inspect_RejectsANestedParentSegment()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "evil.hmod");
        File.WriteAllBytes(path, Gzip(Ustar(("usr/../../etc/passwd", "x"u8.ToArray()))));

        Assert.Throws<InvalidDataException>(() => HmodArchive.Inspect(path));
    }

    [Fact]
    public void EnsureUserModule_RejectsTheKernelModuleByNameOrImage()
    {
        using var tmp = new TempDir();
        var byName = Path.Combine(tmp.Path, "hakchi.hmod");
        WriteGzip(byName, ("install", "#!/bin/sh\n"u8.ToArray()), ("readme", "hi"u8.ToArray()));
        var named = HmodArchive.Inspect(byName);
        Assert.True(named.IsKernelModule);
        Assert.Contains("install-kernel", Assert.Throws<InvalidOperationException>(() => HmodArchive.EnsureUserModule(named)).Message);

        var byImage = Path.Combine(tmp.Path, "retroarch.hmod");
        WriteGzip(byImage, ("boot/kernel.img", "KERNEL"u8.ToArray()));
        var image = HmodArchive.Inspect(byImage);
        Assert.True(image.IsKernelModule);
        Assert.Throws<InvalidOperationException>(() => HmodArchive.EnsureUserModule(image));
    }

    [Fact]
    public void Inspect_DirectorySkipsAppleJunkAndPacksATar()
    {
        using var tmp = new TempDir();
        var dir = Path.Combine(tmp.Path, "font.hmod");
        Directory.CreateDirectory(Path.Combine(dir, "usr", "share"));
        File.WriteAllText(Path.Combine(dir, "install"), "#!/bin/sh\n");
        File.WriteAllText(Path.Combine(dir, "usr", "share", "font.ttf"), "font");
        File.WriteAllText(Path.Combine(dir, ".DS_Store"), "junk");

        var inspection = HmodArchive.Inspect(dir);
        Assert.Equal("font", inspection.Name);
        Assert.Equal(HmodSourceKind.Directory, inspection.Kind);
        Assert.DoesNotContain(inspection.Entries, e => e.Contains("DS_Store", StringComparison.Ordinal));
        Assert.Contains("install", inspection.Entries);
        Assert.Contains("usr/share/font.ttf", inspection.Entries);

        var tarPath = Path.Combine(tmp.Path, "packed.hmod");
        using (var output = File.Create(tarPath))
            HmodArchive.WriteDirectoryTar(dir, output);

        var packed = HmodArchive.Inspect(tarPath);
        Assert.Equal(HmodSourceKind.Tar, packed.Kind);
        Assert.Contains("install", packed.Entries);
        Assert.DoesNotContain(packed.Entries, e => e.Contains("DS_Store", StringComparison.Ordinal));
    }

    [Fact]
    public void ModuleName_RejectsSpacesAndAcceptsTheAllowedSet()
    {
        var ex = Assert.Throws<InvalidDataException>(() => HmodArchive.ModuleName("Bad Name.hmod"));
        Assert.Contains("1–64", ex.Message);
        Assert.Throws<InvalidDataException>(() => HmodArchive.ModuleName(".hmod"));
        Assert.Throws<InvalidDataException>(() => HmodArchive.ModuleName(new string('a', 65) + ".hmod"));
        Assert.Equal("core+1.0_a-b", HmodArchive.ModuleName("core+1.0_a-b.hmod"));
    }

    [Fact]
    public void Inspect_RejectsAColonAndAnAbsoluteLinkAndKeepsARelativeLink()
    {
        using var tmp = new TempDir();
        var colon = Path.Combine(tmp.Path, "colon.hmod");
        File.WriteAllBytes(colon, Gzip(Ustar(("bad:name", "x"u8.ToArray()))));
        Assert.Contains("scheme", Assert.Throws<InvalidDataException>(() => HmodArchive.Inspect(colon)).Message);

        var absolute = Path.Combine(tmp.Path, "absolute.hmod");
        WriteLink(absolute, "bin/tool", "/etc/passwd");
        Assert.Contains("absolute", Assert.Throws<InvalidDataException>(() => HmodArchive.Inspect(absolute)).Message);

        var relative = Path.Combine(tmp.Path, "relative.hmod");
        WriteLink(relative, "bin/tool", "payload");
        var inspection = HmodArchive.Inspect(relative);
        Assert.Contains("bin/tool", inspection.Entries);
    }

    [Fact]
    public void Inspect_NormalizesBackslashesAndADotSlashPrefix()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "slash.hmod");
        File.WriteAllBytes(path, Gzip(Ustar(("usr\\bin\\tool", "x"u8.ToArray()), ("./readme", "hi"u8.ToArray()))));

        var inspection = HmodArchive.Inspect(path);
        Assert.Contains("usr/bin/tool", inspection.Entries);
        Assert.Contains("readme", inspection.Entries);
    }

    [Fact]
    public void Inspect_DirectoryRefusesASymlink()
    {
        using var tmp = new TempDir();
        var dir = Path.Combine(tmp.Path, "mod.hmod");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "payload"), "x");
        File.CreateSymbolicLink(Path.Combine(dir, "link"), "payload");

        var ex = Assert.Throws<InvalidDataException>(() => HmodArchive.Inspect(dir));
        Assert.Contains("symlink", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteDirectoryTar_UsesRootOwnershipAndSkipsAppleJunk()
    {
        using var tmp = new TempDir();
        var dir = Path.Combine(tmp.Path, "font.hmod");
        Directory.CreateDirectory(Path.Combine(dir, "usr"));
        Directory.CreateDirectory(Path.Combine(dir, "__MACOSX"));
        File.WriteAllText(Path.Combine(dir, "install"), "#!/bin/sh\n");
        File.WriteAllText(Path.Combine(dir, "usr", "font.ttf"), "font");
        File.WriteAllText(Path.Combine(dir, "._skip"), "junk");
        File.WriteAllText(Path.Combine(dir, "__MACOSX", "x"), "junk");

        var tarPath = Path.Combine(tmp.Path, "packed.hmod");
        using (var output = File.Create(tarPath))
            HmodArchive.WriteDirectoryTar(dir, output);

        using var fs = File.OpenRead(tarPath);
        using var reader = new TarReader(fs);
        var seen = new List<string>();
        while (reader.GetNextEntry() is { } entry)
        {
            seen.Add(entry.Name);
            Assert.Equal(0, entry.Uid);
            Assert.Equal(0, entry.Gid);
            Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(1_700_000_000), entry.ModificationTime);
            if (entry.Name == "install")
            {
                Assert.Equal(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
                    entry.Mode);
            }
            else if (entry.Name == "usr/font.ttf")
            {
                Assert.Equal(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                    entry.Mode);
            }
        }

        Assert.Contains("install", seen);
        Assert.Contains("usr/font.ttf", seen);
        Assert.DoesNotContain(seen, name => name.Contains("._", StringComparison.Ordinal) || name.Contains("__MACOSX", StringComparison.Ordinal));
    }

    [Fact]
    public void ExtractEntry_CopiesTheNamedFile()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "retroarch.hmod");
        WriteGzip(path, ("usr/bin/retroarch", "payload"u8.ToArray()));
        var dest = Path.Combine(tmp.Path, "out", "retroarch");

        HmodArchive.ExtractEntry(path, "usr/bin/retroarch", dest);

        Assert.Equal("payload", File.ReadAllText(dest));
        Assert.Throws<FileNotFoundException>(() => HmodArchive.ExtractEntry(path, "missing", dest));
    }

    [Fact]
    public void TarExtractCommand_AddsGzipDecompressionOnlyForGzip()
    {
        const string ustar = "tar -xC /hakchi/transfer --exclude=./hakchi.hmod";
        Assert.Equal(
            "tar -xzC /hakchi/transfer --exclude=./hakchi.hmod",
            HmodArchive.TarExtractCommand(ustar, HmodSourceKind.Gzip));
        Assert.Equal(ustar, HmodArchive.TarExtractCommand(ustar, HmodSourceKind.Tar));
        Assert.Throws<InvalidOperationException>(() => HmodArchive.TarExtractCommand(ustar, HmodSourceKind.Directory));
    }

    [Fact]
    public void DetectKind_RejectsAFileThatIsNotAnArchive()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "notes.hmod");
        File.WriteAllText(path, "not an archive");
        Assert.Throws<InvalidDataException>(() => HmodArchive.DetectKind(path));
    }

    [Fact]
    public void UploadTimeout_GrowsWithSizeAndStaysBounded()
    {
        Assert.Equal(180_000, HmodInstaller.UploadTimeoutMs(1));
        Assert.True(HmodInstaller.UploadTimeoutMs(50 * 1024 * 1024) > 180_000);
        Assert.Equal(3_600_000, HmodInstaller.UploadTimeoutMs(1024L * 1024 * 1024));
    }

    private static void WriteLink(string path, string name, string target)
    {
        using var output = File.Create(path);
        using var gzip = new GZipStream(output, CompressionLevel.SmallestSize);
        using var writer = new TarWriter(gzip, TarEntryFormat.Ustar, leaveOpen: true);
        writer.WriteEntry(new UstarTarEntry(TarEntryType.SymbolicLink, name) { LinkName = target });
    }

    private static void WriteGzip(string path, params (string Name, byte[] Data)[] files)
    {
        using var output = File.Create(path);
        using var gzip = new GZipStream(output, CompressionLevel.SmallestSize);
        using var writer = new TarWriter(gzip, TarEntryFormat.Ustar, leaveOpen: true);
        foreach (var (name, data) in files)
        {
            var entry = new UstarTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(data),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            };
            writer.WriteEntry(entry);
        }
    }

    private static byte[] Gzip(byte[] tar)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            gzip.Write(tar);
        return output.ToArray();
    }

    private static byte[] Ustar(params (string Name, byte[] Data)[] files)
    {
        using var output = new MemoryStream();
        foreach (var (name, data) in files)
        {
            var header = new byte[512];
            Encoding.ASCII.GetBytes(name).CopyTo(header, 0);
            Encoding.ASCII.GetBytes("0000644\0").CopyTo(header, 100);
            Encoding.ASCII.GetBytes("0000000\0").CopyTo(header, 108);
            Encoding.ASCII.GetBytes("0000000\0").CopyTo(header, 116);
            Encoding.ASCII.GetBytes(Convert.ToString(data.Length, 8).PadLeft(11, '0') + "\0").CopyTo(header, 124);
            Encoding.ASCII.GetBytes("00000000000\0").CopyTo(header, 136);
            header[156] = (byte)'0';
            Encoding.ASCII.GetBytes("ustar\0").CopyTo(header, 257);
            Encoding.ASCII.GetBytes("00").CopyTo(header, 263);
            for (var i = 148; i < 156; i++)
                header[i] = (byte)' ';
            var sum = 0;
            foreach (var b in header)
                sum += b;
            Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0')).CopyTo(header, 148);
            header[154] = 0;
            header[155] = (byte)' ';
            output.Write(header);
            output.Write(data);
            var pad = (512 - (data.Length % 512)) % 512;
            if (pad > 0)
                output.Write(new byte[pad]);
        }

        output.Write(new byte[1024]);
        return output.ToArray();
    }
}
