using System.IO.Compression;
using System.Text;

namespace Hakchi.Cli;

internal static partial class GamePackager
{
    public const string DefaultMdEmulator = "/bin/m2engage";

    private static readonly HashSet<string> MegaDriveExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".gen", ".smd", ".bin"
    };

    private static bool IsMegaDrivePath(string path)
    {
        var name = Path.GetFileName(path);
        if (MegaDriveExt.Contains(Path.GetExtension(name)))
            return true;
        // Hakchi stores a cartridge as Game.md.7z. A bare .7z, or Tetris.nes.7z, is not one.
        var lower = name.ToLowerInvariant();
        return lower.EndsWith(".md.7z", StringComparison.Ordinal) ||
               lower.EndsWith(".gen.7z", StringComparison.Ordinal) ||
               lower.EndsWith(".smd.7z", StringComparison.Ordinal) ||
               lower.EndsWith(".bin.7z", StringComparison.Ordinal);
    }

    private static bool ZipIsMegaDrive(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var files = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name) && !e.FullName.EndsWith('/'))
            .Select(e => e.FullName.Replace('\\', '/'))
            .Where(n => !IsZipJunk(n))
            .ToList();

        var carts = files.Where(IsMegaDrivePath).ToList();
        if (carts.Count == 0)
            return false;

        ValidateZipEntries(files);
        if (carts.Count != 1)
            throw new InvalidOperationException(
                $"Multiple ROMs in zip ({carts.Count}); need exactly one. Found: " +
                string.Join(", ", carts));
        if (files.Any(n => SupportedRomExt.Contains(ExtOf(n)) || IsPlayStationEntry(n)))
            throw new InvalidOperationException("Zip mixes a Mega Drive ROM with another system.");
        return true;
    }

    private static GamePackage PackageMegaDrive(string inputPath, string outputRoot, string? emulatorOverride)
    {
        var ext = Path.GetExtension(inputPath).ToLowerInvariant();
        if (ext == ".zip")
        {
            var temp = Path.Combine(Path.GetTempPath(), "hakchi-cli-md-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var extracted = ExtractMegaDriveZip(inputPath, temp);
                return WriteMegaDrivePackage(
                    extracted,
                    outputRoot,
                    emulatorOverride,
                    Path.GetFileName(extracted));
            }
            finally
            {
                try { Directory.Delete(temp, recursive: true); } catch { /* temp extract */ }
            }
        }

        return WriteMegaDrivePackage(inputPath, outputRoot, emulatorOverride, Path.GetFileName(inputPath));
    }

    private static GamePackage WriteMegaDrivePackage(
        string inputPath,
        string outputRoot,
        string? emulatorOverride,
        string originalFileName)
    {
        if (!IsMegaDrivePath(inputPath))
            throw new NotSupportedException(
                $"Unsupported Mega Drive file '{Path.GetExtension(inputPath)}'. Use .md, .gen, .smd, .bin, or a .md.7z.");

        // /bin/m2engage extracts .7z, then runs genesis-plus-gx. A loose ROM is passed through.
        // The file is copied as-is, including a .md.7z already packed by hakchi.
        var emulator = string.IsNullOrWhiteSpace(emulatorOverride) ? DefaultMdEmulator : emulatorOverride!;
        var payloadName = SanitizeFileName(Path.GetFileName(inputPath));
        uint crc;
        using (var source = File.OpenRead(inputPath))
            crc = ~CopyAndCrc(source, Stream.Null);

        var name = CleanDisplayName(Path.GetFileNameWithoutExtension(originalFileName));
        if (originalFileName.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
            name = CleanDisplayName(Path.GetFileNameWithoutExtension(name));

        var code = GenerateCode(crc, MdRuntime.Prefix);
        var packageDir = Path.Combine(outputRoot, code);
        if (Directory.Exists(packageDir))
            Directory.Delete(packageDir, recursive: true);
        Directory.CreateDirectory(packageDir);

        var dest = Path.Combine(packageDir, payloadName);
        File.Copy(inputPath, dest, overwrite: true);

        var iconName = code + ".png";
        var box = LoadIcon("blank_md.png");
        File.WriteAllBytes(Path.Combine(packageDir, iconName), box);
        var small = LoadIconOptional("blank_md_small.png");
        if (small != null)
            File.WriteAllBytes(Path.Combine(packageDir, code + "_small.png"), small);
        File.WriteAllBytes(Path.Combine(packageDir, code + "_mdmini.png"), box);

        var exec = BuildExec(emulator, $"{GamesMountPath}/{code}/{payloadName}", "");
        var desktop = BuildDesktopFile(
            code: code,
            name: name,
            exec: exec,
            profilePath: GamesProfilePath,
            iconPath: GamesMountPath,
            iconFilename: iconName,
            sortTitle: name.ToLowerInvariant(),
            saveCount: 0,
            players: 1,
            simultaneous: false);
        File.WriteAllText(Path.Combine(packageDir, code + ".desktop"), desktop, new UTF8Encoding(false));

        var core = MdRuntime.CoreNameFromCommand(emulator);
        File.WriteAllText(
            Path.Combine(packageDir, "metadata.json"),
            "{\n" +
            $"  \"System\": {JsonString(MdRuntime.SystemLabel)},\n" +
            $"  \"Core\": {JsonString(core)},\n" +
            $"  \"OriginalFilename\": {JsonString(originalFileName)},\n" +
            $"  \"OriginalCrc32\": {crc},\n" +
            "  \"CustomCoverArt\": false\n" +
            "}\n",
            new UTF8Encoding(false));

        return new GamePackage(
            Code: code,
            Name: name,
            LocalDirectory: packageDir,
            RomFileName: payloadName,
            DesktopFileName: code + ".desktop",
            Crc32: crc,
            Emulator: emulator,
            EmulatorArgs: "",
            System: GameSystem.MegaDrive,
            SourcePath: inputPath);
    }

    public static void RewriteMdCore(GamePackage package, string emulator)
    {
        if (package.System != GameSystem.MegaDrive)
            return;
        var path = Path.Combine(package.LocalDirectory, "metadata.json");
        if (!File.Exists(path))
            return;
        var core = MdRuntime.CoreNameFromCommand(emulator);
        var text = File.ReadAllText(path);
        text = System.Text.RegularExpressions.Regex.Replace(
            text,
            "\"Core\":\\s*\"[^\"]*\"",
            "\"Core\": " + JsonString(core));
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    private static string ExtractMegaDriveZip(string zipPath, string temp)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        string? cart = null;
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith('/'))
                continue;
            var name = entry.FullName.Replace('\\', '/');
            if (IsZipJunk(name))
                continue;
            ValidateOneZipName(name);
            if (!IsMegaDrivePath(name))
                continue;
            var dest = Path.GetFullPath(Path.Combine(temp, Path.GetFileName(name)));
            var root = Path.GetFullPath(temp);
            if (!dest.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"Zip entry escapes the archive: {name}");
            using (var input = entry.Open())
            using (var output = File.Create(dest))
                CopyAndCrc(input, output);
            cart = dest;
        }

        return cart ?? throw new InvalidDataException("Mega Drive zip has no .md, .gen, .smd, or .bin.");
    }
}
