using DotPadBridge.Core.Localization;

namespace DotPadBridge.Core.Braille;

/// <summary>Selectable braille tables (identities match jy-a11y 1.3.10).</summary>
public enum BrailleTableId
{
    /// <summary>Unified English Braille, contracted: unicode.dis,en-ueb-g2.ctb (default).</summary>
    EnglishUebContracted = 0,

    /// <summary>Unified English Braille, uncontracted: unicode.dis,en-ueb-g1.ctb.</summary>
    EnglishUebUncontracted = 1,

    /// <summary>Korean contracted braille: unicode.dis,ko-g2.ctb (or the DotPad SDK engine).</summary>
    KoreanContracted = 2,
}

/// <summary>Which engine translates Korean contracted braille.</summary>
public enum KoreanEngine
{
    /// <summary>liblouis ko-g2.ctb — same table identity and, on the test corpus, the same output as the web version.</summary>
    LiblouisKoG2 = 0,

    /// <summary>DotPad SDK's built-in engine (DOT_PAD_SET_LANGUAGE Korean, grade 2). Different rules; see docs.</summary>
    DotPadSdk = 1,
}

/// <param name="Name">The table's name as the settings window shows it (one text per language).</param>
public sealed record BrailleTableInfo(
    BrailleTableId Id,
    string Key,
    TextId Name,
    string LanguageTag,
    IReadOnlyList<string> LiblouisTables,
    bool Contracted)
{
    public bool IsKorean => LanguageTag == "ko";
}

public static class BrailleTables
{
    public static readonly BrailleTableInfo EnglishUebContracted = new(
        BrailleTableId.EnglishUebContracted, "en-ueb-g2", TextId.TableEnglishG2, "en", ["unicode.dis", "en-ueb-g2.ctb"], true);

    public static readonly BrailleTableInfo EnglishUebUncontracted = new(
        BrailleTableId.EnglishUebUncontracted, "en-ueb-g1", TextId.TableEnglishG1, "en", ["unicode.dis", "en-ueb-g1.ctb"], false);

    public static readonly BrailleTableInfo KoreanContracted = new(
        BrailleTableId.KoreanContracted, "ko-g2", TextId.TableKoreanG2, "ko", ["unicode.dis", "ko-g2.ctb"], true);

    public static IReadOnlyList<BrailleTableInfo> All { get; } = [EnglishUebContracted, EnglishUebUncontracted, KoreanContracted];

    public static BrailleTableInfo Get(BrailleTableId id) => All.First(t => t.Id == id);

    public static BrailleTableInfo? FromKey(string? key) => All.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));
}
