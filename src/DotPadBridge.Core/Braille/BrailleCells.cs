using System.Text;

namespace DotPadBridge.Core.Braille;

/// <summary>
/// Braille cell bytes.
/// <para>
/// The bridge's internal, canonical order is STANDARD: bit 0 = dot 1 … bit 7 = dot 8.
/// Both liblouis (Unicode braille U+2800+bits) and DOT_PAD_TRANSLATE_TEXT return this
/// order (verified: 그래서 → 01 0E, 그리고 → 01 25).
/// </para>
/// <para>
/// DotPad graphic cells use GRAPHIC order, bit (column × 4 + row): the left pin column
/// (dots 1, 2, 3, 7) is bits 0–3 and the right column (dots 4, 5, 6, 8) is bits 4–7.
/// Conversion happens exactly once, at the device boundary (jy-a11y core.js
/// brailleToGraphicHex): 그래서 01 0E → 01 16, 그리고 01 25 → 01 45.
/// </para>
/// <para>
/// The separate 20-cell braille line is NOT converted: DOT_PAD_BRAILLE_DISPLAY_DATA takes
/// STANDARD order. (The web version converts its status line too, but it also passes the
/// web SDK's DisplayMode.GraphicMode, which the Windows SDK does not offer.)
/// </para>
/// </summary>
public static class BrailleCells
{
    public const byte Blank = 0;

    public static byte StandardToGraphic(byte b) =>
        (byte)((b & 0x87) | ((b & 0x38) << 1) | ((b & 0x40) >> 3));

    public static byte GraphicToStandard(byte g) =>
        (byte)((g & 0x87) | ((g & 0x70) >> 1) | ((g & 0x08) << 3));

    public static byte[] StandardToGraphic(ReadOnlySpan<byte> cells)
    {
        var result = new byte[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            result[i] = StandardToGraphic(cells[i]);
        }

        return result;
    }

    /// <summary>Builds a standard-order cell from dot numbers 1–8.</summary>
    public static byte FromDots(params int[] dots)
    {
        int value = 0;
        foreach (int dot in dots)
        {
            if (dot is < 1 or > 8)
            {
                throw new ArgumentOutOfRangeException(nameof(dots), "Dots are numbered 1 to 8.");
            }

            value |= 1 << (dot - 1);
        }

        return (byte)value;
    }

    public static string ToHex(ReadOnlySpan<byte> cells) => Convert.ToHexString(cells);

    /// <summary>Unicode braille text for diagnostics (standard order).</summary>
    public static string ToUnicodeBraille(ReadOnlySpan<byte> standardCells)
    {
        var builder = new StringBuilder(standardCells.Length);
        foreach (byte cell in standardCells)
        {
            builder.Append((char)(0x2800 + cell));
        }

        return builder.ToString();
    }

    /// <summary>Removes blank cells at both ends (translators may or may not keep spaces).</summary>
    public static ReadOnlySpan<byte> TrimBlank(ReadOnlySpan<byte> cells)
    {
        int start = 0, end = cells.Length;
        while (start < end && cells[start] == Blank)
        {
            start++;
        }

        while (end > start && cells[end - 1] == Blank)
        {
            end--;
        }

        return cells[start..end];
    }
}
