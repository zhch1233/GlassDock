using System.Windows.Forms;
using System.Windows.Threading;
using GlassDock.Models;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Watches cursor proximity to screen edges for auto-summoning fixed docks or adaptive cursor-following docks.
/// Completely halted in Game Mode or when edge hover is disabled.
/// </summary>
public sealed class EdgeHoverService : IDisposable
{
    private readonly DispatcherTimer _pollTimer;
    private AppSettings _settings = new();

    private string? _pendingTargetKey;
    private string? _firedTargetKey;
    private long _pendingStartMs;
    private bool _disposed;

    /// <summary>
    /// Raised when cursor dwells on a configured dock's edge (passes DockInstanceConfig.Id).
    /// </summary>
    public event Action<string>? ConfiguredDockEdgeHovered;

    /// <summary>
    /// Raised when Adaptive Edge Summon is enabled and cursor dwells on any screen edge.
    /// </summary>
    public event Action<AdaptiveEdgeHit>? AdaptiveEdgeHovered;

    public EdgeHoverService()
    {
        _pollTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(35)
        };
        _pollTimer.Tick += OnPollTick;
    }

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        _pendingTargetKey = null;

        bool shouldPoll =
            settings.Mode == AppMode.Work &&
            (settings.SummonMode == SummonMode.EdgeHover || settings.SummonMode == SummonMode.Both);

        if (shouldPoll)
        {
            if (!_pollTimer.IsEnabled)
                _pollTimer.Start();
        }
        else
        {
            _pollTimer.Stop();
        }
    }

    public static List<MonitorBoundsPx> GetMonitors(double fallbackDpiX = 1.0, double fallbackDpiY = 1.0)
    {
        var screens = Screen.AllScreens;
        var list = new List<MonitorBoundsPx>(screens.Length);
        for (int i = 0; i < screens.Length; i++)
        {
            var b = screens[i].Bounds;
            var w = screens[i].WorkingArea;
            list.Add(new MonitorBoundsPx(
                i,
                b.Left, b.Top, b.Right, b.Bottom,
                fallbackDpiX, fallbackDpiY,
                w.Left, w.Top, w.Right, w.Bottom));
        }
        return list;
    }

    private void OnPollTick(object? sender, EventArgs e)
    {
        if (_settings.Mode == AppMode.Game)
        {
            _pollTimer.Stop();
            return;
        }

        if (!Win32Interop.GetCursorPos(out var pt))
            return;

        var monitors = GetMonitors();
        if (monitors.Count == 0)
            return;

        int thickness = Math.Max(2, _settings.EdgeTriggerThicknessPx);
        var activeDocks = _settings.GetEffectiveDocks();

        // 1. Check dedicated configured docks first (especially important in Multi-Dock mode!)
        DockInstanceConfig? matchedDock = null;
        foreach (var dock in activeDocks)
        {
            int monIdx = Math.Clamp(dock.MonitorIndex, 0, monitors.Count - 1);
            if (DockGeometryHelper.IsCursorOnEdge(pt.X, pt.Y, monitors[monIdx], dock.Position, thickness))
            {
                // If adaptive mode is ON and single-dock mode is active, let adaptive handler carry cursor anchor too!
                if (!_settings.EnableAdaptiveEdgeSummon || _settings.EnableMultiDock)
                {
                    matchedDock = dock;
                    break;
                }
            }
        }

        if (matchedDock is not null)
        {
            HandleDwell($"dock:{matchedDock.Id}", () => ConfiguredDockEdgeHovered?.Invoke(matchedDock.Id));
            return;
        }

        // 2. If Adaptive Edge Summon is ON, detect ANY edge (Top/Bottom/Left/Right) on ANY monitor!
        if (_settings.EnableAdaptiveEdgeSummon)
        {
            var hit = DockGeometryHelper.DetectAnyEdgeHit(pt.X, pt.Y, monitors, thickness);
            if (hit.HasValue)
            {
                var value = hit.Value;
                HandleDwell($"adaptive:{value.MonitorIndex}:{value.Edge}", () => AdaptiveEdgeHovered?.Invoke(value));
                return;
            }
        }

        // Cursor not on any active trigger edge
        _pendingTargetKey = null;
        _firedTargetKey = null;
    }

    private void HandleDwell(string key, Action onTriggered)
    {
        if (_firedTargetKey == key)
        {
            // Already triggered while cursor stayed on this edge strip; avoid spamming rebuilds every 35ms.
            return;
        }

        long now = Environment.TickCount64;
        if (_pendingTargetKey != key)
        {
            _pendingTargetKey = key;
            _pendingStartMs = now;
        }

        if (now - _pendingStartMs >= _settings.EdgeHoverDelayMs)
        {
            _firedTargetKey = key;
            onTriggered();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer.Stop();
        _pollTimer.Tick -= OnPollTick;
    }
}
