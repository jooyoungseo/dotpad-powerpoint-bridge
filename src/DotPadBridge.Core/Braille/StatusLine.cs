using System.Globalization;

namespace DotPadBridge.Core.Braille;

/// <summary>Timer state as shown on the status line.</summary>
public readonly record struct TimerIndicator(bool Running, bool Paused, double Percent);

/// <summary>Status line content: a description and exactly 20 cells in STANDARD dot order.</summary>
public sealed record StatusLineContent(string Text, byte[] StandardCells)
{
    public bool SameCells(StatusLineContent? other) =>
        other is not null && StandardCells.AsSpan().SequenceEqual(other.StandardCells);
}

/// <summary>
/// The separate 20-cell status line, ported from jy-a11y core.js formatStatus/statusFrame.
/// <list type="bullet">
/// <item>Local 12-hour hhmm (midnight and noon start with 12), one space, current/total.</item>
/// <item>Fixed lowered digits without a number sign; slash = dots 3-4; space = blank.</item>
/// <item>Fullscreen adds dots 1-2-4 immediately before the clock.</item>
/// <item>A running (or completed, unpaused) timer occupies the last four cells:
/// outline 123478 / 1478 / 1478 / 145678; each reached quarter fills one cell with all 8 dots.</item>
/// </list>
/// This encoding never goes through a text translator and never depends on the table.
/// Overlong content is rejected, never truncated.
/// </summary>
public static class StatusLine
{
    public const int CellCount = 20;
    public const int TimerCells = 4;

    private static readonly Dictionary<char, byte> s_cells = new()
    {
        ['0'] = 0x34, ['1'] = 0x02, ['2'] = 0x06, ['3'] = 0x12, ['4'] = 0x32,
        ['5'] = 0x22, ['6'] = 0x16, ['7'] = 0x36, ['8'] = 0x26, ['9'] = 0x14,
        ['/'] = 0x0C, [' '] = 0x00, ['f'] = 0x0B,
    };

    private static readonly byte[] s_timerOutline = [0xCF, 0xC9, 0xC9, 0xF9];

    /// <summary>"hhmm current/total" exactly as the web version.</summary>
    public static string FormatBase(int hour24, int minute, int current, int total)
    {
        if (hour24 is < 0 or > 23 || minute is < 0 or > 59)
        {
            throw new ArgumentOutOfRangeException(nameof(hour24), "Invalid time of day.");
        }

        if (current < 0 || total < 0 || current > total)
        {
            throw new ArgumentOutOfRangeException(nameof(current), "Status requires 0 <= current <= total.");
        }

        int hour12 = hour24 % 12 == 0 ? 12 : hour24 % 12;
        return hour12.ToString("00", CultureInfo.InvariantCulture)
             + minute.ToString("00", CultureInfo.InvariantCulture)
             + " " + current.ToString(CultureInfo.InvariantCulture)
             + "/" + total.ToString(CultureInfo.InvariantCulture);
    }

    public static StatusLineContent Build(DateTime localTime, int current, int total, bool fullscreen, TimerIndicator? timer)
    {
        string baseText = FormatBase(localTime.Hour, localTime.Minute, current, total);
        if (timer is { } t && (!double.IsFinite(t.Percent) || t.Percent < 0))
        {
            throw new ArgumentOutOfRangeException(nameof(timer), "Timer percent must be a non-negative finite number.");
        }

        // A paused timer is deliberately absent, even if it reached completion.
        bool showTimer = timer is { } shown && !shown.Paused && (shown.Running || shown.Percent >= 100);
        string prefix = (fullscreen ? "f" : string.Empty) + baseText;
        int capacity = showTimer ? CellCount - TimerCells : CellCount;
        if (prefix.Length > capacity)
        {
            throw new ArgumentOutOfRangeException(nameof(current), $"Status exceeds {capacity} cells{(showTimer ? " with timer active" : string.Empty)}.");
        }

        var cells = new byte[CellCount];
        for (int i = 0; i < prefix.Length; i++)
        {
            cells[i] = s_cells[prefix[i]];
        }

        if (showTimer)
        {
            int filled = Math.Min(TimerCells, (int)Math.Floor(timer!.Value.Percent / 25));
            for (int i = 0; i < TimerCells; i++)
            {
                cells[CellCount - TimerCells + i] = i < filled ? (byte)0xFF : s_timerOutline[i];
            }
        }

        string text = baseText + (fullscreen ? " fullscreen" : string.Empty)
                    + (timer is { } any ? " timer " + any.Percent.ToString("0.##", CultureInfo.InvariantCulture) + "%" : string.Empty);
        return new StatusLineContent(text, cells);
    }
}
