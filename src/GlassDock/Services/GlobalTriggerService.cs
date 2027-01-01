using System.Diagnostics;
using System.Runtime.InteropServices;
using GlassDock.Models;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Manages Windows global keyboard and mouse triggers for active dock summoning
/// AND optional dedicated Always-Show (persistent display) hotkey toggling.
/// Automatically unhooks all listeners in Game Mode so games incur zero overhead.
/// </summary>
public sealed class GlobalTriggerService : IDisposable
{
    private readonly TriggerEvaluator _summonEvaluator = new();
    private readonly TriggerEvaluator _alwaysShowEvaluator = new();
    private readonly TriggerEvaluator _presetSwitchEvaluator = new();
    private readonly TriggerEvaluator _quickSearchEvaluator = new();
    private readonly Win32Interop.LowLevelProc _keyboardProc;
    private readonly Win32Interop.LowLevelProc _mouseProc;

    private IntPtr _keyboardHookHandle = IntPtr.Zero;
    private IntPtr _mouseHookHandle = IntPtr.Zero;
    private bool _disposed;
    private bool _suspendedForCapture;

    public event Action? TriggerActivated;
    public event Action? AlwaysShowTriggerActivated;
    public event Action? PresetSwitchTriggerActivated;
    public event Action? QuickSearchTriggerActivated;

    public GlobalTriggerService()
    {
        _keyboardProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;
    }

    public bool IsKeyboardHookActive => _keyboardHookHandle != IntPtr.Zero;
    public bool IsMouseHookActive => _mouseHookHandle != IntPtr.Zero;

    public void SuspendForCapture(bool suspend)
    {
        _suspendedForCapture = suspend;
        _summonEvaluator.Reset();
        _alwaysShowEvaluator.Reset();
        _presetSwitchEvaluator.Reset();
        _quickSearchEvaluator.Reset();
    }

    public void ApplySettings(AppSettings settings)
    {
        _summonEvaluator.UpdateConfig(settings.Trigger);
        _alwaysShowEvaluator.UpdateConfig(settings.AlwaysShowTrigger);
        _presetSwitchEvaluator.UpdateConfig(settings.PresetSwitchTrigger);
        _quickSearchEvaluator.UpdateConfig(settings.QuickSearchTrigger);

        if (settings.Mode == AppMode.Game)
        {
            _summonEvaluator.IsEnabled = false;
            _alwaysShowEvaluator.IsEnabled = false;
            _presetSwitchEvaluator.IsEnabled = false;
            _quickSearchEvaluator.IsEnabled = false;
            UninstallAllHooks();
            return;
        }

        bool listenSummon =
            settings.SummonMode == SummonMode.ActiveTrigger ||
            settings.SummonMode == SummonMode.Both ||
            (settings.PersistOnActiveSummon && settings.SummonMode == SummonMode.AlwaysVisible);

        bool listenAlwaysShow = settings.EnableAlwaysShowTrigger;
        bool listenPresetSwitch = settings.IsPresetSwitchHotkeyEnabled() && settings.GlobalItemSets.Count > 1;
        bool listenQuickSearch = settings.EnableQuickSearchTrigger;

        _summonEvaluator.IsEnabled = listenSummon;
        _alwaysShowEvaluator.IsEnabled = listenAlwaysShow;
        _presetSwitchEvaluator.IsEnabled = listenPresetSwitch;
        _quickSearchEvaluator.IsEnabled = listenQuickSearch;

        if (!listenSummon && !listenAlwaysShow && !listenPresetSwitch && !listenQuickSearch)
        {
            UninstallAllHooks();
            return;
        }

        bool needKeyboard =
            (listenSummon && settings.Trigger.TriggerType != ActiveTriggerType.MouseMultiClick) ||
            (listenAlwaysShow && settings.AlwaysShowTrigger.TriggerType != ActiveTriggerType.MouseMultiClick) ||
            (listenPresetSwitch && settings.PresetSwitchTrigger.TriggerType != ActiveTriggerType.MouseMultiClick) ||
            (listenQuickSearch && settings.QuickSearchTrigger.TriggerType != ActiveTriggerType.MouseMultiClick);

        bool needMouse =
            (listenSummon && settings.Trigger.TriggerType == ActiveTriggerType.MouseMultiClick) ||
            (listenAlwaysShow && settings.AlwaysShowTrigger.TriggerType == ActiveTriggerType.MouseMultiClick) ||
            (listenPresetSwitch && settings.PresetSwitchTrigger.TriggerType == ActiveTriggerType.MouseMultiClick) ||
            (listenQuickSearch && settings.QuickSearchTrigger.TriggerType == ActiveTriggerType.MouseMultiClick);

        if (needKeyboard)
            EnsureKeyboardHook();
        else
            UninstallKeyboardHook();

        if (needMouse)
            EnsureMouseHook();
        else
            UninstallMouseHook();
    }

    private void EnsureKeyboardHook()
    {
        if (_keyboardHookHandle != IntPtr.Zero) return;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr moduleHandle = Win32Interop.GetModuleHandle(curModule?.ModuleName);
        _keyboardHookHandle = Win32Interop.SetWindowsHookEx(
            Win32Interop.WH_KEYBOARD_LL,
            _keyboardProc,
            moduleHandle,
            0);
    }

    private void EnsureMouseHook()
    {
        if (_mouseHookHandle != IntPtr.Zero) return;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr moduleHandle = Win32Interop.GetModuleHandle(curModule?.ModuleName);
        _mouseHookHandle = Win32Interop.SetWindowsHookEx(
            Win32Interop.WH_MOUSE_LL,
            _mouseProc,
            moduleHandle,
            0);
    }

    private void UninstallKeyboardHook()
    {
        if (_keyboardHookHandle != IntPtr.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_keyboardHookHandle);
            _keyboardHookHandle = IntPtr.Zero;
        }
    }

    private void UninstallMouseHook()
    {
        if (_mouseHookHandle != IntPtr.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_mouseHookHandle);
            _mouseHookHandle = IntPtr.Zero;
        }
    }

    private void UninstallAllHooks()
    {
        UninstallKeyboardHook();
        UninstallMouseHook();
        _summonEvaluator.Reset();
        _alwaysShowEvaluator.Reset();
        _presetSwitchEvaluator.Reset();
        _quickSearchEvaluator.Reset();
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && !_suspendedForCapture && (_summonEvaluator.IsEnabled || _alwaysShowEvaluator.IsEnabled || _presetSwitchEvaluator.IsEnabled || _quickSearchEvaluator.IsEnabled))
            {
                int msg = wParam.ToInt32();
                bool isDown = msg is Win32Interop.WM_KEYDOWN or Win32Interop.WM_SYSKEYDOWN;
                bool isUp = msg is Win32Interop.WM_KEYUP or Win32Interop.WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    var info = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);
                    int vk = unchecked((int)info.vkCode);

                    bool ctrlDown = IsKeyDown(0x11) || IsKeyDown(0xA2) || IsKeyDown(0xA3);
                    bool altDown = IsKeyDown(0x12) || IsKeyDown(0xA4) || IsKeyDown(0xA5);
                    bool shiftDown = IsKeyDown(0x10) || IsKeyDown(0xA0) || IsKeyDown(0xA1);
                    bool winDown = IsKeyDown(0x5B) || IsKeyDown(0x5C);

                    if (vk is 0x11 or 0xA2 or 0xA3) ctrlDown = false;
                    if (vk is 0x12 or 0xA4 or 0xA5) altDown = false;
                    if (vk is 0x10 or 0xA0 or 0xA1) shiftDown = false;
                    if (vk is 0x5B or 0x5C) winDown = false;

                    long nowMs = Environment.TickCount64;

                    bool quickSearchFired = _quickSearchEvaluator.IsEnabled &&
                        _quickSearchEvaluator.ProcessKeyEvent(vk, isDown, ctrlDown, altDown, shiftDown, winDown, nowMs);
                    if (quickSearchFired)
                    {
                        QuickSearchTriggerActivated?.Invoke();
                    }

                    bool presetFired = _presetSwitchEvaluator.IsEnabled &&
                        _presetSwitchEvaluator.ProcessKeyEvent(vk, isDown, ctrlDown, altDown, shiftDown, winDown, nowMs);
                    if (presetFired && !quickSearchFired)
                    {
                        PresetSwitchTriggerActivated?.Invoke();
                    }

                    bool alwaysFired = _alwaysShowEvaluator.IsEnabled &&
                        _alwaysShowEvaluator.ProcessKeyEvent(vk, isDown, ctrlDown, altDown, shiftDown, winDown, nowMs);
                    if (alwaysFired && !presetFired && !quickSearchFired)
                    {
                        AlwaysShowTriggerActivated?.Invoke();
                    }

                    bool summonFired = _summonEvaluator.IsEnabled &&
                        _summonEvaluator.ProcessKeyEvent(vk, isDown, ctrlDown, altDown, shiftDown, winDown, nowMs);
                    if (summonFired && !alwaysFired && !presetFired && !quickSearchFired)
                    {
                        TriggerActivated?.Invoke();
                    }
                }
            }
        }
        catch
        {
            // Never let managed exceptions escape a native Win32 hook callback.
        }

        return Win32Interop.CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && !_suspendedForCapture && (_summonEvaluator.IsEnabled || _alwaysShowEvaluator.IsEnabled || _presetSwitchEvaluator.IsEnabled || _quickSearchEvaluator.IsEnabled))
            {
                int msg = wParam.ToInt32();
                MouseTriggerButton? button = msg switch
                {
                    Win32Interop.WM_LBUTTONDOWN => MouseTriggerButton.Left,
                    Win32Interop.WM_RBUTTONDOWN => MouseTriggerButton.Right,
                    Win32Interop.WM_MBUTTONDOWN => MouseTriggerButton.Middle,
                    Win32Interop.WM_XBUTTONDOWN => ParseXButton(lParam),
                    _ => null
                };

                if (button.HasValue)
                {
                    long nowMs = Environment.TickCount64;

                    bool quickSearchFired = _quickSearchEvaluator.IsEnabled &&
                        _quickSearchEvaluator.ProcessMouseDown(button.Value, nowMs);
                    if (quickSearchFired)
                    {
                        QuickSearchTriggerActivated?.Invoke();
                    }

                    bool presetFired = _presetSwitchEvaluator.IsEnabled &&
                        _presetSwitchEvaluator.ProcessMouseDown(button.Value, nowMs);
                    if (presetFired && !quickSearchFired)
                    {
                        PresetSwitchTriggerActivated?.Invoke();
                    }

                    bool alwaysFired = _alwaysShowEvaluator.IsEnabled &&
                        _alwaysShowEvaluator.ProcessMouseDown(button.Value, nowMs);
                    if (alwaysFired && !presetFired && !quickSearchFired)
                    {
                        AlwaysShowTriggerActivated?.Invoke();
                    }

                    bool summonFired = _summonEvaluator.IsEnabled &&
                        _summonEvaluator.ProcessMouseDown(button.Value, nowMs);
                    if (summonFired && !alwaysFired && !presetFired && !quickSearchFired)
                    {
                        TriggerActivated?.Invoke();
                    }
                }
            }
        }
        catch
        {
            // Never let managed exceptions escape a native Win32 hook callback.
        }

        return Win32Interop.CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    private static MouseTriggerButton? ParseXButton(IntPtr lParam)
    {
        var info = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
        uint xButton = (info.mouseData >> 16) & 0xFFFF;
        return xButton switch
        {
            1 => MouseTriggerButton.XButton1,
            2 => MouseTriggerButton.XButton2,
            _ => null
        };
    }

    private static bool IsKeyDown(int vk) => (Win32Interop.GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UninstallAllHooks();
    }
}
