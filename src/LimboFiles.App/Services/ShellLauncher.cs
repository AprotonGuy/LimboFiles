using System.ComponentModel;
using System.Diagnostics;

namespace LimboFiles.App.Services;

/// <summary>Opens a stored file with its default Windows app — only ever on an explicit user action.</summary>
internal static class ShellLauncher
{
    private const int ErrorNoAssociation = 1155;
    private const int ErrorCancelled = 1223;

    /// <returns>null on success, otherwise a message for the user.</returns>
    public static string? Open(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorNoAssociation)
        {
            return "Windows has no app installed for this type of file.";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return null; // the user cancelled a Windows prompt (e.g. SmartScreen)
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
