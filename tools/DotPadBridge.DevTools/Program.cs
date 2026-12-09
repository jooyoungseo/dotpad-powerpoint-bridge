using System.Text;
using DotPadBridge.DevTools;

Console.OutputEncoding = Encoding.UTF8;
string command = args.Length > 0 ? args[0] : "help";
string[] rest = args.Skip(1).ToArray();
try
{
    return command switch
    {
        "sdk-probe" => SdkProbe.Run(rest),
        "louis-probe" => LouisProbe.Run(rest),
        "compare-translators" => TranslatorComparison.Run(rest),
        "dump-typelib" => TypeLibDump.Run(rest),
        "make-test-decks" => TestDeckCommand.Run(rest),
        "ppt-explore" => PowerPointExplore.Run(rest),
        "ppt-quit-idle" => QuitIdlePowerPoint(),
        "sink-diagnostics" => SinkDiagnostics.Run(),
        "make-icon" => IconWriter.Run(rest),
        "ui-audit" => UiAudit.Run(rest),
        _ => Help(),
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[{command}] {ex.GetType().Name}: {ex.Message}");
    return 2;
}

// Quits a running PowerPoint only if it has no open presentation and no window
// (an automation instance left by a test run). Never touches a user's documents.
static int QuitIdlePowerPoint()
{
    object? running = DotPadBridge.Windows.PowerPoint.ComInterop.TryGetRunningPowerPoint();
    if (running is null)
    {
        Console.WriteLine("PowerPoint is not running.");
        return 0;
    }

    dynamic app = running;
    int presentations = (int)app.Presentations.Count;
    int windows = (int)app.Windows.Count;
    Console.WriteLine($"PowerPoint: presentations={presentations} windows={windows}");
    if (presentations == 0 && windows == 0)
    {
        app.Quit();
        Console.WriteLine("Idle automation instance quit.");
    }
    else
    {
        Console.WriteLine("Left running: it has open presentations or windows.");
    }

    DotPadBridge.Windows.PowerPoint.ComInterop.FinalRelease(running);
    return 0;
}

static int Help()
{
    Console.WriteLine("""
        DotPadBridge.DevTools <command>
          sdk-probe             Load DotPadSDK-3.0.2.dll, check exports, run DOT_PAD_TRANSLATE_TEXT (no device)
          louis-probe           Run liblouis 3.31.0 with en-ueb-g1/g2 and ko-g1/g2 tables
          compare-translators   Compare SDK translation and liblouis on a fixed corpus (writes JSON)
          dump-typelib [out]    Dump PowerPoint EApplication DISPIDs and enums from MSPPT.OLB
          make-test-decks <dir> Generate test PPTX files through PowerPoint COM
          ppt-explore <pptx>    Explore slide show click/animation behaviour (windowed show)
        """);
    return 1;
}
