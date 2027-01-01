using System.Runtime.InteropServices;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Healing helper that restores any open desktop windows into Windows Shell ITaskbarList (AddTab)
/// so Alt+Tab and Win+Tab always list every open window cleanly.
/// Note: Hiding native taskbar app buttons is now performed purely via visual taskbar region clipping
/// in NativeTrayControlService so ITaskbarList.DeleteTab is NEVER called and Alt+Tab is NEVER disrupted.
/// </summary>
public sealed class NativeTaskbarAppsService : IDisposable
{
    public void HealAllOpenWindowTabs(IReadOnlyList<RunningAppWindowInfo> openWindows)
    {
        if (openWindows.Count == 0) return;

        ITaskbarList? taskbarList = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"));
            if (type is null) return;
            taskbarList = (ITaskbarList?)Activator.CreateInstance(type);
            if (taskbarList is null) return;
            taskbarList.HrInit();

            foreach (var w in openWindows)
            {
                if (w.Handle != IntPtr.Zero && Win32Interop.IsWindow(w.Handle) && Win32Interop.IsWindowVisible(w.Handle))
                {
                    taskbarList.AddTab(w.Handle);
                }
            }
        }
        catch { }
        finally
        {
            if (taskbarList is not null && Marshal.IsComObject(taskbarList))
                Marshal.ReleaseComObject(taskbarList);
        }
    }

    public void RestoreAllTabs()
    {
        // Visual clipping is restored by NativeTrayControlService.RestoreNativeTray();
        // nothing was removed from ITaskbarList.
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
    }
}
