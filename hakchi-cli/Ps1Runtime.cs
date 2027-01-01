namespace Hakchi.Cli;

/// <summary>
/// What add-game needs on a Mini that already runs hakchi before a PS1 disc is uploaded.
/// Paths match the RetroArch install on the connected console: km_ wrappers and
/// <c>/etc/libretro/system</c>.
/// </summary>
internal static class Ps1Runtime
{
    public const char Prefix = 'Z';

    public const string SystemLabel = "Sony - PlayStation";

    public const string BiosDirectory = "/etc/libretro/system";

    public static readonly string[] BiosFileNames = ["scph5500.bin", "scph5501.bin", "scph5502.bin"];

    public const string ProbeScript =
        """
        set +e
        echo "PS1 checked_retroarch=/bin/retroarch /usr/bin/retroarch /bin/retroarch-clover /usr/bin/retroarch-clover"
        for b in /bin/retroarch /usr/bin/retroarch /bin/retroarch-clover /usr/bin/retroarch-clover; do
          if [ -x "$b" ]; then echo "PS1 retroarch=$b"; fi
        done
        echo "PS1 checked_wrapper=/bin/km_pcsx* /usr/bin/km_pcsx*"
        for b in /bin/km_pcsx* /usr/bin/km_pcsx*; do
          if [ -x "$b" ]; then echo "PS1 wrapper=$b"; fi
        done
        echo "PS1 checked_core=/etc/libretro/core/*pcsx* /etc/libretro/cores/*pcsx*"
        for c in /etc/libretro/core/*pcsx* /etc/libretro/cores/*pcsx*; do
          if [ -f "$c" ]; then echo "PS1 core=$c"; fi
        done
        echo "PS1 checked_bios=/etc/libretro/system/scph5500.bin /etc/libretro/system/scph5501.bin /etc/libretro/system/scph5502.bin"
        for n in scph5500.bin scph5501.bin scph5502.bin SCPH5500.BIN SCPH5501.BIN SCPH5502.BIN; do
          for d in /etc/libretro/system /usr/share/libretro/system; do
            if [ -f "$d/$n" ]; then echo "PS1 bios=$d/$n"; fi
          done
        done
        echo PS1_DONE
        """;

    public static Ps1Probe Parse(string output)
    {
        var retroarch = new List<string>();
        var wrappers = new List<string>();
        var cores = new List<string>();
        var bios = new List<string>();
        var checkedRetroarch = "";
        var checkedWrapper = "";
        var checkedCore = "";
        var checkedBios = "";

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (!line.StartsWith("PS1 ", StringComparison.Ordinal))
                continue;
            var body = line["PS1 ".Length..];
            if (body.StartsWith("retroarch=", StringComparison.Ordinal))
                retroarch.Add(body["retroarch=".Length..].Trim());
            else if (body.StartsWith("wrapper=", StringComparison.Ordinal))
                wrappers.Add(body["wrapper=".Length..].Trim());
            else if (body.StartsWith("core=", StringComparison.Ordinal))
                cores.Add(body["core=".Length..].Trim());
            else if (body.StartsWith("bios=", StringComparison.Ordinal))
                bios.Add(body["bios=".Length..].Trim());
            else if (body.StartsWith("checked_retroarch=", StringComparison.Ordinal))
                checkedRetroarch = body["checked_retroarch=".Length..].Trim();
            else if (body.StartsWith("checked_wrapper=", StringComparison.Ordinal))
                checkedWrapper = body["checked_wrapper=".Length..].Trim();
            else if (body.StartsWith("checked_core=", StringComparison.Ordinal))
                checkedCore = body["checked_core=".Length..].Trim();
            else if (body.StartsWith("checked_bios=", StringComparison.Ordinal))
                checkedBios = body["checked_bios=".Length..].Trim();
        }

        return new Ps1Probe(retroarch, wrappers, cores, bios, checkedRetroarch, checkedWrapper, checkedCore, checkedBios);
    }

    public static void Ensure(Ps1Probe probe)
    {
        var problems = new List<string>();
        if (probe.Clover == null && probe.Retroarch == null)
        {
            problems.Add(
                "RetroArch was not found. Checked: " +
                Fallback(probe.CheckedRetroarch, "/bin/retroarch /bin/retroarch-clover"));
        }

        if (PickCommand(probe) == null)
        {
            problems.Add(
                "PCSX-ReARMed was not found. Checked: " +
                Fallback(probe.CheckedWrapper, "/bin/km_pcsx*") + " and " +
                Fallback(probe.CheckedCore, "/etc/libretro/core/*pcsx*"));
        }

        if (probe.Bios.Count == 0)
        {
            problems.Add(
                "No PlayStation BIOS was found. Checked: " +
                Fallback(probe.CheckedBios, BiosDirectory + "/scph5500.bin " + BiosDirectory + "/scph5501.bin " + BiosDirectory + "/scph5502.bin"));
        }

        if (problems.Count > 0)
            throw new InvalidOperationException(string.Join("\n", problems));
    }

    /// <summary>
    /// Prefer the km_ wrapper. That is what the PC Engine desktop on this Mini uses.
    /// Fall back to <c>retroarch-clover &lt;core&gt;</c>, which is what those wrappers exec.
    /// </summary>
    public static string? PickCommand(Ps1Probe probe)
    {
        var wrapper = Prefer(probe.Wrappers, Path.GetFileName);
        if (wrapper != null)
            return wrapper;

        var core = Prefer(probe.Cores, CoreStem);
        if (core == null)
            return null;
        var launcher = probe.Clover ?? probe.Retroarch;
        if (launcher == null)
            return null;
        return launcher + " " + CoreStem(core);
    }

    public static string CoreStem(string path)
    {
        var name = Path.GetFileName(path);
        const string suffix = "_libretro.so";
        if (name.EndsWith(suffix, StringComparison.Ordinal))
            return name[..^suffix.Length];
        if (name.EndsWith(".so", StringComparison.OrdinalIgnoreCase))
            return name[..^3];
        return name;
    }

    public static string CoreNameFromCommand(string command)
    {
        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length >= 2 && parts[0].Contains("retroarch", StringComparison.OrdinalIgnoreCase))
            return parts[1];
        return Path.GetFileName(parts[0]);
    }

    private static string? Prefer(IReadOnlyList<string> paths, Func<string, string> nameOf)
    {
        string? best = null;
        var bestRank = int.MaxValue;
        foreach (var path in paths)
        {
            if (path.Contains('*', StringComparison.Ordinal))
                continue;
            var name = nameOf(path);
            var rank = name.Equals("km_pcsx_rearmed", StringComparison.Ordinal) ? 0
                : name.Contains("pcsx_rearmed", StringComparison.Ordinal) ? 1
                : name.Contains("pcsx", StringComparison.OrdinalIgnoreCase) ? 2
                : 3;
            if (rank < bestRank)
            {
                bestRank = rank;
                best = path;
            }
        }
        return best;
    }

    private static string Fallback(string reported, string otherwise) =>
        string.IsNullOrWhiteSpace(reported) ? otherwise : reported;
}

internal sealed class Ps1Probe
{
    public Ps1Probe(
        IReadOnlyList<string> retroarch,
        IReadOnlyList<string> wrappers,
        IReadOnlyList<string> cores,
        IReadOnlyList<string> bios,
        string checkedRetroarch,
        string checkedWrapper,
        string checkedCore,
        string checkedBios)
    {
        RetroarchPaths = retroarch;
        Wrappers = wrappers;
        Cores = cores;
        Bios = bios;
        CheckedRetroarch = checkedRetroarch;
        CheckedWrapper = checkedWrapper;
        CheckedCore = checkedCore;
        CheckedBios = checkedBios;
    }

    public IReadOnlyList<string> RetroarchPaths { get; }
    public IReadOnlyList<string> Wrappers { get; }
    public IReadOnlyList<string> Cores { get; }
    public IReadOnlyList<string> Bios { get; }
    public string CheckedRetroarch { get; }
    public string CheckedWrapper { get; }
    public string CheckedCore { get; }
    public string CheckedBios { get; }

    public string? Clover => RetroarchPaths.FirstOrDefault(p =>
        p.EndsWith("/retroarch-clover", StringComparison.Ordinal) ||
        p.Equals("retroarch-clover", StringComparison.Ordinal));

    public string? Retroarch => RetroarchPaths.FirstOrDefault(p =>
        p.EndsWith("/retroarch", StringComparison.Ordinal) ||
        p.Equals("retroarch", StringComparison.Ordinal));
}
