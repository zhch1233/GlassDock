using GlassDock.Models;
using GlassDock.Services;
using Xunit;

namespace GlassDock.Tests;

public sealed class DockGeometryTests
{
    private static readonly List<MonitorBoundsPx> DualMonitors =
    [
        new(0, 0, 0, 1920, 1080, 1.0, 1.0),
        new(1, 1920, 0, 3840, 1080, 1.0, 1.0)
    ];

    [Fact]
    public void DetectAnyEdgeHit_FindsAllFourEdgesAndSecondaryMonitor()
    {
        var top = DockGeometryHelper.DetectAnyEdgeHit(960, 2, DualMonitors, thicknessPx: 6);
        Assert.NotNull(top);
        Assert.Equal(0, top!.Value.MonitorIndex);
        Assert.Equal(DockPosition.Top, top.Value.Edge);
        Assert.InRange(top.Value.NormalizedAnchorRatio, 0.49, 0.51);

        var bottom = DockGeometryHelper.DetectAnyEdgeHit(480, 1078, DualMonitors, thicknessPx: 6);
        Assert.NotNull(bottom);
        Assert.Equal(DockPosition.Bottom, bottom!.Value.Edge);
        Assert.InRange(bottom.Value.NormalizedAnchorRatio, 0.24, 0.26);

        var left = DockGeometryHelper.DetectAnyEdgeHit(1, 540, DualMonitors, thicknessPx: 6);
        Assert.NotNull(left);
        Assert.Equal(DockPosition.Left, left!.Value.Edge);

        var rightSecondMon = DockGeometryHelper.DetectAnyEdgeHit(3838, 270, DualMonitors, thicknessPx: 6);
        Assert.NotNull(rightSecondMon);
        Assert.Equal(1, rightSecondMon!.Value.MonitorIndex);
        Assert.Equal(DockPosition.Right, rightSecondMon.Value.Edge);
        Assert.InRange(rightSecondMon.Value.NormalizedAnchorRatio, 0.24, 0.26);

        // Center of screen returns null
        Assert.Null(DockGeometryHelper.DetectAnyEdgeHit(960, 540, DualMonitors, thicknessPx: 6));
    }

    [Fact]
    public void CalculateDockPositionPx_ClampsInsideMonitorAtExtremeCursorPositions()
    {
        var mon = DualMonitors[0];

        // Cursor near far-left on Bottom edge should clamp nicely inside monitor left edge
        var (leftNearStart, topBottom) = DockGeometryHelper.CalculateDockPositionPx(
            mon, DockPosition.Bottom, dockWidthPx: 400, dockHeightPx: 80, edgeOffsetPx: 10, alignmentRatio: 0.01, marginClampPx: 8);
        Assert.Equal(8, leftNearStart);
        Assert.Equal(1080 - 80 - 10, topBottom);

        // Cursor near far-right on Top edge should clamp inside monitor right edge
        var (leftNearEnd, topTop) = DockGeometryHelper.CalculateDockPositionPx(
            mon, DockPosition.Top, dockWidthPx: 400, dockHeightPx: 80, edgeOffsetPx: 12, alignmentRatio: 0.99, marginClampPx: 8);
        Assert.Equal(1920 - 400 - 8, leftNearEnd);
        Assert.Equal(12, topTop);
    }

    [Fact]
    public void DetectNearestEdge_SelectsClosestEdgeForAdaptiveHotkeySummon()
    {
        var nearLeft = DockGeometryHelper.DetectNearestEdge(120, 540, DualMonitors, DockPosition.Bottom);
        Assert.Equal(DockPosition.Left, nearLeft.Edge);

        var nearTopRightMon = DockGeometryHelper.DetectNearestEdge(2880, 90, DualMonitors, DockPosition.Bottom);
        Assert.Equal(1, nearTopRightMon.MonitorIndex);
        Assert.Equal(DockPosition.Top, nearTopRightMon.Edge);
    }
}
