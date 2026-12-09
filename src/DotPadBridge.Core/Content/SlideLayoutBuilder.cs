using System.Globalization;
using System.Text;
using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Layout;

namespace DotPadBridge.Core.Content;

public sealed record ReadingOptions(ReadingOrderMode Mode = ReadingOrderMode.Auto, bool ColumnsSideBySide = false);

public sealed record SlideLayout(IReadOnlyList<LayoutBlock> Blocks, bool ContainsHangul, IReadOnlyList<UnsupportedAnimation> Unsupported)
{
    public static readonly SlideLayout Empty = new([], false, []);
}

/// <summary>
/// Turns a slide (or its notes) into semantic layout blocks for <see cref="PreviewFormatter"/>.
/// <list type="bullet">
/// <item>Titles become headings; bulleted paragraphs become list items (depth = indent level − 1,
/// marker "- " or the number); other paragraphs are compact lines, with one blank separator row
/// after the last paragraph of each text frame (jy-a11y keeps a blank row after h/p blocks).</item>
/// <item>Pictures, charts, media and OLE objects contribute their alternative text (charts fall
/// back to their title); decorative objects and footer/date/slide-number placeholders are skipped.
/// Master/layout artwork is never read because only the slide's own shapes are inspected.</item>
/// <item>Tables read row by row, cell by cell. SmartArt nodes read as an outline. Groups stay together.</item>
/// <item>Content hidden by the animation state is omitted; nothing appears before its build.</item>
/// </list>
/// </summary>
public static class SlideLayoutBuilder
{
    public static SlideLayout Build(RawSlide slide, VisibilityState visibility, ReadingOptions options)
    {
        var blocks = new List<LayoutBlock>();
        var text = new StringBuilder();
        foreach (ReadingNode node in ReadingOrder.Order(slide.Shapes, options.Mode))
        {
            Emit(node, blocks, visibility, options, text);
        }

        return new SlideLayout(blocks, TextNormalization.ContainsHangul(text.ToString()), visibility.Unsupported);
    }

    private static void Emit(ReadingNode node, List<LayoutBlock> blocks, VisibilityState visibility, ReadingOptions options, StringBuilder text)
    {
        switch (node)
        {
            case ColumnNode columns when options.ColumnsSideBySide:
                var built = new List<IReadOnlyList<LayoutBlock>>();
                foreach (var column in columns.Columns)
                {
                    var columnBlocks = new List<LayoutBlock>();
                    foreach (ReadingNode child in column)
                    {
                        Emit(child, columnBlocks, visibility, options, text);
                    }

                    if (columnBlocks.Count > 0)
                    {
                        built.Add(columnBlocks);
                    }
                }

                if (built.Count > 1)
                {
                    blocks.Add(new ColumnsBlock(built));
                }
                else if (built.Count == 1)
                {
                    blocks.AddRange(built[0]);
                }

                break;
            case ColumnNode sequential:
                foreach (var column in sequential.Columns)
                {
                    foreach (ReadingNode child in column)
                    {
                        Emit(child, blocks, visibility, options, text);
                    }
                }

                break;
            case ShapeNode { Shape: var shape }:
                EmitShape(shape, blocks, visibility, options, text, visibility.IsShapeVisible(shape.Id));
                break;
        }
    }

    private static void EmitShape(RawShape shape, List<LayoutBlock> blocks, VisibilityState visibility, ReadingOptions options, StringBuilder text, bool visible)
    {
        if (!visible)
        {
            return;
        }

        switch (shape.Kind)
        {
            case ShapeKind.Group:
                foreach (ReadingNode child in ReadingOrder.Order(shape.ChildShapes, options.Mode))
                {
                    // Members of a group are animated with the group.
                    if (child is ShapeNode { Shape: var member })
                    {
                        EmitShape(member, blocks, VisibilityState.Everything, options, text, true);
                    }
                    else
                    {
                        Emit(child, blocks, VisibilityState.Everything, options, text);
                    }
                }

                return;
            case ShapeKind.Table:
                foreach (var row in shape.TableCells ?? [])
                {
                    foreach (var cell in row)
                    {
                        foreach (RawParagraph p in cell.Where(p => !string.IsNullOrWhiteSpace(p.Text)))
                        {
                            Add(blocks, text, new TextBlock(CleanText(p.Text), TextKind.TableCell, p.Align));
                        }
                    }
                }

                return;
            case ShapeKind.SmartArt:
                var nodes = (shape.SmartArtNodes ?? []).Where(n => !string.IsNullOrWhiteSpace(n.Text)).ToList();
                if (nodes.Count == 0 && !string.IsNullOrWhiteSpace(shape.AltText))
                {
                    Add(blocks, text, new TextBlock(CleanText(shape.AltText!), TextKind.Image));
                }

                foreach (RawSmartArtNode n in nodes)
                {
                    Add(blocks, text, new TextBlock(CleanText(n.Text), TextKind.ListItem, TextAlignment.Left, new ListInfo(Math.Max(0, n.Level - 1), "- ")));
                }

                return;
        }

        bool hasText = shape.Paragraphs.Any(p => !string.IsNullOrWhiteSpace(p.Text));
        if (!hasText)
        {
            string? description = !string.IsNullOrWhiteSpace(shape.AltText) ? shape.AltText
                : shape.Kind == ShapeKind.Chart ? shape.ChartTitle : null;
            if (!shape.Decorative && !string.IsNullOrWhiteSpace(description))
            {
                Add(blocks, text, new TextBlock(CleanText(description!), TextKind.Image));
            }

            return;
        }

        var paragraphs = shape.Paragraphs
            .Where(p => !string.IsNullOrWhiteSpace(p.Text) && visibility.IsParagraphVisible(shape.Id, shape.Paragraphs, p.Index))
            .ToList();
        int lastPlain = paragraphs.FindLastIndex(p => p.Bullet == BulletKind.None);
        for (int i = 0; i < paragraphs.Count; i++)
        {
            RawParagraph p = paragraphs[i];
            string content = CleanText(p.Text);
            if (shape.IsTitle)
            {
                Add(blocks, text, new TextBlock(content, i == paragraphs.Count - 1 ? TextKind.Heading : TextKind.Line, p.Align));
            }
            else if (p.Bullet != BulletKind.None)
            {
                var list = new ListInfo(Math.Max(0, p.IndentLevel - 1), BulletMarkers.Marker(p));
                Add(blocks, text, new TextBlock(content, TextKind.ListItem, p.Align, list));
            }
            else
            {
                Add(blocks, text, new TextBlock(content, i == lastPlain ? TextKind.Paragraph : TextKind.Line, p.Align));
            }
        }
    }

    private static void Add(List<LayoutBlock> blocks, StringBuilder text, TextBlock block)
    {
        blocks.Add(block);
        text.Append(block.Text).Append('\n');
    }

    /// <summary>PowerPoint uses \r between paragraphs and \v (11) for line breaks.</summary>
    public static string CleanText(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace('\v', '\n').Replace('\u2028', '\n').TrimEnd('\n');

    /// <summary>
    /// Speaker notes: each paragraph on its own row (the web version flattened notes into one
    /// run; PowerPoint notes keep paragraph rows here). Bullets keep their markers; runs of empty
    /// paragraphs collapse to one blank row; leading/trailing empty paragraphs are dropped.
    /// </summary>
    public static IReadOnlyList<LayoutBlock> BuildNotes(IReadOnlyList<RawParagraph> notes)
    {
        var blocks = new List<LayoutBlock>();
        bool pendingBlank = false;
        foreach (RawParagraph p in notes)
        {
            if (string.IsNullOrWhiteSpace(p.Text))
            {
                pendingBlank = blocks.Count > 0;
                continue;
            }

            if (pendingBlank)
            {
                blocks.Add(new TextBlock(string.Empty, TextKind.Line));
                pendingBlank = false;
            }

            string content = CleanText(p.Text);
            blocks.Add(p.Bullet != BulletKind.None
                ? new TextBlock(content, TextKind.ListItem, TextAlignment.Left, new ListInfo(Math.Max(0, p.IndentLevel - 1), BulletMarkers.Marker(p)))
                : new TextBlock(content, TextKind.Line));
        }

        return blocks;
    }
}

/// <summary>List markers. Unnumbered bullets use "- " like jy-a11y; numbers follow PpNumberedBulletStyle.</summary>
public static class BulletMarkers
{
    public static string Marker(RawParagraph p)
    {
        if (p.Bullet != BulletKind.Numbered)
        {
            return "- ";
        }

        int n = Math.Max(1, p.BulletNumber);
        string arabic = n.ToString(CultureInfo.InvariantCulture);
        return p.NumberStyle switch
        {
            0 => Alpha(n, false) + ". ",      // ppBulletAlphaLCPeriod
            1 => Alpha(n, true) + ". ",       // ppBulletAlphaUCPeriod
            2 => arabic + ") ",               // ppBulletArabicParenRight
            3 => arabic + ". ",               // ppBulletArabicPeriod
            4 => "(" + Roman(n, false) + ") ",
            5 => Roman(n, false) + ") ",
            6 => Roman(n, false) + ". ",
            7 => Roman(n, true) + ". ",
            8 => "(" + Alpha(n, false) + ") ",
            9 => Alpha(n, false) + ") ",
            10 => "(" + Alpha(n, true) + ") ",
            11 => Alpha(n, true) + ") ",
            12 => "(" + arabic + ") ",
            13 => arabic + " ",               // ppBulletArabicPlain
            14 => "(" + Roman(n, true) + ") ",
            15 => Roman(n, true) + ") ",
            _ => arabic + ". ",
        };
    }

    private static string Alpha(int n, bool upper)
    {
        var builder = new StringBuilder();
        while (n > 0)
        {
            n--;
            builder.Insert(0, (char)((upper ? 'A' : 'a') + n % 26));
            n /= 26;
        }

        return builder.ToString();
    }

    private static string Roman(int n, bool upper)
    {
        if (n is <= 0 or >= 4000)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        (int Value, string Text)[] table = [(1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"), (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")];
        var builder = new StringBuilder();
        foreach (var (value, text) in table)
        {
            while (n >= value)
            {
                builder.Append(text);
                n -= value;
            }
        }

        return upper ? builder.ToString().ToUpperInvariant() : builder.ToString();
    }
}
