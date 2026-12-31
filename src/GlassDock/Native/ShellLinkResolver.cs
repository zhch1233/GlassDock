using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GlassDock.Native;

public sealed record ResolvedShortcut(string TargetPath, string Arguments, string WorkingDirectory, string IconLocation);

/// <summary>
/// Resolves Windows .lnk shortcut files directly through native COM IShellLinkW without scripting dependencies.
/// </summary>
internal static class ShellLinkResolver
{
    private const uint SLGP_RAWPATH = 4;

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        int GetIDList(out IntPtr ppidl);
        int SetIDList(IntPtr pidl);
        int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        int GetHotkey(out short pwHotkey);
        int SetHotkey(short wHotkey);
        int GetShowCmd(out int piShowCmd);
        int SetShowCmd(int iShowCmd);
        int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        int Resolve(IntPtr hwnd, uint fFlags);
        int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        int GetClassID(out Guid pClassID);
        int IsDirty();
        int Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        int Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        int SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        int GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    public static ResolvedShortcut? Resolve(string lnkPath)
    {
        if (string.IsNullOrWhiteSpace(lnkPath) || !File.Exists(lnkPath))
            return null;

        if (!lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            return new ResolvedShortcut(lnkPath, string.Empty, string.Empty, string.Empty);

        object? comObj = null;
        try
        {
            comObj = new ShellLink();
            var link = (IShellLinkW)comObj;
            var file = (IPersistFile)comObj;

            int hr = file.Load(lnkPath, 0);
            if (hr != 0) return null;

            var pathSb = new StringBuilder(1024);
            var argsSb = new StringBuilder(1024);
            var dirSb = new StringBuilder(1024);
            var iconSb = new StringBuilder(1024);

            _ = link.GetPath(pathSb, pathSb.Capacity, IntPtr.Zero, SLGP_RAWPATH);
            _ = link.GetArguments(argsSb, argsSb.Capacity);
            _ = link.GetWorkingDirectory(dirSb, dirSb.Capacity);
            _ = link.GetIconLocation(iconSb, iconSb.Capacity, out _);

            var target = Environment.ExpandEnvironmentVariables(pathSb.ToString().Trim());
            if (string.IsNullOrWhiteSpace(target))
                return null;

            return new ResolvedShortcut(
                target,
                argsSb.ToString().Trim(),
                Environment.ExpandEnvironmentVariables(dirSb.ToString().Trim()),
                Environment.ExpandEnvironmentVariables(iconSb.ToString().Trim()));
        }
        catch
        {
            return null;
        }
        finally
        {
            if (comObj is not null && Marshal.IsComObject(comObj))
            {
                Marshal.ReleaseComObject(comObj);
            }
        }
    }
}
