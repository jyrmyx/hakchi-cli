using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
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
    }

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
