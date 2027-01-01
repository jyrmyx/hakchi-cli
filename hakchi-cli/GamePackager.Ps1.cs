using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Hakchi.Cli;

internal static partial class GamePackager
{
    // D FDS, E PC Engine CD, G Genesis, H added NES, P stock NES, S menu folders, U SNES.
    // Z is free on this Mini. CLV-Z-RARCH, when present, is a fixed RetroArch shortcut, not a disc code.

    private static readonly Regex CueFileLine = new(
        @"^\s*FILE\s+(?:""([^""]*)""|(\S+))\s+(\S+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static bool ZipIsPlayStation(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var files = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name) && !e.FullName.EndsWith('/'))
            .Select(e => e.FullName.Replace('\\', '/'))
            .Where(n => !IsZipJunk(n))
            .ToList();

        if (!files.Any(IsPlayStationEntry))
            return false;

        ValidateZipEntries(files);
        var cues = files.Count(n => ExtOf(n) == ".cue");
        var pbps = files.Count(n => ExtOf(n) == ".pbp");
        var chds = files.Count(n => ExtOf(n) == ".chd");
        if (files.Any(n => ExtOf(n) == ".m3u"))
            throw new NotSupportedException("Multi-disc .m3u playlists are not supported.");
        if (cues > 1)
            throw new InvalidOperationException("Zip has more than one .cue. One disc per zip.");
        if (cues == 1 && (pbps > 0 || chds > 0))
            throw new InvalidOperationException("Zip mixes a .cue with another PlayStation disc.");
        if (cues == 0 && pbps + chds != 1)
            throw new InvalidOperationException("Zip must contain exactly one .pbp or one .chd.");
        if (files.Any(n => SupportedRomExt.Contains(ExtOf(n))))
            throw new InvalidOperationException("Zip mixes a PlayStation disc with a NES or SNES ROM.");
        return true;
    }

    private static GamePackage PackagePlayStation(string inputPath, string outputRoot, string? emulatorOverride)
    {
        var ext = Path.GetExtension(inputPath).ToLowerInvariant();
        if (ext == ".m3u")
            throw new NotSupportedException("Multi-disc .m3u playlists are not supported.");

        if (ext == ".zip")
        {
            var temp = Path.Combine(Path.GetTempPath(), "hakchi-cli-ps1-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var entry = ExtractPlayStationZip(inputPath, temp);
                return PackagePlayStationFiles(entry, outputRoot, emulatorOverride, Path.GetFileName(inputPath));
            }
            finally
            {
                try { Directory.Delete(temp, recursive: true); } catch { /* temp extract */ }
            }
        }

        return PackagePlayStationFiles(inputPath, outputRoot, emulatorOverride, Path.GetFileName(inputPath));
    }

    private static GamePackage PackagePlayStationFiles(
        string inputPath,
        string outputRoot,
        string? emulatorOverride,
        string originalFileName)
    {
        var ext = Path.GetExtension(inputPath).ToLowerInvariant();
        var emulator = string.IsNullOrWhiteSpace(emulatorOverride) ? DefaultPs1Emulator : emulatorOverride!;
        uint crc;
        string payloadName;
        IReadOnlyList<(string Source, string PackedName)> extras = Array.Empty<(string, string)>();

        if (ext == ".cue")
        {
            var sheet = ParseCue(inputPath);
            payloadName = SanitizeFileName(Path.GetFileName(inputPath));
            if (!payloadName.EndsWith(".cue", StringComparison.OrdinalIgnoreCase))
                payloadName += ".cue";
            var cueBytes = Encoding.UTF8.GetBytes(sheet.RewrittenCue);
            crc = UpdateCrc(0xFFFFFFFFu, cueBytes);
            var files = new List<(string Source, string PackedName)>();
            foreach (var file in sheet.Files)
            {
                using var source = File.OpenRead(file.SourcePath);
                crc = CopyAndCrc(source, Stream.Null, crc);
                files.Add((file.SourcePath, file.PackedName));
            }
            crc = ~crc;
            if (files.Any(f => f.PackedName.Equals(payloadName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Cue track uses the same name as the cue sheet: {payloadName}");
            extras = files;
            // The cue itself is written below from sheet.RewrittenCue, not copied from the source.
            return WritePlayStationPackage(
                outputRoot, emulator, crc, payloadName, originalFileName, inputPath,
                cueText: sheet.RewrittenCue, extras: extras);
        }

        if (ext is not ".pbp" and not ".chd")
            throw new NotSupportedException($"Unsupported PlayStation file '{ext}'. Use .pbp, .chd, or .cue.");

        payloadName = SanitizeFileName(Path.GetFileName(inputPath));
        using (var source = File.OpenRead(inputPath))
            crc = ~CopyAndCrc(source, Stream.Null);

        return WritePlayStationPackage(
            outputRoot, emulator, crc, payloadName, originalFileName, inputPath,
            cueText: null, extras: new[] { (inputPath, payloadName) });
    }

    private static GamePackage WritePlayStationPackage(
        string outputRoot,
        string emulator,
        uint crc,
        string payloadName,
        string originalFileName,
        string sourcePath,
        string? cueText,
        IReadOnlyList<(string Source, string PackedName)> extras)
    {
        var name = CleanDisplayName(Path.GetFileNameWithoutExtension(originalFileName));
        var code = GenerateCode(crc, Ps1Runtime.Prefix);
        var packageDir = Path.Combine(outputRoot, code);
        if (Directory.Exists(packageDir))
            Directory.Delete(packageDir, recursive: true);
        Directory.CreateDirectory(packageDir);

        if (cueText != null)
            File.WriteAllText(Path.Combine(packageDir, payloadName), cueText, new UTF8Encoding(false));

        foreach (var (source, packed) in extras)
        {
            var dest = Path.Combine(packageDir, packed);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var input = File.OpenRead(source);
            using var output = File.Create(dest);
            CopyAndCrc(input, output);
        }

        var iconName = code + ".png";
        File.WriteAllBytes(Path.Combine(packageDir, iconName), LoadIcon("blank_ps1.png"));
        var small = LoadIconOptional("blank_ps1_small.png");
        if (small != null)
            File.WriteAllBytes(Path.Combine(packageDir, code + "_small.png"), small);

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

        var core = Ps1Runtime.CoreNameFromCommand(emulator);
        File.WriteAllText(
            Path.Combine(packageDir, "metadata.json"),
            "{\n" +
            $"  \"System\": {JsonString(Ps1Runtime.SystemLabel)},\n" +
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
            System: GameSystem.Ps1,
            SourcePath: sourcePath);
    }

    public static void RewritePs1Core(GamePackage package, string emulator)
    {
        if (package.System != GameSystem.Ps1)
            return;
        var path = Path.Combine(package.LocalDirectory, "metadata.json");
        if (!File.Exists(path))
            return;
        var core = Ps1Runtime.CoreNameFromCommand(emulator);
        var text = File.ReadAllText(path);
        text = Regex.Replace(
            text,
            "\"Core\":\\s*\"[^\"]*\"",
            "\"Core\": " + JsonString(core));
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    private static string ExtractPlayStationZip(string zipPath, string temp)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        string? cue = null;
        string? disc = null;
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith('/'))
                continue;
            var name = entry.FullName.Replace('\\', '/');
            if (IsZipJunk(name))
                continue;
            ValidateOneZipName(name);
            var dest = Path.GetFullPath(Path.Combine(temp, name));
            var root = Path.GetFullPath(temp);
            if (!dest.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"Zip entry escapes the archive: {name}");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using (var input = entry.Open())
            using (var output = File.Create(dest))
                CopyAndCrc(input, output);

            var ext = ExtOf(name);
            if (ext == ".cue")
                cue = dest;
            else if (ext is ".pbp" or ".chd")
                disc = dest;
        }

        return cue ?? disc ?? throw new InvalidDataException("PlayStation zip has no .cue, .pbp, or .chd.");
    }

    internal static Ps1CueSheet ParseCue(string cuePath)
    {
        var cueDir = Path.GetDirectoryName(Path.GetFullPath(cuePath)) ?? ".";
        var lines = File.ReadAllLines(cuePath);
        var rewritten = new StringBuilder();
        var files = new List<Ps1CueFile>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var match = CueFileLine.Match(line);
            if (!match.Success)
            {
                rewritten.Append(line.TrimEnd('\r')).Append('\n');
                continue;
            }

            var rawName = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            var type = match.Groups[3].Value;
            if (!type.Equals("BINARY", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Cue track is {type}, not BINARY: {rawName}");

            var relative = rawName.Replace('\\', '/').Trim();
            if (relative.Length == 0 || relative.StartsWith('/') || Path.IsPathRooted(relative))
                throw new InvalidDataException($"Cue file name is absolute: {rawName}");
            if (relative.Split('/').Any(p => p is "" or "." or ".."))
                throw new InvalidDataException($"Cue file name escapes its directory: {rawName}");

            var source = Path.GetFullPath(Path.Combine(cueDir, relative));
            var root = Path.GetFullPath(cueDir);
            if (!source.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"Cue file name escapes its directory: {rawName}");
            if (!File.Exists(source))
                throw new FileNotFoundException($"Cue is missing {relative}", source);

            var packed = SanitizeFileName(Path.GetFileName(relative));
            if (!used.Add(packed))
                throw new InvalidDataException($"Two cue tracks sanitize to the same file name: {packed}");
            files.Add(new Ps1CueFile(source, packed));
            rewritten.Append("FILE \"").Append(packed).Append("\" BINARY\n");
        }

        if (files.Count == 0)
            throw new InvalidDataException("Cue has no FILE lines.");

        return new Ps1CueSheet(rewritten.ToString(), files);
    }

    private static void ValidateZipEntries(IReadOnlyList<string> names)
    {
        foreach (var name in names)
            ValidateOneZipName(name);
    }

    private static void ValidateOneZipName(string name)
    {
        if (name.StartsWith('/') || Path.IsPathRooted(name) || name.Contains(':', StringComparison.Ordinal))
            throw new InvalidDataException($"Zip entry is absolute: {name}");
        if (name.Split('/').Any(p => p is "" or "." or ".."))
            throw new InvalidDataException($"Zip entry escapes the archive: {name}");
    }

    private static bool IsPlayStationEntry(string name)
    {
        var ext = ExtOf(name);
        return ext is ".pbp" or ".chd" or ".cue" or ".m3u";
    }

    private static bool IsZipJunk(string name)
    {
        var file = name.Split('/')[^1];
        return file == ".DS_Store" || file.StartsWith("._", StringComparison.Ordinal) ||
               name.StartsWith("__MACOSX/", StringComparison.Ordinal);
    }

    private static string ExtOf(string name) => Path.GetExtension(name).ToLowerInvariant();
}

internal sealed record Ps1CueSheet(string RewrittenCue, IReadOnlyList<Ps1CueFile> Files);

internal readonly record struct Ps1CueFile(string SourcePath, string PackedName);
