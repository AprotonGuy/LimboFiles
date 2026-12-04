using System.Diagnostics;
using LimboFiles.Core;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Vault;

namespace LimboFiles.Tests;

/// <summary>A throwaway vault + source folder under %TEMP%. Never touches the real LIMBOFILES vault.</summary>
public sealed class TestEnv : IDisposable
{
    private readonly string _baseDir;

    public TestEnv(VaultOptions? options = null)
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "LimboFilesTests", Guid.NewGuid().ToString("N"));
        Root = Path.Combine(_baseDir, "LIMBOFILES");
        SourceDir = Path.Combine(_baseDir, "Source");
        OutsideDir = Path.Combine(_baseDir, "Outside");
        Directory.CreateDirectory(SourceDir);
        Directory.CreateDirectory(OutsideDir);
        Vault = LimboVault.Open(new VaultPaths(Root), NullLog.Instance, options);
    }

    public string Root { get; }
    public string SourceDir { get; }
    public string OutsideDir { get; }
    public LimboVault Vault { get; private set; }
    public VaultPaths Paths => Vault.Paths;

    /// <summary>Simulates closing and reopening LIMBOFILES (e.g. after a Windows restart).</summary>
    public LimboVault Reopen(VaultOptions? options = null) =>
        Vault = LimboVault.Open(new VaultPaths(Root), NullLog.Instance, options);

    public string CreateSource(string relativePath, int bytes = 1024, int seed = 1)
    {
        var path = Path.Combine(SourceDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[bytes];
        new Random(seed).NextBytes(data);
        File.WriteAllBytes(path, data);
        return path;
    }

    /// <summary>Deletes a file even though LIMBOFILES stores originals read-only.</summary>
    public static void ForceDelete(string path)
    {
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
    }

    public static void CreateJunction(string link, string target)
    {
        var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.WaitForExit();
        if (!Directory.Exists(link)) throw new InvalidOperationException("Could not create junction: " + process.StandardError.ReadToEnd());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_baseDir, recursive: true);
        }
        catch
        {
            // best effort
        }
    }
}
