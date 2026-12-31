using GlassDock.Models;
using GlassDock.Native;
using GlassDock.Services;
using Xunit;

namespace GlassDock.Tests;

public sealed class FullscreenDetectorTests
{
    private static readonly Win32Interop.RECT Monitor1080p = new() { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };

    [Fact]
    public void ClassifyWindow_DistinguishesNormal_Borderless_AndExclusiveFullscreen()
    {
        // Normal windowed app
        var normalRect = new Win32Interop.RECT { Left = 100, Top = 100, Right = 1200, Bottom = 800 };
        Assert.Equal(
            ForegroundWindowState.DesktopOrNormal,
            FullscreenDetector.ClassifyWindow(normalRect, Monitor1080p, Win32Interop.WS_CAPTION | Win32Interop.WS_THICKFRAME, false));

        // Borderless fullscreen popup covering full monitor
        Assert.Equal(
            ForegroundWindowState.BorderlessFullscreen,
            FullscreenDetector.ClassifyWindow(Monitor1080p, Monitor1080p, Win32Interop.WS_POPUP | Win32Interop.WS_VISIBLE, false));

        // Exclusive D3D fullscreen
        Assert.Equal(
            ForegroundWindowState.ExclusiveFullscreen,
            FullscreenDetector.ClassifyWindow(Monitor1080p, Monitor1080p, Win32Interop.WS_POPUP, isExclusiveD3D: true));
    }

    [Fact]
    public void GameMode_NeverAllowsDockToShowOrBeTopMost()
    {
        var settings = new AppSettings
        {
            Mode = AppMode.Game,
            AllowFloatAboveNonFullscreen = true,
            AllowFloatAboveBorderlessFullscreen = true
        };

        Assert.False(FullscreenDetector.CanShowDock(settings, ForegroundWindowState.DesktopOrNormal));
        Assert.False(FullscreenDetector.CanShowDock(settings, ForegroundWindowState.BorderlessFullscreen));
        Assert.False(FullscreenDetector.CanShowDock(settings, ForegroundWindowState.ExclusiveFullscreen));
        Assert.False(FullscreenDetector.ShouldUseTopMost(settings, ForegroundWindowState.DesktopOrNormal, wasExplicitlySummoned: true));
    }

    [Fact]
    public void WorkMode_AllowsBorderlessFullscreen_WhenConfigured_AndBlocksExclusive()
    {
        var settings = new AppSettings
        {
            Mode = AppMode.Work,
            AllowFloatAboveNonFullscreen = true,
            AllowFloatAboveBorderlessFullscreen = true
        };

        Assert.True(FullscreenDetector.CanShowDock(settings, ForegroundWindowState.DesktopOrNormal));
        Assert.True(FullscreenDetector.CanShowDock(settings, ForegroundWindowState.BorderlessFullscreen));
        Assert.True(FullscreenDetector.ShouldUseTopMost(settings, ForegroundWindowState.BorderlessFullscreen, false));
        Assert.False(FullscreenDetector.CanShowDock(settings, ForegroundWindowState.ExclusiveFullscreen));

        // Disable floating over non-fullscreen apps
        settings.AllowFloatAboveNonFullscreen = false;
        Assert.False(FullscreenDetector.CanShowDock(settings, ForegroundWindowState.BorderlessFullscreen));
        Assert.False(FullscreenDetector.ShouldUseTopMost(settings, ForegroundWindowState.DesktopOrNormal, wasExplicitlySummoned: false));
    }
}
