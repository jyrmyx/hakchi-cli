using Xunit;

namespace Hakchi.Cli.Tests;

public class EmulatorPickTests
{
    [Fact]
    public void PickNesEmulator_ReturnsThePreferredCommandWhenThatBinaryExists()
    {
        using var session = new DeviceSession();
        var layout = Layout("/bin/clover-kachikachi-wr", "/bin/fceumm");
        const string preferred = "/bin/clover-kachikachi-wr --volume 75";

        Assert.Equal(preferred, session.PickNesEmulator(layout, preferred));
    }

    [Fact]
    public void PickNesEmulator_FallsThroughToTheFirstInstalledBinary()
    {
        using var session = new DeviceSession();
        var layout = Layout("/bin/fceumm");

        Assert.Equal("/bin/fceumm", session.PickNesEmulator(layout));
    }

    [Fact]
    public void PickSnesEmulator_PrefersCanoeAndAppendsRomFlag()
    {
        using var session = new DeviceSession();
        var layout = Layout("/bin/snes9x", "/bin/clover-canoe-shvc-wr");

        Assert.Equal("/bin/clover-canoe-shvc-wr -rom", session.PickSnesEmulator(layout));
    }

    [Fact]
    public void PickSnesEmulator_UsesSnes9xWithoutTheCanoeFlag()
    {
        using var session = new DeviceSession();
        var layout = Layout("/usr/bin/snes9x");

        Assert.Equal("/bin/snes9x", session.PickSnesEmulator(layout));
    }

    [Fact]
    public void PickSnesEmulator_UsesTheSampleExecWhenNothingWasProbed()
    {
        using var session = new DeviceSession();
        var layout = Layout();
        layout.SampleExec = "/bin/clover-canoe-shvc-wr -rom /var/games/CLV-U-ABCDE/game.sfrom";

        Assert.Equal(GamePackager.DefaultSnesEmulator, session.PickSnesEmulator(layout, "/bin/missing"));
    }

    [Fact]
    public void PickEmulator_KeepsThePreferredCommandWhenTheConsoleHasNone()
    {
        using var session = new DeviceSession();
        var layout = Layout();
        var nes = Package(GamePackager.GameSystem.Nes, "/bin/custom-nes");
        var snes = Package(GamePackager.GameSystem.Snes, "/bin/custom-snes");

        Assert.Equal("/bin/custom-nes", session.PickEmulator(layout, nes));
        Assert.Equal("/bin/custom-snes", session.PickEmulator(layout, snes));
    }

    private static ConsoleGamesLayout Layout(params string[] emulators) => new()
    {
        AvailableEmulators = emulators.ToList(),
    };

    private static GamePackage Package(GamePackager.GameSystem system, string emulator) => new(
        Code: "CLV-H-AAAAA",
        Name: "Demo",
        LocalDirectory: ".",
        RomFileName: "demo.nes",
        DesktopFileName: "CLV-H-AAAAA.desktop",
        Crc32: 0,
        Emulator: emulator,
        EmulatorArgs: "",
        System: system,
        SourcePath: "demo.nes");
}
