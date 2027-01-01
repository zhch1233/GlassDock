using System.Runtime.InteropServices;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Safely hides and restores open desktop application buttons from the Windows 10/11 native taskbar
/// using the official Windows Shell COM ITaskbarList interface (DeleteTab / AddTab).
/// Never modifies target window styles and always restores all hidden tabs on Dispose, Game Mode,
/// crash, or toggle OFF.
/// </summary>
public sealed class NativeTaskbarAppsService : IDisposable
{
    private readonly object _sync = new();
    private readonly HashSet<IntPtr> _hiddenTabHandles = [];
    private bool _disposed;

    public int HiddenTabCount
    {
        get { lock (_sync) return _hiddenTabHandles.Count; }
    }

    /// <summary>
    /// Synchronizes which open desktop application windows have their native Windows taskbar tabs hidden.
    /// </summary>
    public void SyncHiddenTabs(bool hideNativeTaskbarApps, IReadOnlyList<RunningAppWindowInfo> openWindows)
    {
        lock (_sync)
        {
            if (_disposed) return;

            if (!hideNativeTaskbarApps)
            {
                if (_hiddenTabHandles.Count > 0)
                {
                    RestoreAllTabsLocked();
                }
                return;
            }

            // Prune closed window handles first
            _hiddenTabHandles.RemoveWhere(h => h == IntPtr.Zero || !Win32Interop.IsWindow(h));

            var toHide = openWindows
                .Where(w => w.Handle != IntPtr.Zero && !_hiddenTabHandles.Contains(w.Handle))
                .Select(w => w.Handle)
                .ToList();

            if (toHide.Count == 0)
                return;

            WithTaskbarList(tb =>
            {
                foreach (IntPtr hwnd in toHide)
                {
                    if (Win32Interop.IsWindow(hwnd))
                    {
                        tb.DeleteTab(hwnd);
                        _hiddenTabHandles.Add(hwnd);
                    }
                }
            });
        }
    }

    public void RestoreAllTabs()
    {
        lock (_sync)
        {
            RestoreAllTabsLocked();
        }
    }

    private void RestoreAllTabsLocked()
    {
        if (_hiddenTabHandles.Count == 0)
            return;

        try
        {
            var handles = _hiddenTabHandles.ToList();
            WithTaskbarList(tb =>
            {
                foreach (IntPtr hwnd in handles)
                {
                    if (hwnd != IntPtr.Zero && Win32Interop.IsWindow(hwnd) && Win32Interop.IsWindowVisible(hwnd))
                    {
                        tb.AddTab(hwnd);
                    }
                }
            });
        }
        catch
        {
            // Never throw during cleanup/exit.
        }
        finally
        {
            _hiddenTabHandles.Clear();
        }
    }

    private static void WithTaskbarList(Action<ITaskbarList> action)
    {
        ITaskbarList? taskbarList = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"));
            if (type is null) return;
            taskbarList = (ITaskbarList?)Activator.CreateInstance(type);
            if (taskbarList is null) return;
            taskbarList.HrInit();
            action(taskbarList);
        }
        catch
        {
            // Ignore COM failures gracefully if Explorer is restarting.
        }
        finally
        {
            if (taskbarList is not null && Marshal.IsComObject(taskbarList))
                Marshal.ReleaseComObject(taskbarList);
        }
    }

    [ComImport]
    [Guid("56FDF342-FD6D-11d0-958A-006097C9A090")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            RestoreAllTabsLocked();
        }
    }
}
