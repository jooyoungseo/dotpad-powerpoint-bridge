using DotPadBridge.Testing;
using DotPadBridge.Windows.PowerPoint;

namespace DotPadBridge.DevTools;

internal static class TestDeckCommand
{
    public static int Run(string[] args)
    {
        string folder = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(TranslatorComparison.FindProjectRoot(), "testdata", "generated");
        dynamic app = TestDeckBuilder.GetOrStartPowerPoint(out bool started);
        try
        {
            TestDeckBuilder.BuildAll(app, folder);
            Console.WriteLine($"Test decks written to {folder}");
        }
        finally
        {
            if (started && (int)app.Presentations.Count == 0)
            {
                app.Quit();
            }

            ComInterop.FinalRelease((object)app);
        }

        return 0;
    }
}
