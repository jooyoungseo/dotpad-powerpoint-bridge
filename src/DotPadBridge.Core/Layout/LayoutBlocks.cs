namespace DotPadBridge.Core.Layout;

public enum TextAlignment
{
    Left,
    Center,
    Right,
}

/// <summary>
/// Kind of a text leaf. As in jy-a11y preview.js, Heading and Paragraph get one blank
/// separator row after them (unless last in their block list); the others stay compact.
/// </summary>
public enum TextKind
{
    Heading,
    Paragraph,
    Line,
    ListItem,
    Image,
    TableCell,
    Message,
}

public sealed record ListInfo(int Depth, string Marker);

public abstract record LayoutBlock;

/// <summary>One text leaf. Text may contain '\n' (explicit line breaks).</summary>
public sealed record TextBlock(string Text, TextKind Kind, TextAlignment Align = TextAlignment.Left, ListInfo? List = null) : LayoutBlock
{
    public bool AddsSeparatorRow => List is null && Kind is TextKind.Heading or TextKind.Paragraph;
}

/// <summary>Columns laid out side by side when the 20-cell grid allows (else stacked).</summary>
public sealed record ColumnsBlock(IReadOnlyList<IReadOnlyList<LayoutBlock>> Columns, TextAlignment Align = TextAlignment.Left) : LayoutBlock;
