using DotPadBridge.Core.Content;
using DotPadBridge.Core.Layout;
using static DotPadBridge.Core.Tests.Slides;

namespace DotPadBridge.Core.Tests;

public class ReadingOrderTests
{
    private static List<string> Names(IReadOnlyList<ReadingNode> nodes) =>
        nodes.SelectMany(Flatten).ToList();

    private static IEnumerable<string> Flatten(ReadingNode node) => node switch
    {
        ShapeNode s => [s.Shape.Name],
        ColumnNode c => c.Columns.SelectMany(col => col.SelectMany(Flatten)),
        _ => [],
    };

    private static RawShape Box(int id, string name, double left, double top, double width, double height, int z) =>
        Text(id, name, new Bounds(left, top, width, height), z, PlaceholderKind.None, P(1, name));

    [Fact]
    public void Title_first_then_left_column_then_right_column_even_when_shape_order_differs()
    {
        var shapes = new[]
        {
            Box(3, "Right", 500, 150, 400, 300, 0),
            Box(2, "Left", 50, 150, 400, 300, 1),
            Title(1, "Title", 2) with { Name = "Title" },
        };
        Assert.Equal(["Title", "Left", "Right"], Names(ReadingOrder.Order(shapes, ReadingOrderMode.Auto)));
        Assert.Equal(["Right", "Left", "Title"], Names(ReadingOrder.Order(shapes, ReadingOrderMode.ShapeOrder)));
    }

    [Fact]
    public void Comparison_layout_reads_column_by_column()
    {
        var shapes = new[]
        {
            Box(1, "HeadL", 50, 120, 400, 40, 0), Box(2, "HeadR", 500, 120, 400, 40, 1),
            Box(3, "BodyL", 50, 170, 400, 300, 2), Box(4, "BodyR", 500, 170, 400, 300, 3),
        };
        Assert.Equal(["HeadL", "BodyL", "HeadR", "BodyR"], Names(ReadingOrder.Order(shapes, ReadingOrderMode.Auto)));
    }

    [Fact]
    public void Full_width_band_splits_rows_before_columns_and_footnote_stays_last()
    {
        var shapes = new[]
        {
            Box(5, "Footnote", 50, 480, 860, 30, 0),
            Box(4, "ColB", 500, 160, 400, 300, 1),
            Box(3, "ColA", 50, 160, 400, 300, 2),
            Box(2, "Intro", 50, 100, 860, 40, 3),
        };
        Assert.Equal(["Intro", "ColA", "ColB", "Footnote"], Names(ReadingOrder.Order(shapes, ReadingOrderMode.Auto)));
        var nodes = ReadingOrder.Order(shapes, ReadingOrderMode.Auto);
        Assert.IsType<ColumnNode>(nodes[1]);
    }

    [Fact]
    public void Overlapping_shapes_fall_back_to_shape_order_and_small_overlaps_are_tolerated()
    {
        var overlapping = new[] { Box(1, "Back", 100, 100, 400, 300, 0), Box(2, "Front", 150, 150, 400, 300, 1) };
        Assert.Equal(["Back", "Front"], Names(ReadingOrder.Order(overlapping, ReadingOrderMode.Auto)));
        // Columns overlapping by 4 pt (less than the 6 pt tolerance) still split into columns.
        var nearly = new[] { Box(1, "L", 50, 100, 454, 300, 1), Box(2, "R", 500, 100, 400, 300, 0) };
        Assert.IsType<ColumnNode>(Assert.Single(ReadingOrder.Order(nearly, ReadingOrderMode.Auto)));
    }

    [Fact]
    public void Chrome_placeholders_hidden_and_decorative_shapes_are_not_read()
    {
        var shapes = new[]
        {
            Text(1, "Footer", new Bounds(0, 500, 300, 20), 0, PlaceholderKind.Footer, P(1, "Confidential")),
            Text(2, "Num", new Bounds(800, 500, 100, 20), 1, PlaceholderKind.SlideNumber, P(1, "3")),
            Text(3, "Date", new Bounds(400, 500, 100, 20), 2, PlaceholderKind.Date, P(1, "2026")),
            new RawShape(4, "Logo", ShapeKind.Picture, new Bounds(0, 0, 50, 50), 3, [], AltText: "Logo", Decorative: true),
            Box(5, "Hidden", 10, 10, 10, 10, 4) with { Visible = false },
            new RawShape(6, "Photo", ShapeKind.Picture, new Bounds(100, 100, 300, 200), 5, [], AltText: "A chart of results"),
            new RawShape(7, "NoAlt", ShapeKind.Picture, new Bounds(500, 100, 300, 200), 6, []),
        };
        Assert.Equal(["Photo"], Names(ReadingOrder.Order(shapes, ReadingOrderMode.Auto)));
    }
}

public class VisibilityModelTests
{
    private static RawSlide BulletSlide(AnimationTimeline timeline) => Slide(256, 1,
    [
        Title(2, "Agenda"),
        Body(3, new Bounds(50, 120, 860, 380), 1, P(1, "first", bullet: BulletKind.Unnumbered), P(2, "second", bullet: BulletKind.Unnumbered), P(3, "detail", level: 2, bullet: BulletKind.Unnumbered), P(4, "third", bullet: BulletKind.Unnumbered)),
    ], timeline);

    private static List<string> Visible(RawSlide slide, int click) =>
        SlideLayoutBuilder.Build(slide, VisibilityModel.Compute(slide, click), new ReadingOptions()).Blocks.OfType<TextBlock>().Select(b => b.Text).ToList();

    [Fact]
    public void Click_builds_by_paragraph_reveal_one_bullet_per_click_and_children_follow_their_parent()
    {
        var slide = BulletSlide(Timeline(Click(3, 1), Click(3, 2), Click(3, 4)));
        Assert.Equal(3, VisibilityModel.CountClicks(slide.Animation));
        Assert.Equal(["Agenda"], Visible(slide, 0));
        Assert.Equal(["Agenda", "first"], Visible(slide, 1));
        Assert.Equal(["Agenda", "first", "second", "detail"], Visible(slide, 2)); // "detail" (level 2) follows "second"
        Assert.Equal(["Agenda", "first", "second", "detail", "third"], Visible(slide, 3));
        // Backward navigation simply recomputes for the lower click index.
        Assert.Equal(["Agenda", "first"], Visible(slide, 1));
    }

    [Fact]
    public void With_and_after_previous_belong_to_their_click_group_and_group_zero_autoplays()
    {
        var slide = BulletSlide(Timeline(With(3, 1), After(3, 2), Click(3, 4)));
        Assert.Equal(1, VisibilityModel.CountClicks(slide.Animation));
        Assert.Equal(["Agenda", "first", "second", "detail"], Visible(slide, 0));
        Assert.Equal(["Agenda", "first", "second", "detail", "third"], Visible(slide, 1));
    }

    [Fact]
    public void Exit_hide_after_animation_and_hide_on_next_click_remove_content()
    {
        var exit = Slide(1, 1, [Title(2, "T"), Body(3, new Bounds(50, 120, 860, 300), 1, P(1, "goes away"))],
            Timeline(Click(3, 0, VisibilityChange.Hide)));
        Assert.Equal(["T", "goes away"], Visible(exit, 0));
        Assert.Equal(["T"], Visible(exit, 1));

        var afterHide = Slide(1, 1, [Title(2, "T"), Body(3, new Bounds(50, 120, 860, 300), 1, P(1, "flash"))],
            Timeline(new AnimationEffect(3, 0, EffectTrigger.OnPageClick, VisibilityChange.Show, AfterEffectKind.Hide)));
        Assert.Equal(["T"], Visible(afterHide, 1));

        var nextClick = Slide(1, 1, [Title(2, "T"), Body(3, new Bounds(50, 120, 860, 300), 1, P(1, "a")), Body(4, new Bounds(50, 420, 860, 50), 2, P(1, "b"))],
            Timeline(new AnimationEffect(3, 0, EffectTrigger.OnPageClick, VisibilityChange.Show, AfterEffectKind.HideOnNextClick), Click(4)));
        Assert.Equal(["T", "a"], Visible(nextClick, 1));
        Assert.Equal(["T", "b"], Visible(nextClick, 2));
    }

    [Fact]
    public void Trigger_entrances_stay_hidden_and_are_reported_as_unsupported()
    {
        var slide = Slide(1, 1, [Title(2, "T"), Body(3, new Bounds(50, 120, 860, 300), 1, P(1, "secret"))],
            new AnimationTimeline([], [new AnimationEffect(3, 0, EffectTrigger.OnShapeClick, VisibilityChange.Show)], []));
        var state = VisibilityModel.Compute(slide, 0);
        Assert.Contains(UnsupportedAnimation.Triggers, state.Unsupported);
        Assert.Equal(["T"], Visible(slide, 0));
    }

    [Fact]
    public void Element_wise_chart_build_appears_only_after_its_last_group()
    {
        var chart = new RawShape(5, "Chart", ShapeKind.Chart, new Bounds(50, 120, 860, 300), 1, [], AltText: "Sales by quarter");
        var slide = Slide(1, 1, [Title(2, "T"), chart], Timeline(Click(5), Click(5), Click(5)));
        Assert.Equal(["T"], Visible(slide, 2));
        Assert.Equal(["T", "Sales by quarter"], Visible(slide, 3));
        Assert.Contains(UnsupportedAnimation.SubElementBuild, VisibilityModel.Compute(slide, 0).Unsupported);
    }

    [Fact]
    public void Emphasis_effects_change_nothing_and_everything_state_shows_all()
    {
        var slide = BulletSlide(Timeline(new AnimationEffect(3, 0, EffectTrigger.OnPageClick, VisibilityChange.None)));
        Assert.Equal(5, Visible(slide, 0).Count);
        var all = SlideLayoutBuilder.Build(BulletSlide(Timeline(Click(3, 1))), VisibilityState.Everything, new ReadingOptions());
        Assert.Equal(5, all.Blocks.Count);
    }
}

public class SlideLayoutBuilderTests
{
    [Fact]
    public void Paragraphs_are_compact_inside_a_text_frame_and_separated_between_frames()
    {
        var slide = Slide(1, 1,
        [
            Title(2, "Results"),
            Body(3, new Bounds(50, 120, 860, 100), 1, P(1, "one"), P(2, "two"), P(3, "three")),
            Body(4, new Bounds(50, 300, 860, 100), 2, P(1, "four")),
        ]);
        var blocks = SlideLayoutBuilder.Build(slide, VisibilityState.Everything, new ReadingOptions()).Blocks.Cast<TextBlock>().ToList();
        Assert.Equal([TextKind.Heading, TextKind.Line, TextKind.Line, TextKind.Paragraph, TextKind.Paragraph], blocks.Select(b => b.Kind));
    }

    [Fact]
    public void Bullets_numbers_line_breaks_alignment_tables_and_alt_text()
    {
        var table = new RawShape(5, "Table", ShapeKind.Table, new Bounds(50, 400, 860, 100), 3, [],
            TableCells: [[[P(1, "Name")], [P(1, "Score")]], [[P(1, "Kim")], [P(1, "90")]]]);
        var slide = Slide(1, 1,
        [
            Title(2, "Line one\vLine two"),
            Body(3, new Bounds(50, 120, 860, 100), 1, P(1, "point", bullet: BulletKind.Unnumbered), P(2, "sub", level: 2, bullet: BulletKind.Numbered, number: 2), P(3, "centered", align: TextAlignment.Center)),
            new RawShape(4, "Pic", ShapeKind.Picture, new Bounds(50, 250, 300, 100), 2, [], AltText: "Bar chart, 3 bars"),
            table,
        ]);
        var blocks = SlideLayoutBuilder.Build(slide, VisibilityState.Everything, new ReadingOptions()).Blocks.Cast<TextBlock>().ToList();
        Assert.Equal("Line one\nLine two", blocks[0].Text);
        Assert.Equal(new ListInfo(0, "- "), blocks[1].List);
        Assert.Equal(new ListInfo(1, "2. "), blocks[2].List);
        Assert.Equal(TextAlignment.Center, blocks[3].Align);
        Assert.Contains(blocks, b => b.Text == "Bar chart, 3 bars" && b.Kind == TextKind.Image);
        Assert.Equal(["Name", "Score", "Kim", "90"], blocks.Where(b => b.Kind == TextKind.TableCell).Select(b => b.Text));
    }

    [Fact]
    public void Groups_are_read_together_and_columns_can_render_side_by_side()
    {
        var group = new RawShape(10, "Group", ShapeKind.Group, new Bounds(500, 120, 400, 300), 2, [],
            Children: [Text(11, "g2", new Bounds(500, 300, 400, 100), 1, PlaceholderKind.None, P(1, "group bottom")), Text(12, "g1", new Bounds(500, 120, 400, 100), 0, PlaceholderKind.None, P(1, "group top"))]);
        var slide = Slide(1, 1, [Title(2, "T"), Body(3, new Bounds(50, 120, 400, 300), 1, P(1, "left")), group]);
        var sequential = SlideLayoutBuilder.Build(slide, VisibilityState.Everything, new ReadingOptions()).Blocks.Cast<TextBlock>().Select(b => b.Text);
        Assert.Equal(["T", "left", "group top", "group bottom"], sequential);
        var sideBySide = SlideLayoutBuilder.Build(slide, VisibilityState.Everything, new ReadingOptions(ColumnsSideBySide: true)).Blocks;
        Assert.IsType<ColumnsBlock>(sideBySide[1]);
    }

    [Fact]
    public void Notes_keep_paragraph_rows_and_collapse_empty_runs()
    {
        var notes = SlideLayoutBuilder.BuildNotes([P(1, ""), P(2, "Say hello"), P(3, ""), P(4, ""), P(5, "point", bullet: BulletKind.Unnumbered), P(6, "")]);
        Assert.Equal(["Say hello", "", "point"], notes.Cast<TextBlock>().Select(b => b.Text));
        Assert.NotNull(((TextBlock)notes[2]).List);
    }

    [Fact]
    public void Hangul_content_is_detected_for_the_english_table_warning()
    {
        var slide = Slide(1, 1, [Title(2, "발표 제목")]);
        Assert.True(SlideLayoutBuilder.Build(slide, VisibilityState.Everything, new ReadingOptions()).ContainsHangul);
    }
}
