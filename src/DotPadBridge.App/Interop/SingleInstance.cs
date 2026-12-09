using System.Runtime.InteropServices;

namespace DotPadBridge.App.Interop;

/// <summary>
/// One instance per Windows session. Starting the program again asks the running instance
/// to show its settings window — an entry point that does not depend on the tray icon.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\DotPadPowerPointBridge.Instance";
    private const string EventName = @"Local\DotPadPowerPointBridge.ShowSettings";

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle show)
    {
        _mutex = mutex;
        _show = show;
    }

    /// <summary>Returns null (after signalling the first instance) if one is already running.</summary>
    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(true, MutexName, out bool created);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
        if (!created)
        {
            AllowSetForegroundWindow(-1); // ASFW_ANY: let the running instance come to the front
            show.Set();
            show.Dispose();
            mutex.Dispose();
            return null;
        }

        return new SingleInstance(mutex, show);
    }

    public void OnShowRequested(Action action)
    {
        _wait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => action(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _show.Dispose();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch
        {
            // ignore
        }

        _mutex.Dispose();
    }
}

/// <summary>Focus helpers: remember the window that had focus and give it back.</summary>
public static class Foreground
{
    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint hwnd);

    public static void Restore(nint hwnd)
    {
        if (hwnd != 0 && IsWindow(hwnd))
        {
            SetForegroundWindow(hwnd);
        }
    }
}
