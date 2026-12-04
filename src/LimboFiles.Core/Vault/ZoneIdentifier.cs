using LimboFiles.Core.Logging;

namespace LimboFiles.Core.Vault;

/// <summary>
/// Windows tags downloaded files with a hidden "Zone.Identifier" stream (Mark of the Web).
/// Streamed copies lose it, which would silently switch off SmartScreen and Office
/// Protected View. LIMBOFILES carries it over onto its own copies.
/// </summary>
internal static class ZoneIdentifier
{
    private const string StreamSuffix = ":Zone.Identifier";

    public static void TryCopy(string fromFile, string toFile, ILimboLog log)
    {
        if (!OperatingSystem.IsWindows()) return;
        byte[] content;
        try
        {
            content = File.ReadAllBytes(fromFile + StreamSuffix);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            return; // No mark (or the filesystem has no streams, e.g. FAT/exFAT/some network shares).
        }

        try
        {
            File.WriteAllBytes(toFile + StreamSuffix, content);
        }
        catch (Exception ex)
        {
            log.Warn($"Could not copy the download mark (Zone.Identifier) to '{toFile}': {ex.Message}");
        }
    }

    public static bool Has(string file) =>
        OperatingSystem.IsWindows() && File.Exists(file + StreamSuffix);
}
