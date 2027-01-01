using System.Text;

namespace Hakchi.Cli.Tests;

/// <summary>Tiny NES and SNES images with a header that passes checksum complementarity.</summary>
static class RomFixtures
{
    public static byte[] LoRom(
        byte romType = 0,
        byte sramSize = 0,
        byte makeup = 0x20,
        string title = "TEST GAME",
        int size = 0x8000)
    {
        var rom = new byte[size];
        WriteSnesHeader(rom, 0x7FC0, title, makeup, romType, sramSize);
        return rom;
    }

    public static byte[] HiRom(string title = "HIROM GAME", byte makeup = 0x21, byte romType = 0)
    {
        var rom = new byte[0x10000];
        WriteSnesHeader(rom, 0xFFC0, title, makeup, romType, sramSize: 0);
        return rom;
    }

    /// <summary>64 KiB image with a valid header at both the LoROM and HiROM locations.</summary>
    public static byte[] BothMaps(byte loMakeup, byte hiMakeup = 0x21)
    {
        var rom = new byte[0x10000];
        WriteSnesHeader(rom, 0x7FC0, "LO TITLE", loMakeup, romType: 0, sramSize: 0);
        WriteSnesHeader(rom, 0xFFC0, "HI TITLE", hiMakeup, romType: 0, sramSize: 0);
        return rom;
    }

    public static byte[] WithCopierHeader(byte[] body)
    {
        var withHeader = new byte[512 + body.Length];
        Array.Fill(withHeader, (byte)0xA5, 0, 512);
        Array.Copy(body, 0, withHeader, 512, body.Length);
        return withHeader;
    }

    public static byte[] Ines(byte seed = 1, bool battery = false, byte headerJunk = 0)
    {
        var data = new byte[16 + 16384];
        data[0] = (byte)'N';
        data[1] = (byte)'E';
        data[2] = (byte)'S';
        data[3] = 0x1A;
        data[4] = 1; // 1 × 16 KiB PRG
        data[6] = battery ? (byte)0x02 : (byte)0x00;
        data[8] = headerJunk;
        for (int i = 16; i < data.Length; i++)
            data[i] = (byte)(seed + i);
        return data;
    }

    public static void WriteSnesHeader(
        byte[] rom, int pos, string title, byte makeup, byte romType, byte sramSize)
    {
        var raw = Encoding.ASCII.GetBytes(title);
        if (raw.Length is 0 or > 21)
            throw new ArgumentException("SNES title must be 1..21 ASCII bytes and must not start with a space.", nameof(title));
        for (int i = 0; i < 21; i++)
            rom[pos + i] = i < raw.Length ? raw[i] : (byte)' ';
        rom[pos + 21] = makeup;
        rom[pos + 22] = romType;
        rom[pos + 23] = 0x09;
        rom[pos + 24] = sramSize;
        rom[pos + 25] = 0x01; // country
        // Checksum complement / checksum: 0xFFFF and 0x0000, so XOR is 0xFFFF.
        rom[pos + 28] = 0xFF;
        rom[pos + 29] = 0xFF;
        rom[pos + 30] = 0x00;
        rom[pos + 31] = 0x00;
    }
}
