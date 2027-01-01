using System.ComponentModel;
using System.Text;
using FelLib;
using Hakchi.Usb;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Hakchi.Cli;

internal sealed class InstallKernelCommand : Command<InstallKernelCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--hmod <PATH>")]
        [Description("Packed hakchi.hmod from Hakchi2-CE. The recovery script inside it writes the kernel.")]
        public string Hmod { get; init; } = "";

        [CommandOption("--fes1 <PATH>")]
        [Description("fes1.bin from Hakchi2-CE (FEL DRAM init). Not inside the hmod.")]
        public string Fes1 { get; init; } = "";

        [CommandOption("--uboot <PATH>")]
        [Description("uboot.bin. Omit to use boot/uboot.bin from the hmod.")]
        public string? Uboot { get; init; }

        [CommandOption("--boot <PATH>")]
        [Description("Recovery boot.img whose cmdline contains hakchi-shell. Omit to use boot/boot.img from the hmod.")]
        public string? Boot { get; init; }

        [CommandOption("--base-hmods <PATH>")]
        [Description("Optional basehmods.tar from Hakchi2-CE (clovershell, font, controller).")]
        public string? BaseHmods { get; init; }

        [CommandOption("--confirm <PHRASE>")]
        [Description("Must be INSTALL-KERNEL. Dry-run does not need it.")]
        public string? Confirm { get; init; }

        [CommandOption("--backup-out <PATH>")]
        [Description("After reboot, save the on-NAND stock kernel if hakchi getBackup2 succeeds.")]
        public string? BackupOut { get; init; }

        [CommandOption("--wait")]
        [Description("Seconds to wait for FEL, and again for the shell after memboot and after boot.")]
        public int WaitSeconds { get; init; } = 120;

        [CommandOption("--dry-run")]
        [Description("Check the files and print the plan. Do not open USB.")]
        public bool DryRun { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        AnsiConsole.MarkupLine("[yellow]Kernel install memboots a recovery image and runs its boot script.[/]");
        AnsiConsole.MarkupLine("[grey]This Mac does not call sunxi_flash. The script inside hakchi.hmod writes NAND and is supposed to keep a stock backup on the console.[/]");
        AnsiConsole.MarkupLine("[grey]Power the Mini off, hold RESET, and plug in USB so it enumerates as FEL (1F3A:EFE8).[/]");

        var handedToBoot = false;
        try
        {
            if (string.IsNullOrWhiteSpace(settings.Hmod) || string.IsNullOrWhiteSpace(settings.Fes1))
                throw new ArgumentException("Pass --hmod and --fes1. --uboot and --boot are optional when those files are inside the hmod.");

            using var plan = KernelInstallPlan.Create(
                CliPaths.ExpandHome(settings.Hmod),
                CliPaths.ExpandHome(settings.Fes1),
                string.IsNullOrWhiteSpace(settings.Uboot) ? null : CliPaths.ExpandHome(settings.Uboot),
                string.IsNullOrWhiteSpace(settings.Boot) ? null : CliPaths.ExpandHome(settings.Boot),
                string.IsNullOrWhiteSpace(settings.BaseHmods) ? null : CliPaths.ExpandHome(settings.BaseHmods),
                settings.Confirm,
                string.IsNullOrWhiteSpace(settings.BackupOut) ? null : CliPaths.ExpandHome(settings.BackupOut),
                settings.DryRun);

            PrintPlan(plan);
            if (settings.DryRun)
            {
                AnsiConsole.MarkupLine("[green]Dry run.[/] USB was not opened.");
                return 0;
            }

            if (!WaitForFel(settings.WaitSeconds))
            {
                throw new InvalidOperationException(
                    "No FEL device (1F3A:EFE8). NAND was not modified. Power off, hold RESET, and plug in USB.");
            }

            var fes1 = File.ReadAllBytes(plan.Fes1Path);
            var uboot = File.ReadAllBytes(plan.UbootPath);
            var boot = File.ReadAllBytes(plan.BootPath);
            AnsiConsole.MarkupLine($"[grey]Membooting recovery image ({boot.Length / 1024} KiB) into RAM…[/]");
            Memboot.BootFromRam(fes1, uboot, boot, msg => AnsiConsole.MarkupLine($"[grey]{Markup.Escape(msg)}[/]"));

            if (!WaitForRole(ClassicUsbRole.HakchiRndisGadget, settings.WaitSeconds))
            {
                throw new TimeoutException(
                    "The recovery image did not come up as RNDIS. NAND was not modified. Power-cycle the Mini; it should still be on its previous kernel.");
            }

            using (var session = ConnectWhenReady(settings.WaitSeconds))
            {
                var probeOut = session.RunScript(RecoveryShell.ProbeScript, timeoutMs: 30000);
                AnsiConsole.WriteLine(probeOut.TrimEnd());
                RecoveryShell.Ensure(RecoveryShell.Parse(probeOut), plan.RecoveryToken);

                var backupNote = session.Run(
                    "if hakchi haveBackup2 >/dev/null 2>&1; then echo HAVE_BACKUP; else echo NO_BACKUP; fi",
                    timeoutMs: 20000);
                AnsiConsole.MarkupLine(backupNote.Contains("HAVE_BACKUP", StringComparison.Ordinal)
                    ? "[grey]A stock kernel backup is already on the console.[/]"
                    : "[grey]No on-NAND backup yet. The hakchi install script is supposed to create one during boot.[/]");

                session.Run("mkdir -p /hakchi/transfer", timeoutMs: 15000);
                var config = session.Run(
                    "echo \"cf_install=y\" >> /hakchi/config; echo \"cf_update=y\" >> /hakchi/config; echo CONFIG_OK",
                    timeoutMs: 15000);
                if (!config.Contains("CONFIG_OK", StringComparison.Ordinal))
                    throw new InvalidOperationException("Could not set cf_install. NAND was not modified. Power-cycle the Mini.");

                if (plan.BaseHmodsPath != null)
                    UploadArchive(session, plan.BaseHmodsPath, "tar -xC /hakchi/transfer --exclude=./hakchi.hmod");

                UploadFile(session, plan.HmodPath, "cat > /hakchi/transfer/hakchi.hmod");
                var remoteSizeText = session.Run("wc -c < /hakchi/transfer/hakchi.hmod", timeoutMs: 20000).Trim();
                if (!long.TryParse(remoteSizeText, out var remoteSize) || remoteSize != new FileInfo(plan.HmodPath).Length)
                {
                    throw new InvalidOperationException(
                        $"hakchi.hmod size mismatch (console says \"{remoteSizeText}\", file is {new FileInfo(plan.HmodPath).Length}). " +
                        "boot was not run. NAND was not modified. Power-cycle the Mini.");
                }

                handedToBoot = true;
                AnsiConsole.MarkupLine("[yellow]Running boot. The recovery script writes the kernel from here.[/]");
                try
                {
                    var bootOut = session.Run("boot", timeoutMs: 180000, allowDestructive: true, retry: false);
                    AnsiConsole.WriteLine(bootOut.TrimEnd());
                    if (bootOut.Contains("flash md5 mismatch", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(bootOut.Trim());
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AnsiConsole.MarkupLine(
                        $"[grey]boot closed the shell ({Markup.Escape(ex.GetType().Name)}). Waiting for the Mini to come back.[/]");
                }
            }

            if (!WaitForRole(ClassicUsbRole.HakchiRndisGadget, settings.WaitSeconds))
            {
                throw new TimeoutException(
                    "boot was started, but the Mini did not come back on RNDIS. If the TV is on the hakchi splash, power-cycle it and run ./run status.");
            }

            using (var session = ConnectWhenReady(settings.WaitSeconds))
            {
                var version = session.RunScript(
                    """
                    set +e
                    if [ -f /var/version ]; then
                      . /var/version
                      echo "VERSION boot=${bootVersion:-unknown} kernel=${kernelVersion:-unknown} script=${hakchiVersion:-unknown}"
                    else
                      echo VERSION_MISSING
                    fi
                    root=$(awk '$2=="/" {print $3; exit}' /proc/mounts 2>/dev/null)
                    echo "ROOTTYPE=$root"
                    if hakchi haveBackup2 >/dev/null 2>&1; then echo BACKUP_ON_NAND; else echo NO_NAND_BACKUP; fi
                    """,
                    timeoutMs: 30000);
                AnsiConsole.WriteLine(version.TrimEnd());
                if (version.Contains("VERSION_MISSING", StringComparison.Ordinal))
                    throw new InvalidOperationException("The Mini came back, but /var/version is missing. Check ./run status before trying again.");

                var stillRam = version.Split('\n').Any(static line =>
                {
                    var t = line.TrimEnd('\r');
                    return t is "ROOTTYPE=rootfs" or "ROOTTYPE=ramfs" or "ROOTTYPE=tmpfs";
                });
                if (stillRam)
                    throw new InvalidOperationException("The shell is still a RAM disk. boot did not finish the install.");

                if (plan.BackupOutPath != null)
                    SaveBackup(session, plan.BackupOutPath, version.Contains("BACKUP_ON_NAND", StringComparison.Ordinal));
            }

            AnsiConsole.MarkupLine("[green]Kernel install finished.[/] The version line above is what the console reported after reboot.");
            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.WriteException(ex);
            if (!handedToBoot)
                AnsiConsole.MarkupLine("[grey]NAND was not modified.[/]");
            else
                AnsiConsole.MarkupLine("[yellow]boot was started. Power-cycle the Mini and run ./run status before trying again.[/]");
            return 1;
        }
    }

    private static void PrintPlan(KernelInstallPlan plan)
    {
        AnsiConsole.MarkupLine($"[grey]hmod:[/]  {Markup.Escape(plan.HmodPath)}");
        AnsiConsole.MarkupLine($"[grey]fes1:[/]  {Markup.Escape(plan.Fes1Path)}");
        AnsiConsole.MarkupLine(plan.ExtractedUboot
            ? "[grey]uboot:[/] boot/uboot.bin inside the hmod"
            : $"[grey]uboot:[/] {Markup.Escape(plan.UbootPath)}");
        AnsiConsole.MarkupLine(plan.ExtractedBoot
            ? "[grey]boot:[/]  boot/boot.img inside the hmod"
            : $"[grey]boot:[/]  {Markup.Escape(plan.BootPath)}");
        AnsiConsole.MarkupLine($"[grey]token:[/] {Markup.Escape(plan.RecoveryToken)}");
        if (plan.BaseHmodsPath == null)
            AnsiConsole.MarkupLine("[grey]base hmods:[/] not included. Hakchi2-CE normally sends basehmods.tar as well.");
        else
            AnsiConsole.MarkupLine($"[grey]base hmods:[/] {Markup.Escape(plan.BaseHmodsPath)}");
        if (plan.BackupOutPath != null)
            AnsiConsole.MarkupLine($"[grey]local backup:[/] {Markup.Escape(plan.BackupOutPath)}");
    }

    private static void UploadArchive(DeviceSession session, string path, string tarCommand)
    {
        var kind = HmodArchive.DetectKind(path);
        var command = kind == HmodSourceKind.Gzip
            ? tarCommand.Replace("tar -xC", "tar -xzC", StringComparison.Ordinal)
            : tarCommand;
        UploadFile(session, path, command);
    }

    private static void UploadFile(DeviceSession session, string path, string command)
    {
        var length = new FileInfo(path).Length;
        AnsiConsole.MarkupLine($"[grey]Uploading {Markup.Escape(Path.GetFileName(path))} ({length / 1024} KiB)…[/]");
        using var fs = File.OpenRead(path);
        session.RunWithStdin(command, fs, timeoutMs: HmodInstaller.UploadTimeoutMs(length));
    }

    private static void SaveBackup(DeviceSession session, string destination, bool reported)
    {
        if (!reported)
        {
            AnsiConsole.MarkupLine("[yellow]The console did not report an on-NAND kernel backup, so no local file was written.[/]");
            return;
        }

        var partial = destination + ".partial";
        try
        {
            using (var fs = File.Create(partial))
                session.Download("hakchi getBackup2", fs, timeoutMs: 300000);
            using (var fs = File.OpenRead(partial))
            {
                var magic = new byte[8];
                var n = fs.Read(magic, 0, magic.Length);
                if (n < 8 || Encoding.ASCII.GetString(magic) != "ANDROID!")
                {
                    AnsiConsole.MarkupLine("[yellow]getBackup2 did not return an Android boot image. The local backup was discarded.[/]");
                    return;
                }
            }

            File.Move(partial, destination);
            AnsiConsole.MarkupLine($"[green]Stock kernel saved to[/] {Markup.Escape(destination)}");
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[yellow]Local kernel backup failed:[/] {Markup.Escape(ex.Message)}");
        }
        finally
        {
            if (File.Exists(partial))
            {
                try { File.Delete(partial); } catch { /* partial download */ }
            }
        }
    }

    private static DeviceSession ConnectWhenReady(int waitSeconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(5, waitSeconds));
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            if (UsbEnumerator.DetectRole() != ClassicUsbRole.HakchiRndisGadget)
            {
                Thread.Sleep(1000);
                continue;
            }

            var session = new DeviceSession();
            try
            {
                session.Connect(20);
                return session;
            }
            catch (Exception ex)
            {
                last = ex;
                session.Dispose();
                Thread.Sleep(2000);
            }
        }

        throw new TimeoutException("RNDIS appeared, but SSH did not come up. " + (last?.Message ?? ""));
    }

    private static bool WaitForFel(int seconds)
    {
        if (Fel.DeviceExists())
            return true;
        if (UsbEnumerator.DetectRole() == ClassicUsbRole.HakchiRndisGadget)
        {
            AnsiConsole.MarkupLine("[yellow]The Mini is at the game menu. Power it off, hold RESET, and plug USB back in.[/]");
        }

        return WaitUntil(_ => Fel.DeviceExists(), seconds);
    }

    private static bool WaitForRole(ClassicUsbRole role, int seconds) =>
        WaitUntil(seen => seen == role, seconds);

    private static bool WaitUntil(Func<ClassicUsbRole, bool> predicate, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, seconds));
        while (DateTime.UtcNow < deadline)
        {
            if (predicate(UsbEnumerator.DetectRole()))
                return true;
            Thread.Sleep(500);
        }

        return predicate(UsbEnumerator.DetectRole());
    }
}

internal sealed class DumpKernelCommand : Command<DumpKernelCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--output <PATH>")]
        [Description("Where to write the stock kernel image")]
        public string Output { get; init; } = "";

        [CommandOption("--force")]
        [Description("Overwrite --output if it already exists")]
        public bool Force { get; init; }

        [CommandOption("-t|--timeout")]
        [Description("Seconds to wait for network/SSH")]
        public int TimeoutSeconds { get; init; } = 30;
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        AnsiConsole.MarkupLine("[yellow]Reading the stock kernel backup stored on the console. This does not write NAND.[/]");
        try
        {
            if (string.IsNullOrWhiteSpace(settings.Output))
                throw new ArgumentException("Pass --output for the image file.");

            var destination = Path.GetFullPath(CliPaths.ExpandHome(settings.Output));
            if (File.Exists(destination) && !settings.Force)
                throw new InvalidOperationException($"Refusing to overwrite {destination}. Pass --force to replace it.");

            var parent = Path.GetDirectoryName(destination);
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                throw new DirectoryNotFoundException($"Directory does not exist: {parent}");

            using var session = new DeviceSession();
            session.Connect(settings.TimeoutSeconds);
            var partial = destination + ".partial";
            try
            {
                using (var fs = File.Create(partial))
                    session.Download("hakchi getBackup2", fs, timeoutMs: 300000);
                using (var fs = File.OpenRead(partial))
                {
                    var magic = new byte[8];
                    var n = fs.Read(magic, 0, magic.Length);
                    if (n < 8 || Encoding.ASCII.GetString(magic) != "ANDROID!")
                    {
                        throw new InvalidDataException(
                            "The console did not return an Android boot image. There may be no stock backup on NAND yet.");
                    }
                }

                if (File.Exists(destination))
                    File.Delete(destination);
                File.Move(partial, destination);
            }
            finally
            {
                if (File.Exists(partial))
                {
                    try { File.Delete(partial); } catch { /* partial download */ }
                }
            }

            AnsiConsole.MarkupLine($"[green]Wrote[/] {Markup.Escape(destination)} ({new FileInfo(destination).Length / 1024} KiB).");
            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.WriteException(ex);
            return 1;
        }
    }
}
