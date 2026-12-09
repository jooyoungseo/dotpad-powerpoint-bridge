using DotPadBridge.Core.Layout;

namespace DotPadBridge.Core.Content;

// PowerPoint-neutral snapshot of a slide, filled by the Windows COM adapter and by tests.

public enum ShapeKind
{
    Text,
    Picture,
    Graphic,
    Chart,
    Table,
    Group,
    SmartArt,
    Media,
    Ole,
    Other,
}

public enum PlaceholderKind
{
    None,
    Title,
    CenterTitle,
    VerticalTitle,
    Subtitle,
    Body,
    VerticalBody,
    Object,
    VerticalObject,
    Chart,
    Table,
    Picture,
    SlideNumber,
    Header,
    Footer,
    Date,
    Other,
}

public enum BulletKind
{
    None,
    Unnumbered,
    Numbered,
    Picture,
}

public readonly record struct Bounds(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;

    public double Bottom => Top + Height;
}

/// <summary>A paragraph. <see cref="Index"/> is 1-based in its text frame (as Effect.Paragraph).</summary>
public sealed record RawParagraph(
    int Index,
    string Text,
    int IndentLevel = 1,
    BulletKind Bullet = BulletKind.None,
    int BulletNumber = 0,
    int NumberStyle = 3,
    TextAlignment Align = TextAlignment.Left);

public sealed record RawSmartArtNode(string Text, int Level);

public sealed record RawShape(
    int Id,
    string Name,
    ShapeKind Kind,
    Bounds Bounds,
    int ZOrder,
    IReadOnlyList<RawParagraph> Paragraphs,
    PlaceholderKind Placeholder = PlaceholderKind.None,
    string? AltText = null,
    bool Decorative = false,
    bool Visible = true,
    IReadOnlyList<RawShape>? Children = null,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<RawParagraph>>>? TableCells = null,
    IReadOnlyList<RawSmartArtNode>? SmartArtNodes = null,
    string? ChartTitle = null)
{
    public bool IsTitle => Placeholder is PlaceholderKind.Title or PlaceholderKind.CenterTitle or PlaceholderKind.VerticalTitle;

    public bool IsChrome => Placeholder is PlaceholderKind.SlideNumber or PlaceholderKind.Header or PlaceholderKind.Footer or PlaceholderKind.Date;

    public IReadOnlyList<RawShape> ChildShapes => Children ?? [];
}

public sealed record RawSlide(
    int SlideId,
    int SlideIndex,
    IReadOnlyList<RawShape> Shapes,
    AnimationTimeline Animation,
    IReadOnlyList<RawParagraph> Notes,
    bool Hidden = false)
{
    /// <summary>True if the notes contain any non-blank text.</summary>
    public bool HasNotes => Notes.Any(p => !string.IsNullOrWhiteSpace(p.Text));
}
