using System.Windows.Threading;
using DotPadBridge.Core.Localization;

namespace DotPadBridge.Windows.Threading;

/// <summary>
/// A dedicated STA thread running a WPF <see cref="Dispatcher"/> message loop.
/// <list type="bullet">
/// <item>PowerPoint COM: Office objects live in this apartment, COM events are pumped here and
/// the OLE message filter is registered here.</item>
/// <item>DotPad SDK + liblouis: every native call is serialized here, matching the vendor
/// DemoApp's environment (calls from an STA thread with a message loop). liblouis is not
/// thread-safe and is shared with the SDK's TTBEngine, so serialization is required.</item>
/// </list>
/// </summary>
public sealed class StaWorker : IDisposable
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private Dispatcher? _dispatcher;

    public StaWorker(string name, Action? onStart = null, Action? onStop = null)
    {
        Name = name;
        _thread = new Thread(() =>
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            onStart?.Invoke();
            _ready.Set();
            Dispatcher.Run();
            onStop?.Invoke();
        })
        {
            IsBackground = true,
            Name = name,
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
    }

    public string Name { get; }

    public Dispatcher Dispatcher => _dispatcher!;

    public bool IsCurrentThread => Thread.CurrentThread == _thread;

    public T Invoke<T>(Func<T> func, TimeSpan timeout)
    {
        if (IsCurrentThread)
        {
            return func();
        }

        DispatcherOperation<T> op = Dispatcher.InvokeAsync(func, DispatcherPriority.Normal);
        if (op.Wait(timeout) != DispatcherOperationStatus.Completed)
        {
            op.Abort();
            throw new WorkerTimeoutException(Name, timeout);
        }

        return op.Task.GetAwaiter().GetResult();
    }

    public void Invoke(Action action, TimeSpan timeout) => Invoke(() =>
    {
        action();
        return true;
    }, timeout);

    public void Post(Action action) => Dispatcher.BeginInvoke(action, DispatcherPriority.Normal);

    public void Post(Action action, DispatcherPriority priority) => Dispatcher.BeginInvoke(action, priority);

    public DispatcherTimer CreateTimer(TimeSpan interval, EventHandler tick)
    {
        return Invoke(() =>
        {
            var timer = new DispatcherTimer(interval, DispatcherPriority.Background, tick, Dispatcher);
            return timer;
        }, TimeSpan.FromSeconds(5));
    }

    public void Dispose()
    {
        try
        {
            _dispatcher?.InvokeShutdown();
        }
        catch
        {
            // ignore
        }

        _thread.Join(TimeSpan.FromSeconds(3));
        _ready.Dispose();
    }
}

/// <summary>
/// A call on a worker thread did not finish in time. The user can be shown this (a connection
/// or a translation that hangs), so it carries a message the window renders in its language.
/// </summary>
public sealed class WorkerTimeoutException : TimeoutException, ILocalizedError
{
    public WorkerTimeoutException(string worker, TimeSpan timeout)
        : this(new UiMessage(TextId.WorkerTimeout, worker, (long)Math.Round(timeout.TotalSeconds)))
    {
    }

    private WorkerTimeoutException(UiMessage message)
        : base(message.ToString())
    {
        UiMessage = message;
    }

    public UiMessage UiMessage { get; }
}
