using DotPadBridge.Windows.Sdk;

namespace DotPadBridge.DevTools;

/// <summary>Loads the SDK and exercises device-free functions. Never connects a device.</summary>
internal static class SdkProbe
{
    internal static readonly string[] Corpus =
    [
        "그래서", "그리고", "가 나", "Hello world", "the", "123", "3.14",
        "PowerPoint 발표 2026년", "안녕하세요, DotPad!", "",
    ];

    public static int Run(string[] args)
    {
        string dir = AppContext.BaseDirectory;
        Console.WriteLine($"Process: {(Environment.Is64BitProcess ? "x64" : "x86")}, base dir: {dir}");
        var missing = NativeRuntimeCheck.MissingVisualCppRuntime();
        Console.WriteLine($"VC++ runtime missing: {(missing.Count == 0 ? "none" : string.Join(", ", missing))}");
        Environment.CurrentDirectory = dir;
        var sdk = DotPadSdkLibrary.Load(dir);
        Console.WriteLine($"Loaded {sdk.LoadedPath}; all {DotPadSdkLibrary.RequiredExports.Count} exports resolved; callbacks registered.");
        Console.WriteLine($"Connected devices (no connection attempted): {sdk.GetConnectedDeviceCount()}");
        int caller = Environment.CurrentManagedThreadId;
        Console.WriteLine($"Caller managed thread: {caller}");

        foreach ((DotPadLanguage language, int grade) in new[]
                 {
                     (DotPadLanguage.Korean, 1), (DotPadLanguage.Korean, 2),
                     (DotPadLanguage.English, 1), (DotPadLanguage.English, 2),
                 })
        {
            sdk.SetLanguage(language, grade);
            sdk.SetEnglishGradeIfKorean(grade);
            Console.WriteLine($"--- language={language}({(int)language}) grade={grade} englishGradeIfKorean={grade}");
            foreach (string text in Corpus)
            {
                try
                {
                    SdkTranslationResult r = sdk.TranslateText(text, 20, TimeSpan.FromSeconds(5));
                    Console.WriteLine($"  {Quote(text),-28} returned={r.Returned} cells={(r.Cells is null ? "null" : r.Cells.Length.ToString())} " +
                                      $"sync={r.CallbackBeforeReturn} sameThread={r.CallbackOnCallerThread} {r.Elapsed.TotalMilliseconds:F1}ms  {Hex(r.Cells)}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  {Quote(text),-28} EXCEPTION {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        if (args.Contains("--unload"))
        {
            sdk.Unload();
            Console.WriteLine("Unloaded. Reloading...");
            var again = DotPadSdkLibrary.Load(dir);
            again.SetLanguage(DotPadLanguage.Korean, 2);
            var r = again.TranslateText("그래서", 20, TimeSpan.FromSeconds(5));
            Console.WriteLine($"After reload: returned={r.Returned} {Hex(r.Cells)}");
            again.Unload();
        }

        return 0;
    }

    internal static string Quote(string s) => "\"" + s + "\"";

    internal static string Hex(byte[]? cells)
    {
        if (cells is null)
        {
            return "(none)";
        }

        int last = cells.Length;
        while (last > 0 && cells[last - 1] == 0)
        {
            last--;
        }

        string body = string.Join(" ", cells.Take(last).Select(b => b.ToString("X2")));
        return last < cells.Length ? $"{body} [+{cells.Length - last} zero pad]" : body;
    }
}
