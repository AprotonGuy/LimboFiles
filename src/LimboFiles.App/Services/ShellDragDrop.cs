using System.IO;
using System.Runtime.InteropServices;

namespace LimboFiles.App.Services;

/// <summary>
/// Drags files out exactly the way File Explorer does: with the Windows shell's own data object (file list,
/// shell item IDs, file names, …) and the shell's drag image. Apps such as Illustrator and Photoshop look at
/// these formats and at the offered effects to decide between opening a file and placing it as a picture —
/// a bare file list (what WPF offers by default) makes some of them place an image instead of opening the file.
/// Only Copy and Link are offered, so a drop can never move LIMBOFILES' working copy away.
/// </summary>
public static class ShellDragDrop
{
    private const uint DropEffectCopy = 1;
    private const uint DropEffectLink = 4;

    private static readonly Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly Guid IidDataObject = new("0000010e-0000-0000-C000-000000000046");
    private static readonly Guid BhidDataObject = new("B8C0BD9F-ED24-455c-83E6-D5390C4FE8C4");

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string pszPath, IntPtr pbc, [In] ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

    [DllImport("shell32.dll")]
    private static extern int SHDoDragDrop(IntPtr hwnd, IntPtr pdtobj, IntPtr pdsrc, uint dwEffect, out uint pdwEffect);

    /// <summary>The shell's data object for a file (caller releases it with <see cref="Marshal.Release"/>).</summary>
    public static IntPtr CreateDataObject(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("Nothing to drag.", path);
        var iidItem = IidShellItem;
        var bhid = BhidDataObject;
        var iidData = IidDataObject;
        SHCreateItemFromParsingName(Path.GetFullPath(path), IntPtr.Zero, ref iidItem, out var item);
        try
        {
            item.BindToHandler(IntPtr.Zero, ref bhid, ref iidData, out var dataObject);
            return dataObject;
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>What happened during a drag: whether the shell drag ran, its HRESULT and the effect the target chose.</summary>
    public sealed record DragResult(bool Started, int HResult, uint Effect, string? Error)
    {
        public string EffectName => Effect switch
        {
            0 => "none (dropped nowhere / refused)",
            DropEffectCopy => "copy",
            DropEffectLink => "link",
            2 => "move",
            _ => $"0x{Effect:X}",
        };
    }

    /// <summary>Runs an Explorer-style drag of <paramref name="path"/>.</summary>
    public static DragResult DoDragDrop(IntPtr ownerWindow, string path)
    {
        IntPtr dataObject;
        try
        {
            dataObject = CreateDataObject(path);
        }
        catch (Exception ex)
        {
            return new DragResult(false, ex.HResult, 0, ex.Message);
        }
        try
        {
            // A null drop source makes the shell supply Explorer's own (with the usual drag image and cursors).
            var hr = SHDoDragDrop(ownerWindow, dataObject, IntPtr.Zero, DropEffectCopy | DropEffectLink, out var effect);
            return new DragResult(hr >= 0, hr, effect, null);
        }
        finally
        {
            Marshal.Release(dataObject);
        }
    }
}
