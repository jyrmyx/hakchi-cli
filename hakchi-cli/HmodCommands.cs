using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Hakchi.Cli;

internal static class CliPaths
{
    public static string ExpandHome(string path)
    {
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            path = path == "~" ? home : Path.Combine(home, path[2..]);
        }

        return path;
    }
}

internal static class HmodInstaller
{
    public const string TransferRoot = "/tmp/hakchi-cli-hmods";

    public static int UploadTimeoutMs(long bytes)
    {
        // Userspace RNDIS is slow. Budget about 64 KiB/s plus a minute, and never less than 3 minutes.
        var seconds = 60 + bytes / (64 * 1024);
        return (int)Math.Clamp(seconds * 1000, 180_000L, 3_600_000L);
    }

    public static IReadOnlyList<string> List(DeviceSession session)
    {
        // Installed modules are recorded as /var/lib/hakchi/hmod/uninstall-<name>.
        // pack_list prints the name. A raw ls shows the uninstall- filename instead.
        var raw = session.RunScript(
            """
            set +e
            if command -v hakchi >/dev/null 2>&1; then
              hakchi pack_list
            elif [ -d /var/lib/hakchi/hmod ]; then
              ls -1 /var/lib/hakchi/hmod
            else
              echo HMOD_NONE
            fi
            """,
            timeoutMs: 30000);

        var names = new List<string>();
        foreach (var rawLine in raw.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r').Trim();
            if (line.Length == 0 || line == "HMOD_NONE")
                continue;
            names.Add(line);
        }

        return names;
    }

    public static void Install(DeviceSession session, HmodInspection module)
    {
        HmodArchive.EnsureUserModule(module);
        var dir = $"{TransferRoot}/{module.Name}.hmod";
        session.Run(
            $"rm -rf -- \"{TransferRoot}\" && mkdir -p \"{dir}\"",
            timeoutMs: 20000,
            allowDestructive: true);

        string? tempTar = null;
        try
        {
            var uploadPath = module.SourcePath;
            var kind = module.Kind;
            if (module.Kind == HmodSourceKind.Directory)
            {
                tempTar = Path.Combine(Path.GetTempPath(), "hakchi-hmod-" + Guid.NewGuid().ToString("N") + ".tar");
                using (var created = File.Create(tempTar))
                    HmodArchive.WriteDirectoryTar(module.SourcePath, created);
                uploadPath = tempTar;
                kind = HmodSourceKind.Tar;
            }

            var flags = kind == HmodSourceKind.Gzip ? "-xz" : "-x";
            var length = new FileInfo(uploadPath).Length;
            AnsiConsole.MarkupLine($"[grey]Uploading {Markup.Escape(module.Name)} ({length / 1024} KiB)…[/]");
            using (var fs = File.OpenRead(uploadPath))
            {
                session.RunWithStdin(
                    $"tar {flags}C \"{dir}\"",
                    fs,
                    timeoutMs: UploadTimeoutMs(length));
            }

            var output = session.RunScript(
                """
                set +e
                command -v hakchi >/dev/null 2>&1 || { echo HAKCHI_MISSING; exit 1; }
                hakchi packs_install "__ROOT__"
                rc=$?
                echo HMOD_EXIT:$rc
                exit $rc
                """.Replace("__ROOT__", TransferRoot, StringComparison.Ordinal),
                timeoutMs: 180000,
                allowDestructive: true);
            AnsiConsole.WriteLine(output.TrimEnd());
            if (output.Contains("HAKCHI_MISSING", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The console has no hakchi command. The custom kernel is not installed.");
            }

            if (!ExitOk(output))
                throw new InvalidOperationException($"hakchi packs_install failed for {module.Name}.");
        }
        finally
        {
            if (tempTar != null)
            {
                try { File.Delete(tempTar); } catch { /* temp tar */ }
            }

            try
            {
                session.Run($"rm -rf -- \"{TransferRoot}\"", timeoutMs: 20000, allowDestructive: true);
            }
            catch (Exception ex)
            {
                AnsiConsole.MarkupLine($"[yellow]Could not remove {TransferRoot}: {Markup.Escape(ex.Message)}[/]");
            }
        }
    }

    public static void Uninstall(DeviceSession session, string name)
    {
        var module = HmodArchive.ModuleName(name.EndsWith(".hmod", StringComparison.OrdinalIgnoreCase)
            ? name
            : name + ".hmod");
        var output = session.RunScript(
            """
            set +e
            command -v hakchi >/dev/null 2>&1 || { echo HAKCHI_MISSING; exit 1; }
            hakchi pack_uninstall "__NAME__"
            rc=$?
            echo HMOD_EXIT:$rc
            exit $rc
            """.Replace("__NAME__", module, StringComparison.Ordinal),
            timeoutMs: 180000,
            allowDestructive: true);
        AnsiConsole.WriteLine(output.TrimEnd());
        if (output.Contains("HAKCHI_MISSING", StringComparison.Ordinal))
            throw new InvalidOperationException("The console has no hakchi command.");
        if (!ExitOk(output))
            throw new InvalidOperationException($"hakchi pack_uninstall failed for {module}.");
    }

    private static bool ExitOk(string output)
    {
        string? exit = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("HMOD_EXIT:", StringComparison.Ordinal))
                exit = line;
        }

        return exit == "HMOD_EXIT:0";
    }
}

internal static class HmodPaths
{
    public static List<string> Expand(IEnumerable<string> rawPaths)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            foreach (var path in ExpandOne(CliPaths.ExpandHome(raw.Trim())))
            {
                var full = Path.GetFullPath(path);
                if (seen.Add(full))
                    result.Add(full);
            }
        }

        return result;
    }

    private static IEnumerable<string> ExpandOne(string path)
    {
        if (Directory.Exists(path) || File.Exists(path))
        {
            yield return path;
            yield break;
        }

        var hasGlob = path.Contains('*', StringComparison.Ordinal) || path.Contains('?', StringComparison.Ordinal);
        if (!hasGlob)
            throw new FileNotFoundException($"Hmod not found: {path}", path);

        var dir = Path.GetDirectoryName(path);
        var pattern = Path.GetFileName(path);
        if (string.IsNullOrEmpty(dir))
            dir = Directory.GetCurrentDirectory();
        if (string.IsNullOrEmpty(pattern) || !Directory.Exists(dir))
            throw new DirectoryNotFoundException($"Glob directory not found: {dir}");

        var matches = Directory.GetFileSystemEntries(dir, pattern)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (matches.Count == 0)
            throw new FileNotFoundException($"No hmods matched pattern: {path}");
        foreach (var match in matches)
            yield return match;
    }
}

internal sealed class HmodsCommand : Command<HmodsCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-t|--timeout")]
        [Description("Seconds to wait for network/SSH")]
        public int TimeoutSeconds { get; init; } = 30;
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        AnsiConsole.MarkupLine("[yellow]Listing installed hmods. Nothing will be changed.[/]");
        try
        {
            using var session = new DeviceSession();
            session.Connect(settings.TimeoutSeconds);
            var names = HmodInstaller.List(session);
            if (names.Count == 0)
            {
                AnsiConsole.MarkupLine("[yellow]No modules under /var/lib/hakchi/hmod.[/]");
                return 0;
            }

            foreach (var name in names)
                AnsiConsole.MarkupLine($"[cyan]{Markup.Escape(name)}[/]");
            AnsiConsole.MarkupLine($"[green]{names.Count}[/] module(s).");
            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.WriteException(ex);
            return 1;
        }
    }
}

internal sealed class InstallHmodCommand : Command<InstallHmodCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<hmods>")]
        [Description("One or more .hmod files, name.hmod directories, or a glob")]
        public string[] Paths { get; init; } = Array.Empty<string>();

        [CommandOption("-t|--timeout")]
        [Description("Seconds to wait for network/SSH")]
        public int TimeoutSeconds { get; init; } = 30;

        [CommandOption("--dry-run")]
        [Description("Check the archives and print the plan. Do not connect.")]
        public bool DryRun { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        AnsiConsole.MarkupLine("[yellow]Hmod install copies modules into the hakchi overlay. It does not flash the kernel.[/]");
        try
        {
            var inputs = HmodPaths.Expand(settings.Paths);
            if (inputs.Count == 0)
                throw new ArgumentException("Pass at least one .hmod file or name.hmod directory.");

            var modules = new List<HmodInspection>();
            foreach (var path in inputs)
            {
                var inspection = HmodArchive.Inspect(path);
                HmodArchive.EnsureUserModule(inspection);
                modules.Add(inspection);
                var script = inspection.HasInstallScript ? "install script" : "files only";
                AnsiConsole.MarkupLine(
                    $"[grey]{Markup.Escape(inspection.Name)}[/]  {inspection.Entries.Count} entries  {script}  {Markup.Escape(inspection.SourcePath)}");
            }

            if (settings.DryRun)
            {
                AnsiConsole.MarkupLine("[green]Dry run.[/] Nothing was uploaded.");
                return 0;
            }

            using var session = new DeviceSession();
            session.Connect(settings.TimeoutSeconds);
            foreach (var module in modules)
            {
                AnsiConsole.MarkupLine($"[bold]Installing {Markup.Escape(module.Name)}[/]");
                HmodInstaller.Install(session, module);
                AnsiConsole.MarkupLine($"[green]Installed {Markup.Escape(module.Name)}.[/]");
            }

            AnsiConsole.MarkupLine("[grey]Reboot the Classic if a module does not show up yet. This command does not reboot it.[/]");
            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.WriteException(ex);
            return 1;
        }
    }
}

internal sealed class UninstallHmodCommand : Command<UninstallHmodCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<name>")]
        [Description("Module name, with or without the .hmod suffix")]
        public string Name { get; init; } = "";

        [CommandOption("-t|--timeout")]
        [Description("Seconds to wait for network/SSH")]
        public int TimeoutSeconds { get; init; } = 30;
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Name))
        {
            AnsiConsole.MarkupLine("[red]Pass the module name to uninstall.[/]");
            return 1;
        }

        AnsiConsole.MarkupLine($"[yellow]Uninstalling hmod {Markup.Escape(settings.Name)} via hakchi pack_uninstall.[/]");
        try
        {
            using var session = new DeviceSession();
            session.Connect(settings.TimeoutSeconds);
            HmodInstaller.Uninstall(session, settings.Name.Trim());
            AnsiConsole.MarkupLine("[green]Uninstall finished.[/] Reboot the Classic if the menu still shows the module.");
            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.WriteException(ex);
            return 1;
        }
    }
}
