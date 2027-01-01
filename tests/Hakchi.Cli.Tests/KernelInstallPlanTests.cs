using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using FelLib;
using Xunit;

namespace Hakchi.Cli.Tests;

public class KernelInstallPlanTests
{
    [Fact]
    public void HakchiShellToken_DoesNotMatchTheClovershellImage()
    {
        Assert.True(KernelInstallPlan.ContainsHakchiShell("consoleblank=0 hakchi-shell"));
        Assert.False(KernelInstallPlan.ContainsHakchiShell("consoleblank=0 hakchi-clovershell"));
    }

    [Fact]
    public void ValidateBootImage_RejectsAClovershellBuild()
    {
        using var tmp = new TempDir();
        var path = WriteBoot(tmp.Path, "root=/dev/nandb hakchi-clovershell");
        var ex = Assert.Throws<InvalidDataException>(() => KernelInstallPlan.ValidateBootImage(path));
        Assert.Contains("clovershell", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Create_DryRunExtractsBootAndUbootFromTheHmod()
    {
        using var tmp = new TempDir();
        var hmod = Path.Combine(tmp.Path, "hakchi.hmod");
        var boot = BootImage("root=/dev/nandb hakchi-shell");
        var uboot = Uboot();
        WriteGzip(hmod,
            ("install", "#!/bin/sh\necho install\n"u8.ToArray()),
            ("boot/kernel.img", "not-the-memboot-image"u8.ToArray()),
            ("boot/boot.img", boot),
            ("boot/uboot.bin", uboot));
        var fes1 = Path.Combine(tmp.Path, "fes1.bin");
        File.WriteAllBytes(fes1, new byte[128]);

        using var plan = KernelInstallPlan.Create(hmod, fes1, null, null, null, null, null, dryRun: true);

        Assert.Equal("hakchi-shell", plan.RecoveryToken);
        Assert.True(plan.ExtractedBoot);
        Assert.True(plan.ExtractedUboot);
        Assert.True(new FileInfo(plan.BootPath).Length >= 576);
        var bootPath = plan.BootPath;
        var ubootPath = plan.UbootPath;
        plan.Dispose();
        Assert.False(File.Exists(bootPath));
        Assert.False(File.Exists(ubootPath));
    }

    [Fact]
    public void Create_RequiresTheConfirmPhraseWhenItWillTouchUsb()
    {
        using var tmp = new TempDir();
        var hmod = Path.Combine(tmp.Path, "hakchi.hmod");
        WriteGzip(hmod,
            ("install", "#!/bin/sh\n"u8.ToArray()),
            ("boot/kernel.img", "kernel"u8.ToArray()),
            ("boot/boot.img", BootImage("hakchi-shell")));
        var fes1 = Path.Combine(tmp.Path, "fes1.bin");
        File.WriteAllBytes(fes1, new byte[128]);
        var uboot = Path.Combine(tmp.Path, "uboot.bin");
        File.WriteAllBytes(uboot, Uboot());

        var ex = Assert.Throws<InvalidOperationException>(() =>
            KernelInstallPlan.Create(hmod, fes1, uboot, null, null, confirm: "yes", backupOutPath: null, dryRun: false));
        Assert.Contains("INSTALL-KERNEL", ex.Message);

        using var plan = KernelInstallPlan.Create(
            hmod, fes1, uboot, null, null, KernelInstallPlan.ConfirmPhrase, null, dryRun: false);
        Assert.False(plan.ExtractedUboot);
        Assert.True(plan.ExtractedBoot);
    }

    [Fact]
    public void Create_RejectsAModuleThatIsNotAKernel()
    {
        using var tmp = new TempDir();
        var hmod = Path.Combine(tmp.Path, "retroarch.hmod");
        WriteGzip(hmod, ("install", "#!/bin/sh\n"u8.ToArray()), ("usr/bin/retroarch", "x"u8.ToArray()));
        var fes1 = Path.Combine(tmp.Path, "fes1.bin");
        File.WriteAllBytes(fes1, new byte[128]);

        var ex = Assert.Throws<InvalidDataException>(() =>
            KernelInstallPlan.Create(hmod, fes1, null, null, null, null, null, dryRun: true));
        Assert.Contains("kernel.img", ex.Message);
    }

    [Fact]
    public void Create_RejectsAnUnpackedDirectoryAndAModuleWithNoInstallScript()
    {
        using var tmp = new TempDir();
        var dir = Path.Combine(tmp.Path, "hakchi.hmod");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "install"), "#!/bin/sh\n");
        File.WriteAllText(Path.Combine(dir, "kernel.img"), "kernel");
        var fes1 = Path.Combine(tmp.Path, "fes1.bin");
        File.WriteAllBytes(fes1, new byte[128]);

        var unpacked = Assert.Throws<InvalidOperationException>(() =>
            KernelInstallPlan.Create(dir, fes1, null, null, null, null, null, dryRun: true));
        Assert.Contains("packed", unpacked.Message);

        var packed = Path.Combine(tmp.Path, "noinstall.hmod");
        WriteGzip(packed, ("boot/kernel.img", "kernel"u8.ToArray()));
        var missing = Assert.Throws<InvalidDataException>(() =>
            KernelInstallPlan.Create(packed, fes1, null, null, null, null, null, dryRun: true));
        Assert.Contains("install", missing.Message);
    }

    [Fact]
    public void ValidateFes1AndUboot_RejectShortAndOversizedFiles()
    {
        using var tmp = new TempDir();
        var fes1 = Path.Combine(tmp.Path, "fes1.bin");
        File.WriteAllBytes(fes1, new byte[0x7f]);
        Assert.Throws<InvalidDataException>(() => KernelInstallPlan.ValidateFes1(fes1));
        File.WriteAllBytes(fes1, new byte[0x80]);
        KernelInstallPlan.ValidateFes1(fes1);

        var uboot = Path.Combine(tmp.Path, "uboot.bin");
        File.WriteAllBytes(uboot, new byte[127]);
        Assert.Throws<InvalidDataException>(() => KernelInstallPlan.ValidateUboot(uboot));
        File.WriteAllBytes(uboot, new byte[128]);
        Assert.Contains("bootcmd", Assert.Throws<InvalidDataException>(() => KernelInstallPlan.ValidateUboot(uboot)).Message);
        File.WriteAllBytes(uboot, Uboot());
        KernelInstallPlan.ValidateUboot(uboot);

        var huge = Path.Combine(tmp.Path, "huge.bin");
        using (var fs = File.Create(huge))
            fs.SetLength(Fel.uboot_maxsize_f + 1);
        Assert.Throws<InvalidDataException>(() => KernelInstallPlan.ValidateFes1(huge));
        Assert.Throws<InvalidDataException>(() => KernelInstallPlan.ValidateUboot(huge));
    }

    [Fact]
    public void ValidateBootImage_RejectsAMissingTokenAndASizeThatDoesNotFit()
    {
        using var tmp = new TempDir();
        var plain = WriteBoot(tmp.Path, "consoleblank=0");
        Assert.Contains("hakchi-shell", Assert.Throws<InvalidDataException>(() => KernelInstallPlan.ValidateBootImage(plain)).Message);

        var shortImage = Path.Combine(tmp.Path, "short.img");
        File.WriteAllBytes(shortImage, new byte[100]);
        Assert.Contains("too small", Assert.Throws<InvalidDataException>(() => KernelInstallPlan.ValidateBootImage(shortImage)).Message);

        var oversized = BootImage("hakchi-shell");
        BitConverter.GetBytes(10_000_000).CopyTo(oversized, 8);
        var oversizedPath = Path.Combine(tmp.Path, "big.img");
        File.WriteAllBytes(oversizedPath, oversized);
        Assert.Contains("does not fit", Assert.Throws<InvalidDataException>(() => KernelInstallPlan.ValidateBootImage(oversizedPath)).Message);
    }

    [Fact]
    public void Create_AcceptsBaseHmodsAndANewBackupPath()
    {
        using var tmp = new TempDir();
        var hmod = Path.Combine(tmp.Path, "hakchi.hmod");
        WriteGzip(hmod,
            ("install", "#!/bin/sh\n"u8.ToArray()),
            ("boot/boot.img", BootImage("hakchi-shell")),
            ("boot/uboot.bin", Uboot()));
        var fes1 = Path.Combine(tmp.Path, "fes1.bin");
        File.WriteAllBytes(fes1, new byte[128]);
        var baseHmods = Path.Combine(tmp.Path, "base.hmod");
        WriteGzip(baseHmods, ("install", "#!/bin/sh\n"u8.ToArray()));
        var backup = Path.Combine(tmp.Path, "out", "stock.img");
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);

        using var plan = KernelInstallPlan.Create(hmod, fes1, null, null, baseHmods, null, backup, dryRun: true);
        Assert.Equal(Path.GetFullPath(backup), plan.BackupOutPath);
        Assert.Equal(Path.GetFullPath(baseHmods), plan.BaseHmodsPath);
    }

    [Fact]
    public void Create_DeletesExtractedImagesWhenALaterCheckFails()
    {
        using var tmp = new TempDir();
        var hmod = Path.Combine(tmp.Path, "hakchi.hmod");
        WriteGzip(hmod,
            ("install", "#!/bin/sh\n"u8.ToArray()),
            ("boot/boot.img", BootImage("hakchi-shell")),
            ("boot/uboot.bin", Uboot()));
        var fes1 = Path.Combine(tmp.Path, "fes1.bin");
        File.WriteAllBytes(fes1, new byte[128]);
        var backup = Path.Combine(tmp.Path, "stock.img");
        File.WriteAllText(backup, "already");
        var before = TempExtracts();

        var exists = Assert.Throws<InvalidOperationException>(() =>
            KernelInstallPlan.Create(hmod, fes1, null, null, null, null, backup, dryRun: true));
        Assert.Contains("already exists", exists.Message);
        Assert.Equal(before, TempExtracts());

        var missingDir = Path.Combine(tmp.Path, "missing", "stock.img");
        Assert.Throws<DirectoryNotFoundException>(() =>
            KernelInstallPlan.Create(hmod, fes1, null, null, null, null, missingDir, dryRun: true));
        Assert.Equal(before, TempExtracts());

        var notes = Path.Combine(tmp.Path, "notes.txt");
        File.WriteAllText(notes, "not an archive");
        Assert.Throws<InvalidDataException>(() =>
            KernelInstallPlan.Create(hmod, fes1, null, null, notes, null, null, dryRun: true));
        Assert.Equal(before, TempExtracts());
    }

    [Fact]
    public void RecoveryShell_AcceptsRamdiskAndRejectsAMountedRoot()
    {
        var output = """
            CMDLINE=root=/dev/nandb hakchi-shell
            ROOTTYPE=rootfs
            BOOT_OK
            """;
        var probe = RecoveryShell.Parse(output);
        RecoveryShell.Ensure(probe, "hakchi-shell");

        var mounted = probe with { RootType = "ubifs" };
        var ex = Assert.Throws<InvalidOperationException>(() => RecoveryShell.Ensure(mounted, "hakchi-shell"));
        Assert.Contains("NAND was not modified", ex.Message);

        var noBoot = probe with { BootPresent = false };
        Assert.Throws<InvalidOperationException>(() => RecoveryShell.Ensure(noBoot, "hakchi-shell"));

        RecoveryShell.Ensure(probe with { RootType = "ramfs" }, "hakchi-shell");
        RecoveryShell.Ensure(probe with { RootType = "tmpfs" }, "hakchi-shell");
        var wrongImage = Assert.Throws<InvalidOperationException>(() =>
            RecoveryShell.Ensure(probe with { Cmdline = "consoleblank=0" }, "hakchi-shell"));
        Assert.Contains("hakchi-shell", wrongImage.Message);
    }

    [Fact]
    public void RecoveryShell_ParseKeepsTheLastBootLineAndRamCheckReadsRootType()
    {
        var probe = RecoveryShell.Parse("BOOT_OK\nBOOT_MISSING\nCMDLINE=hakchi-shell\nROOTTYPE=tmpfs\n");
        Assert.False(probe.BootPresent);
        Assert.Equal("hakchi-shell", probe.Cmdline);
        Assert.Equal("tmpfs", probe.RootType);

        Assert.True(RecoveryShell.StillOnRamDisk("VERSION boot=1\nROOTTYPE=ubifs\nROOTTYPE=ramfs\n"));
        Assert.False(RecoveryShell.StillOnRamDisk("VERSION boot=1\nROOTTYPE=ubifs\n"));
    }

    [Fact]
    public void AndroidBootImage_RequiresTheEightByteMagic()
    {
        Assert.True(AndroidBootImage.HasMagic(new MemoryStream("ANDROID!rest"u8.ToArray())));
        Assert.False(AndroidBootImage.HasMagic(new MemoryStream("BOOTIMG!"u8.ToArray())));
        Assert.False(AndroidBootImage.HasMagic(new MemoryStream("ANDR"u8.ToArray())));
    }

    private static string[] TempExtracts() =>
        Directory.GetFiles(Path.GetTempPath(), "hakchi-cli-*").OrderBy(f => f, StringComparer.Ordinal).ToArray();

    private static string WriteBoot(string directory, string cmdline)
    {
        var path = Path.Combine(directory, "boot.img");
        File.WriteAllBytes(path, BootImage(cmdline));
        return path;
    }

    private static byte[] BootImage(string cmdline)
    {
        const uint page = 2048;
        var image = new byte[page * 2];
        Encoding.ASCII.GetBytes("ANDROID!").CopyTo(image, 0);
        BitConverter.GetBytes(page).CopyTo(image, 8);
        BitConverter.GetBytes(page).CopyTo(image, 36);
        Encoding.ASCII.GetBytes(cmdline).CopyTo(image, 64);
        return image;
    }

    private static byte[] Uboot()
    {
        var data = new byte[256];
        Encoding.ASCII.GetBytes("bootcmd=boota 43000000").CopyTo(data, 32);
        return data;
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
}
