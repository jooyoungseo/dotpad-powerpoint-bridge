using System.Text.Json;
using System.Text.RegularExpressions;
using DotPadBridge.Windows.Louis;
using DotPadBridge.Windows.Sdk;

namespace DotPadBridge.DevTools;

/// <summary>
/// Compares, on testdata/translation-corpus.json:
/// (1) native liblouis 3.31.0 (SDK-bundled) with en-ueb-g2/en-ueb-g1/ko-g2,
/// (2) the web version's engine output (testdata/web-reference/*.json, produced by Node),
/// (3) the DotPad SDK's own engine (DOT_PAD_TRANSLATE_TEXT) for the same language/grade.
/// </summary>
internal static partial class TranslatorComparison
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static int Run(string[] args)
    {
        string root = args.Length > 0 ? args[0] : FindProjectRoot();
        string corpusPath = Path.Combine(root, "testdata", "translation-corpus.json");
        string webPath = Path.Combine(root, "testdata", "web-reference", "web-sdk-3.0.5-liblouis.json");
        string outPath = Path.Combine(root, "testdata", "web-reference", "comparison-report.json");
        var corpus = JsonDocument.Parse(File.ReadAllText(corpusPath)).RootElement.GetProperty("items")
            .EnumerateArray().Select(e => e.GetString()!).ToList();
        var web = JsonDocument.Parse(File.ReadAllText(webPath)).RootElement.GetProperty("results");

        string dir = AppContext.BaseDirectory;
        Environment.CurrentDirectory = dir;
        var louis = LiblouisLibrary.Load(dir);
        var sdk = DotPadSdkLibrary.Load(dir);
        string tables = Path.Combine(dir, "tables");
        var configs = new[]
        {
            (Id: "en-ueb-g2", Table: "en-ueb-g2.ctb", Language: DotPadLanguage.English, Grade: 2),
            (Id: "en-ueb-g1", Table: "en-ueb-g1.ctb", Language: DotPadLanguage.English, Grade: 1),
            (Id: "ko-g2", Table: "ko-g2.ctb", Language: DotPadLanguage.Korean, Grade: 2),
        };

        var report = new Dictionary<string, object>();
        int totalMismatchWeb = 0;
        foreach (var config in configs)
        {
            byte[] list = LiblouisLibrary.EncodeTableList([Path.Combine(tables, "unicode.dis"), Path.Combine(tables, config.Table)]);
            sdk.SetLanguage(config.Language, config.Grade);
            sdk.SetEnglishGradeIfKorean(2);
            var rows = new List<object>();
            int sameWeb = 0, sameSdk = 0;
            foreach (string raw in corpus)
            {
                string text = Whitespace().Replace(raw, " ").Trim();
                string native = Hex(louis.Translate(list, text));
                string webCells = web.GetProperty(config.Id).GetProperty(raw).ValueKind == JsonValueKind.String
                    ? web.GetProperty(config.Id).GetProperty(raw).GetString()!
                    : "ERROR";
                int cellCount = Math.Max(64, text.Length * 8 + 64);
                var sdkResult = sdk.TranslateText(text, cellCount, TimeSpan.FromSeconds(5));
                string sdkCells = Hex(TrimTrailingBlanks(sdkResult.Cells ?? []));
                bool matchWeb = native == webCells;
                bool matchSdk = native == sdkCells;
                sameWeb += matchWeb ? 1 : 0;
                sameSdk += matchSdk ? 1 : 0;
                rows.Add(new { text = raw, nativeLiblouis = native, web = webCells, sdkEngine = sdkCells, matchWeb, matchSdk });
                if (!matchWeb)
                {
                    Console.WriteLine($"[{config.Id}] native≠web: {SdkProbe.Quote(raw)}\n    native {native}\n    web    {webCells}");
                }
            }

            totalMismatchWeb += corpus.Count - sameWeb;
            Console.WriteLine($"{config.Id}: native liblouis = web reference for {sameWeb}/{corpus.Count}; = SDK engine for {sameSdk}/{corpus.Count}");
            report[config.Id] = new { liblouisVersion = louis.Version, sameAsWeb = sameWeb, sameAsSdkEngine = sameSdk, total = corpus.Count, rows };
        }

        File.WriteAllText(outPath, JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
        Console.WriteLine($"Report: {outPath}");
        return totalMismatchWeb == 0 ? 0 : 1;
    }

    private static byte[] TrimTrailingBlanks(byte[] cells)
    {
        int end = cells.Length;
        while (end > 0 && cells[end - 1] == 0)
        {
            end--;
        }

        int start = 0;
        while (start < end && cells[start] == 0)
        {
            start++;
        }

        return cells[start..end];
    }

    private static string Hex(byte[] cells) => Convert.ToHexString(cells);

    internal static string FindProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotPadPowerPointBridge.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("project root not found");
    }
}
