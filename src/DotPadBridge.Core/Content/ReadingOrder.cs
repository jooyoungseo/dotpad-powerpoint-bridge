namespace DotPadBridge.Core.Content;

public enum ReadingOrderMode
{
    /// <summary>Title placeholders first, then column-aware geometric order (recursive XY-cut).</summary>
    Auto = 0,

    /// <summary>PowerPoint shape order (z-order, as in the Selection / Reading Order pane).</summary>
    ShapeOrder = 1,
}

public abstract record ReadingNode;

public sealed record ShapeNode(RawShape Shape) : ReadingNode;

/// <summary>Side-by-side columns found by the XY-cut, left to right.</summary>
public sealed record ColumnNode(IReadOnlyList<IReadOnlyList<ReadingNode>> Columns) : ReadingNode;

/// <summary>
/// Reading order of the readable shapes on a slide.
/// <para>
/// Neither the shape collection order nor a plain top-left coordinate sort is always right,
/// so Auto mode combines semantics and layout: title placeholders come first, then the
/// remaining shapes are split recursively — by vertical whitespace gaps into columns
/// (read left column first) and otherwise by horizontal gaps into rows (top to bottom).
/// Groups are kept together and ordered inside. Shapes that overlap so no clean cut exists
/// fall back to PowerPoint's shape order. Known limits (documented): a 2×2 grid reads
/// column by column; free-form overlapping layouts follow shape order.
/// </para>
/// </summary>
public static class ReadingOrder
{
    /// <summary>Overlap (points) still treated as a gap, absorbing small alignment errors.</summary>
    public const double Tolerance = 6.0;

    public static bool IsReadable(RawShape shape)
    {
        if (!shape.Visible || shape.IsChrome)
        {
            return false;
        }

        return shape.Kind switch
        {
            ShapeKind.Group => shape.ChildShapes.Any(IsReadable),
            ShapeKind.Table => shape.TableCells?.Any(r => r.Any(c => c.Any(p => !string.IsNullOrWhiteSpace(p.Text)))) == true,
            ShapeKind.SmartArt => shape.SmartArtNodes?.Any(n => !string.IsNullOrWhiteSpace(n.Text)) == true || HasAlt(shape),
            ShapeKind.Chart => !shape.Decorative && (HasAlt(shape) || !string.IsNullOrWhiteSpace(shape.ChartTitle)),
            ShapeKind.Text => shape.Paragraphs.Any(p => !string.IsNullOrWhiteSpace(p.Text)) || (!shape.Decorative && HasAlt(shape)),
            _ => shape.Paragraphs.Any(p => !string.IsNullOrWhiteSpace(p.Text)) || (!shape.Decorative && HasAlt(shape)),
        };
    }

    private static bool HasAlt(RawShape shape) => !string.IsNullOrWhiteSpace(shape.AltText);

    public static IReadOnlyList<ReadingNode> Order(IReadOnlyList<RawShape> shapes, ReadingOrderMode mode)
    {
        var items = shapes.Where(IsReadable).ToList();
        if (mode == ReadingOrderMode.ShapeOrder)
        {
            return items.OrderBy(s => s.ZOrder).Select(s => (ReadingNode)new ShapeNode(s)).ToList();
        }

        var result = new List<ReadingNode>();
        result.AddRange(items.Where(s => s.IsTitle).OrderBy(s => s.ZOrder).Select(s => new ShapeNode(s)));
        result.AddRange(Cut(items.Where(s => !s.IsTitle).ToList()));
        return result;
    }

    private static List<ReadingNode> Cut(List<RawShape> items)
    {
        if (items.Count <= 1)
        {
            return items.Select(s => (ReadingNode)new ShapeNode(s)).ToList();
        }

        var columns = Split(items, s => s.Bounds.Left, s => s.Bounds.Right);
        if (columns.Count > 1)
        {
            return [new ColumnNode(columns.Select(Cut).ToList())];
        }

        var rows = Split(items, s => s.Bounds.Top, s => s.Bounds.Bottom);
        if (rows.Count > 1)
        {
            return rows.SelectMany(Cut).ToList();
        }

        // No clean cut (overlapping shapes): the author's shape order decides.
        return items.OrderBy(s => s.ZOrder).Select(s => (ReadingNode)new ShapeNode(s)).ToList();
    }

    /// <summary>Groups items whose [start, end) projections overlap by more than the tolerance.</summary>
    private static List<List<RawShape>> Split(List<RawShape> items, Func<RawShape, double> start, Func<RawShape, double> end)
    {
        var sorted = items.OrderBy(start).ThenBy(s => s.ZOrder).ToList();
        var bands = new List<List<RawShape>>();
        double bandEnd = double.NegativeInfinity;
        foreach (RawShape item in sorted)
        {
            if (bands.Count == 0 || start(item) >= bandEnd - Tolerance)
            {
                bands.Add([item]);
                bandEnd = end(item);
            }
            else
            {
                bands[^1].Add(item);
                bandEnd = Math.Max(bandEnd, end(item));
            }
        }

        return bands;
    }
}
