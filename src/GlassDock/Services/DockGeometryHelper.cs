using GlassDock.Models;

namespace GlassDock.Services;

public readonly record struct MonitorBoundsPx(
    int Index,
    int Left,
    int Top,
    int Right,
    int Bottom,
    double DpiScaleX,
    double DpiScaleY,
    int WorkLeft,
    int WorkTop,
    int WorkRight,
    int WorkBottom)
{
    public MonitorBoundsPx(int index, int left, int top, int right, int bottom, double dpiScaleX, double dpiScaleY)
        : this(index, left, top, right, bottom, dpiScaleX, dpiScaleY, left, top, right, bottom)
    {
    }

    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public int WorkWidth => WorkRight - WorkLeft;
    public int WorkHeight => WorkBottom - WorkTop;

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    /// <summary>
    /// Detects which edge (if any) is occupied by the Windows native taskbar on this monitor
    /// by comparing full monitor Bounds against WorkingArea.
    /// Returns null if the taskbar is hidden or auto-hidden on this monitor.
    /// </summary>
    public DockPosition? DetectNativeTaskbarEdge()
    {
        int insetBottom = Bottom - WorkBottom;
        int insetTop = WorkTop - Top;
        int insetLeft = WorkLeft - Left;
        int insetRight = Right - WorkRight;

        int maxInset = Math.Max(Math.Max(insetBottom, insetTop), Math.Max(insetLeft, insetRight));
        if (maxInset < 8)
            return null;

        if (insetBottom == maxInset) return DockPosition.Bottom;
        if (insetTop == maxInset) return DockPosition.Top;
        if (insetLeft == maxInset) return DockPosition.Left;
        return DockPosition.Right;
    }

    /// <summary>
    /// Returns the effective placement rectangle: WorkingArea when avoiding native taskbar,
    /// or full monitor Bounds when taskbar avoidance is disabled.
    /// </summary>
    public (int Left, int Top, int Right, int Bottom) GetEffectiveArea(bool avoidNativeTaskbar)
    {
        if (avoidNativeTaskbar && WorkWidth > 100 && WorkHeight > 100)
            return (WorkLeft, WorkTop, WorkRight, WorkBottom);
        return (Left, Top, Right, Bottom);
    }
}

public readonly record struct AdaptiveEdgeHit(int MonitorIndex, DockPosition Edge, double NormalizedAnchorRatio);

/// <summary>
/// Pure geometry calculations for multi-monitor dock positioning, DPI conversion,
/// native Windows taskbar avoidance (Top/Bottom/Left/Right), fixed-edge hover hits,
/// and adaptive cursor-following edge detection.
/// </summary>
public static class DockGeometryHelper
{
    /// <summary>
    /// Checks if the cursor (physical pixels) hits a specific monitor's physical edge strip.
    /// </summary>
    public static bool IsCursorOnEdge(
        int cursorX,
        int cursorY,
        MonitorBoundsPx monitor,
        DockPosition edge,
        int thicknessPx)
    {
        if (!monitor.Contains(cursorX, cursorY))
            return false;

        int strip = Math.Max(1, thicknessPx);
        return edge switch
        {
            DockPosition.Top => cursorY <= monitor.Top + strip,
            DockPosition.Bottom => cursorY >= monitor.Bottom - strip,
            DockPosition.Left => cursorX <= monitor.Left + strip,
            DockPosition.Right => cursorX >= monitor.Right - strip,
            _ => false
        };
    }

    /// <summary>
    /// Detects if the cursor is touching ANY of the four edges (Top, Bottom, Left, Right)
    /// of whichever monitor currently contains the cursor. Used for Adaptive Edge Summon.
    /// </summary>
    public static AdaptiveEdgeHit? DetectAnyEdgeHit(
        int cursorX,
        int cursorY,
        IReadOnlyList<MonitorBoundsPx> monitors,
        int thicknessPx)
    {
        if (monitors.Count == 0)
            return null;

        MonitorBoundsPx? current = null;
        foreach (var m in monitors)
        {
            if (m.Contains(cursorX, cursorY))
            {
                current = m;
                break;
            }
        }

        if (current is null)
            return null;

        var mon = current.Value;
        int strip = Math.Max(1, thicknessPx);

        int distTop = cursorY - mon.Top;
        int distBottom = (mon.Bottom - 1) - cursorY;
        int distLeft = cursorX - mon.Left;
        int distRight = (mon.Right - 1) - cursorX;

        int bestDist = int.MaxValue;
        DockPosition? bestEdge = null;

        if (distBottom <= strip && distBottom < bestDist)
        {
            bestDist = distBottom;
            bestEdge = DockPosition.Bottom;
        }
        if (distTop <= strip && distTop < bestDist)
        {
            bestDist = distTop;
            bestEdge = DockPosition.Top;
        }
        if (distLeft <= strip && distLeft < bestDist)
        {
            bestDist = distLeft;
            bestEdge = DockPosition.Left;
        }
        if (distRight <= strip && distRight < bestDist)
        {
            bestEdge = DockPosition.Right;
        }

        if (bestEdge is null)
            return null;

        double anchor = bestEdge.Value is DockPosition.Top or DockPosition.Bottom
            ? Math.Clamp((double)(cursorX - mon.Left) / Math.Max(1, mon.Width), 0.0, 1.0)
            : Math.Clamp((double)(cursorY - mon.Top) / Math.Max(1, mon.Height), 0.0, 1.0);

        return new AdaptiveEdgeHit(mon.Index, bestEdge.Value, anchor);
    }

    /// <summary>
    /// Determines the nearest edge to the cursor on the cursor's current monitor (useful for active hotkey adaptive summon).
    /// </summary>
    public static AdaptiveEdgeHit DetectNearestEdge(
        int cursorX,
        int cursorY,
        IReadOnlyList<MonitorBoundsPx> monitors,
        DockPosition fallbackEdge)
    {
        if (monitors.Count == 0)
            return new AdaptiveEdgeHit(0, fallbackEdge, 0.5);

        var mon = monitors.FirstOrDefault(m => m.Contains(cursorX, cursorY));
        if (mon.Width <= 0)
            mon = monitors[0];

        double normX = Math.Clamp((double)(cursorX - mon.Left) / Math.Max(1, mon.Width), 0.0, 1.0);
        double normY = Math.Clamp((double)(cursorY - mon.Top) / Math.Max(1, mon.Height), 0.0, 1.0);

        double dTop = normY;
        double dBottom = 1.0 - normY;
        double dLeft = normX;
        double dRight = 1.0 - normX;

        double min = Math.Min(Math.Min(dTop, dBottom), Math.Min(dLeft, dRight));
        DockPosition edge;
        double anchor;

        if (Math.Abs(min - dBottom) < 1e-6)
        {
            edge = DockPosition.Bottom;
            anchor = normX;
        }
        else if (Math.Abs(min - dTop) < 1e-6)
        {
            edge = DockPosition.Top;
            anchor = normX;
        }
        else if (Math.Abs(min - dLeft) < 1e-6)
        {
            edge = DockPosition.Left;
            anchor = normY;
        }
        else
        {
            edge = DockPosition.Right;
            anchor = normY;
        }

        return new AdaptiveEdgeHit(mon.Index, edge, anchor);
    }

    /// <summary>
    /// Computes WPF DIP (Left, Top) for a dock window clamped strictly inside the effective area
    /// (automatically avoiding Windows native taskbar on Top/Bottom/Left/Right when enabled).
    /// </summary>
    public static (double LeftDip, double TopDip) CalculateDockPositionDip(
        MonitorBoundsPx monitor,
        DockPosition position,
        double dockWidthDip,
        double dockHeightDip,
        double edgeOffsetDip,
        double alignmentRatio = 0.5,
        double marginClampDip = 8.0,
        bool avoidNativeTaskbar = true,
        double taskbarExtraGapDip = 0.0)
    {
        double scaleX = monitor.DpiScaleX > 0 ? monitor.DpiScaleX : 1.0;
        double scaleY = monitor.DpiScaleY > 0 ? monitor.DpiScaleY : 1.0;

        var (aLeft, aTop, aRight, aBottom) = monitor.GetEffectiveArea(avoidNativeTaskbar);
        double areaLeft = aLeft / scaleX;
        double areaTop = aTop / scaleY;
        double areaWidth = (aRight - aLeft) / scaleX;
        double areaHeight = (aBottom - aTop) / scaleY;

        bool sharesTaskbarEdge = avoidNativeTaskbar && monitor.DetectNativeTaskbarEdge() == position;
        double effectiveOffset = edgeOffsetDip + (sharesTaskbarEdge ? Math.Max(0, taskbarExtraGapDip) : 0);

        double ratio = Math.Clamp(alignmentRatio, 0.0, 1.0);
        double left;
        double top;

        switch (position)
        {
            case DockPosition.Top:
                left = areaLeft + (areaWidth * ratio) - (dockWidthDip / 2.0);
                top = areaTop + effectiveOffset;
                left = ClampWithin(left, areaLeft + marginClampDip, areaLeft + areaWidth - dockWidthDip - marginClampDip);
                break;

            case DockPosition.Left:
                left = areaLeft + effectiveOffset;
                top = areaTop + (areaHeight * ratio) - (dockHeightDip / 2.0);
                top = ClampWithin(top, areaTop + marginClampDip, areaTop + areaHeight - dockHeightDip - marginClampDip);
                break;

            case DockPosition.Right:
                left = areaLeft + areaWidth - dockWidthDip - effectiveOffset;
                top = areaTop + (areaHeight * ratio) - (dockHeightDip / 2.0);
                top = ClampWithin(top, areaTop + marginClampDip, areaTop + areaHeight - dockHeightDip - marginClampDip);
                break;

            case DockPosition.Bottom:
            default:
                left = areaLeft + (areaWidth * ratio) - (dockWidthDip / 2.0);
                top = areaTop + areaHeight - dockHeightDip - effectiveOffset;
                left = ClampWithin(left, areaLeft + marginClampDip, areaLeft + areaWidth - dockWidthDip - marginClampDip);
                break;
        }

        return (left, top);
    }

    /// <summary>
    /// Computes exact physical pixel (Left, Top) inside the effective area (WorkingArea when avoiding
    /// Windows native taskbar on any edge Top/Bottom/Left/Right, or full Bounds when disabled).
    /// Immune to mixed-DPI multi-monitor drift.
    /// </summary>
    public static (int LeftPx, int TopPx) CalculateDockPositionPx(
        MonitorBoundsPx monitor,
        DockPosition position,
        int dockWidthPx,
        int dockHeightPx,
        int edgeOffsetPx,
        double alignmentRatio = 0.5,
        int marginClampPx = 8,
        bool avoidNativeTaskbar = true,
        int taskbarExtraGapPx = 0)
    {
        var (areaLeft, areaTop, areaRight, areaBottom) = monitor.GetEffectiveArea(avoidNativeTaskbar);
        int areaWidth = areaRight - areaLeft;
        int areaHeight = areaBottom - areaTop;

        bool sharesTaskbarEdge = avoidNativeTaskbar && monitor.DetectNativeTaskbarEdge() == position;
        int effectiveOffset = edgeOffsetPx + (sharesTaskbarEdge ? Math.Max(0, taskbarExtraGapPx) : 0);

        double ratio = Math.Clamp(alignmentRatio, 0.0, 1.0);
        int left;
        int top;

        switch (position)
        {
            case DockPosition.Top:
                left = areaLeft + (int)Math.Round(areaWidth * ratio - dockWidthPx / 2.0);
                top = areaTop + effectiveOffset;
                left = ClampWithinInt(left, areaLeft + marginClampPx, areaRight - dockWidthPx - marginClampPx);
                break;

            case DockPosition.Left:
                left = areaLeft + effectiveOffset;
                top = areaTop + (int)Math.Round(areaHeight * ratio - dockHeightPx / 2.0);
                top = ClampWithinInt(top, areaTop + marginClampPx, areaBottom - dockHeightPx - marginClampPx);
                break;

            case DockPosition.Right:
                left = areaRight - dockWidthPx - effectiveOffset;
                top = areaTop + (int)Math.Round(areaHeight * ratio - dockHeightPx / 2.0);
                top = ClampWithinInt(top, areaTop + marginClampPx, areaBottom - dockHeightPx - marginClampPx);
                break;

            case DockPosition.Bottom:
            default:
                left = areaLeft + (int)Math.Round(areaWidth * ratio - dockWidthPx / 2.0);
                top = areaBottom - dockHeightPx - effectiveOffset;
                left = ClampWithinInt(left, areaLeft + marginClampPx, areaRight - dockWidthPx - marginClampPx);
                break;
        }

        return (left, top);
    }

    private static int ClampWithinInt(int value, int min, int max)
    {
        if (max < min)
            return min;
        return Math.Clamp(value, min, max);
    }

    private static double ClampWithin(double value, double min, double max)
    {
        if (max < min)
            return min;
        return Math.Clamp(value, min, max);
    }
}
