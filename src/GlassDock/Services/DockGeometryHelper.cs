using GlassDock.Models;

namespace GlassDock.Services;

public readonly record struct MonitorBoundsPx(int Index, int Left, int Top, int Right, int Bottom, double DpiScaleX, double DpiScaleY)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

public readonly record struct AdaptiveEdgeHit(int MonitorIndex, DockPosition Edge, double NormalizedAnchorRatio);

/// <summary>
/// Pure geometry calculations for multi-monitor dock positioning, DPI conversion,
/// fixed-edge hover hits, and adaptive cursor-following edge detection.
/// </summary>
public static class DockGeometryHelper
{
    /// <summary>
    /// Checks if the cursor (physical pixels) hits a specific monitor's edge strip.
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

        // Pick the closest edge within the trigger thickness (clean corner disambiguation)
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
    /// Computes WPF DIP (Left, Top) for a dock window clamped strictly inside the monitor bounds.
    /// </summary>
    public static (double LeftDip, double TopDip) CalculateDockPositionDip(
        MonitorBoundsPx monitor,
        DockPosition position,
        double dockWidthDip,
        double dockHeightDip,
        double edgeOffsetDip,
        double alignmentRatio = 0.5,
        double marginClampDip = 8.0)
    {
        double scaleX = monitor.DpiScaleX > 0 ? monitor.DpiScaleX : 1.0;
        double scaleY = monitor.DpiScaleY > 0 ? monitor.DpiScaleY : 1.0;

        double monLeft = monitor.Left / scaleX;
        double monTop = monitor.Top / scaleY;
        double monWidth = monitor.Width / scaleX;
        double monHeight = monitor.Height / scaleY;

        double ratio = Math.Clamp(alignmentRatio, 0.0, 1.0);

        double left;
        double top;

        switch (position)
        {
            case DockPosition.Top:
                left = monLeft + (monWidth * ratio) - (dockWidthDip / 2.0);
                top = monTop + edgeOffsetDip;
                left = ClampWithin(left, monLeft + marginClampDip, monLeft + monWidth - dockWidthDip - marginClampDip);
                break;

            case DockPosition.Left:
                left = monLeft + edgeOffsetDip;
                top = monTop + (monHeight * ratio) - (dockHeightDip / 2.0);
                top = ClampWithin(top, monTop + marginClampDip, monTop + monHeight - dockHeightDip - marginClampDip);
                break;

            case DockPosition.Right:
                left = monLeft + monWidth - dockWidthDip - edgeOffsetDip;
                top = monTop + (monHeight * ratio) - (dockHeightDip / 2.0);
                top = ClampWithin(top, monTop + marginClampDip, monTop + monHeight - dockHeightDip - marginClampDip);
                break;

            case DockPosition.Bottom:
            default:
                left = monLeft + (monWidth * ratio) - (dockWidthDip / 2.0);
                top = monTop + monHeight - dockHeightDip - edgeOffsetDip;
                left = ClampWithin(left, monLeft + marginClampDip, monLeft + monWidth - dockWidthDip - marginClampDip);
                break;
        }

        return (left, top);
    }

    /// <summary>
    /// Computes exact physical pixel (Left, Top) inside the target monitor bounds (immune to mixed-DPI drift).
    /// </summary>
    public static (int LeftPx, int TopPx) CalculateDockPositionPx(
        MonitorBoundsPx monitor,
        DockPosition position,
        int dockWidthPx,
        int dockHeightPx,
        int edgeOffsetPx,
        double alignmentRatio = 0.5,
        int marginClampPx = 8)
    {
        double ratio = Math.Clamp(alignmentRatio, 0.0, 1.0);
        int left;
        int top;

        switch (position)
        {
            case DockPosition.Top:
                left = monitor.Left + (int)Math.Round(monitor.Width * ratio - dockWidthPx / 2.0);
                top = monitor.Top + edgeOffsetPx;
                left = ClampWithinInt(left, monitor.Left + marginClampPx, monitor.Right - dockWidthPx - marginClampPx);
                break;

            case DockPosition.Left:
                left = monitor.Left + edgeOffsetPx;
                top = monitor.Top + (int)Math.Round(monitor.Height * ratio - dockHeightPx / 2.0);
                top = ClampWithinInt(top, monitor.Top + marginClampPx, monitor.Bottom - dockHeightPx - marginClampPx);
                break;

            case DockPosition.Right:
                left = monitor.Right - dockWidthPx - edgeOffsetPx;
                top = monitor.Top + (int)Math.Round(monitor.Height * ratio - dockHeightPx / 2.0);
                top = ClampWithinInt(top, monitor.Top + marginClampPx, monitor.Bottom - dockHeightPx - marginClampPx);
                break;

            case DockPosition.Bottom:
            default:
                left = monitor.Left + (int)Math.Round(monitor.Width * ratio - dockWidthPx / 2.0);
                top = monitor.Bottom - dockHeightPx - edgeOffsetPx;
                left = ClampWithinInt(left, monitor.Left + marginClampPx, monitor.Right - dockWidthPx - marginClampPx);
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
