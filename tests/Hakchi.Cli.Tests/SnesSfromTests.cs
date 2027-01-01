using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Xunit;

namespace Hakchi.Cli.Tests;

public class SnesSfromTests
{
    [Fact]
    public void ConvertToSfrom_WritesCanoeHeadersAroundTheRom()
    {
        var rom = RomFixtures.LoRom();
        rom[0] = 0x5A;
        var sfrom = SnesSfrom.ConvertToSfrom(rom, out var saveCount);

        int h1 = Marshal.SizeOf<SnesSfrom.SfromHeader1>();
        int h2 = Marshal.SizeOf<SnesSfrom.SfromHeader2>();
        Assert.Equal(h1 + rom.Length + h2, sfrom.Length);
        Assert.Equal(0, saveCount);
        Assert.Equal(0x5A, sfrom[h1]);

        Assert.Equal(0x00000100u, BinaryPrimitives.ReadUInt32LittleEndian(sfrom));
        Assert.Equal((uint)sfrom.Length, BinaryPrimitives.ReadUInt32LittleEndian(sfrom.AsSpan(4)));

        int idAt = Marshal.OffsetOf<SnesSfrom.SfromHeader1>(nameof(SnesSfrom.SfromHeader1.VCGameID)).ToInt32();
        Assert.Equal("WUP-XXXX", System.Text.Encoding.ASCII.GetString(sfrom, idAt, 8));

        int footer = h1 + rom.Length;
        Assert.Equal(60, sfrom[footer + Field(nameof(SnesSfrom.SfromHeader2.FPS))]);
        Assert.Equal(0x5A, sfrom[footer + Field(nameof(SnesSfrom.SfromHeader2.Volume))]);
        Assert.Equal((byte)SnesSfrom.SnesRomType.LoRom, sfrom[footer + Field(nameof(SnesSfrom.SfromHeader2.RomType))]);
        Assert.Equal(0u, ReadU32(sfrom, footer + Field(nameof(SnesSfrom.SfromHeader2.Chip))));
    }

    [Fact]
    public void ConvertToSfrom_Strips512ByteCopierHeader()
    {
        var body = RomFixtures.LoRom();
        body[0] = 0x5A;
        var withHeader = RomFixtures.WithCopierHeader(body);

        var sfrom = SnesSfrom.ConvertToSfrom(withHeader, out _);

        int h1 = Marshal.SizeOf<SnesSfrom.SfromHeader1>();
        int h2 = Marshal.SizeOf<SnesSfrom.SfromHeader2>();
        Assert.Equal(h1 + body.Length + h2, sfrom.Length);
        Assert.Equal(0x5A, sfrom[h1]);
        Assert.Equal(body[1], sfrom[h1 + 1]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 3)]
    [InlineData(5, 3)]
    public void ConvertToSfrom_SaveCountIsThreeWheneverSramIsPresent(byte sramSize, int expected)
    {
        var rom = RomFixtures.LoRom(sramSize: sramSize);
        SnesSfrom.ConvertToSfrom(rom, out var saveCount);
        Assert.Equal(expected, saveCount);
    }

    [Theory]
    [InlineData(0x00, 0x0000, 0x00)]
    [InlineData(0x13, 0x0000, 0x0C)] // SuperFX
    [InlineData(0x03, 0x10BD, 0x00)] // DSP-1 (Mario Kart preset)
    [InlineData(0x34, 0x109C, 0x00)] // SA-1 (Super Mario RPG preset)
    public void ConvertToSfrom_SetsChipAndPresetFromCartridgeType(byte cartType, int preset, int chip)
    {
        var rom = RomFixtures.LoRom(romType: cartType);
        var sfrom = SnesSfrom.ConvertToSfrom(rom, out _);
        int footer = Marshal.SizeOf<SnesSfrom.SfromHeader1>() + rom.Length;

        Assert.Equal((ushort)preset, BinaryPrimitives.ReadUInt16LittleEndian(
            sfrom.AsSpan(footer + Field(nameof(SnesSfrom.SfromHeader2.PresetID)))));
        Assert.Equal((uint)chip, ReadU32(sfrom, footer + Field(nameof(SnesSfrom.SfromHeader2.Chip))));
    }

    [Fact]
    public void GetCorrectHeader_DetectsHiRomWhenLoRomHeaderIsAbsent()
    {
        var rom = RomFixtures.HiRom();
        var header = SnesSfrom.GetCorrectHeader(rom, out var romType, out var title);

        Assert.Equal(SnesSfrom.SnesRomType.HiRom, romType);
        Assert.Equal("HIROM GAME", title);
        Assert.Equal(0x21, header.RomMakeup);
    }

    [Theory]
    [InlineData(0x20, (byte)SnesSfrom.SnesRomType.LoRom, "LO TITLE")]
    [InlineData(0x21, (byte)SnesSfrom.SnesRomType.HiRom, "HI TITLE")]
    public void GetCorrectHeader_PrefersMapModeBitWhenBothHeadersMatch(
        byte loMakeup, byte expected, string expectedTitle)
    {
        var rom = RomFixtures.BothMaps(loMakeup);
        SnesSfrom.GetCorrectHeader(rom, out var romType, out var title);
        Assert.Equal(expected, (byte)romType);
        Assert.Equal(expectedTitle, title);
    }

    [Fact]
    public void ConvertToSfrom_EmptyRom_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SnesSfrom.ConvertToSfrom([], out _));
        Assert.Contains("Empty", ex.Message);
    }

    [Fact]
    public void ConvertToSfrom_RomTooSmallForHeader_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SnesSfrom.ConvertToSfrom(new byte[1024], out _));
        Assert.Contains("too small", ex.Message);
    }

    private static int Field(string name) =>
        Marshal.OffsetOf<SnesSfrom.SfromHeader2>(name).ToInt32();

    private static uint ReadU32(byte[] buf, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset));
}
