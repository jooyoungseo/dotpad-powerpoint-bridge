using System.Globalization;
using System.Text.RegularExpressions;

namespace DotPadBridge.Core.Timing;

/// <summary>Monotonic milliseconds. Never affected by wall-clock changes.</summary>
public interface IMonotonicClock
{
    long NowMs { get; }
}

/// <summary>
/// Environment.TickCount64 (GetTickCount64): monotonic, unaffected by clock changes and
/// counting while the computer sleeps, so a presentation's elapsed time is real time.
/// </summary>
public sealed class SystemMonotonicClock : IMonotonicClock
{
    public static readonly SystemMonotonicClock Instance = new();

    public long NowMs => Environment.TickCount64;
}

/// <summary>Local wall-clock time, for the status line clock only.</summary>
public interface ILocalClock
{
    DateTime Now { get; }
}

public sealed class SystemLocalClock : ILocalClock
{
    public static readonly SystemLocalClock Instance = new();

    public DateTime Now => DateTime.Now;
}

public sealed record ParsedDuration(string Text, long Milliseconds);

/// <summary>
/// Port of jy-a11y timer.js parseDuration. Hours:minutes, NOT minutes:seconds:
/// 01:00 = one hour, 00:01 = one minute. Accepts H:MM / HH:MM or 1–4 digits (HHMM,
/// left-padded: "30" = 00:30). Range 00:01–99:59.
/// </summary>
public static partial class DurationParser
{
    [GeneratedRegex(@"^\d{1,4}$")]
    private static partial Regex Compact();

    [GeneratedRegex(@"^(\d{1,2}):(\d{2})$")]
    private static partial Regex Colon();

    public static ParsedDuration Parse(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        string value = input.Trim();
        int hours, minutes;
        if (Compact().IsMatch(value))
        {
            string padded = value.PadLeft(4, '0');
            hours = int.Parse(padded[..2], CultureInfo.InvariantCulture);
            minutes = int.Parse(padded[2..], CultureInfo.InvariantCulture);
        }
        else
        {
            Match match = Colon().Match(value);
            if (!match.Success)
            {
                throw new FormatException("Expected hh:mm (hours:minutes) or up to four digits such as 0130.");
            }

            hours = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            minutes = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        }

        if (hours > 99 || minutes >= 60 || (hours == 0 && minutes == 0))
        {
            throw new FormatException("The duration must be from 00:01 to 99:59, with minutes from 00 to 59.");
        }

        return new ParsedDuration($"{hours:00}:{minutes:00}", (hours * 60L + minutes) * 60_000L);
    }

    public static bool TryParse(string input, out ParsedDuration? duration)
    {
        try
        {
            duration = Parse(input);
            return true;
        }
        catch (FormatException)
        {
            duration = null;
            return false;
        }
    }
}

public readonly record struct TimerSnapshot(bool Running, bool Paused, long DurationMs, long ElapsedMs, double Percent, int Milestone)
{
    public bool Completed => !Running && !Paused && DurationMs > 0 && ElapsedMs >= DurationMs;

    public bool NeverStarted => !Running && !Paused && ElapsedMs == 0;
}

/// <summary>
/// Port of jy-a11y timer.js on a monotonic clock. Paused time is excluded. Milestones at
/// 25/50/75/100 % are each reported at most once per run; a late tick (sleep, delay)
/// reports only the highest newly crossed milestone, never a burst. The owner calls
/// <see cref="Tick"/> (about once a second); this class has no thread or timer of its own.
/// </summary>
public sealed class PresentationTimer
{
    public static readonly int[] Milestones = [25, 50, 75, 100];

    private readonly IMonotonicClock _clock;
    private bool _running;
    private bool _paused;
    private long _duration;
    private long _elapsed;
    private long _startedAt;
    private int _milestone;

    public PresentationTimer(IMonotonicClock clock) => _clock = clock;

    public TimerSnapshot State
    {
        get
        {
            long elapsed = CurrentElapsed();
            double percent = _duration > 0 ? Math.Min(100, elapsed * 100.0 / _duration) : 0;
            return new TimerSnapshot(_running, _paused, _duration, elapsed, percent, _milestone);
        }
    }

    private long CurrentElapsed()
    {
        if (!_running)
        {
            return _elapsed;
        }

        return Math.Clamp(_clock.NowMs - _startedAt, 0, _duration);
    }

    /// <summary>Starts a fresh run (also after completion).</summary>
    public void Start(long durationMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(durationMs);
        _duration = durationMs;
        _elapsed = 0;
        _startedAt = _clock.NowMs;
        _milestone = 0;
        _paused = false;
        _running = true;
    }

    /// <summary>Returns the newly crossed milestone (25/50/75/100) or null.</summary>
    public int? Tick()
    {
        if (!_running)
        {
            return null;
        }

        _elapsed = CurrentElapsed();
        double percent = _duration > 0 ? _elapsed * 100.0 / _duration : 0;
        int crossed = 0;
        foreach (int m in Milestones)
        {
            if (percent >= m)
            {
                crossed = m;
            }
        }

        int? newly = crossed > _milestone ? crossed : null;
        if (newly is { } value)
        {
            _milestone = value;
        }

        if (_elapsed >= _duration)
        {
            _running = false;
            _paused = false;
        }

        return newly;
    }

    /// <summary>Settles at the current time first so a completion is not lost, then pauses.</summary>
    public (bool Paused, int? Milestone) Pause()
    {
        if (!_running)
        {
            return (false, null);
        }

        int? milestone = Tick();
        if (!_running)
        {
            return (false, milestone);
        }

        _elapsed = CurrentElapsed();
        _running = false;
        _paused = true;
        return (true, milestone);
    }

    public bool Resume()
    {
        if (!_paused)
        {
            return false;
        }

        _startedAt = _clock.NowMs - _elapsed;
        _paused = false;
        _running = true;
        return true;
    }

    /// <summary>Back to never-started (used when the saved duration changes).</summary>
    public void Reset()
    {
        _running = false;
        _paused = false;
        _duration = 0;
        _elapsed = 0;
        _startedAt = 0;
        _milestone = 0;
    }

    /// <summary>Milliseconds of run time until the next milestone, or null.</summary>
    public long? UntilNextMilestoneMs()
    {
        TimerSnapshot s = State;
        if (s.DurationMs <= 0 || s.Completed)
        {
            return null;
        }

        foreach (int m in Milestones)
        {
            if (m > s.Milestone)
            {
                long target = (long)Math.Ceiling(s.DurationMs * m / 100.0);
                return Math.Max(0, target - s.ElapsedMs);
            }
        }

        return null;
    }
}
