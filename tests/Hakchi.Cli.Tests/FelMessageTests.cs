using Xunit;

namespace Hakchi.Cli.Tests;

public class FelMessageTests
{
    [Fact]
    public void StandardRequest_RoundTripsCommandAndTagLittleEndian()
    {
        var request = new FelLib.AWFELStandardRequest
        {
            Cmd = FelLib.AWFELStandardRequest.RequestType.FEL_DOWNLOAD,
            Tag = 0x1234,
        };

        Assert.Equal(new byte[] { 0x01, 0x01, 0x34, 0x12 }, request.Data.Take(4));

        var parsed = new FelLib.AWFELStandardRequest(request.Data);
        Assert.Equal(FelLib.AWFELStandardRequest.RequestType.FEL_DOWNLOAD, parsed.Cmd);
        Assert.Equal(0x1234, parsed.Tag);
    }

    [Fact]
    public void VerifyDeviceResponse_ParsesBoardIdentityLittleEndian()
    {
        var original = new FelLib.AWFELVerifyDeviceResponse
        {
            Board = 0x00166700,
            FW = 0x00000200,
            Mode = 0x0100,
            DataFlag = 0xAB,
            DataLength = 0x20,
            DataStartAddress = 0x4A000000,
        };

        // Board 0x00166700 and data address 0x4A000000 are little-endian on the wire.
        Assert.Equal(new byte[] { 0x00, 0x67, 0x16, 0x00 }, original.Data.Skip(8).Take(4));
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x4A }, original.Data.Skip(20).Take(4));

        var parsed = new FelLib.AWFELVerifyDeviceResponse(original.Data);
        Assert.Equal(original.Board, parsed.Board);
        Assert.Equal(original.FW, parsed.FW);
        Assert.Equal(original.Mode, parsed.Mode);
        Assert.Equal(original.DataFlag, parsed.DataFlag);
        Assert.Equal(original.DataLength, parsed.DataLength);
        Assert.Equal(original.DataStartAddress, parsed.DataStartAddress);
        Assert.Equal("AWUSBFEX", System.Text.Encoding.ASCII.GetString(original.Data, 0, 8));
    }

    [Fact]
    public void VerifyDeviceResponse_RejectsABufferWithoutTheMagic()
    {
        Assert.Throws<FelLib.FelParseException>(() => new FelLib.AWFELVerifyDeviceResponse(new byte[32]));
    }
}
