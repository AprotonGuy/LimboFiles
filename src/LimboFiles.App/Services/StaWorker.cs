using System.Windows.Threading;

namespace LimboFiles.App.Services;

/// <summary>
/// One background thread with a WPF dispatcher (STA), for rendering work that WPF only allows on
/// such threads (SVG drawings, RenderTargetBitmap) without blocking the user interface.
/// Everything it returns is frozen so the UI thread can use it.
/// </summary>
public sealed class StaWorker : IDisposable
{
    public static readonly StaWorker Shared = new("LIMBOFILES render worker");

    private readonly Dispatcher _dispatcher;

    private StaWorker(string name)
    {
        using var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        {
            Name = name,
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        _dispatcher = dispatcher!;
    }

    public Task<T> RunAsync<T>(Func<T> work) => _dispatcher.InvokeAsync(work, DispatcherPriority.Background).Task;

    public T Run<T>(Func<T> work) => _dispatcher.CheckAccess() ? work() : _dispatcher.Invoke(work, DispatcherPriority.Background);

    public void Dispose() => _dispatcher.InvokeShutdown();
}
