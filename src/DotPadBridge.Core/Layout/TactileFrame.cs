using DotPadBridge.Core.Braille;

namespace DotPadBridge.Core.Layout;

/// <summary>
/// DotPad X geometry (jy-a11y core.js). The graphic area is 30×10 hardware blocks of
/// 2×4 pins (60×40 pins). Braille is laid out on the SDK grid: x stride 3 (two dot
/// columns + one blank), y stride 5 (four dot rows + one blank), i.e. 20 characters per
/// line. All 8 dots survive. This is manufacturer-grid conformance, not a physical
/// signage-size certification.
/// </summary>
public static class TactileGeometry
{
    public const int HardwareColumns = 30;
    public const int HardwareRows = 10;
    public const int GraphicBytes = HardwareColumns * HardwareRows; // 300
    public const int PinWidth = 60;
    public const int PinHeight = 40;
    public const int TextColumns = 20;
    public const int CurrentRows = 5;
    public const int UpcomingRows = 2;
    public const int FullRows = 8;
    public const int NotesRows = FullRows;
    public const int CurrentCapacity = CurrentRows * TextColumns;   // 100
    public const int UpcomingCapacity = UpcomingRows * TextColumns; // 40
    public const int FullCapacity = FullRows * TextColumns;         // 160
    public const int NotesCapacity = FullCapacity;
    public const int DividerPinRow = 26;

    public static readonly int[] CurrentRowStarts = [0, 5, 10, 15, 20];
    public static readonly int[] UpcomingRowStarts = [28, 33];
    public static readonly int[] FullRowStarts = [0, 5, 10, 15, 20, 25, 30, 35];
    public static readonly int[] NotesRowStarts = FullRowStarts;

    public static int CurrentPageCapacity(DisplayMode previewMode) =>
        previewMode == DisplayMode.CurrentOnly ? FullCapacity : CurrentCapacity;
}

public enum DisplayMode
{
    Previews,
    Notes,
    CurrentOnly,
}

public enum BufferRegion
{
    Current,
    Upcoming,
    Notes,
}

public sealed record PageInfo(int Offset, int Count, int Capacity, int Cells)
{
    public bool HasPrevious => Offset > 0;

    public bool HasNext => Offset < Count - 1;

    public static int PageCount(int cells, int capacity) => Math.Max(1, (cells + capacity - 1) / capacity);

    public static PageInfo For(int cells, int requestedOffset, int capacity)
    {
        int count = PageCount(cells, capacity);
        int offset = Math.Clamp(requestedOffset, 0, count - 1);
        return new PageInfo(offset, count, capacity, cells);
    }
}

public sealed record BufferOffsets(int Current, int Upcoming, int Notes)
{
    public static readonly BufferOffsets Zero = new(0, 0, 0);

    public int Get(BufferRegion region) => region switch
    {
        BufferRegion.Current => Current,
        BufferRegion.Upcoming => Upcoming,
        _ => Notes,
    };

    public BufferOffsets With(BufferRegion region, int value) => region switch
    {
        BufferRegion.Current => this with { Current = value },
        BufferRegion.Upcoming => this with { Upcoming = value },
        _ => this with { Notes = value },
    };
}

/// <summary>Graphic bytes for the device (GRAPHIC order) plus the page state of each buffer.</summary>
public sealed record TactileFrame(byte[] Graphic, PageInfo Current, PageInfo Upcoming, PageInfo Notes, DisplayMode Mode)
{
    public PageInfo Get(BufferRegion region) => region switch
    {
        BufferRegion.Current => Current,
        BufferRegion.Upcoming => Upcoming,
        _ => Notes,
    };
}

/// <summary>Port of jy-a11y core.js makeFrame for pre-formatted rows of 20 cells.</summary>
public static class FrameComposer
{
    public static TactileFrame Compose(byte[] currentRows, byte[] upcomingRows, byte[] notesRows,
        DisplayMode mode, BufferOffsets offsets, DisplayMode previewBehindNotes = DisplayMode.Previews)
    {
        Validate(currentRows, nameof(currentRows));
        Validate(upcomingRows, nameof(upcomingRows));
        Validate(notesRows, nameof(notesRows));
        // Keep the hidden preview paginated in its selected layout while reading notes.
        var preview = mode == DisplayMode.Notes ? previewBehindNotes : mode;
        var current = PageInfo.For(currentRows.Length, offsets.Current, TactileGeometry.CurrentPageCapacity(preview));
        var upcoming = PageInfo.For(upcomingRows.Length, offsets.Upcoming, TactileGeometry.UpcomingCapacity);
        var notes = PageInfo.For(notesRows.Length, offsets.Notes, TactileGeometry.NotesCapacity);

        // A fresh zeroed buffer clears every old pin, including empty or short regions.
        var graphic = new byte[TactileGeometry.GraphicBytes];
        if (mode == DisplayMode.Notes)
        {
            Write(graphic, notesRows, notes, TactileGeometry.NotesRowStarts);
        }
        else if (mode == DisplayMode.CurrentOnly)
        {
            Write(graphic, currentRows, current, TactileGeometry.FullRowStarts);
        }
        else
        {
            Write(graphic, currentRows, current, TactileGeometry.CurrentRowStarts);
            Write(graphic, upcomingRows, upcoming, TactileGeometry.UpcomingRowStarts);
            // All 60 pins raised across one physical pin row (not a cell row).
            for (int x = 0; x < TactileGeometry.PinWidth; x++)
            {
                Pin(graphic, x, TactileGeometry.DividerPinRow);
            }
        }

        return new TactileFrame(graphic, current, upcoming, notes, mode);
    }

    private static void Validate(byte[] rows, string name)
    {
        if (rows.Length % TactileGeometry.TextColumns != 0)
        {
            throw new ArgumentException("Formatted buffers require complete 20-cell rows.", name);
        }
    }

    internal static void Pin(byte[] graphic, int x, int y) =>
        graphic[(y / 4) * TactileGeometry.HardwareColumns + (x / 2)] |= (byte)(1 << ((x % 2) * 4 + (y % 4)));

    private static void Write(byte[] graphic, byte[] cells, PageInfo page, int[] rowStarts)
    {
        int start = page.Offset * page.Capacity;
        int length = Math.Min(page.Capacity, Math.Max(0, cells.Length - start));
        for (int index = 0; index < length; index++)
        {
            // Exactly one standard-to-graphic conversion per cell.
            byte value = BrailleCells.StandardToGraphic(cells[start + index]);
            if (value == 0)
            {
                continue;
            }

            int x = (index % TactileGeometry.TextColumns) * 3;
            int y = rowStarts[index / TactileGeometry.TextColumns];
            for (int dx = 0; dx < 2; dx++)
            {
                for (int dy = 0; dy < 4; dy++)
                {
                    if ((value & (1 << (dx * 4 + dy))) != 0)
                    {
                        Pin(graphic, x + dx, y + dy);
                    }
                }
            }
        }
    }
}
