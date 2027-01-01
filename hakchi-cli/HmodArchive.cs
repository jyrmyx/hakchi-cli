using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace Hakchi.Cli;

internal enum HmodSourceKind
{
    Gzip,
    Tar,
    Directory,
}

/// <summary>
/// One .hmod file (gzip or ustar) or an unpacked directory named <c>name.hmod</c>.
/// Entry names are checked so <c>tar -x</c> cannot write outside the module directory.
/// </summary>
internal sealed class HmodInspection
{
    public required string Name { get; init; }
    public required string SourcePath { get; init; }
    public required HmodSourceKind Kind { get; init; }
    public required IReadOnlyList<string> Entries { get; init; }

    public bool HasInstallScript => Entries.Contains("install", StringComparer.Ordinal);

    /// <summary>
    /// The kernel module is named hakchi, or it carries a <c>kernel.img</c>.
    /// That file is what the recovery <c>boot</c> script flashes. A normal module must not take that path.
    /// </summary>
    public bool IsKernelModule =>
        Name.Equals("hakchi", StringComparison.OrdinalIgnoreCase) ||
        Entries.Any(static e => e.Equals("kernel.img", StringComparison.Ordinal) ||
                                e.EndsWith("/kernel.img", StringComparison.Ordinal));

    public string? PickEntry(string fileName, params string[] preferred)
    {
        foreach (var candidate in preferred)
        {
            if (Entries.Contains(candidate, StringComparer.Ordinal))
                return candidate;
        }

        return Entries.FirstOrDefault(e =>
            e.Equals(fileName, StringComparison.Ordinal) ||
            e.EndsWith("/" + fileName, StringComparison.Ordinal));
    }
}

internal static class HmodArchive
{
    public static HmodInspection Inspect(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Hmod path is empty.");

        var full = Path.GetFullPath(path);
        if (Directory.Exists(full))
            return InspectDirectory(full);
        if (!File.Exists(full))
            throw new FileNotFoundException("Hmod not found.", full);

        var kind = DetectKind(full);
        var entries = new List<string>();
        using (var reader = OpenReader(full, kind))
        {
            while (reader.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes)
                {
                    Drain(entry);
                    continue;
                }

                var name = NormalizeEntryName(entry.Name);
                if (name.Length == 0)
                {
                    Drain(entry);
                    continue;
                }

                ValidateEntryName(name);
                if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                    ValidateLinkTarget(entry.LinkName);

                if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.SymbolicLink or TarEntryType.HardLink
                    or TarEntryType.Directory)
                    entries.Add(name);

                Drain(entry);
            }
        }

        if (!entries.Any(static e => !e.EndsWith('/')))
            throw new InvalidDataException($"Hmod has no files: {full}");

        return new HmodInspection
        {
            Name = ModuleName(Path.GetFileName(full)),
            SourcePath = full,
            Kind = kind,
            Entries = entries,
        };
    }

    public static void ExtractEntry(string archivePath, string entryName, string destinationPath)
    {
        var kind = DetectKind(archivePath);
        if (kind == HmodSourceKind.Directory)
            throw new InvalidOperationException("Cannot extract an entry from a directory hmod.");

        using var reader = OpenReader(archivePath, kind);
        while (reader.GetNextEntry() is { } entry)
        {
            var name = NormalizeEntryName(entry.Name);
            if (!name.Equals(entryName, StringComparison.Ordinal))
            {
                Drain(entry);
                continue;
            }

            ValidateEntryName(name);
            if (entry.DataStream == null)
                throw new InvalidDataException($"Hmod entry has no data: {entryName}");

            var parent = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            using (var output = File.Create(destinationPath))
                entry.DataStream.CopyTo(output);
            return;
        }

        throw new FileNotFoundException($"Hmod entry not found: {entryName}", archivePath);
    }

    public static void WriteDirectoryTar(string directory, Stream output)
    {
        using var writer = new TarWriter(output, TarEntryFormat.Ustar, leaveOpen: true);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            var rel = NormalizeEntryName(Path.GetRelativePath(directory, file));
            if (rel.Length == 0 || IsJunkRelative(rel))
                continue;
            ValidateEntryName(rel);

            var attrs = File.GetAttributes(file);
            if (attrs.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Refusing to pack a symlink from a directory hmod: {rel}");

            using var fs = File.OpenRead(file);
            var entry = new UstarTarEntry(TarEntryType.RegularFile, rel)
            {
                Mode = ModeFor(rel),
                Uid = 0,
                Gid = 0,
                UserName = "root",
                GroupName = "root",
                ModificationTime = DateTimeOffset.UnixEpoch.AddSeconds(1_700_000_000),
                DataStream = fs,
            };
            writer.WriteEntry(entry);
        }
    }

    /// <summary>
    /// Busybox needs <c>-xz</c> for a gzip hmod. A plain <c>-x</c> is the ustar form.
    /// A directory is packed to ustar before this runs.
    /// </summary>
    internal static string TarExtractCommand(string ustarCommand, HmodSourceKind kind)
    {
        if (kind == HmodSourceKind.Directory)
            throw new InvalidOperationException("A directory hmod is packed to ustar before upload.");
        return kind == HmodSourceKind.Gzip
            ? ustarCommand.Replace("tar -xC", "tar -xzC", StringComparison.Ordinal)
            : ustarCommand;
    }

    public static void EnsureUserModule(HmodInspection inspection)
    {
        if (!inspection.IsKernelModule)
            return;

        throw new InvalidOperationException(
            $"\"{inspection.Name}\" is the hakchi kernel module. " +
            "install-hmod only copies files into the mod overlay. " +
            "Use install-kernel so the recovery image can back up the stock kernel before anything is written.");
    }

    internal static string ModuleName(string fileName)
    {
        if (!fileName.EndsWith(".hmod", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected a name ending in .hmod, got \"{fileName}\".");

        var name = fileName[..^".hmod".Length];
        if (name.Length == 0 || name.Length > 64 ||
            !name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '+' or '-'))
            throw new InvalidDataException(
                $"Hmod name \"{name}\" must be 1–64 characters of letters, digits, '.', '_', '+', or '-'.");

        return name;
    }

    internal static string NormalizeEntryName(string name)
    {
        var norm = name.Replace('\\', '/').Trim();
        if (norm.StartsWith('/'))
            throw new InvalidDataException($"Hmod entry is absolute: {name}");
        while (norm.StartsWith("./", StringComparison.Ordinal))
            norm = norm[2..];
        if (norm.StartsWith('/'))
            throw new InvalidDataException($"Hmod entry is absolute: {name}");
        return norm;
    }

    internal static void ValidateEntryName(string name)
    {
        if (name.Contains(':', StringComparison.Ordinal))
            throw new InvalidDataException($"Hmod entry has a drive or scheme prefix: {name}");

        var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            throw new InvalidDataException("Hmod entry name is empty.");
        if (parts.Any(static p => p == "." || p == ".."))
            throw new InvalidDataException($"Hmod entry escapes its directory: {name}");
    }

    private static void ValidateLinkTarget(string? target)
    {
        if (string.IsNullOrEmpty(target))
            return;
        var norm = target.Replace('\\', '/');
        if (norm.StartsWith('/') || norm.Contains(':', StringComparison.Ordinal))
            throw new InvalidDataException($"Hmod link target is absolute: {target}");
    }

    private static HmodInspection InspectDirectory(string full)
    {
        var entries = new List<string>();
        foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
        {
            var rel = NormalizeEntryName(Path.GetRelativePath(full, file));
            if (rel.Length == 0 || IsJunkRelative(rel))
                continue;
            ValidateEntryName(rel);
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Refusing to pack a symlink from a directory hmod: {rel}");
            entries.Add(rel);
        }

        if (entries.Count == 0)
            throw new InvalidDataException($"Hmod directory has no files: {full}");

        return new HmodInspection
        {
            Name = ModuleName(Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))),
            SourcePath = full,
            Kind = HmodSourceKind.Directory,
            Entries = entries,
        };
    }

    private static bool IsJunkRelative(string rel)
    {
        var name = rel.Split('/')[^1];
        return name == ".DS_Store" || name.StartsWith("._", StringComparison.Ordinal) ||
               rel.StartsWith("__MACOSX/", StringComparison.Ordinal);
    }

    private static UnixFileMode ModeFor(string rel)
    {
        var file = rel.Split('/')[^1];
        var exec = file is "install" or "uninstall";
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
                   UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        if (exec)
            mode |= UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return mode;
    }

    internal static HmodSourceKind DetectKind(string path)
    {
        Span<byte> magic = stackalloc byte[263];
        using var fs = File.OpenRead(path);
        var n = fs.Read(magic);
        if (n >= 2 && magic[0] == 0x1f && magic[1] == 0x8b)
            return HmodSourceKind.Gzip;
        if (n >= 262 && Encoding.ASCII.GetString(magic.Slice(257, 5)) == "ustar")
            return HmodSourceKind.Tar;
        throw new InvalidDataException($"{path} is neither a gzip hmod nor a ustar archive.");
    }

    private static TarReader OpenReader(string path, HmodSourceKind kind)
    {
        var fs = File.OpenRead(path);
        Stream input = kind switch
        {
            HmodSourceKind.Gzip => new GZipStream(fs, CompressionMode.Decompress),
            HmodSourceKind.Tar => fs,
            _ => throw new InvalidOperationException("Not an archive."),
        };
        return new TarReader(input, leaveOpen: false);
    }

    private static void Drain(TarEntry entry)
    {
        entry.DataStream?.CopyTo(Stream.Null);
    }
}
