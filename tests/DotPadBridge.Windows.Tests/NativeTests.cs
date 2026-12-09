using System.Text.Json;
using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Localization;
using DotPadBridge.Windows.Audio;
using DotPadBridge.Windows.Louis;
using DotPadBridge.Windows.Sdk;
using DotPadBridge.Windows.Threading;

namespace DotPadBridge.Windows.Tests;

/// <summary>Native DLL tests (no device, no connection): liblouis parity and SDK FFI.</summary>
[Collection("native")]
public class NativeTests
{
    private static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotPadPowerPointBridge.sln")))
            {
                dir = dir.Parent;
            }

            return dir!.FullName;
        }
    }

    [Fact]
    public void Bundled_liblouis_matches_the_web_versions_engine_on_the_whole_corpus()
    {
        var louis = LiblouisLibrary.Load(AppContext.BaseDirectory);
        Assert.Equal("3.31.0", louis.Version);
        var corpus = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "testdata", "translation-corpus.json"))).RootElement.GetProperty("items").EnumerateArray().Select(e => e.GetString()!).ToList();
        var web = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "testdata", "web-reference", "web-sdk-3.0.5-liblouis.json"))).RootElement.GetProperty("results");
        string tables = Path.Combine(AppContext.BaseDirectory, "tables");
        var mismatches = new List<string>();
        foreach (var table in BrailleTables.All)
        {
            byte[] list = LiblouisLibrary.EncodeTableList(table.LiblouisTables.Select(t => Path.Combine(tables, t)));
            foreach (string raw in corpus)
            {
                string text = TextNormalization.Normalize(raw);
                string native = Convert.ToHexString(louis.Translate(list, text));
                string reference = web.GetProperty(table.Key).GetProperty(raw).GetString()!;
                if (native != reference)
                {
                    mismatches.Add($"{table.Key}: {raw} ({native.Length / 2} vs {reference.Length / 2} cells)");
                }
            }
        }

        // The only known difference: the web engine truncates one very long undefined-character
        // run (a Korean sentence under an English table) at 281 cells; native output is complete.
        string truncated = "시각장애인 발표자가 점자 디스플레이로 현재 슬라이드와 다음 슬라이드를 동시에 읽을 수 있습니다.";
        Assert.All(mismatches, m => Assert.Contains(truncated, m, StringComparison.Ordinal));
        Assert.True(mismatches.Count <= 2, string.Join("\n", mismatches));
    }

    [Fact]
    public void Korean_contractions_and_bit_order_match_the_reference_values()
    {
        var louis = LiblouisLibrary.Load(AppContext.BaseDirectory);
        string tables = Path.Combine(AppContext.BaseDirectory, "tables");
        byte[] ko = LiblouisLibrary.EncodeTableList([Path.Combine(tables, "unicode.dis"), Path.Combine(tables, "ko-g2.ctb")]);
        Assert.Equal(new byte[] { 0x01, 0x0E }, louis.Translate(ko, "그래서"));
        Assert.Equal(new byte[] { 0x01, 0x25 }, louis.Translate(ko, "그리고"));
        Assert.Equal(new byte[] { 0x01, 0x16 }, BrailleCells.StandardToGraphic(louis.Translate(ko, "그래서")));
        byte[] g1 = LiblouisLibrary.EncodeTableList([Path.Combine(tables, "unicode.dis"), Path.Combine(tables, "ko-g1.ctb")]);
        Assert.Equal(6, louis.Translate(g1, "그래서").Length); // uncontracted: six cells
        byte[] uebG2 = LiblouisLibrary.EncodeTableList([Path.Combine(tables, "unicode.dis"), Path.Combine(tables, "en-ueb-g2.ctb")]);
        byte[] uebG1 = LiblouisLibrary.EncodeTableList([Path.Combine(tables, "unicode.dis"), Path.Combine(tables, "en-ueb-g1.ctb")]);
        Assert.Equal(new byte[] { 0x2E }, louis.Translate(uebG2, "the"));
        Assert.Equal(new byte[] { 0x1E, 0x13, 0x11 }, louis.Translate(uebG1, "the"));
        Assert.Equal(new byte[] { 0x3C, 0x01, 0x03, 0x09 }, louis.Translate(uebG2, "123")); // number sign + abc
    }

    [Fact]
    public void Table_paths_with_commas_are_rejected_instead_of_silently_breaking_the_table_list()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dpb,comma-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "x.ctb");
            File.WriteAllText(file, string.Empty);
            var comma = Assert.ThrowsAny<IOException>(() => LiblouisLibrary.EncodeTableList([file]));
            // A user who unpacked the program into such a folder is shown this, in their language.
            Assert.Equal(new UiMessage(TextId.TablePathComma, Path.GetFullPath(file)), Assert.IsAssignableFrom<ILocalizedError>(comma).UiMessage);
            var missing = Assert.ThrowsAny<IOException>(() => LiblouisLibrary.EncodeTableList([Path.Combine(dir, "absent.ctb")]));
            Assert.Equal(TextId.TableFileMissing, Assert.IsAssignableFrom<ILocalizedError>(missing).UiMessage.Id);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Sdk_exports_load_translate_synchronously_in_standard_order_unload_and_reload()
    {
        string dir = AppContext.BaseDirectory;
        Assert.Empty(NativeRuntimeCheck.MissingVisualCppRuntime());
        var sdk = DotPadSdkLibrary.Load(dir);
        try
        {
            Assert.Equal(0, sdk.GetConnectedDeviceCount());
            sdk.SetLanguage(DotPadLanguage.Korean, 2);
            sdk.SetEnglishGradeIfKorean(2);
            SdkTranslationResult r = sdk.TranslateText("그래서", 20, TimeSpan.FromSeconds(5));
            Assert.True(r.Returned);
            Assert.True(r.CallbackBeforeReturn);
            Assert.True(r.CallbackOnCallerThread);
            Assert.Equal(20, r.Cells!.Length); // zero-padded to a multiple of cellCount
            Assert.Equal(new byte[] { 0x01, 0x0E }, r.Cells[..2]);
            Assert.All(r.Cells[2..], c => Assert.Equal(0, c));
            // A null handle (all devices) is never accepted by the wrapper.
            Assert.Throws<ArgumentException>(() => sdk.DisplayData(0, new byte[300]));
            Assert.Throws<ArgumentException>(() => sdk.RequestVibrator(0, 70, 50, 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => sdk.RequestVibrator(1, 70, 50, 6));
        }
        finally
        {
            sdk.Unload();
        }

        var again = DotPadSdkLibrary.Load(dir);
        try
        {
            again.SetLanguage(DotPadLanguage.English, 2);
            Assert.Equal(0x2E, again.TranslateText("the", 20, TimeSpan.FromSeconds(5)).Cells![0]);
        }
        finally
        {
            again.Unload();
        }
    }

    [Fact]
    public void Sdk_english_engine_drops_hangul_so_it_is_never_used_as_a_silent_fallback()
    {
        var sdk = DotPadSdkLibrary.Load(AppContext.BaseDirectory);
        try
        {
            sdk.SetLanguage(DotPadLanguage.English, 2);
            byte[] cells = sdk.TranslateText("그래서", 20, TimeSpan.FromSeconds(5)).Cells!;
            Assert.All(cells, c => Assert.Equal(0, c)); // measured: Korean text disappears
        }
        finally
        {
            sdk.Unload();
        }
    }

    [Fact]
    public void Native_translator_serializes_on_the_worker_and_keys_caches_by_engine()
    {
        using var worker = new StaWorker("test-native");
        var louis = LiblouisLibrary.Load(AppContext.BaseDirectory);
        var sdk = DotPadSdkLibrary.Load(AppContext.BaseDirectory);
        try
        {
            var translator = new NativeBrailleTranslator(worker, louis, sdk, Path.Combine(AppContext.BaseDirectory, "tables"));
            Assert.Empty(translator.Validate());
            Assert.NotEqual(translator.ConfigurationKey(BrailleTableId.KoreanContracted, KoreanEngine.LiblouisKoG2), translator.ConfigurationKey(BrailleTableId.KoreanContracted, KoreanEngine.DotPadSdk));
            byte[] viaLouis = translator.Translate(BrailleTableId.KoreanContracted, KoreanEngine.LiblouisKoG2, "PowerPoint 발표");
            byte[] viaSdk = translator.Translate(BrailleTableId.KoreanContracted, KoreanEngine.DotPadSdk, "PowerPoint 발표");
            Assert.NotEqual(viaLouis, viaSdk); // the SDK engine adds the Roman-letter indicator (dots 3-5-6)
            Assert.Equal(0x34, viaSdk[0]);
            var parallel = Enumerable.Range(0, 8).AsParallel().Select(_ => translator.Translate(BrailleTableId.EnglishUebContracted, KoreanEngine.LiblouisKoG2, "Hello world")).ToList();
            Assert.All(parallel, cells => Assert.Equal("20131107071500383A", Convert.ToHexString(cells)));
        }
        finally
        {
            worker.Invoke(() => sdk.Unload(), TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void Timer_cues_rise_for_start_and_fall_for_pause_with_the_web_envelope()
    {
        short[] start = AudioCuePlayer.Synthesize(660, 880);
        Assert.Equal((int)(AudioCuePlayer.SampleRate * 0.24), start.Length);
        Assert.True(Math.Abs((int)start.Max()) <= (int)(short.MaxValue * 0.081));
        Assert.Equal(0, start[^1]); // released before the end
        Assert.True(ZeroCrossings(AudioCuePlayer.Synthesize(440, 330)[..4000]) < ZeroCrossings(start[..4000]));
    }

    private static int ZeroCrossings(short[] samples) => samples.Zip(samples.Skip(1)).Count(p => (p.First < 0) != (p.Second < 0));
}
