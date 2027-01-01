namespace Hakchi.Cli;

/// <summary>
/// What add-game needs before a Mega Drive cartridge is uploaded.
/// The desktops already on this Mini run <c>/bin/m2engage</c>. That wrapper
/// extracts a .7z and otherwise execs <c>genesis-plus-gx</c>.
/// </summary>
internal static class MdRuntime
{
    public const char Prefix = 'G';

    public const string SystemLabel = "Sega - Mega Drive - Genesis";

    public const string ProbeScript =
        """
        set +e
        echo "MD checked_launcher=/bin/m2engage /usr/bin/m2engage"
        for b in /bin/m2engage /usr/bin/m2engage; do
          if [ -x "$b" ]; then echo "MD launcher=$b"; fi
        done
        echo "MD checked_wrapper=/bin/genesis-plus-gx /bin/km_genesis_plus_gx /bin/km_genesis_plus_gx_ws /bin/km_genesis_xtreme_gx /bin/picodrive /usr/bin/genesis-plus-gx /usr/bin/km_genesis_plus_gx /usr/bin/picodrive"
        for b in /bin/genesis-plus-gx /bin/km_genesis_plus_gx /bin/km_genesis_plus_gx_ws /bin/km_genesis_xtreme_gx /bin/picodrive /usr/bin/genesis-plus-gx /usr/bin/km_genesis_plus_gx /usr/bin/picodrive; do
          if [ -x "$b" ]; then echo "MD wrapper=$b"; fi
        done
        echo "MD checked_core=/etc/libretro/core/*genesis* /etc/libretro/cores/*genesis*"
        for c in /etc/libretro/core/*genesis* /etc/libretro/cores/*genesis*; do
          if [ -f "$c" ]; then echo "MD core=$c"; fi
        done
        echo "MD checked_retroarch=/bin/retroarch /usr/bin/retroarch /bin/retroarch-clover /usr/bin/retroarch-clover"
        for b in /bin/retroarch /usr/bin/retroarch /bin/retroarch-clover /usr/bin/retroarch-clover; do
          if [ -x "$b" ]; then echo "MD retroarch=$b"; fi
        done
        echo MD_DONE
        """;

    public static MdProbe Parse(string output)
    {
        var launchers = new List<string>();
        var wrappers = new List<string>();
        var cores = new List<string>();
        var retroarch = new List<string>();
        var checkedLauncher = "";
        var checkedWrapper = "";
        var checkedCore = "";
        var checkedRetroarch = "";

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (!line.StartsWith("MD ", StringComparison.Ordinal))
                continue;
            var body = line["MD ".Length..];
            if (body.StartsWith("launcher=", StringComparison.Ordinal))
                launchers.Add(body["launcher=".Length..].Trim());
            else if (body.StartsWith("wrapper=", StringComparison.Ordinal))
                wrappers.Add(body["wrapper=".Length..].Trim());
            else if (body.StartsWith("core=", StringComparison.Ordinal))
                cores.Add(body["core=".Length..].Trim());
            else if (body.StartsWith("retroarch=", StringComparison.Ordinal))
                retroarch.Add(body["retroarch=".Length..].Trim());
            else if (body.StartsWith("checked_launcher=", StringComparison.Ordinal))
                checkedLauncher = body["checked_launcher=".Length..].Trim();
            else if (body.StartsWith("checked_wrapper=", StringComparison.Ordinal))
                checkedWrapper = body["checked_wrapper=".Length..].Trim();
            else if (body.StartsWith("checked_core=", StringComparison.Ordinal))
                checkedCore = body["checked_core=".Length..].Trim();
            else if (body.StartsWith("checked_retroarch=", StringComparison.Ordinal))
                checkedRetroarch = body["checked_retroarch=".Length..].Trim();
        }

        return new MdProbe(
            launchers, wrappers, cores, retroarch,
            checkedLauncher, checkedWrapper, checkedCore, checkedRetroarch);
    }

    public static void Ensure(MdProbe probe)
    {
        if (PickCommand(probe) != null)
            return;

        throw new InvalidOperationException(
            "Mega Drive is not runnable on this Mini. Checked: " +
            Fallback(probe.CheckedLauncher, "/bin/m2engage") + "; " +
            Fallback(probe.CheckedWrapper, "/bin/genesis-plus-gx /bin/km_genesis_plus_gx") + "; " +
            Fallback(probe.CheckedCore, "/etc/libretro/core/*genesis*"));
    }

    /// <summary>
    /// Prefer <c>/bin/m2engage</c>. That is the Exec on the Mega Drive desktops
    /// already installed here. Otherwise use a Genesis Plus GX wrapper, then
    /// <c>retroarch-clover</c> plus the core.
    /// </summary>
    public static string? PickCommand(MdProbe probe)
    {
        var launcher = Prefer(probe.Launchers, Path.GetFileName, LauncherRank);
        if (launcher != null)
            return launcher;

        var wrapper = Prefer(probe.Wrappers, Path.GetFileName, WrapperRank);
        if (wrapper != null)
            return wrapper;

        var core = Prefer(probe.Cores, CoreStem, WrapperRank);
        if (core == null)
            return null;
        var retro = probe.Clover ?? probe.Retroarch;
        if (retro == null)
            return null;
        return retro + " " + CoreStem(core);
    }

    public static string CoreNameFromCommand(string command)
    {
        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return "m2engage";
        if (parts.Length >= 2 && parts[0].Contains("retroarch", StringComparison.OrdinalIgnoreCase))
            return parts[1];
        return Path.GetFileName(parts[0]);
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

    private static string? Prefer(
        IReadOnlyList<string> paths,
        Func<string, string> nameOf,
        Func<string, int> rankOf)
    {
        string? best = null;
        var bestRank = int.MaxValue;
        foreach (var path in paths)
        {
            if (path.Contains('*', StringComparison.Ordinal))
                continue;
            var rank = rankOf(nameOf(path));
            if (rank < bestRank)
            {
                bestRank = rank;
                best = path;
            }
        }
        return best;
    }

    private static int LauncherRank(string name) =>
        name.Equals("m2engage", StringComparison.Ordinal) ? 0 : 1;

    private static int WrapperRank(string name)
    {
        if (name.Equals("genesis-plus-gx", StringComparison.Ordinal) ||
            name.Equals("km_genesis_plus_gx", StringComparison.Ordinal))
            return 0;
        if (name.Contains("genesis_plus_gx", StringComparison.Ordinal))
            return 1;
        if (name.Contains("genesis", StringComparison.OrdinalIgnoreCase))
            return 2;
        if (name.Contains("picodrive", StringComparison.OrdinalIgnoreCase))
            return 3;
        return 4;
    }

    private static string Fallback(string reported, string otherwise) =>
        string.IsNullOrWhiteSpace(reported) ? otherwise : reported;
}

internal sealed class MdProbe
{
    public MdProbe(
        IReadOnlyList<string> launchers,
        IReadOnlyList<string> wrappers,
        IReadOnlyList<string> cores,
        IReadOnlyList<string> retroarch,
        string checkedLauncher,
        string checkedWrapper,
        string checkedCore,
        string checkedRetroarch)
    {
        Launchers = launchers;
        Wrappers = wrappers;
        Cores = cores;
        RetroarchPaths = retroarch;
        CheckedLauncher = checkedLauncher;
        CheckedWrapper = checkedWrapper;
        CheckedCore = checkedCore;
        CheckedRetroarch = checkedRetroarch;
    }

    public IReadOnlyList<string> Launchers { get; }
    public IReadOnlyList<string> Wrappers { get; }
    public IReadOnlyList<string> Cores { get; }
    public IReadOnlyList<string> RetroarchPaths { get; }
    public string CheckedLauncher { get; }
    public string CheckedWrapper { get; }
    public string CheckedCore { get; }
    public string CheckedRetroarch { get; }

    public string? Clover => RetroarchPaths.FirstOrDefault(p =>
        p.EndsWith("/retroarch-clover", StringComparison.Ordinal) ||
        p.Equals("retroarch-clover", StringComparison.Ordinal));

    public string? Retroarch => RetroarchPaths.FirstOrDefault(p =>
        p.EndsWith("/retroarch", StringComparison.Ordinal) ||
        p.Equals("retroarch", StringComparison.Ordinal));
}
