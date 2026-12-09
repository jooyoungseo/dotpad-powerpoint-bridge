using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Localization;
using DotPadBridge.Windows.Sdk;
using DotPadBridge.Windows.Threading;

namespace DotPadBridge.Windows.Louis;

/// <summary>
/// The bridge's translator.
/// <list type="bullet">
/// <item>Default (all three tables): liblouis 3.31.0 shipped in DotPad SDK 3.0.2 with
/// unicode.dis + en-ueb-g2.ctb / en-ueb-g1.ctb / ko-g2.ctb — the same table identities as
/// the web version; on the 39-item corpus its output equals the web engine's byte for byte
/// (testdata/web-reference).</item>
/// <item>Optional for Korean: the DotPad SDK's own engine (DOT_PAD_SET_LANGUAGE Korean,
/// grade 2, English grade 2). It is a different engine (e.g. it adds Roman-letter
/// indicators); results differ from ko-g2.ctb on 14 of 39 corpus items.</item>
/// </list>
/// All native calls run on the native worker. Output is STANDARD dot order (verified for
/// both engines: 그래서 → 01 0E).
/// </summary>
public sealed class NativeBrailleTranslator : IBrailleTranslator
{
    private readonly StaWorker _worker;
    private readonly LiblouisLibrary _louis;
    private readonly DotPadSdkLibrary? _sdk;
    private readonly Dictionary<BrailleTableId, byte[]> _tableLists = [];

    public NativeBrailleTranslator(StaWorker worker, LiblouisLibrary louis, DotPadSdkLibrary? sdk, string tablesDirectory)
    {
        _worker = worker;
        _louis = louis;
        _sdk = sdk;
        TablesDirectory = tablesDirectory;
        foreach (BrailleTableInfo table in BrailleTables.All)
        {
            byte[] list = LiblouisLibrary.EncodeTableList(table.LiblouisTables.Select(t => Path.Combine(tablesDirectory, t)));
            _tableLists[table.Id] = list;
        }
    }

    public string TablesDirectory { get; }

    public string LiblouisVersion => _louis.Version;

    public bool SdkEngineAvailable => _sdk is not null;

    /// <summary>Compiles every table once (on the worker) so configuration errors surface at start-up.</summary>
    public IReadOnlyList<UiMessage> Validate()
    {
        return _worker.Invoke(() =>
        {
            var problems = new List<UiMessage>();
            foreach (var (id, list) in _tableLists)
            {
                if (!_louis.CheckTable(list))
                {
                    problems.Add(new UiMessage(TextId.TableCompileFailed, new UiMessage(BrailleTables.Get(id).Name)));
                }
            }

            return (IReadOnlyList<UiMessage>)problems;
        }, TimeSpan.FromSeconds(30));
    }

    public string ConfigurationKey(BrailleTableId table, KoreanEngine koreanEngine) =>
        table == BrailleTableId.KoreanContracted && koreanEngine == KoreanEngine.DotPadSdk
            ? $"dotpad-sdk-{DotPadSdkLibrary.SdkVersion}:korean:g2:en-g2"
            : $"liblouis-{_louis.Version}:{BrailleTables.Get(table).Key}";

    public byte[] Translate(BrailleTableId table, KoreanEngine koreanEngine, string normalizedText) =>
        _worker.Invoke(() => TranslateOnWorker(table, koreanEngine, normalizedText), TimeSpan.FromSeconds(15));

    private byte[] TranslateOnWorker(BrailleTableId table, KoreanEngine koreanEngine, string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        if (table == BrailleTableId.KoreanContracted && koreanEngine == KoreanEngine.DotPadSdk)
        {
            if (_sdk is null)
            {
                throw new BrailleTranslationException(new UiMessage(TextId.SdkEngineUnavailable));
            }

            _sdk.SetLanguage(DotPadLanguage.Korean, 2);
            _sdk.SetEnglishGradeIfKorean(2);
            // A cell count larger than any result prevents the SDK's own line wrapping.
            int cellCount = Math.Max(64, text.Length * 8 + 64);
            SdkTranslationResult result = _sdk.TranslateText(text, cellCount, TimeSpan.FromSeconds(5));
            if (!result.Returned || result.Cells is null)
            {
                throw new BrailleTranslationException(new UiMessage(TextId.SdkTranslateFailed));
            }

            // The SDK zero-pads to a multiple of cellCount; drop that padding only.
            int end = result.Cells.Length;
            while (end > 0 && result.Cells[end - 1] == 0)
            {
                end--;
            }

            return result.Cells[..end];
        }

        return _louis.Translate(_tableLists[table], text);
    }
}
