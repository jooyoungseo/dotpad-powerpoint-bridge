using System.Globalization;
using System.Text;
using DotPadBridge.Core.Localization;

namespace DotPadBridge.Core.Diagnostics;

/// <summary>
/// Log sink. Messages must not contain slide text or speaker notes; use
/// <see cref="Content"/> for content, which is dropped unless the user explicitly enabled
/// content logging for debugging.
/// </summary>
public interface IBridgeLog
{
    void Info(string area, string message);

    void Warn(string area, string message);

    void Error(string area, string message, Exception? exception = null);

    /// <summary>Content-bearing diagnostics. Written only when content logging is enabled.</summary>
    void Content(string area, Func<string> message);
}

public sealed class NullLog : IBridgeLog
{
    public static readonly NullLog Instance = new();

    public void Info(string area, string message) { }

    public void Warn(string area, string message) { }

    public void Error(string area, string message, Exception? exception = null) { }

    public void Content(string area, Func<string> message) { }
}

/// <summary>
/// Daily log files under a writable per-user folder (never the program folder), kept 7 days.
/// Thread-safe. Content logging is off by default.
/// </summary>
public sealed class FileLog : IBridgeLog, IDisposable
{
    private readonly string _directory;
    private readonly object _lock = new();
    private StreamWriter? _writer;
    private DateOnly _day;

    public FileLog(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
        PruneOldFiles();
    }

    public bool ContentLoggingEnabled { get; set; }

    public string LogDirectory => _directory;

    public void Info(string area, string message) => Write("INFO", area, message);

    public void Warn(string area, string message) => Write("WARN", area, message);

    public void Error(string area, string message, Exception? exception = null) =>
        Write("ERROR", area, exception is null ? message : $"{message} | {exception.GetType().Name}: {exception.Message}\n{exception.StackTrace}");

    public void Content(string area, Func<string> message)
    {
        if (ContentLoggingEnabled)
        {
            Write("CONTENT", area, message());
        }
    }

    private void Write(string level, string area, string message)
    {
        try
        {
            lock (_lock)
            {
                var today = DateOnly.FromDateTime(DateTime.Now);
                if (_writer is null || today != _day)
                {
                    _writer?.Dispose();
                    _day = today;
                    string path = Path.Combine(_directory, $"bridge-{today:yyyyMMdd}.log");
                    _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
                }

                _writer.WriteLine($"{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {level,-7} [{area}] {message}");
            }
        }
        catch
        {
            // Logging must never break presenting.
        }
    }

    private void PruneOldFiles()
    {
        try
        {
            foreach (string file in System.IO.Directory.GetFiles(_directory, "bridge-*.log"))
            {
                if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-7))
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
            // ignore
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}

/// <summary>Running statistics for a measured latency in milliseconds.</summary>
public sealed class LatencyStats
{
    private readonly object _lock = new();
    private long _count;
    private double _sum;
    private long _min = long.MaxValue;
    private long _max;
    private long _last;

    public void Add(long ms)
    {
        lock (_lock)
        {
            _count++;
            _sum += ms;
            _min = Math.Min(_min, ms);
            _max = Math.Max(_max, ms);
            _last = ms;
        }
    }

    public (long Count, long Last, long Min, double Mean, long Max) Snapshot()
    {
        lock (_lock)
        {
            return _count == 0 ? (0, 0, 0, 0, 0) : (_count, _last, _min, _sum / _count, _max);
        }
    }

    /// <summary>The figures as a message, for the settings window (rendered in its language).</summary>
    public UiMessage ToMessage()
    {
        var s = Snapshot();
        return s.Count == 0
            ? new UiMessage(TextId.LatencyNone)
            : new UiMessage(TextId.LatencySummary, s.Count, s.Last, s.Min, (long)Math.Round(s.Mean), s.Max);
    }

    /// <summary>English, for logs and result files.</summary>
    public string Describe() => ToMessage().ToString();
}
