using GlassDock.Models;

namespace GlassDock.Services;

/// <summary>
/// Pure, deterministic state machine evaluating single key, key combo, key double-tap,
/// and mouse multi-click triggers. Designed for zero false positives from key auto-repeat.
/// </summary>
public sealed class TriggerEvaluator
{
    private readonly HashSet<int> _pressedKeys = [];
    private long _lastTapTimestampMs = -1;
    private int _lastTapVk = -1;

    private readonly Queue<long> _mouseClickTimestamps = new();
    private MouseTriggerButton _lastMouseButton = MouseTriggerButton.Middle;

    public TriggerConfig Config { get; private set; } = new();
    public bool IsEnabled { get; set; } = true;

    public void UpdateConfig(TriggerConfig config)
    {
        Config = config.Clone();
        Config.Normalize();
        Reset();
    }

    public void Reset()
    {
        _pressedKeys.Clear();
        _lastTapTimestampMs = -1;
        _lastTapVk = -1;
        _mouseClickTimestamps.Clear();
    }

    /// <summary>
    /// Evaluates a keyboard event. Returns true if the configured trigger fired.
    /// </summary>
    public bool ProcessKeyEvent(
        int vkCode,
        bool isKeyDown,
        bool ctrlDown,
        bool altDown,
        bool shiftDown,
        bool winDown,
        long timestampMs)
    {
        if (!IsEnabled)
            return false;

        if (!isKeyDown)
        {
            _pressedKeys.Remove(vkCode);
            return false;
        }

        // Ignore OS key auto-repeat while key is held down
        if (!_pressedKeys.Add(vkCode))
            return false;

        switch (Config.TriggerType)
        {
            case ActiveTriggerType.SingleKey:
                return KeysMatch(vkCode, Config.VirtualKeyCode);

            case ActiveTriggerType.KeyCombo:
            {
                if (!KeysMatch(vkCode, Config.VirtualKeyCode))
                    return false;

                bool matchesModifiers =
                    ctrlDown == Config.RequireCtrl &&
                    altDown == Config.RequireAlt &&
                    shiftDown == Config.RequireShift &&
                    winDown == Config.RequireWin;

                return matchesModifiers;
            }

            case ActiveTriggerType.KeyDoubleTap:
            {
                if (!KeysMatch(vkCode, Config.VirtualKeyCode))
                {
                    // Pressing another key breaks a pending double-tap sequence
                    _lastTapTimestampMs = -1;
                    _lastTapVk = -1;
                    return false;
                }

                if (_lastTapVk == Config.VirtualKeyCode &&
                    _lastTapTimestampMs >= 0 &&
                    timestampMs >= _lastTapTimestampMs &&
                    (timestampMs - _lastTapTimestampMs) <= Config.DoubleTapIntervalMs)
                {
                    _lastTapTimestampMs = -1;
                    _lastTapVk = -1;
                    return true;
                }

                _lastTapTimestampMs = timestampMs;
                _lastTapVk = Config.VirtualKeyCode;
                return false;
            }

            default:
                return false;
        }
    }

    /// <summary>
    /// Evaluates a mouse button-down event. Returns true if the configured multi-click trigger fired.
    /// </summary>
    public bool ProcessMouseDown(MouseTriggerButton button, long timestampMs)
    {
        if (!IsEnabled || Config.TriggerType != ActiveTriggerType.MouseMultiClick)
            return false;

        if (button != Config.MouseButton)
        {
            _mouseClickTimestamps.Clear();
            return false;
        }

        if (_lastMouseButton != button)
        {
            _mouseClickTimestamps.Clear();
            _lastMouseButton = button;
        }

        while (_mouseClickTimestamps.Count > 0 &&
               (timestampMs - _mouseClickTimestamps.Peek()) > Config.MouseClickIntervalMs)
        {
            _mouseClickTimestamps.Dequeue();
        }

        _mouseClickTimestamps.Enqueue(timestampMs);

        if (_mouseClickTimestamps.Count >= Config.MouseClickCount)
        {
            _mouseClickTimestamps.Clear();
            return true;
        }

        return false;
    }

    internal static bool KeysMatch(int incomingVk, int configuredVk)
    {
        if (incomingVk == configuredVk)
            return true;

        // Allow generic Shift/Ctrl/Alt to match left or right variants if configured generically
        return configuredVk switch
        {
            0x10 => incomingVk is 0xA0 or 0xA1,
            0x11 => incomingVk is 0xA2 or 0xA3,
            0x12 => incomingVk is 0xA4 or 0xA5,
            _ => false
        };
    }
}
