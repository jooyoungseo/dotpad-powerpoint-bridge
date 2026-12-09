using System.Globalization;
using DotPadBridge.Core.Content;
using DotPadBridge.Core.Layout;

namespace DotPadBridge.Windows.PowerPoint;

/// <summary>
/// Reads one slide from PowerPoint's object model (late bound) into the neutral
/// <see cref="RawSlide"/>. Read-only: no property is ever set, and the notes page is only
/// opened when Slide.HasNotesPage says it exists, so the presentation is not dirtied.
/// Constants come from the installed type libraries (docs/reference/powerpoint-typelib.txt).
/// Must run on the PowerPoint STA thread.
/// </summary>
internal static class SlideExtractor
{
    private const int MsoGroup = 6, MsoPlaceholder = 14, MsoPicture = 13, MsoLinkedPicture = 11, MsoGraphic = 28, MsoLinkedGraphic = 29;
    private const int MsoMedia = 16, MsoEmbeddedOle = 7, MsoLinkedOle = 10, MsoOleControl = 12, MsoChart = 3, MsoTable = 19, MsoSmartArt = 24;
    private const int MsoAnimTypeSet = 8, MsoAnimVisibility = 8;
    private const int PpPlaceholderBody = 2;

    public static RawSlide Extract(object slideObject)
    {
        dynamic slide = slideObject;
        var warnings = new List<string>();
        int id = (int)slide.SlideID;
        int index = (int)slide.SlideIndex;
        bool hidden = Try(() => ComInterop.IsTrue((object)slide.SlideShowTransition.Hidden), false);
        var shapes = new List<RawShape>();
        dynamic collection = slide.Shapes;
        int count = (int)collection.Count;
        for (int i = 1; i <= count; i++)
        {
            try
            {
                shapes.Add(ExtractShape((object)collection.Item(i)));
            }
            catch (Exception ex) when (!ComInterop.IsGone(ex))
            {
                warnings.Add($"shape {i}: {ex.GetType().Name}");
            }
        }

        AnimationTimeline timeline = ExtractTimeline(slideObject, warnings);
        IReadOnlyList<RawParagraph> notes = ExtractNotes(slideObject);
        return new RawSlide(id, index, shapes, timeline with { Warnings = [.. timeline.Warnings, .. warnings] }, notes, hidden);
    }

    private static T Try<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (!ComInterop.IsGone(ex))
        {
            return fallback;
        }
    }

    private static PlaceholderKind MapPlaceholder(int type) => type switch
    {
        1 => PlaceholderKind.Title,
        2 => PlaceholderKind.Body,
        3 => PlaceholderKind.CenterTitle,
        4 => PlaceholderKind.Subtitle,
        5 => PlaceholderKind.VerticalTitle,
        6 => PlaceholderKind.VerticalBody,
        7 => PlaceholderKind.Object,
        8 => PlaceholderKind.Chart,
        12 => PlaceholderKind.Table,
        13 => PlaceholderKind.SlideNumber,
        14 => PlaceholderKind.Header,
        15 => PlaceholderKind.Footer,
        16 => PlaceholderKind.Date,
        17 => PlaceholderKind.VerticalObject,
        18 => PlaceholderKind.Picture,
        _ => PlaceholderKind.Other,
    };

    private static RawShape ExtractShape(object shapeObject)
    {
        dynamic shape = shapeObject;
        int id = (int)shape.Id;
        string name = Try(() => (string)shape.Name, string.Empty);
        int type = Try(() => (int)shape.Type, 0);
        int z = Try(() => (int)shape.ZOrderPosition, 0);
        var bounds = new Bounds(
            Try(() => Convert.ToDouble((object)shape.Left, CultureInfo.InvariantCulture), 0d),
            Try(() => Convert.ToDouble((object)shape.Top, CultureInfo.InvariantCulture), 0d),
            Try(() => Convert.ToDouble((object)shape.Width, CultureInfo.InvariantCulture), 0d),
            Try(() => Convert.ToDouble((object)shape.Height, CultureInfo.InvariantCulture), 0d));
        bool visible = Try(() => ComInterop.IsTrue((object)shape.Visible), true);
        string? alt = Try<string?>(() => (string)shape.AlternativeText, null);
        if (string.IsNullOrWhiteSpace(alt))
        {
            alt = Try<string?>(() => (string)shape.Title, null);
        }

        bool decorative = Try(() => ComInterop.IsTrue((object)shape.Decorative), false); // newer Office only
        var placeholder = PlaceholderKind.None;
        int contained = 0;
        if (type == MsoPlaceholder)
        {
            placeholder = MapPlaceholder(Try(() => (int)shape.PlaceholderFormat.Type, 0));
            contained = Try(() => (int)shape.PlaceholderFormat.ContainedType, 0);
        }

        if (type == MsoGroup)
        {
            var children = new List<RawShape>();
            dynamic items = shape.GroupItems;
            int n = (int)items.Count;
            for (int i = 1; i <= n; i++)
            {
                children.Add(ExtractShape((object)items.Item(i)));
            }

            return new RawShape(id, name, ShapeKind.Group, bounds, z, [], placeholder, alt, decorative, visible, children);
        }

        if (Try(() => ComInterop.IsTrue((object)shape.HasTable), false) || type == MsoTable)
        {
            return new RawShape(id, name, ShapeKind.Table, bounds, z, [], placeholder, alt, decorative, visible, TableCells: ExtractTable((object)shape.Table));
        }

        if (Try(() => ComInterop.IsTrue((object)shape.HasSmartArt), false) || type == MsoSmartArt)
        {
            return new RawShape(id, name, ShapeKind.SmartArt, bounds, z, [], placeholder, alt, decorative, visible, SmartArtNodes: ExtractSmartArt(shapeObject));
        }

        if (Try(() => ComInterop.IsTrue((object)shape.HasChart), false) || type == MsoChart)
        {
            string? title = Try<string?>(() => ComInterop.IsTrue((object)shape.Chart.HasTitle) ? (string)shape.Chart.ChartTitle.Text : null, null);
            return new RawShape(id, name, ShapeKind.Chart, bounds, z, [], placeholder, alt, decorative, visible, ChartTitle: title);
        }

        ShapeKind kind = (type == MsoPlaceholder ? contained : type) switch
        {
            MsoPicture or MsoLinkedPicture => ShapeKind.Picture,
            MsoGraphic or MsoLinkedGraphic => ShapeKind.Graphic,
            MsoMedia => ShapeKind.Media,
            MsoEmbeddedOle or MsoLinkedOle or MsoOleControl => ShapeKind.Ole,
            _ => ShapeKind.Text,
        };
        IReadOnlyList<RawParagraph> paragraphs = [];
        if (Try(() => ComInterop.IsTrue((object)shape.HasTextFrame) && ComInterop.IsTrue((object)shape.TextFrame.HasText), false))
        {
            paragraphs = ExtractParagraphs((object)shape.TextFrame.TextRange);
        }

        if (kind == ShapeKind.Text && paragraphs.Count == 0 && type is not (1 or 5 or 17 or MsoPlaceholder))
        {
            kind = ShapeKind.Other; // lines, connectors and empty autoshapes: only alt text counts
        }

        return new RawShape(id, name, kind, bounds, z, paragraphs, placeholder, alt, decorative, visible);
    }

    internal static IReadOnlyList<RawParagraph> ExtractParagraphs(object textRangeObject)
    {
        dynamic textRange = textRangeObject;
        var result = new List<RawParagraph>();
        int count = (int)textRange.Paragraphs().Count;
        for (int i = 1; i <= count; i++)
        {
            dynamic p = textRange.Paragraphs(i, 1);
            string text = ((string)p.Text).TrimEnd('\r', '\n');
            int level = Try(() => (int)p.IndentLevel, 1);
            var bullet = BulletKind.None;
            int number = 0, style = 3;
            try
            {
                dynamic b = p.ParagraphFormat.Bullet;
                if (ComInterop.IsTrue((object)b.Visible))
                {
                    int bulletType = (int)b.Type;
                    bullet = bulletType switch
                    {
                        1 => BulletKind.Unnumbered,
                        2 => BulletKind.Numbered,
                        3 => BulletKind.Picture,
                        _ => BulletKind.None,
                    };
                    if (bullet == BulletKind.Numbered)
                    {
                        number = Try(() => (int)b.Number, 0);
                        style = Try(() => (int)b.Style, 3);
                    }
                }
            }
            catch (Exception ex) when (!ComInterop.IsGone(ex))
            {
                // keep no bullet
            }

            int alignment = Try(() => (int)p.ParagraphFormat.Alignment, 1);
            var align = alignment switch
            {
                2 => TextAlignment.Center,
                3 => TextAlignment.Right,
                _ => TextAlignment.Left,
            };
            result.Add(new RawParagraph(i, text, Math.Max(1, level), bullet, number, style, align));
        }

        return result;
    }

    private static IReadOnlyList<IReadOnlyList<IReadOnlyList<RawParagraph>>> ExtractTable(object tableObject)
    {
        dynamic table = tableObject;
        var rows = new List<IReadOnlyList<IReadOnlyList<RawParagraph>>>();
        int rowCount = (int)table.Rows.Count;
        int columnCount = (int)table.Columns.Count;
        for (int r = 1; r <= rowCount; r++)
        {
            var cells = new List<IReadOnlyList<RawParagraph>>();
            for (int c = 1; c <= columnCount; c++)
            {
                try
                {
                    dynamic frame = table.Cell(r, c).Shape.TextFrame;
                    cells.Add(ComInterop.IsTrue((object)frame.HasText) ? ExtractParagraphs((object)frame.TextRange) : []);
                }
                catch (Exception ex) when (!ComInterop.IsGone(ex))
                {
                    cells.Add([]);
                }
            }

            rows.Add(cells);
        }

        return rows;
    }

    private static IReadOnlyList<RawSmartArtNode> ExtractSmartArt(object shapeObject)
    {
        dynamic shape = shapeObject;
        var nodes = new List<RawSmartArtNode>();
        dynamic all = shape.SmartArt.AllNodes;
        int count = (int)all.Count;
        for (int i = 1; i <= count; i++)
        {
            dynamic node = all.Item(i);
            string text = Try(() => (string)node.TextFrame2.TextRange.Text, string.Empty);
            int level = Try(() => (int)node.Level, 1);
            nodes.Add(new RawSmartArtNode(text.Replace('\r', ' ').Trim(), level));
        }

        return nodes;
    }

    private static AnimationTimeline ExtractTimeline(object slideObject, List<string> warnings)
    {
        dynamic slide = slideObject;
        var main = new List<AnimationEffect>();
        var interactive = new List<AnimationEffect>();
        try
        {
            dynamic timeline = slide.TimeLine;
            dynamic sequence = timeline.MainSequence;
            int count = (int)sequence.Count;
            for (int i = 1; i <= count; i++)
            {
                if (ExtractEffect((object)sequence.Item(i), warnings, i) is { } effect)
                {
                    main.Add(effect);
                }
            }

            dynamic sequences = timeline.InteractiveSequences;
            int interactiveCount = (int)sequences.Count;
            for (int s = 1; s <= interactiveCount; s++)
            {
                dynamic seq = sequences.Item(s);
                int n = (int)seq.Count;
                for (int i = 1; i <= n; i++)
                {
                    if (ExtractEffect((object)seq.Item(i), warnings, i) is { } effect)
                    {
                        interactive.Add(effect with { Trigger = EffectTrigger.OnShapeClick });
                    }
                }
            }
        }
        catch (Exception ex) when (!ComInterop.IsGone(ex))
        {
            warnings.Add($"timeline: {ex.GetType().Name}");
        }

        return new AnimationTimeline(main, interactive, []);
    }

    private static AnimationEffect? ExtractEffect(object effectObject, List<string> warnings, int index)
    {
        dynamic effect = effectObject;
        int shapeId;
        try
        {
            shapeId = (int)effect.Shape.Id;
        }
        catch (Exception ex) when (!ComInterop.IsGone(ex))
        {
            warnings.Add($"effect {index}: no target shape");
            return null;
        }

        int level = Try(() => (int)effect.EffectInformation.BuildByLevelEffect, 0);
        int paragraph = level is >= 1 and <= 6 ? Try(() => (int)effect.Paragraph, 0) : 0;
        int trigger = Try(() => (int)effect.Timing.TriggerType, 0);
        bool exit = Try(() => ComInterop.IsTrue((object)effect.Exit), false);
        int after = Try(() => (int)effect.EffectInformation.AfterEffect, 0);
        bool rewind = Try(() => ComInterop.IsTrue((object)effect.Timing.RewindAtEnd), false);
        // Exit effects hide (their behaviour list can still contain a "visible" set, as measured
        // on a Fade converted with Exit = msoTrue). Otherwise the last set-visibility behaviour
        // decides: entrances set style.visibility to visible. Emphasis/motion change nothing.
        VisibilityChange change = VisibilityChange.None;
        if (exit)
        {
            change = VisibilityChange.Hide;
        }
        else
        {
            try
            {
                dynamic behaviors = effect.Behaviors;
                int n = (int)behaviors.Count;
                for (int b = 1; b <= n; b++)
                {
                    dynamic behavior = behaviors.Item(b);
                    if ((int)behavior.Type == MsoAnimTypeSet && (int)behavior.SetEffect.Property == MsoAnimVisibility)
                    {
                        string to = Convert.ToString((object)behavior.SetEffect.To, CultureInfo.InvariantCulture) ?? string.Empty;
                        change = to.Equals("hidden", StringComparison.OrdinalIgnoreCase) ? VisibilityChange.Hide : VisibilityChange.Show;
                    }
                }
            }
            catch (Exception ex) when (!ComInterop.IsGone(ex))
            {
                warnings.Add($"effect {index}: behaviours unreadable");
            }
        }

        var kind = trigger is >= 1 and <= 5 ? (EffectTrigger)trigger : EffectTrigger.Other;
        return new AnimationEffect(shapeId, Math.Max(0, paragraph), kind, change, after is >= 0 and <= 3 ? (AfterEffectKind)after : AfterEffectKind.None, rewind);
    }

    private static IReadOnlyList<RawParagraph> ExtractNotes(object slideObject)
    {
        dynamic slide = slideObject;
        try
        {
            if (!ComInterop.IsTrue((object)slide.HasNotesPage))
            {
                return [];
            }

            dynamic shapes = slide.NotesPage.Shapes;
            int count = (int)shapes.Count;
            for (int i = 1; i <= count; i++)
            {
                dynamic shape = shapes.Item(i);
                if ((int)shape.Type == MsoPlaceholder && (int)shape.PlaceholderFormat.Type == PpPlaceholderBody)
                {
                    return ComInterop.IsTrue((object)shape.HasTextFrame) && ComInterop.IsTrue((object)shape.TextFrame.HasText)
                        ? ExtractParagraphs((object)shape.TextFrame.TextRange)
                        : [];
                }
            }
        }
        catch (Exception ex) when (!ComInterop.IsGone(ex))
        {
            // No readable notes.
        }

        return [];
    }
}
