namespace LimboFiles.Core.Logging;

public interface ILimboLog
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
}

public sealed class NullLog : ILimboLog
{
    public static readonly NullLog Instance = new();
    public void Info(string message) { }
    public void Warn(string message) { }
    public void Error(string message, Exception? exception = null) { }
}

/// <summary>Plain daily log files in the LIMBOFILES Logs folder, kept for 14 days. Never throws.</summary>
public sealed class FileLog : ILimboLog
{
    private const int KeepDays = 14;
    private readonly string _directory;
    private readonly Lock _gate = new();

    public FileLog(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
        PruneOldFiles();
    }

    public void Info(string message) => Write("INFO ", message, null);
    public void Warn(string message) => Write("WARN ", message, null);
    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private void Write(string level, string message, Exception? exception)
    {
        var now = DateTime.Now;
        var line = $"{now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}"
                   + (exception is null ? "" : Environment.NewLine + exception)
                   + Environment.NewLine;
        lock (_gate)
        {
            try
            {
                File.AppendAllText(Path.Combine(_directory, $"limbofiles-{now:yyyyMMdd}.log"), line);
            }
            catch
            {
                // Logging must never take the app down.
            }
        }
    }

    private void PruneOldFiles()
    {
        try
        {
            var cutoff = DateTime.Now.AddDays(-KeepDays);
            foreach (var file in new DirectoryInfo(_directory).EnumerateFiles("limbofiles-*.log"))
                if (file.LastWriteTime < cutoff) file.Delete();
        }
        catch
        {
            // ignore
        }
    }
}
