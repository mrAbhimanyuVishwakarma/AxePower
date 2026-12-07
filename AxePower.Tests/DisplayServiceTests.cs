using AxePower.Core.Services;
using Xunit;

namespace AxePower.Tests;

public class DisplayServiceTests
{
    [Theory]
    [InlineData(0xC7u, 1u, false, false)] // Windows 11 ACM / WCG on SDR panel (no HDR)
    [InlineData(0x00u, 0u, false, false)] // Plain SDR panel
    [InlineData(0x11u, 0u, false, true)]  // HDR supported, currently Off
    [InlineData(0xD3u, 1u, false, true)]  // HDR supported + WCG active, HDR Off
    [InlineData(0x33u, 2u, true, true)]   // HDR active
    public void ClassifyHdrFromInfo2_DistinguishesWcgFromHdr(
        uint value, uint activeColorMode, bool expectedOn, bool expectedSupported)
    {
        var (isOn, isSupported) = DisplayService.ClassifyHdrFromInfo2(value, activeColorMode);
        Assert.Equal(expectedOn, isOn);
        Assert.Equal(expectedSupported, isSupported);
    }

    [Theory]
    [InlineData(0x7u, false, false)] // Legacy query when wideColorEnforced (ACM on SDR) is set
    [InlineData(0x0u, false, false)] // SDR only
    [InlineData(0x1u, false, true)]  // HDR supported, currently Off
    [InlineData(0x3u, true, true)]   // HDR On
    public void ClassifyHdrFromInfo1_IgnoresWideColorEnforced(
        uint value, bool expectedOn, bool expectedSupported)
    {
        var (isOn, isSupported) = DisplayService.ClassifyHdrFromInfo1(value);
        Assert.Equal(expectedOn, isOn);
        Assert.Equal(expectedSupported, isSupported);
    }

    [Fact]
    public void LiveDisplayInfo_ReportsHonestHdrStatus_OnCurrentMachine()
    {
        var service = new DisplayService(new LogService());
        var info = service.GetDisplayInfo();
        Assert.Contains(info.HdrStatus, new[] { "On", "Off" });
    }
}
