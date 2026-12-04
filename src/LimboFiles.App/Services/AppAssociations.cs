using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LimboFiles.App.Services;

public sealed record InstalledApp(string Name, string ExePath, bool IsDefault, bool IsRecommended)
{
    public ImageSource? Icon { get; init; }
    public string Detail => IsDefault ? "Windows default" : IsRecommended ? "Recommended" : Path.GetFileName(ExePath);

    /// <summary>What screen readers announce for the list item.</summary>
    public override string ToString() => $"{Name}, {Detail}";
}

/// <summary>
/// Which installed programs can open a file type — the same list Windows' own "Open with" uses —
/// plus the default app, Windows' "Choose another app" dialog and launching with a real file path.
/// </summary>
public static class AppAssociations
{
    public static IReadOnlyList<InstalledApp> ForExtension(string extension)
    {
        var dotted = "." + extension.TrimStart('.');
        var apps = new List<InstalledApp>();
        var (defaultExe, defaultName) = DefaultApp(extension);
        if (defaultExe is not null) apps.Add(Create(defaultName ?? Path.GetFileNameWithoutExtension(defaultExe), defaultExe, true, true));

        try
        {
            if (SHAssocEnumHandlers(dotted, AssocFilter.None, out var handlers) == 0 && handlers is not null)
            {
                var one = new IAssocHandler[1];
                while (handlers.Next(1, one, out var fetched) == 0 && fetched == 1)
                {
                    var handler = one[0];
                    try
                    {
                        if (handler.GetName(out var path) != 0 || string.IsNullOrWhiteSpace(path)) continue;
                        // Store apps have no .exe path; they stay reachable through "Choose another app".
                        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) continue;
                        if (apps.Any(a => string.Equals(a.ExePath, path, StringComparison.OrdinalIgnoreCase))) continue;
                        var name = handler.GetUIName(out var ui) == 0 && !string.IsNullOrWhiteSpace(ui) ? ui : Path.GetFileNameWithoutExtension(path);
                        apps.Add(Create(name, path, false, handler.IsRecommended() == 0));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(handler);
                    }
                }
                Marshal.ReleaseComObject(handlers);
            }
        }
        catch
        {
            // An unusual shell extension must never break the dialog; the default app and Browse still work.
        }

        return apps.OrderByDescending(a => a.IsDefault).ThenByDescending(a => a.IsRecommended).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static InstalledApp FromExe(string exePath) =>
        Create(FileVersionInfo.GetVersionInfo(exePath).FileDescription is { Length: > 0 } d ? d : Path.GetFileNameWithoutExtension(exePath), exePath, false, false);

    public static (string? Exe, string? Name) DefaultApp(string extension)
    {
        var dotted = "." + extension.TrimStart('.');
        var exe = AssocQuery(dotted, AssocStr.Executable);
        if (exe is null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe)) return (null, null);
        // With no real default, Windows reports its own "Pick an application" window (OpenWith.exe): that's not an app.
        if (string.Equals(Path.GetFileName(exe), "OpenWith.exe", StringComparison.OrdinalIgnoreCase)) return (null, null);
        return (exe, AssocQuery(dotted, AssocStr.FriendlyAppName));
    }

    /// <summary>Starts the program with the file path as its argument. Returns the process id when Windows gives one.</summary>
    public static int? Launch(string exePath, string filePath)
    {
        var info = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(filePath) ?? "",
        };
        // Blender imports 3D formats instead of opening them, so it gets a small import script (see BlenderImport).
        foreach (var argument in BlenderImport.Applies(exePath, filePath) ? BlenderImport.Arguments(filePath) : [filePath])
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info);
        return process?.Id;
    }

    /// <summary>Windows' own "How do you want to open this file?" dialog; it opens the file itself. False if cancelled.</summary>
    public static bool ShowWindowsOpenWith(string filePath, Window? owner)
    {
        var info = new OpenAsInfo
        {
            File = filePath,
            Flags = OpenAsFlags.Exec | OpenAsFlags.AllowRegistration | OpenAsFlags.HideRegistration,
        };
        var hwnd = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
        return SHOpenWithDialog(hwnd, ref info) == 0;
    }

    /// <summary>True while the process that was started for a session is still running.</summary>
    public static bool IsRunning(int processId, DateTime startedUtc)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            // Guard against a different program that happened to get the same id later.
            return !process.HasExited && process.StartTime.ToUniversalTime() <= startedUtc.AddMinutes(1);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static InstalledApp Create(string name, string exe, bool isDefault, bool recommended) =>
        new(name, exe, isDefault, recommended) { Icon = IconOf(exe) };

    private static ImageSource? IconOf(string exe)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
            if (icon is null) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static string? AssocQuery(string extension, AssocStr what)
    {
        uint size = 1024;
        var buffer = new StringBuilder((int)size);
        return AssocQueryString(AssocF.None, what, extension, null, buffer, ref size) == 0 ? buffer.ToString() : null;
    }

    // ---------------- Windows shell interop ----------------

    private enum AssocFilter { None = 0, Recommended = 1 }
    private enum AssocF : uint { None = 0 }
    private enum AssocStr { Executable = 2, FriendlyAppName = 4 }

    [Flags]
    private enum OpenAsFlags : uint { AllowRegistration = 0x1, Exec = 0x4, HideRegistration = 0x20 }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string File;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Class;
        public OpenAsFlags Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHAssocEnumHandlers(string pszExtra, AssocFilter afFilter, out IEnumAssocHandlers? ppEnumHandler);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHOpenWithDialog(IntPtr hwndParent, ref OpenAsInfo poainfo);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(AssocF flags, AssocStr str, string pszAssoc, string? pszExtra, StringBuilder pszOut, ref uint pcchOut);

    [ComImport, Guid("973810ae-9599-4b88-9e4d-6ee98c9552da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumAssocHandlers
    {
        [PreserveSig]
        int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IAssocHandler[] rgelt, out uint pceltFetched);
    }

    [ComImport, Guid("F04061AC-1659-4a3f-A954-775AA57FC083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAssocHandler
    {
        [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
        [PreserveSig] int GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
        [PreserveSig] int GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] out string ppszPath, out int pIndex);
        [PreserveSig] int IsRecommended();
        [PreserveSig] int MakeDefault([MarshalAs(UnmanagedType.LPWStr)] string pszDescription);
        [PreserveSig] int Invoke(IntPtr pdo);
        [PreserveSig] int CreateInvoker(IntPtr pdo, out IntPtr ppInvoker);
    }
}
