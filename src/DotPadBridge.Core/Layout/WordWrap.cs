namespace DotPadBridge.Core.Layout;

/// <summary>Port of jy-a11y core.js wrapHex: word wrap on blank cells; only overlong words split.</summary>
public static class WordWrap
{
    public static byte[] WrapCells(ReadOnlySpan<byte> cells, int width = TactileGeometry.TextColumns)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        var output = new List<byte>(cells.Length + width);
        int column = 0, gap = 0;
        for (int i = 0; i < cells.Length;)
        {
            if (cells[i] == 0)
            {
                gap++;
                i++;
                continue;
            }

            int end = i;
            while (end < cells.Length && cells[end] != 0)
            {
                end++;
            }

            int length = end - i;
            if (column != 0 && column + gap + length > width)
            {
                output.AddRange(new byte[width - column]);
                column = 0;
            }
            else if (column != 0 && gap != 0)
            {
                output.AddRange(new byte[gap]);
                column += gap;
            }

            // Whole words start on a fresh line if they cannot fit. A word longer than the
            // entire line is the sole hard-wrap exception; no cells are lost.
            for (; i < end; i++)
            {
                output.Add(cells[i]);
                column = (column + 1) % width;
            }

            gap = 0;
        }

        return [.. output];
    }
}
