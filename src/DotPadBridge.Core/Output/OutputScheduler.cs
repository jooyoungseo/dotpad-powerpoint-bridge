using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Timing;

namespace DotPadBridge.Core.Output;

/// <summary>Vibration request (DOT_PAD_REQUEST_VIBRATOR onMs/offMs/repeatCount).</summary>
public readonly record struct VibrationPattern(int OnMs, int OffMs, int Count)
{
    /// <summary>Timer milestone: 1–4 short pulses (jy-a11y requestVibrator(70, 120, percent/25)).</summary>
    public static VibrationPattern TimerMilestone(int percent) => new(70, 120, Math.Clamp(percent / 25, 1, 4));

    /// <summary>No speaker notes: two short pulses (jy-a11y requestVibrator(70, 50, 2)).</summary>
    public static readonly VibrationPattern NoNotes = new(70, 50, 2);
}

/// <summary>
/// Device output used by <see cref="OutputScheduler"/>. Every call names the connection
/// generation; implementations must refuse a generation that is no longer current, so
/// work started for an old connection can never reach a new one.
/// </summary>
public interface IDotPadOutputDevice
{
    /// <summary>300 graphic-area bytes in GRAPHIC order (DOT_PAD_DISPLAY_DATA).</summary>
    bool WriteGraphic(long generation, byte[] graphic);

    /// <summary>20 braille-line cells in STANDARD order (DOT_PAD_BRAILLE_DISPLAY_DATA).</summary>
    bool WriteStatus(long generation, byte[] deviceCells);

    bool Vibrate(long generation, VibrationPattern pattern);

    /// <summary>Waits for a display-complete callback received after <paramref name="sinceMs"/> (monotonic).</summary>
    bool WaitDisplayComplete(long generation, long sinceMs, TimeSpan timeout);
}

/// <summary>
/// Serializes all device writes on one worker thread with bounded, latest-wins slots:
/// one graphic frame, one status line and one vibration. A newer frame replaces an unwritten
/// older one (the queue can never grow), identical content is not rewritten, and every slot
/// is tagged with the connection generation so a reconnect drops older work.
/// After a graphic write the worker waits for the SDK display-complete callback (bounded);
/// if callbacks never arrive it falls back to a minimum interval. The SDK callback is not
/// proof that pins have physically settled.
/// </summary>
public sealed class OutputScheduler : IDisposable
{
    private readonly IDotPadOutputDevice _device;
    private readonly IMonotonicClock _clock;
    private readonly IBridgeLog _log;
    private readonly object _lock = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _worker;
    private long _generation;
    private (byte[] Graphic, long RequestedAt)? _graphic;
    private (byte[] Cells, long RequestedAt)? _status;
    private VibrationPattern? _vibration;
    private bool _vibrationBusy;
    private byte[]? _lastGraphic;
    private byte[]? _lastStatus;
    private int _completionTimeouts;
    private long _lastGraphicWriteAt = long.MinValue;
    private volatile bool _disposed;

    public OutputScheduler(IDotPadOutputDevice device, IMonotonicClock clock, IBridgeLog log)
    {
        _device = device;
        _clock = clock;
        _log = log;
        _worker = new Thread(Run) { IsBackground = true, Name = "dotpad-output" };
        _worker.Start();
    }

    public TimeSpan CompletionTimeout { get; init; } = TimeSpan.FromMilliseconds(1500);

    public TimeSpan FallbackInterval { get; init; } = TimeSpan.FromMilliseconds(150);

    public int CompletionTimeoutsBeforeFallback { get; init; } = 3;

    public LatencyStats RequestToComplete { get; } = new();

    public LatencyStats RequestToSdkReturn { get; } = new();

    public long ActiveGeneration
    {
        get
        {
            lock (_lock)
            {
                return _generation;
            }
        }
    }

    public bool CompletionFallbackActive => Volatile.Read(ref _completionTimeouts) >= CompletionTimeoutsBeforeFallback;

    public int GraphicWrites { get; private set; }

    public int StatusWrites { get; private set; }

    public int SkippedIdentical { get; private set; }

    public int DroppedStale { get; private set; }

    public int Superseded { get; private set; }

    /// <summary>Starts accepting work for a new connection; older pending work is dropped.</summary>
    public void Activate(long generation)
    {
        lock (_lock)
        {
            _generation = generation;
            _graphic = null;
            _status = null;
            _vibration = null;
            _lastGraphic = null;
            _lastStatus = null;
            _completionTimeouts = 0;
        }
    }

    public void Deactivate()
    {
        lock (_lock)
        {
            _generation = 0;
            _graphic = null;
            _status = null;
            _vibration = null;
        }
    }

    public void SubmitFrame(long generation, byte[] graphic, byte[] statusCells)
    {
        long now = _clock.NowMs;
        lock (_lock)
        {
            if (generation == 0 || generation != _generation)
            {
                DroppedStale++;
                return;
            }

            if (_graphic is not null)
            {
                Superseded++;
            }

            _graphic = (graphic, now);
            _status = (statusCells, now);
        }

        _signal.Set();
    }

    public void SubmitStatus(long generation, byte[] statusCells)
    {
        long now = _clock.NowMs;
        lock (_lock)
        {
            if (generation == 0 || generation != _generation)
            {
                DroppedStale++;
                return;
            }

            _status = (statusCells, now);
        }

        _signal.Set();
    }

    /// <summary>Queues a vibration unless one is pending or running (no catch-up bursts).</summary>
    public bool TrySubmitVibration(long generation, VibrationPattern pattern)
    {
        lock (_lock)
        {
            if (generation == 0 || generation != _generation || _vibration is not null || _vibrationBusy)
            {
                return false;
            }

            _vibration = pattern;
        }

        _signal.Set();
        return true;
    }

    private void Run()
    {
        while (!_disposed)
        {
            _signal.WaitOne(500);
            while (!_disposed && TakeWork(out long generation, out var vibration, out var graphic, out var status))
            {
                try
                {
                    if (vibration is { } v)
                    {
                        _device.Vibrate(generation, v);
                        lock (_lock)
                        {
                            _vibrationBusy = false;
                        }
                    }

                    if (graphic is { } g)
                    {
                        WriteGraphic(generation, g.Graphic, g.RequestedAt);
                    }

                    if (status is { } s)
                    {
                        WriteStatus(generation, s.Cells);
                    }
                }
                catch (Exception ex)
                {
                    _log.Warn("output", $"Device write failed: {ex.GetType().Name}: {ex.Message}");
                    lock (_lock)
                    {
                        _vibrationBusy = false;
                    }
                }
            }
        }
    }

    private bool TakeWork(out long generation, out VibrationPattern? vibration, out (byte[] Graphic, long RequestedAt)? graphic, out (byte[] Cells, long RequestedAt)? status)
    {
        lock (_lock)
        {
            generation = _generation;
            vibration = _vibration;
            graphic = _graphic;
            status = _status;
            _vibration = null;
            _graphic = null;
            _status = null;
            if (vibration is not null)
            {
                _vibrationBusy = true;
            }

            if (graphic is { } g && _lastGraphic is not null && g.Graphic.AsSpan().SequenceEqual(_lastGraphic))
            {
                graphic = null;
                SkippedIdentical++;
            }

            if (status is { } s && _lastStatus is not null && s.Cells.AsSpan().SequenceEqual(_lastStatus))
            {
                status = null;
                SkippedIdentical++;
            }

            return generation != 0 && (vibration is not null || graphic is not null || status is not null);
        }
    }

    private void WriteGraphic(long generation, byte[] graphic, long requestedAt)
    {
        if (CompletionFallbackActive && _lastGraphicWriteAt != long.MinValue)
        {
            long wait = (long)FallbackInterval.TotalMilliseconds - (_clock.NowMs - _lastGraphicWriteAt);
            if (wait > 0)
            {
                Thread.Sleep((int)wait);
            }
        }

        long before = _clock.NowMs;
        bool ok = _device.WriteGraphic(generation, graphic);
        _lastGraphicWriteAt = _clock.NowMs;
        RequestToSdkReturn.Add(_lastGraphicWriteAt - requestedAt);
        if (!ok)
        {
            _log.Warn("output", "DOT_PAD_DISPLAY_DATA returned false.");
            return;
        }

        lock (_lock)
        {
            if (generation == _generation)
            {
                _lastGraphic = graphic;
            }
        }

        GraphicWrites++;
        if (!CompletionFallbackActive)
        {
            if (_device.WaitDisplayComplete(generation, before, CompletionTimeout))
            {
                Interlocked.Exchange(ref _completionTimeouts, 0);
                RequestToComplete.Add(_clock.NowMs - requestedAt);
            }
            else if (Interlocked.Increment(ref _completionTimeouts) == CompletionTimeoutsBeforeFallback)
            {
                _log.Warn("output", $"No display-complete callback after {CompletionTimeoutsBeforeFallback} frames; using a {FallbackInterval.TotalMilliseconds} ms minimum interval instead.");
            }
        }
    }

    private void WriteStatus(long generation, byte[] cells)
    {
        if (!_device.WriteStatus(generation, cells))
        {
            _log.Warn("output", "DOT_PAD_BRAILLE_DISPLAY_DATA returned false.");
            return;
        }

        lock (_lock)
        {
            if (generation == _generation)
            {
                _lastStatus = cells;
            }
        }

        StatusWrites++;
    }

    public void Dispose()
    {
        _disposed = true;
        _signal.Set();
        _worker.Join(TimeSpan.FromSeconds(2));
        _signal.Dispose();
    }
}
