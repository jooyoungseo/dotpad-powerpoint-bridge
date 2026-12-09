namespace DotPadBridge.Core.Layout;

/// <summary>
/// Semantic formatter ported from jy-a11y preview.js (format/render/lineCells).
/// Produces complete rows of <c>width</c> cells. Headings and paragraphs stay distinct,
/// explicit line breaks, list markers and indentation, and left/center/right alignment
/// are kept; words wrap on translated cell widths and only overlong words split.
/// No bold/italic indicators are added. Cells are in STANDARD order (blank = 0).
/// </summary>
public static class PreviewFormatter
{
    /// <summary>Collects every text leaf in translation order (markers, then each line part).</summary>
    public static List<string> CollectLeaves(IReadOnlyList<LayoutBlock> blocks)
    {
        var found = new List<string>();
        Collect(blocks, found);
        return found;
    }

    private static void Collect(IReadOnlyList<LayoutBlock> blocks, List<string> found)
    {
        foreach (LayoutBlock block in blocks)
        {
            if (block is ColumnsBlock columns)
            {
                foreach (var column in columns.Columns)
                {
                    Collect(column, found);
                }
            }
            else if (block is TextBlock text)
            {
                if (text.List is not null)
                {
                    found.Add(text.List.Marker);
                }

                found.AddRange(text.Text.Split('\n'));
            }
        }
    }

    /// <summary>
    /// Formats blocks. <paramref name="translate"/> receives each raw leaf (unnormalized, as
    /// the web version) and returns standard cells; every leaf is translated, in order, before
    /// any row is built so one table configuration is used for the whole layout.
    /// </summary>
    public static List<byte[]> Format(IReadOnlyList<LayoutBlock> blocks, Func<string, byte[]> translate, int width = TactileGeometry.TextColumns)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        var leaves = CollectLeaves(blocks);
        var translated = new Queue<byte[]>(leaves.Count);
        foreach (string leaf in leaves)
        {
            translated.Enqueue(translate(leaf));
        }

        return Render(blocks, translated, width);
    }

    public static byte[] Flatten(List<byte[]> rows)
    {
        var all = new byte[rows.Sum(r => r.Length)];
        int at = 0;
        foreach (byte[] row in rows)
        {
            row.CopyTo(all, at);
            at += row.Length;
        }

        return all;
    }

    private static List<byte> Blank(int n) => [.. new byte[Math.Max(0, n)]];

    private static List<byte> Trim(byte[] cells)
    {
        var list = new List<byte>(cells);
        while (list.Count > 0 && list[0] == 0)
        {
            list.RemoveAt(0);
        }

        while (list.Count > 0 && list[^1] == 0)
        {
            list.RemoveAt(list.Count - 1);
        }

        return list;
    }

    private static byte[] Pad(List<byte> row, int width)
    {
        var result = new byte[width];
        for (int i = 0; i < width && i < row.Count; i++)
        {
            result[i] = row[i];
        }

        return result;
    }

    private static int LeadingIndent(string part)
    {
        int n = 0;
        foreach (char c in part)
        {
            if (c == ' ')
            {
                n += 1;
            }
            else if (c == '\t')
            {
                n += 2;
            }
            else
            {
                break;
            }
        }

        return n;
    }

    private static List<byte[]> LineCells(TextBlock item, Queue<byte[]> translated, int width)
    {
        var result = new List<byte[]>();
        ListInfo? list = item.List;
        List<byte> marker = list is not null ? Trim(translated.Dequeue()) : [];
        string[] parts = item.Text.Split('\n');
        for (int partIndex = 0; partIndex < parts.Length; partIndex++)
        {
            string part = parts[partIndex];
            List<byte> content = Trim(translated.Dequeue());
            // Translators may trim whitespace, so retain source indentation ourselves.
            int indent = (list is not null ? list.Depth * 2 : 0) + LeadingIndent(part);
            // A marker is followed by a deliberate blank even when the translator trims it.
            int markerGap = marker.Count > 0 ? 1 : 0;
            indent = Math.Min(indent, Math.Max(0, width - marker.Count - markerGap - 1));
            var first = Blank(indent);
            first.AddRange(partIndex == 0 ? marker : Blank(marker.Count));
            first.AddRange(Blank(markerGap));
            var hanging = Blank(Math.Min(width - 1, marker.Count + markerGap >= width ? indent : indent + marker.Count + markerGap));
            var row = new List<byte>(first);
            bool usedContent = false;
            // An unusually long ordered-list marker can occupy complete rows; keep it all.
            while (row.Count >= width)
            {
                result.Add([.. row.GetRange(0, width)]);
                row.RemoveRange(0, width);
            }

            void Flush()
            {
                result.Add(Pad(row, width));
                row = new List<byte>(hanging);
            }

            // Split on blank cells so words move intact.
            var words = new List<List<byte>>();
            var gaps = new List<List<byte>>();
            var run = new List<byte>();
            foreach (byte cell in content)
            {
                if (cell == 0)
                {
                    if (run.Count > 0)
                    {
                        words.Add(run);
                        run = [];
                    }

                    if (gaps.Count < words.Count)
                    {
                        gaps.Add([]);
                    }

                    gaps[^1].Add(cell);
                }
                else
                {
                    run.Add(cell);
                }
            }

            if (run.Count > 0)
            {
                words.Add(run);
            }

            for (int i = 0; i < words.Count; i++)
            {
                List<byte> gap = usedContent ? (i >= 1 && i - 1 < gaps.Count ? gaps[i - 1] : [0]) : [];
                List<byte> word = words[i];
                if (row.Count + gap.Count + word.Count <= width)
                {
                    row.AddRange(gap);
                    row.AddRange(word);
                    usedContent = true;
                    continue;
                }

                if (usedContent || row.Count > first.Count)
                {
                    Flush();
                }

                var remaining = new List<byte>(word);
                while (remaining.Count > 0)
                {
                    int room = Math.Max(1, width - row.Count);
                    int take = Math.Min(room, remaining.Count);
                    row.AddRange(remaining.GetRange(0, take));
                    remaining.RemoveRange(0, take);
                    usedContent = true;
                    if (remaining.Count > 0)
                    {
                        Flush();
                    }
                }
            }

            if (words.Count == 0 && row.Count == 0)
            {
                row = Blank(width);
            }

            result.Add(Pad(row, width));
        }

        return result;
    }

    private static List<byte[]> Render(IReadOnlyList<LayoutBlock> blocks, Queue<byte[]> translated, int width)
    {
        var rows = new List<byte[]>();
        for (int b = 0; b < blocks.Count; b++)
        {
            LayoutBlock block = blocks[b];
            if (block is ColumnsBlock columns)
            {
                int count = columns.Columns.Count;
                const int gap = 1;
                if (count == 0 || count * 6 + (count - 1) * gap > width)
                {
                    foreach (var column in columns.Columns)
                    {
                        rows.AddRange(Render(column, translated, width));
                    }
                }
                else
                {
                    int columnWidth = (width - (count - 1) * gap) / count;
                    var rendered = columns.Columns.Select(c => Render(c, translated, columnWidth)).ToList();
                    int height = rendered.Count == 0 ? 0 : rendered.Max(c => c.Count);
                    for (int y = 0; y < height; y++)
                    {
                        var row = new List<byte>(width);
                        for (int x = 0; x < count; x++)
                        {
                            row.AddRange(y < rendered[x].Count ? rendered[x][y] : new byte[columnWidth]);
                            if (x < count - 1)
                            {
                                row.Add(0);
                            }
                        }

                        rows.Add(Pad(row, width));
                    }
                }
            }
            else if (block is TextBlock item)
            {
                foreach (byte[] row in LineCells(item, translated, width))
                {
                    int useful = row.Count(x => x != 0);
                    if (useful > 0 && item.Align != TextAlignment.Left)
                    {
                        int start = Array.FindIndex(row, x => x != 0);
                        int end = Array.FindLastIndex(row, x => x != 0);
                        int length = end - start + 1;
                        int offset = item.Align == TextAlignment.Right ? width - length : (width - length) / 2;
                        var aligned = new byte[width];
                        Array.Copy(row, start, aligned, offset, length);
                        rows.Add(aligned);
                    }
                    else
                    {
                        rows.Add(row);
                    }
                }

                // Visual text blocks keep a tactile blank boundary; list items stay compact.
                if (item.AddsSeparatorRow && b != blocks.Count - 1)
                {
                    rows.Add(new byte[width]);
                }
            }
        }

        return rows;
    }
}
