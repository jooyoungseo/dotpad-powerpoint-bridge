using DotPadBridge.Core.Layout;

namespace DotPadBridge.Core.Tests;

/// <summary>Port of jy-a11y tests/test-dotpad-preview.mjs (formatter part).</summary>
public class PreviewFormatterTests
{
    // jy-a11y hx(): every character becomes a nonblank cell (i % 250 + 1), spaces included.
    private static byte[] Hx(string s) => s.Select((_, i) => (byte)(i % 250 + 1)).ToArray();

    // jy-a11y spaceCells(): space → blank, other → 01.
    private static byte[] SpaceCells(string s) => s.Select(c => c == ' ' ? (byte)0 : (byte)1).ToArray();

    private static List<byte[]> Format(IReadOnlyList<LayoutBlock> blocks, Func<string, byte[]> translate, int width = 20) =>
        PreviewFormatter.Format(blocks, translate, width);

    [Fact]
    public void Title_and_paragraph_have_a_blank_boundary_and_center_alignment_leads_with_blanks()
    {
        var rows = Format([new TextBlock("Title", TextKind.Heading, TextAlignment.Center), new TextBlock("Body", TextKind.Paragraph)], Hx);
        Assert.Equal(3, rows.Count);
        Assert.All(rows[0][..7], c => Assert.Equal(0, c)); // "Title" (5 cells) centered in 20 → 7 leading blanks
        Assert.All(rows[1], c => Assert.Equal(0, c));
    }

    [Fact]
    public void Explicit_line_break_creates_two_right_aligned_rows()
    {
        var rows = Format([new TextBlock("A\nB", TextKind.Paragraph, TextAlignment.Right)], Hx);
        Assert.Equal(2, rows.Count);
        Assert.All(rows[0][..18], c => Assert.Equal(0, c));
        Assert.All(rows[1][..18], c => Assert.Equal(0, c));
        Assert.NotEqual(0, rows[0][19]);
    }

    [Fact]
    public void Nested_list_keeps_marker_and_indentation()
    {
        var rows = Format(
        [
            new TextBlock("one", TextKind.ListItem, List: new ListInfo(0, "- ")),
            new TextBlock("two", TextKind.ListItem, List: new ListInfo(1, "- ")),
        ], Hx);
        Assert.NotEqual(0, rows[0][0]); // marker retained
        Assert.Equal(0, rows[1][0]);    // nested indentation
        Assert.Equal(0, rows[1][1]);
    }

    [Fact]
    public void Columns_render_side_by_side_and_narrow_nested_columns_stack_without_loss()
    {
        var columns = new ColumnsBlock([[new TextBlock("Left", TextKind.Paragraph)], [new TextBlock("Right", TextKind.Paragraph)]]);
        var rows = Format([columns], Hx);
        Assert.Contains(rows[0][..4], c => c != 0);    // left column
        Assert.Contains(rows[0][11..15], c => c != 0); // right column starts after 9 + 1 gap

        var nested = new ColumnsBlock([[columns], [new TextBlock("Tail", TextKind.Paragraph)]]);
        Assert.True(Format([nested], Hx, 12).Count >= 3);
    }

    [Fact]
    public void Translator_sees_each_leaf_in_order_before_any_row_is_built()
    {
        var calls = new List<string>();
        Format([new TextBlock("Alpha", TextKind.Line), new TextBlock("Beta", TextKind.Line), new TextBlock("Alpha", TextKind.Line)], s => { calls.Add(s); return Hx(s); });
        Assert.Equal(["Alpha", "Beta", "Alpha"], calls);
    }

    [Fact]
    public void Unicode_leaf_is_neither_lost_nor_print_width_expanded()
    {
        byte[] flat = PreviewFormatter.Flatten(Format([new TextBlock("Ω🙂", TextKind.Line)], s => [1, 2], 2));
        Assert.Equal(2, flat.Length);
    }

    [Fact]
    public void Code_indentation_survives_a_trimming_translator_and_long_nested_words_wrap_safely()
    {
        byte[] Trimmed(string s) => Hx(s.Trim());
        // Same structure as the web DOM ul > li > ul > li: the outer item has no own text.
        var rows = Format(
        [
            new TextBlock("    code", TextKind.Line),
            new TextBlock(string.Empty, TextKind.ListItem, List: new ListInfo(0, "- ")),
            new TextBlock("supercalifragilistic", TextKind.ListItem, List: new ListInfo(1, "- ")),
        ], Trimmed, 6);
        Assert.True(rows.Count >= 5 && rows.All(r => r.Length == 6));
        Assert.All(rows[0][..4], c => Assert.Equal(0, c));
        string hex = Convert.ToHexString(PreviewFormatter.Flatten(rows));
        Assert.Contains("000000000100", hex, StringComparison.Ordinal); // nested marker and its explicit gap
    }

    [Fact]
    public void Source_indent_is_not_duplicated_by_a_whitespace_preserving_translator()
    {
        Assert.Equal("000001010000", Convert.ToHexString(PreviewFormatter.Flatten(Format([new TextBlock("  AB", TextKind.Line)], SpaceCells, 6))));
    }

    [Fact]
    public void Whole_word_moves_instead_of_splitting_at_line_end()
    {
        var rows = Format([new TextBlock(new string('A', 17) + " BBBBB", TextKind.Line)], SpaceCells);
        Assert.Equal(Enumerable.Repeat((byte)1, 17).Concat(new byte[3]), rows[0]);
        Assert.Equal(Enumerable.Repeat((byte)1, 5).Concat(new byte[15]), rows[1]);
    }

    [Fact]
    public void Long_marker_preserves_every_content_cell()
    {
        byte[] MarkerHex(string s) => s.StartsWith("12345", StringComparison.Ordinal) ? Enumerable.Repeat((byte)2, 6).ToArray() : Enumerable.Repeat((byte)1, s.Trim().Length).ToArray();
        byte[] flat = PreviewFormatter.Flatten(Format([new TextBlock("ABCD", TextKind.ListItem, List: new ListInfo(0, "12345. "))], MarkerHex, 6));
        Assert.Equal(0, flat.Length % 6);
        Assert.Equal(Enumerable.Repeat((byte)2, 6).Concat(Enumerable.Repeat((byte)1, 4)), flat.Where(b => b != 0));
    }

    [Fact]
    public void Explicit_line_break_does_not_repeat_the_list_marker()
    {
        byte[] flat = PreviewFormatter.Flatten(Format([new TextBlock("AB\nCD", TextKind.ListItem, List: new ListInfo(0, "- "))], s => s == "- " ? [2] : SpaceCells(s), 6));
        Assert.Equal(1, flat.Count(b => b == 2));
    }

    [Fact]
    public void Lines_stay_compact_and_only_headings_and_paragraphs_add_separators()
    {
        var rows = Format(
        [
            new TextBlock("a", TextKind.Line),
            new TextBlock("b", TextKind.Paragraph),
            new TextBlock("c", TextKind.ListItem, List: new ListInfo(0, "- ")),
            new TextBlock("d", TextKind.Paragraph),
        ], SpaceCells);
        Assert.Equal(4 + 1, rows.Count); // one blank after "b"; none after the last block
        Assert.All(rows[2], c => Assert.Equal(0, c));
    }
}
