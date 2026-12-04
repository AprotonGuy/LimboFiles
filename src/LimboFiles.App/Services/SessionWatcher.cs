using System.IO;
using System.Windows.Threading;

namespace LimboFiles.App.Services;

/// <summary>
/// Watches workspace session folders while LIMBOFILES runs and asks for a re-check shortly after
/// files change (debounced: saving a big project touches many files at once).
/// </summary>
public sealed class SessionWatcher : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Func<string, Task> _changed;
    private readonly Dictionary<string, (FileSystemWatcher Watcher, DispatcherTimer Debounce)> _watched = new();

    public SessionWatcher(Dispatcher dispatcher, Func<string, Task> changed)
    {
        _dispatcher = dispatcher;
        _changed = changed;
    }

    public void Watch(string sessionId, string folder)
    {
        if (_watched.ContainsKey(sessionId) || !Directory.Exists(folder)) return;
        var debounce = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, async (s, _) =>
        {
            ((DispatcherTimer)s!).Stop();
            await _changed(sessionId);
        }, _dispatcher);
        debounce.Stop();

        var watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
        };
        void Poke(object? _, EventArgs __) => _dispatcher.BeginInvoke(() =>
        {
            debounce.Stop();
            debounce.Start();
        });
        watcher.Changed += Poke;
        watcher.Created += Poke;
        watcher.Deleted += Poke;
        watcher.Renamed += Poke;
        watcher.Error += Poke; // buffer overflow etc. → just rescan
        watcher.EnableRaisingEvents = true;
        _watched[sessionId] = (watcher, debounce);
    }

    public void Unwatch(string sessionId)
    {
        if (!_watched.Remove(sessionId, out var entry)) return;
        entry.Debounce.Stop();
        entry.Watcher.Dispose();
    }

    public void Dispose()
    {
        foreach (var id in _watched.Keys.ToList()) Unwatch(id);
    }
}
