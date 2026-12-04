using System.Globalization;

namespace LimboFiles.Core.Util;

public static class SizeFormatter
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>Windows-style sizes (1 KB = 1024 bytes), e.g. "4.2 MB".</summary>
    public static string Format(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        var format = value < 10 ? "0.0" : "0";
        return value.ToString(format, CultureInfo.CurrentCulture) + " " + Units[unit];
    }
}
