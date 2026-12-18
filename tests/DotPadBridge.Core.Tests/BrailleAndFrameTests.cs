using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Layout;

namespace DotPadBridge.Core.Tests;

public class BrailleCellTests
{
    [Theory]
    [InlineData(new byte[] { 0x01, 0x0E }, new byte[] { 0x01, 0x16 })] // 그래서 (ko-g2) – jy-a11y reference
    [InlineData(new byte[] { 0x01, 0x25 }, new byte[] { 0x01, 0x45 })] // 그리고 (ko-g2)
    public void Known_Korean_contractions_convert_to_graphic_layout_once(byte[] standard, byte[] graphic)
    {
        Assert.Equal(graphic, BrailleCells.StandardToGraphic(standard));
    }

    [Fact]
    public void All_256_patterns_round_trip()
    {
        for (int b = 0; b < 256; b++)
        {
            byte g = BrailleCells.StandardToGraphic((byte)b);
            Assert.Equal((byte)b, BrailleCells.GraphicToStandard(g));
        }
    }

    [Fact]
    public void Graphic_bits_are_column_major_dots_1237_then_4568()
    {
        // Standard dot n -> graphic bit (column*4 + row)
        int[] expectedBit = [0, 1, 2, 4, 5, 6, 3, 7]; // dots 1..8
        for (int dot = 1; dot <= 8; dot++)
        {
            Assert.Equal((byte)(1 << expectedBit[dot - 1]), BrailleCells.StandardToGraphic(BrailleCells.FromDots(dot)));
        }
    }
}

public class StatusLineTests
{
    private static string Hex(byte[] cells) => Convert.ToHexString(cells);

    [Theory]
    [InlineData(0, 5, "1205")]
    [InlineData(12, 30, "1230")]
    [InlineData(13, 7, "0107")]
    [InlineData(9, 30, "0930")]
    [InlineData(23, 59, "1159")]
    public void Clock_is_zero_padded_12_hour_with_two_digit_minutes(int hour, int minute, string expected)
    {
        Assert.StartsWith(expected + " ", StatusLine.FormatBase(hour, minute, 1, 16));
    }

    [Fact]
    public void Digits_slash_and_blank_are_fixed_lowered_cells_without_number_sign()
    {
        // "1234 5/67" with jy-a11y's table: 1=02 2=06 3=12 4=32 space=00 5=22 /=0C 6=16 7=36
        var status = StatusLine.Build(new DateTime(2026, 1, 1, 12, 34, 0), 5, 67, fullscreen: false, timer: null);
        Assert.Equal("1234 5/67", status.Text);
        Assert.Equal("0206123200220C1636" + new string('0', 22), Hex(status.StandardCells));
        Assert.Equal(20, status.StandardCells.Length);
    }

    [Fact]
    public void Every_digit_uses_the_documented_dots()
    {
        // Digits 1-0: dots 2, 23, 25, 256, 26, 235, 2356, 236, 35, 356
        var dots = new Dictionary<char, int[]>
        {
            ['1'] = [2], ['2'] = [2, 3], ['3'] = [2, 5], ['4'] = [2, 5, 6], ['5'] = [2, 6],
            ['6'] = [2, 3, 5], ['7'] = [2, 3, 5, 6], ['8'] = [2, 3, 6], ['9'] = [3, 5], ['0'] = [3, 5, 6],
        };
        foreach (var (digit, d) in dots)
        {
            int value = digit - '0';
            var status = StatusLine.Build(new DateTime(2026, 1, 1, 10, 0, 0), value, 9, false, null);
            // position 5 is the current slide digit ("1000 d/9")
            Assert.Equal(BrailleCells.FromDots(d), status.StandardCells[5]);
        }

        Assert.Equal(BrailleCells.FromDots(3, 4), StatusLine.Build(new DateTime(2026, 1, 1, 10, 0, 0), 1, 9, false, null).StandardCells[6]);
    }

    [Fact]
    public void Fullscreen_adds_dots_124_immediately_before_the_clock()
    {
        var status = StatusLine.Build(new DateTime(2026, 1, 1, 9, 30, 0), 1, 16, fullscreen: true, timer: null);
        Assert.Equal(BrailleCells.FromDots(1, 2, 4), status.StandardCells[0]);
        Assert.Equal((byte)0x34, status.StandardCells[1]); // '0' of 0930
        Assert.EndsWith("fullscreen", status.Text);
    }

    [Fact]
    public void Running_timer_occupies_the_last_four_cells_and_fills_per_quarter()
    {
        var at = new DateTime(2026, 1, 1, 9, 30, 0);
        byte[] outline = [BrailleCells.FromDots(1, 2, 3, 4, 7, 8), BrailleCells.FromDots(1, 4, 7, 8), BrailleCells.FromDots(1, 4, 7, 8), BrailleCells.FromDots(1, 4, 5, 6, 7, 8)];
        Assert.Equal(outline, StatusLine.Build(at, 1, 16, false, new TimerIndicator(true, false, 10)).StandardCells[16..]);
        for (int quarter = 1; quarter <= 4; quarter++)
        {
            byte[] tail = StatusLine.Build(at, 1, 16, false, new TimerIndicator(quarter < 4, false, quarter * 25)).StandardCells[16..];
            for (int i = 0; i < 4; i++)
            {
                Assert.Equal(i < quarter ? (byte)0xFF : outline[i], tail[i]);
            }
        }
    }

    [Fact]
    public void Paused_or_never_started_timer_hides_the_bar_while_unpaused_completion_shows_it()
    {
        var at = new DateTime(2026, 1, 1, 9, 30, 0);
        Assert.All(StatusLine.Build(at, 1, 16, false, new TimerIndicator(false, true, 60)).StandardCells[16..], c => Assert.Equal(0, c));
        Assert.All(StatusLine.Build(at, 1, 16, false, new TimerIndicator(false, false, 0)).StandardCells[16..], c => Assert.Equal(0, c));
        Assert.All(StatusLine.Build(at, 1, 16, false, new TimerIndicator(false, false, 100)).StandardCells[16..], c => Assert.Equal(0xFF, c));
    }

    [Fact]
    public void Overlong_status_is_rejected_never_truncated()
    {
        var at = new DateTime(2026, 1, 1, 9, 30, 0);
        // "f0930 1234/12345" = 16 chars fits with timer; 17 does not.
        Assert.NotNull(StatusLine.Build(at, 1234, 12345, true, new TimerIndicator(true, false, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => StatusLine.Build(at, 12345, 12345, true, new TimerIndicator(true, false, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => StatusLine.Build(at, 5, 4, false, null));
    }

    [Fact]
    public void Status_encoding_does_not_depend_on_any_translator()
    {
        // The API has no translator parameter; the same inputs always give the same cells.
        var a = StatusLine.Build(new DateTime(2026, 1, 1, 9, 30, 0), 3, 9, true, null);
        var b = StatusLine.Build(new DateTime(2026, 1, 1, 9, 30, 0), 3, 9, true, null);
        Assert.Equal(a.StandardCells, b.StandardCells);
    }
}

public class WordWrapTests
{
    private static byte[] Cells(string pattern) => FakeTranslator.Cells(pattern);

    [Fact]
    public void Whole_word_moves_to_the_next_20_cell_line()
    {
        // jy-a11y wrapHex pads only the line a word leaves; it never pads the end.
        byte[] wrapped = WordWrap.WrapCells(Cells(new string('a', 17) + " bbbbb"));
        Assert.Equal(25, wrapped.Length);
        Assert.Equal(Cells(new string('a', 17)).Concat(new byte[3]), wrapped[..20]);
        Assert.Equal(Cells("bbbbb"), wrapped[20..]);
    }

    [Fact]
    public void Exact_fit_overlong_word_and_blank_input()
    {
        Assert.Equal(20, WordWrap.WrapCells(Cells(new string('a', 14) + " bbbbb")).Length); // 14 + 1 + 5 = 20 fits
        byte[] longWord = WordWrap.WrapCells(Cells(new string('a', 45)));
        Assert.Equal(45, longWord.Count(c => c != 0)); // no cell lost
        Assert.Empty(WordWrap.WrapCells(Cells("   ")));
    }

    [Fact]
    public void Wrapping_preserves_every_nonblank_cell()
    {
        string text = string.Join(" ", Enumerable.Range(1, 40).Select(i => new string('x', i % 9 + 1)));
        byte[] input = Cells(text);
        Assert.Equal(input.Count(c => c != 0), WordWrap.WrapCells(input).Count(c => c != 0));
    }
}

public class FrameComposerTests
{
    private static bool PinAt(byte[] graphic, int x, int y) =>
        (graphic[(y / 4) * TactileGeometry.HardwareColumns + x / 2] & (1 << ((x % 2) * 4 + y % 4))) != 0;

    private static byte[] Rows(int rows, Func<int, byte> cell) => Enumerable.Range(0, rows * 20).Select(cell).ToArray();

    [Fact]
    public void Preview_uses_five_current_lines_two_upcoming_lines_x_stride_3_and_row_26_divider()
    {
        byte full = 0xFF;
        var frame = FrameComposer.Compose(Rows(5, _ => full), Rows(2, _ => full), [], DisplayMode.Previews, BufferOffsets.Zero);
        for (int x = 0; x < 60; x++)
        {
            Assert.True(PinAt(frame.Graphic, x, 26), $"divider pin {x}");
            Assert.False(PinAt(frame.Graphic, x, 25));
            Assert.False(PinAt(frame.Graphic, x, 27));
        }

        // Current rows at y=0,5,10,15,20 (4 pin rows each), upcoming at 28 and 33.
        foreach (int y0 in TactileGeometry.CurrentRowStarts.Concat(TactileGeometry.UpcomingRowStarts))
        {
            for (int c = 0; c < 20; c++)
            {
                Assert.True(PinAt(frame.Graphic, c * 3, y0) && PinAt(frame.Graphic, c * 3 + 1, y0 + 3));
                Assert.False(PinAt(frame.Graphic, c * 3 + 2, y0)); // blank pin column between cells
            }

            Assert.False(PinAt(frame.Graphic, 0, y0 + 4)); // blank pin row between lines
        }
    }

    [Fact]
    public void All_256_patterns_survive_repacking_at_region_edges()
    {
        int[] positions = [0, 19, 20, 99]; // first, row end, second row start, last current cell
        for (int value = 0; value < 256; value++)
        {
            foreach (int position in positions)
            {
                var cells = new byte[100];
                cells[position] = (byte)value;
                var frame = FrameComposer.Compose(cells, Rows(2, _ => (byte)value), [], DisplayMode.Previews, BufferOffsets.Zero);
                int x = position % 20 * 3, y = TactileGeometry.CurrentRowStarts[position / 20];
                byte g = BrailleCells.StandardToGraphic((byte)value);
                for (int dx = 0; dx < 2; dx++)
                {
                    for (int dy = 0; dy < 4; dy++)
                    {
                        Assert.Equal((g & (1 << (dx * 4 + dy))) != 0, PinAt(frame.Graphic, x + dx, y + dy));
                    }
                }
            }
        }
    }

    [Fact]
    public void Notes_use_eight_lines_of_twenty_cells()
    {
        var frame = FrameComposer.Compose([], [], Rows(8, _ => 0xFF), DisplayMode.Notes, BufferOffsets.Zero);
        Assert.Equal(160, frame.Notes.Capacity);
        foreach (int y0 in TactileGeometry.NotesRowStarts)
        {
            Assert.True(PinAt(frame.Graphic, 0, y0) && PinAt(frame.Graphic, 58, y0 + 3));
        }

        Assert.False(PinAt(frame.Graphic, 0, 26) && PinAt(frame.Graphic, 2, 26)); // no divider in notes mode
    }

    [Fact]
    public void Current_only_uses_all_eight_rows_without_a_divider_or_upcoming_pins()
    {
        var current = Rows(9, i => i < 160 ? (byte)0xFF : (byte)0x01);
        var upcoming = Rows(4, _ => 0xFF);
        var frame = FrameComposer.Compose(current, upcoming, [], DisplayMode.CurrentOnly, BufferOffsets.Zero);
        Assert.Equal(new PageInfo(0, 2, 160, 180), frame.Current);
        for (int y = 0; y < 40; y++)
        {
            for (int x = 0; x < 60; x++)
            {
                Assert.Equal(y % 5 < 4 && x % 3 < 2, PinAt(frame.Graphic, x, y));
            }
        }

        var last = FrameComposer.Compose(current, upcoming, [], DisplayMode.CurrentOnly, new BufferOffsets(9, 1, 0));
        Assert.Equal(1, last.Current.Offset);
        Assert.Equal(1, last.Upcoming.Offset); // remembered, but never drawn
        Assert.True(PinAt(last.Graphic, 57, 0));
        Assert.All(last.Graphic.Skip(TactileGeometry.HardwareColumns), b => Assert.Equal((byte)0, b));
    }

    [Fact]
    public void Current_and_upcoming_pages_clamp_independently()
    {
        byte[] current = Rows(12, i => (byte)(i / 100 + 1)); // 3 pages of 100
        byte[] upcoming = Rows(5, i => (byte)(i / 40 + 1));  // 3 pages of 40
        var frame = FrameComposer.Compose(current, upcoming, [], DisplayMode.Previews, new BufferOffsets(9, 1, 0));
        Assert.Equal(2, frame.Current.Offset); // clamped
        Assert.Equal(1, frame.Upcoming.Offset); // untouched
        Assert.Equal(3, frame.Current.Count);
        Assert.Equal(3, frame.Upcoming.Count);
    }

    [Fact]
    public void Empty_upcoming_clears_old_pins_and_rows_must_be_complete()
    {
        var frame = FrameComposer.Compose(Rows(1, _ => 0xFF), [], [], DisplayMode.Previews, BufferOffsets.Zero);
        for (int y = 28; y < 40; y++)
        {
            for (int x = 0; x < 60; x++)
            {
                Assert.False(PinAt(frame.Graphic, x, y));
            }
        }

        Assert.Throws<ArgumentException>(() => FrameComposer.Compose(new byte[21], [], [], DisplayMode.Previews, BufferOffsets.Zero));
    }
}
