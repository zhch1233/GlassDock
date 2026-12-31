using GlassDock.Services;
using Xunit;

namespace GlassDock.Tests;

public sealed class StartupClassifierTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\Steam\\steam.exe\" -silent", @"C:\Program Files\Steam\steam.exe")]
    [InlineData("C:\\Program Files\\Discord\\Update.exe --processStart Discord.exe", @"C:\Program Files\Discord\Update.exe")]
    [InlineData("C:\\Tools\\MyApp.exe", @"C:\Tools\MyApp.exe")]
    [InlineData("\"D:\\Scripts\\boot.bat\" /quiet", @"D:\Scripts\boot.bat")]
    public void ExtractExecutablePath_ParsesQuotedAndUnquotedCommands(string rawCmd, string expected)
    {
        Assert.Equal(expected, StartupScannerService.ExtractExecutablePath(rawCmd));
    }

    [Fact]
    public void StartupApprovedBytes_AccuratelyDistinguishEnabledAndDisabled()
    {
        Assert.True(StartupScannerService.IsStartupApprovedEnabled([0x02, 0x00, 0x00, 0x00]));
        Assert.True(StartupScannerService.IsStartupApprovedEnabled([0x06, 0x00, 0x00, 0x00]));
        Assert.False(StartupScannerService.IsStartupApprovedEnabled([0x03, 0x00, 0x00, 0x00]));
        Assert.False(StartupScannerService.IsStartupApprovedEnabled([0x01, 0x00, 0x00, 0x00]));
        Assert.False(StartupScannerService.IsStartupApprovedEnabled([0x00, 0x00, 0x00, 0x00]));
        Assert.True(StartupScannerService.IsStartupApprovedEnabled(null));
    }

    [Fact]
    public void ClassifyIsSystemApp_SeparatesOsComponentsFromThirdPartyApps()
    {
        Assert.True(StartupScannerService.ClassifyIsSystemApp(
            "SecurityHealth",
            @"C:\Windows\System32\SecurityHealthSystray.exe",
            @"C:\Windows\System32\SecurityHealthSystray.exe",
            "Microsoft Corporation").IsSystem);

        Assert.True(StartupScannerService.ClassifyIsSystemApp(
            "MicrosoftEdgeAutoLaunch_ABC123",
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            "Microsoft Corporation").IsSystem);

        Assert.False(StartupScannerService.ClassifyIsSystemApp(
            "Steam",
            "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent",
            @"C:\Program Files (x86)\Steam\steam.exe",
            "Valve Corporation").IsSystem);

        Assert.False(StartupScannerService.ClassifyIsSystemApp(
            "WeChat",
            @"D:\Apps\WeChat\WeChat.exe",
            @"D:\Apps\WeChat\WeChat.exe",
            "Tencent").IsSystem);

        Assert.False(StartupScannerService.ClassifyIsSystemApp(
            "GlassDock",
            @"E:\GlassDock\GlassDock.exe",
            @"E:\GlassDock\GlassDock.exe",
            "GlassDock").IsSystem);
    }
}
