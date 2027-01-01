using System.Text;
using FelLib;

namespace Hakchi.Cli;

/// <summary>
/// Checks the files for a kernel install. The Mac never calls sunxi_flash.
/// A later step memboots <c>boot.img</c> and the image's own <c>boot</c> script writes NAND.
/// </summary>
internal sealed class KernelInstallPlan : IDisposable
{
    public const string ConfirmPhrase = "INSTALL-KERNEL";

    private readonly List<string> _ownedFiles = new();

    public required string HmodPath { get; init; }
    public required string Fes1Path { get; init; }
    public required string UbootPath { get; init; }
    public required string BootPath { get; init; }
    public required string RecoveryToken { get; init; }
    public string? BaseHmodsPath { get; init; }
    public string? BackupOutPath { get; init; }
    public bool ExtractedBoot { get; init; }
    public bool ExtractedUboot { get; init; }

    public static KernelInstallPlan Create(
        string hmodPath,
        string fes1Path,
        string? ubootPath,
        string? bootPath,
        string? baseHmodsPath,
        string? confirm,
        string? backupOutPath,
        bool dryRun)
    {
        if (!dryRun && !string.Equals(confirm, ConfirmPhrase, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Refusing to install a kernel without --confirm {ConfirmPhrase}. " +
                "Nothing was sent to the console.");
        }

        var inspection = HmodArchive.Inspect(hmodPath);
        if (inspection.Kind == HmodSourceKind.Directory)
            throw new InvalidOperationException("install-kernel needs the packed hakchi.hmod file, not an unpacked directory.");
        if (!inspection.HasInstallScript)
            throw new InvalidDataException("hakchi.hmod has no top-level install script.");
        if (inspection.PickEntry("kernel.img", "boot/kernel.img", "kernel.img") == null &&
            inspection.PickEntry("boot.img", "boot/boot.img", "boot.img") == null)
            throw new InvalidDataException("hakchi.hmod has neither kernel.img nor boot.img.");

        var fes1 = RequireFile(fes1Path, "fes1");
        ValidateFes1(fes1);

        var owned = new List<string>();
        try
        {
            var extractedUboot = false;
            var extractedBoot = false;
            string uboot;
            string boot;

            if (!string.IsNullOrWhiteSpace(ubootPath))
            {
                uboot = RequireFile(ubootPath, "uboot");
            }
            else
            {
                var entry = inspection.PickEntry("uboot.bin", "boot/uboot.bin", "uboot.bin");
                if (entry == null)
                    throw new InvalidOperationException("hakchi.hmod has no uboot.bin. Pass --uboot.");
                uboot = ExtractOwned(inspection.SourcePath, entry, ".bin", owned);
                extractedUboot = true;
            }

            ValidateUboot(uboot);

            if (!string.IsNullOrWhiteSpace(bootPath))
            {
                boot = RequireFile(bootPath, "boot");
            }
            else
            {
                var entry = inspection.PickEntry("boot.img", "boot/boot.img", "boot.img");
                if (entry == null)
                    throw new InvalidOperationException("hakchi.hmod has no boot.img. Pass --boot.");
                boot = ExtractOwned(inspection.SourcePath, entry, ".img", owned);
                extractedBoot = true;
            }

            var token = ValidateBootImage(boot);

            string? baseHmods = null;
            if (!string.IsNullOrWhiteSpace(baseHmodsPath))
            {
                baseHmods = RequireFile(baseHmodsPath, "base hmods");
                _ = HmodArchive.DetectKind(baseHmods);
            }

            string? backup = null;
            if (!string.IsNullOrWhiteSpace(backupOutPath))
            {
                backup = Path.GetFullPath(backupOutPath);
                if (File.Exists(backup))
                    throw new InvalidOperationException($"Backup file already exists: {backup}");
                var parent = Path.GetDirectoryName(backup);
                if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                    throw new DirectoryNotFoundException($"Backup directory does not exist: {parent}");
            }

            var plan = new KernelInstallPlan
            {
                HmodPath = inspection.SourcePath,
                Fes1Path = fes1,
                UbootPath = uboot,
                BootPath = boot,
                RecoveryToken = token,
                BaseHmodsPath = baseHmods,
                BackupOutPath = backup,
                ExtractedBoot = extractedBoot,
                ExtractedUboot = extractedUboot,
            };
            plan._ownedFiles.AddRange(owned);
            return plan;
        }
        catch
        {
            foreach (var path in owned)
            {
                try { File.Delete(path); } catch { /* temp extract */ }
            }

            throw;
        }
    }

    /// <summary>
    /// <c>hakchi-clovershell</c> contains the letters of <c>hakchi-shell</c> but not that token.
    /// Clovershell images never bring up the RNDIS shell this command talks to.
    /// </summary>
    public static string ValidateBootImage(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException("Boot image not found.", path);
        if (info.Length < 576)
            throw new InvalidDataException($"Boot image is too small ({info.Length} bytes).");

        var header = new byte[576];
        using (var fs = File.OpenRead(path))
        {
            var n = fs.Read(header, 0, header.Length);
            if (n < 44)
                throw new InvalidDataException("Boot image header is truncated.");
        }

        var size = Memboot.CalcAndroidBootImageSize(header);
        if (size > info.Length || size > Fel.transfer_max_size)
        {
            throw new InvalidDataException(
                $"Boot image size {size} does not fit the file ({info.Length}) or the FEL transfer limit ({Fel.transfer_max_size}).");
        }

        var end = Array.IndexOf(header, (byte)0, 64, 512);
        if (end < 0)
            end = 576;
        var cmdline = Encoding.ASCII.GetString(header, 64, end - 64);
        if (cmdline.Contains("hakchi-clovershell", StringComparison.Ordinal) &&
            !ContainsHakchiShell(cmdline))
        {
            throw new InvalidDataException(
                "This boot image is the clovershell build. install-kernel needs the image whose cmdline contains hakchi-shell, so the recovery shell speaks RNDIS.");
        }

        if (!ContainsHakchiShell(cmdline))
        {
            throw new InvalidDataException(
                "Boot image cmdline has no hakchi-shell token. Refusing to memboot an image that is not the hakchi recovery shell.");
        }

        return "hakchi-shell";
    }

    public static bool ContainsHakchiShell(string cmdline) =>
        cmdline.Contains("hakchi-shell", StringComparison.Ordinal);

    public static void ValidateFes1(string path)
    {
        var length = new FileInfo(path).Length;
        if (length < 0x80 || length > Fel.uboot_maxsize_f)
        {
            throw new InvalidDataException(
                $"fes1.bin must be between {0x80} and {Fel.uboot_maxsize_f} bytes (got {length}).");
        }
    }

    public static void ValidateUboot(string path)
    {
        var length = new FileInfo(path).Length;
        if (length < 128 || length > Fel.uboot_maxsize_f)
        {
            throw new InvalidDataException(
                $"uboot.bin must be between 128 and {Fel.uboot_maxsize_f} bytes (got {length}).");
        }

        var data = File.ReadAllBytes(path);
        if (!Encoding.ASCII.GetString(data).Contains("bootcmd=", StringComparison.Ordinal))
            throw new InvalidDataException("uboot.bin has no bootcmd= string. This does not look like the hakchi u-boot image.");
    }

    public void Dispose()
    {
        foreach (var path in _ownedFiles)
        {
            try { File.Delete(path); } catch { /* temp extract */ }
        }
    }

    private static string RequireFile(string path, string label)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException($"{label} file not found.", full);
        if (new FileInfo(full).Length == 0)
            throw new InvalidDataException($"{label} file is empty: {full}");
        return full;
    }

    private static string ExtractOwned(string archive, string entry, string extension, List<string> owned)
    {
        var dest = Path.Combine(Path.GetTempPath(), "hakchi-cli-" + Guid.NewGuid().ToString("N") + extension);
        HmodArchive.ExtractEntry(archive, entry, dest);
        owned.Add(dest);
        return dest;
    }
}

internal static class AndroidBootImage
{
    public static bool HasMagic(Stream stream)
    {
        var magic = new byte[8];
        var n = stream.Read(magic, 0, magic.Length);
        return n == 8 && Encoding.ASCII.GetString(magic) == "ANDROID!";
    }
}

internal readonly record struct RecoveryProbe(string Cmdline, string RootType, bool BootPresent);

internal static class RecoveryShell
{
    public static RecoveryProbe Parse(string output)
    {
        var cmdline = "";
        var root = "";
        var boot = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("CMDLINE=", StringComparison.Ordinal))
                cmdline = line["CMDLINE=".Length..];
            else if (line.StartsWith("ROOTTYPE=", StringComparison.Ordinal))
                root = line["ROOTTYPE=".Length..].Trim();
            else if (line == "BOOT_OK")
                boot = true;
            else if (line == "BOOT_MISSING")
                boot = false;
        }

        return new RecoveryProbe(cmdline, root, boot);
    }

    public static void Ensure(RecoveryProbe probe, string token)
    {
        if (!probe.BootPresent)
            throw new InvalidOperationException("Recovery shell has no boot command. NAND was not modified.");

        if (!probe.Cmdline.Contains(token, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Kernel cmdline does not contain {token}. This is not the membooted recovery image. NAND was not modified.");
        }

        if (probe.RootType is not ("rootfs" or "ramfs" or "tmpfs"))
        {
            throw new InvalidOperationException(
                $"Root filesystem is \"{probe.RootType}\", not a RAM disk. NAND was not modified.");
        }
    }

    public static bool StillOnRamDisk(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line is "ROOTTYPE=rootfs" or "ROOTTYPE=ramfs" or "ROOTTYPE=tmpfs")
                return true;
        }

        return false;
    }

    public const string ProbeScript = """
        set +e
        echo "CMDLINE=$(cat /proc/cmdline 2>/dev/null)"
        root=$(awk '$2=="/" {print $3; exit}' /proc/mounts 2>/dev/null)
        echo "ROOTTYPE=$root"
        if command -v boot >/dev/null 2>&1; then echo BOOT_OK; else echo BOOT_MISSING; fi
        """;
}
