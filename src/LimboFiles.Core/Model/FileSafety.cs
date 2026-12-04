namespace LimboFiles.Core.Model;

/// <summary>File types that run code when opened. LIMBOFILES never opens anything automatically and warns before opening these.</summary>
public static class FileSafety
{
    private static readonly HashSet<string> Executable = new(StringComparer.OrdinalIgnoreCase)
    {
        "exe", "com", "scr", "pif", "msi", "msix", "msixbundle", "appx", "appxbundle", "appref-ms",
        "bat", "cmd", "ps1", "psm1", "psd1", "vbs", "vbe", "js", "jse", "wsf", "wsh", "hta",
        "lnk", "url", "reg", "cpl", "msc", "jar", "inf", "scf", "gadget", "application", "chm",
        "dll", "sys", "iso", "img", "vhd", "vhdx",
        "docm", "xlsm", "pptm", "dotm", "xlam",
    };

    public static bool IsRiskyToOpen(string extension) => Executable.Contains(extension);
}
