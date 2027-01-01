using Hakchi.Usb;
using Xunit;

namespace Hakchi.Cli.Tests;

public class ClassicIdsTests
{
    [Theory]
    [InlineData(ClassicIds.FelVid, ClassicIds.FelPid, ClassicUsbRole.FelOrClovershell)]
    [InlineData(ClassicIds.RndisVid, ClassicIds.RndisPid, ClassicUsbRole.HakchiRndisGadget)]
    [InlineData(0x1234, 0x5678, ClassicUsbRole.Unknown)]
    public void Classify_MapsTheKnownClassicIdentities(int vid, int pid, ClassicUsbRole role)
    {
        Assert.Equal(role, ClassicIds.Classify(vid, pid));
    }

    [Fact]
    public void UsbDeviceInfo_FormatsTheIdAndTreatsUnknownAsNotClassic()
    {
        var fel = new UsbDeviceInfo(ClassicIds.FelVid, ClassicIds.FelPid, null, null, ClassicUsbRole.FelOrClovershell);
        var other = new UsbDeviceInfo(0x1234, 0x5678, null, null, ClassicUsbRole.Unknown);

        Assert.Equal("1F3A:EFE8", fel.Id);
        Assert.True(fel.IsClassicFamily);
        Assert.False(other.IsClassicFamily);
        Assert.Contains("1F3A:EFE8", fel.ToString());
    }
}
