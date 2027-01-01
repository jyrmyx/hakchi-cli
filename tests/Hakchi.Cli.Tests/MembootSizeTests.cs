using System.Text;
using Xunit;

namespace Hakchi.Cli.Tests;

public class MembootSizeTests
{
    [Fact]
    public void CalcAndroidBootImageSize_CountsPagesForEachSection()
    {
        const uint page = 2048;
        var header = Header(kernel: page + 1, ramdisk: 1, second: 0, dt: page, pageSize: page);

        // boot header page + 2 kernel pages + 1 ramdisk page + 0 second + 1 dt page
        Assert.Equal(page * 5, FelLib.Memboot.CalcAndroidBootImageSize(header));
    }

    [Fact]
    public void CalcAndroidBootImageSize_ExactPageStillConsumesAPage()
    {
        const uint page = 2048;
        var header = Header(kernel: page, ramdisk: 0, second: 0, dt: 0, pageSize: page);

        Assert.Equal(page * 2, FelLib.Memboot.CalcAndroidBootImageSize(header));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(43)]
    public void CalcAndroidBootImageSize_RejectsAShortHeader(int length)
    {
        var ex = Assert.Throws<Exception>(() => FelLib.Memboot.CalcAndroidBootImageSize(new byte[length]));
        Assert.Contains("Invalid Android boot image", ex.Message);
    }

    [Fact]
    public void CalcAndroidBootImageSize_RejectsAHeaderWithoutTheMagic()
    {
        var header = new byte[64];
        var ex = Assert.Throws<Exception>(() => FelLib.Memboot.CalcAndroidBootImageSize(header));
        Assert.Contains("Invalid Android boot image", ex.Message);
    }

    private static byte[] Header(uint kernel, uint ramdisk, uint second, uint dt, uint pageSize)
    {
        var header = new byte[64];
        Encoding.ASCII.GetBytes("ANDROID!").CopyTo(header, 0);
        BitConverter.GetBytes(kernel).CopyTo(header, 8);
        BitConverter.GetBytes(ramdisk).CopyTo(header, 16);
        BitConverter.GetBytes(second).CopyTo(header, 24);
        BitConverter.GetBytes(pageSize).CopyTo(header, 36);
        BitConverter.GetBytes(dt).CopyTo(header, 40);
        return header;
    }
}
