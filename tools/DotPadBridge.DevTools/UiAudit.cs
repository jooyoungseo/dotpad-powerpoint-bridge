using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Localization;
using DotPadBridge.Core.Settings;
using DotPadBridge.Testing;
using DotPadBridge.Windows.PowerPoint;
using DotPadBridge.Windows.Threading;

namespace DotPadBridge.DevTools;

/// <summary>
/// Drives the real app through UI Automation (what NVDA uses): names/roles/states of every
/// control, tab order, Save/Cancel/Escape, invalid input, hidden-window removal, focus return,
/// the second-launch entry point, the language switch and the PowerPoint-only Ctrl+, hotkey.
/// Keys are sent only after checking that the intended window is in the foreground.
/// <para>
/// The audit works in either interface language: controls are found by automation id (the
/// x:Name in SettingsWindow.xaml, which never changes), the language is read from the window
/// title, and expected texts come from the same tables the app uses (<see cref="UiText"/>).
/// The user's settings file is copied aside first and put back at the end.
/// </para>
/// </summary>
internal static class UiAudit
{
    /// <summary>Both languages' window titles start with the product name.</summary>
    private const string WindowNamePrefix = "DotPad PowerPoint Bridge";

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int cmd);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint Extra;
    }

    // INPUT on x64 is 40 bytes: type (4) + padding (4) + union sized by MOUSEINPUT (32).
    // A wrong cbSize makes SendInput fail silently (the first audit run did exactly that).
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public KeyboardInput Key;
    }

    private static readonly StringBuilder Report = new();
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        Report.AppendLine($"{(ok ? "PASS" : "FAIL")}  {what}");
        if (!ok)
        {
            _failures++;
        }
    }

    private static void Keys(params (ushort Vk, bool Up)[] keys)
    {
        var inputs = keys.Select(k => new Input { Type = 1, Key = new KeyboardInput { Vk = k.Vk, Flags = k.Up ? 2u : 0u } }).ToArray();
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length)
        {
            throw new InvalidOperationException($"SendInput sent {sent}/{inputs.Length} events (error {Marshal.GetLastPInvokeError()}).");
        }

        Thread.Sleep(400);
    }

    private static void Press(ushort vk) => Keys((vk, false), (vk, true));

    /// <summary>SetForegroundWindow, retried after an Alt tap (which releases the foreground lock).</summary>
    private static bool BringToFront(nint hwnd)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            SetForegroundWindow(hwnd);
            Thread.Sleep(500);
            if (GetForegroundWindow() == hwnd)
            {
                return true;
            }

            Keys((0x12, false), (0x12, true)); // Alt
        }

        return false;
    }

    /// <summary>The settings window of process <paramref name="pid"/>, in whichever language it is shown.</summary>
    private static AutomationElement? FindWindow(int pid, int timeoutMs = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            AutomationElement? w = AutomationElement.RootElement
                .FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, pid))
                .Cast<AutomationElement>()
                .FirstOrDefault(e => e.Current.Name.StartsWith(WindowNamePrefix, StringComparison.Ordinal));
            if (w is not null)
            {
                return w;
            }

            Thread.Sleep(200);
        }

        return null;
    }

    private static bool WaitHidden(int pid, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (FindWindow(pid, 1) is null)
            {
                return true;
            }

            Thread.Sleep(150);
        }

        return false;
    }

    /// <summary>A control by its automation id (the x:Name in SettingsWindow.xaml).</summary>
    private static AutomationElement? ById(AutomationElement root, string id) =>
        root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    private static string Value(AutomationElement e) => ((ValuePattern)e.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;

    private static void SetValue(AutomationElement e, string value) => ((ValuePattern)e.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);

    private static void Invoke(AutomationElement e) => ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    private static UiLanguage LanguageOf(AutomationElement window) =>
        window.Current.Name == UiText.Get(TextId.WindowTitle, UiLanguage.Korean) ? UiLanguage.Korean : UiLanguage.English;

    private static bool HasHangul(string text) => text.Any(c => c >= 0xAC00 && c <= 0xD7A3);

    /// <summary>Access keys as UI Automation reports them, by automation id.</summary>
    private static Dictionary<string, string> AccessKeys(AutomationElement window) =>
        window.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
            .Select(e => (Id: e.Current.AutomationId, Key: e.Current.AccessKey))
            .Where(x => !string.IsNullOrEmpty(x.Id) && !string.IsNullOrEmpty(x.Key))
            .GroupBy(x => x.Id)
            .ToDictionary(g => g.Key, g => g.First().Key);

    /// <summary>Selects an item of a combo box by position (the list has to be opened first).</summary>
    private static string? SelectComboItem(AutomationElement combo, int index)
    {
        var expand = (ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        expand.Expand();
        var items = new List<AutomationElement>();
        var sw = Stopwatch.StartNew();
        while (items.Count <= index && sw.ElapsedMilliseconds < 3000)
        {
            Thread.Sleep(250); // the items exist only once the list has been opened
            items = combo.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>().ToList();
        }

        string? name = null;
        if (index < items.Count)
        {
            name = items[index].Current.Name;
            ((SelectionItemPattern)items[index].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            Thread.Sleep(300);
        }

        expand.Collapse();
        Thread.Sleep(300);
        return name;
    }

    public static int Run(string[] args)
    {
        string root = TranslatorComparison.FindProjectRoot();
        string exe = args.Length > 0 ? args[0] : Path.Combine(root, "src", "DotPadBridge.App", "bin", "Debug", "net10.0-windows", "win-x64", "DotPadPowerPointBridge.exe");
        if (Process.GetProcessesByName("DotPadPowerPointBridge").Length > 0)
        {
            Console.WriteLine("The app is already running; close it first (the audit never kills a user's instance).");
            return 2;
        }

        // The audit saves settings (duration, language). The user's file is put back at the end.
        string settingsPath = new SettingsStore(SettingsStore.DefaultDirectory, NullLog.Instance).FilePath;
        byte[]? settingsBackup = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        int originalLanguageIndex = LanguageIndex(settingsBackup);

        using var sta = new StaWorker("ui-audit-dummy");
        nint dummy = sta.Invoke(() =>
        {
            var w = new System.Windows.Window { Title = "UI audit dummy window", Width = 300, Height = 120, Content = new System.Windows.Controls.TextBox() };
            w.Show();
            return new System.Windows.Interop.WindowInteropHelper(w).Handle;
        }, TimeSpan.FromSeconds(10));

        var app = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! })!;
        try
        {
            AutomationElement? window = FindWindow(app.Id, 30000);
            Check(window is not null, "settings window appears at start-up (step 2 of the flow: choose a presentation)");
            if (window is null)
            {
                return Finish(root);
            }

            UiLanguage language = LanguageOf(window);
            Report.AppendLine($"-- interface language: {language} (window title '{window.Current.Name}'; language setting item {originalLanguageIndex}: 0 = follow Windows, 1 = Korean, 2 = English)");
            Check(window.Current.Name == UiText.Get(TextId.WindowTitle, language), "the window title is the title of its language");

            // 1. Names, roles, states
            var focusable = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsKeyboardFocusableProperty, true)).Cast<AutomationElement>().ToList();
            Report.AppendLine($"-- {focusable.Count} keyboard-focusable elements (tree order):");
            foreach (var e in focusable)
            {
                var c = e.Current;
                string help = c.HelpText;
                Report.AppendLine($"   {c.ControlType.ProgrammaticName.Replace("ControlType.", string.Empty),-10} id='{c.AutomationId}' name='{c.Name}'{(string.IsNullOrEmpty(c.AccessKey) ? string.Empty : $" key='{c.AccessKey}'")} enabled={c.IsEnabled}{(string.IsNullOrEmpty(help) ? string.Empty : " help=yes")}{(string.IsNullOrEmpty(c.ItemStatus) ? string.Empty : $" status='{c.ItemStatus}'")}");
            }

            Check(focusable.All(e => !string.IsNullOrWhiteSpace(e.Current.Name) || e.Current.ControlType == ControlType.ListItem), "every focusable control has an accessible name");
            var groups = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group)).Cast<AutomationElement>().Select(g => g.Current.Name).ToList();
            Report.AppendLine($"-- groups: {string.Join(" | ", groups)}");
            Check(groups.Count >= 7 && groups.All(g => !string.IsNullOrWhiteSpace(g)), "seven named sections are exposed as groups");
            var notice = ById(window, "Notice");
            AutomationProperty? live = AutomationProperty.LookupById(30135); // UIA_LiveSettingPropertyId
            if (live is null)
            {
                Report.AppendLine("INFO  LiveSetting is not exposed by the managed UIA client; set as Assertive in SettingsWindow.xaml");
                Check(notice is not null, "notice region exists");
            }
            else
            {
                object? value = notice?.GetCurrentPropertyValue(live);
                if (value is int setting)
                {
                    Check(setting == 2, $"notice region is an assertive live region (LiveSetting = {setting})");
                }
                else
                {
                    Report.AppendLine($"INFO  LiveSetting not readable through the managed UIA client ({value?.GetType().Name}); set as Assertive in SettingsWindow.xaml");
                    Check(notice is not null, "notice region exists");
                }
            }

            var duration = ById(window, "DurationBox");
            string durationName = UiText.Plain(UiText.Get(TextId.DurationLabel, language));
            Check(duration is not null && duration.Current.Name == durationName, $"duration box carries its label's text as its name ('{durationName}')");
            var languageCombo = ById(window, "LanguageCombo");
            Check(languageCombo is not null && languageCombo.Current.Name == UiText.Plain(UiText.Get(TextId.LanguageLabel, language)), $"language setting is present and named in both languages ('{languageCombo?.Current.Name}')");
            Dictionary<string, string> keysBefore = AccessKeys(window);
            Report.AppendLine($"-- access keys ({language}): {string.Join(", ", keysBefore.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"))}");
            string initialDuration = duration is null ? "00:30" : Value(duration);

            // 2. Tab order (keys only while our window is in front)
            var hwnd = (nint)window.Current.NativeWindowHandle;
            SetForegroundWindow(hwnd);
            Thread.Sleep(500);
            var order = new List<string>();
            if (GetForegroundWindow() == hwnd)
            {
                ById(window, "TargetList")?.SetFocus();
                for (int i = 0; i < 40 && GetForegroundWindow() == hwnd; i++)
                {
                    var f = AutomationElement.FocusedElement;
                    order.Add($"{f.Current.ControlType.ProgrammaticName.Replace("ControlType.", string.Empty)}:{f.Current.AutomationId}:{f.Current.Name}");
                    Press(0x09); // Tab
                }

                Report.AppendLine("-- Tab order from the presentation list: " + string.Join(" → ", order.Distinct().Take(40)));
                int follow = order.FindIndex(o => o.Contains(":FollowButton:", StringComparison.Ordinal));
                int table = order.FindIndex(o => o.Contains(":TableCombo:", StringComparison.Ordinal));
                int languageAt = order.FindIndex(o => o.Contains(":LanguageCombo:", StringComparison.Ordinal));
                int save = order.FindIndex(o => o.Contains(":SaveButton:", StringComparison.Ordinal));
                Check(follow >= 0 && table > follow && languageAt > table && save > languageAt, $"Tab order follows the visual order (target={follow}, table={table}, language={languageAt}, save={save})");
            }
            else
            {
                Check(false, "could not bring the settings window to the foreground for the Tab test");
            }

            // 3. Staged duration: auto colon, invalid input keeps the window, Escape discards
            if (duration is not null)
            {
                SetValue(duration, "0145");
                Thread.Sleep(300);
                Check(Value(duration) == "01:45", $"four digits get a colon like the web version (got '{Value(duration)}')");
                SetValue(duration, "99:99");
                Invoke(ById(window, "SaveButton")!);
                Thread.Sleep(600);
                Check(FindWindow(app.Id, 1000) is not null, "invalid duration: Save keeps the window open");
                Check(duration.Current.ItemStatus == UiText.Get(TextId.DurationInvalidStatus, language), $"invalid duration is flagged on the field (ItemStatus '{duration.Current.ItemStatus}')");
                Check((notice?.Current.Name ?? string.Empty) == UiText.Get(TextId.NoticeInvalidDuration, language), $"the live region's accessible name is the message itself ('{notice?.Current.Name}')");
                SetForegroundWindow(dummy);
                Thread.Sleep(300);
                SetForegroundWindow(hwnd);
                Thread.Sleep(400);
                if (GetForegroundWindow() == hwnd)
                {
                    Press(0x1B); // Escape
                    Check(WaitHidden(app.Id), "Escape hides the window (and it leaves the UI Automation tree)");
                }
                else
                {
                    Invoke(ById(window, "CancelButton")!);
                    Check(WaitHidden(app.Id), "Cancel hides the window (Escape not testable: foreground lock)");
                }
            }

            // 4. Second launch = entry point; focus goes back to the window that had it
            SetForegroundWindow(dummy);
            Thread.Sleep(400);
            nint before = GetForegroundWindow();
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!.WaitForExit(10000);
            window = FindWindow(app.Id, 8000);
            Check(window is not null, "starting the program again opens the running instance's settings (not only the tray)");
            if (window is not null)
            {
                string other = initialDuration == "00:45" ? "00:50" : "00:45";
                duration = ById(window, "DurationBox")!;
                Check(Value(duration) == initialDuration, $"Escape discarded the staged duration (got '{Value(duration)}', saved value '{initialDuration}')");
                SetValue(duration, other);
                Invoke(ById(window, "SaveButton")!);
                Check(WaitHidden(app.Id), "Save hides the window");
                Thread.Sleep(500);
                Check(GetForegroundWindow() == before, "focus returns to the window that was active before");
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!.WaitForExit(10000);
                window = FindWindow(app.Id, 8000)!;
                duration = ById(window, "DurationBox")!;
                Check(Value(duration) == other, "Save persisted the duration");
                SetValue(duration, initialDuration); // back to the user's value
                Invoke(ById(window, "SaveButton")!);
                WaitHidden(app.Id);
            }

            // 5. Language: a saved change rewrites the whole window, keeps the access keys, and
            //    a notice made before the change reads in the new language.
            LanguageCheck(app, exe, language, originalLanguageIndex, settingsPath, keysBefore);

            // 6. Ctrl+, only while PowerPoint is in front
            HotkeyCheck(app, exe, dummy);

            // 7. Exit never quits PowerPoint
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!.WaitForExit(10000);
            window = FindWindow(app.Id, 8000);
            if (window is not null)
            {
                Check(LanguageOf(window) == language, $"the window is back in its original language ({language})");
                bool pptBefore = Process.GetProcessesByName("POWERPNT").Length > 0;
                Invoke(ById(window, "ExitButton")!);
                Check(app.WaitForExit(15000), "the exit button ends the app");
                Check(!pptBefore || Process.GetProcessesByName("POWERPNT").Length > 0, "PowerPoint keeps running after the app exits");
            }
        }
        catch (Exception ex)
        {
            Check(false, $"audit aborted: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (!app.HasExited)
            {
                app.Kill(); // the instance this audit started
                app.WaitForExit(5000);
            }

            RestoreSettings(settingsPath, settingsBackup);
        }

        return Finish(root);
    }

    /// <summary>Position of the saved language in the settings combo: 0 follow Windows, 1 Korean, 2 English.</summary>
    private static int LanguageIndex(byte[]? settingsJson)
    {
        if (settingsJson is null)
        {
            return 0;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(settingsJson);
            string? value = document.RootElement.TryGetProperty("Language", out JsonElement element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;
            return value switch
            {
                "Korean" => 1,
                "English" => 2,
                _ => 0,
            };
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private static void RestoreSettings(string path, byte[]? backup)
    {
        try
        {
            if (backup is not null)
            {
                File.WriteAllBytes(path, backup);
                Report.AppendLine("INFO  the settings file was put back as it was before the audit");
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
                Report.AppendLine("INFO  there was no settings file before the audit; the one the audit wrote was removed");
            }
        }
        catch (Exception ex)
        {
            Check(false, $"the settings file could not be put back: {ex.Message}");
        }
    }

    private static void LanguageCheck(Process app, string exe, UiLanguage language, int originalIndex, string settingsPath, Dictionary<string, string> keysBefore)
    {
        try
        {
            UiLanguage target = language == UiLanguage.Korean ? UiLanguage.English : UiLanguage.Korean;
            int targetIndex = target == UiLanguage.Korean ? 1 : 2;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!.WaitForExit(10000);
            AutomationElement? window = FindWindow(app.Id, 8000);
            if (window is null)
            {
                Check(false, "language test: the settings window did not open");
                return;
            }

            // A notice in the old language, on screen while the language changes.
            AutomationElement duration = ById(window, "DurationBox")!;
            string saved = Value(duration);
            SetValue(duration, "99:99");
            Invoke(ById(window, "SaveButton")!);
            Thread.Sleep(600);
            AutomationElement? notice = ById(window, "Notice");
            Check((notice?.Current.Name ?? string.Empty) == UiText.Get(TextId.NoticeInvalidDuration, language), $"before the switch the notice is in {language}");
            SetValue(duration, saved);

            string? picked = SelectComboItem(ById(window, "LanguageCombo")!, targetIndex);
            Check(picked == UiText.Get(target == UiLanguage.Korean ? TextId.LanguageKorean : TextId.LanguageEnglish, language), $"the language list offers {target} under its own name ('{picked}')");
            Invoke(ById(window, "SaveButton")!);
            Check(WaitHidden(app.Id), "Save with a new language hides the window");
            Thread.Sleep(400);
            string json = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : string.Empty;
            Check(json.Contains($"\"Language\": \"{target}\"", StringComparison.Ordinal), $"the language is stored in the settings file (\"Language\": \"{target}\")");

            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!.WaitForExit(10000);
            window = FindWindow(app.Id, 8000);
            if (window is null)
            {
                Check(false, "language test: the settings window did not reopen after the switch");
                return;
            }

            Check(window.Current.Name == UiText.Get(TextId.WindowTitle, target), $"after Save the window title is the {target} one without a restart ('{window.Current.Name}')");
            // A button's name is its caption without the marker: "Save and close", "저장 후 닫기(V)".
            string saveName = ById(window, "SaveButton")?.Current.Name ?? string.Empty;
            Check(saveName == UiText.Get(TextId.SaveButton, target).Replace("_", string.Empty, StringComparison.Ordinal), $"buttons are relabelled ('{saveName}')");
            string groupName = ById(window, "TargetGroup")?.Current.Name ?? string.Empty;
            Check(groupName == UiText.Get(TextId.GroupTarget, target), $"section headers are relabelled ('{groupName}')");
            string durationName = ById(window, "DurationBox")?.Current.Name ?? string.Empty;
            Check(durationName == UiText.Plain(UiText.Get(TextId.DurationLabel, target)), $"field names are relabelled ('{durationName}')");
            string keyHelp = ById(window, "KeyHelp") is { } help ? Value(help) : string.Empty;
            Check(keyHelp == UiText.Get(TextId.KeyHelp, target), "the DotPad key guide is rewritten");
            string noticeText = ById(window, "Notice")?.Current.Name ?? string.Empty;
            Check(noticeText.Length > 0 && HasHangul(noticeText) == (target == UiLanguage.Korean), $"a notice made before the switch now reads in {target} ('{noticeText}')");

            Dictionary<string, string> keysAfter = AccessKeys(window);
            var changed = keysBefore.Where(k => keysAfter.TryGetValue(k.Key, out string? after) && !string.Equals(after, k.Value, StringComparison.OrdinalIgnoreCase)).Select(k => $"{k.Key}: {k.Value} → {keysAfter[k.Key]}").ToList();
            var lost = keysBefore.Keys.Where(k => !keysAfter.ContainsKey(k)).ToList();
            Check(changed.Count == 0 && lost.Count == 0, $"access keys are the same letters in both languages ({keysBefore.Count} compared{(changed.Count + lost.Count == 0 ? string.Empty : "; differences: " + string.Join(", ", changed.Concat(lost)))})");

            // Back to what the user had.
            SelectComboItem(ById(window, "LanguageCombo")!, originalIndex);
            Invoke(ById(window, "SaveButton")!);
            Check(WaitHidden(app.Id), "the original language choice is saved again");
        }
        catch (Exception ex)
        {
            Check(false, $"language test failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// A PowerPoint that a test run started through COM and asked to quit can stay behind for
    /// minutes as a process that is not registered as running (COM keeps it until references of
    /// clients that have exited time out). Creating PowerPoint.Application then returns that
    /// instance, not a fresh one. On 2026-11-23 the hotkey check failed against such an instance
    /// (0.10.0), and in an earlier run one exited in the middle of the test. This waits for it to
    /// go away; false means it is still there. <paramref name="running"/> is set if a normal
    /// PowerPoint (registered as running) appeared meanwhile.
    /// </summary>
    private static bool LeftoverPowerPointGone(out object? running)
    {
        running = null;
        var wait = Stopwatch.StartNew();
        while (Process.GetProcessesByName("POWERPNT").Length > 0)
        {
            running = ComInterop.TryGetRunningPowerPoint();
            if (running is not null)
            {
                return true;
            }

            if (wait.ElapsedMilliseconds > 90_000)
            {
                return false;
            }

            Thread.Sleep(1000);
        }

        return true;
    }

    /// <summary>The bridge's log of today, read while the bridge has it open.</summary>
    private static List<string> ReadBridgeLog()
    {
        string path = Path.Combine(SettingsStore.DefaultDirectory, "logs", $"bridge-{DateTime.Now:yyyyMMdd}.log");
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                lines.Add(line);
            }

            return lines;
        }
        catch (IOException)
        {
            return [];
        }
    }

    /// <summary>
    /// Since 0.10.1 the bridge always logs what it decided about Ctrl+, and when the settings
    /// window opened. Printing those lines next to the check explains a failure on the spot:
    /// no foreground event, a window not taken for PowerPoint, a refused registration, or a key
    /// press that never arrived.
    /// </summary>
    private static void AppendBridgeLog(int skip)
    {
        var lines = ReadBridgeLog().Skip(skip).Where(l => l.Contains("[hotkey]", StringComparison.Ordinal) || l.Contains("[ui]", StringComparison.Ordinal)).ToList();
        Report.AppendLine($"-- the bridge's own log during the hotkey test ({lines.Count} lines):");
        foreach (string line in lines)
        {
            Report.AppendLine("   " + line);
        }
    }

    private static void HotkeyCheck(Process app, string exe, nint dummy)
    {
        int logStart = ReadBridgeLog().Count;
        object? running = ComInterop.TryGetRunningPowerPoint();
        if (running is null && !LeftoverPowerPointGone(out running))
        {
            Report.AppendLine("SKIP  Ctrl+, hotkey: a PowerPoint that an earlier test run started is still exiting (no presentation, not registered as running). COM would hand that instance to this test and it does not behave like a normal PowerPoint. Not verified in this run; run the audit again when no POWERPNT process is left.");
            return;
        }

        dynamic? ppt = running;
        bool started = false;
        dynamic? pres = null;
        try
        {
            if (ppt is null)
            {
                ppt = TestDeckBuilder.GetOrStartPowerPoint(out started);
            }

            string deck = Path.Combine(TranslatorComparison.FindProjectRoot(), "testdata", "generated", TestDeckBuilder.MainDeck);
            pres = ppt.Presentations.Open(deck, -1, 0, -1);
            Thread.Sleep(2500);
            Process? pptProcess = Process.GetProcessesByName("POWERPNT").Where(p => p.MainWindowHandle != 0)
                .OrderByDescending(p => p.StartTime).FirstOrDefault();
            nint pptWindow = pptProcess?.MainWindowHandle ?? 0;
            Report.AppendLine($"-- hotkey test: PowerPoint window=0x{pptWindow:X} process={pptProcess?.Id} (compare with the bridge's log below)");
            ShowWindow(pptWindow, 9);
            SetForegroundWindow(pptWindow);
            Thread.Sleep(1200);
            if (GetForegroundWindow() != pptWindow)
            {
                Check(false, "could not bring PowerPoint to the foreground for the hotkey test (foreground lock)");
                return;
            }

            Keys((0x11, false), (0xBC, false), (0xBC, true), (0x11, true)); // Ctrl+,
            var window = FindWindow(app.Id, 5000);
            Check(window is not null, "Ctrl+, in PowerPoint opens the settings window");
            if (window is not null)
            {
                Thread.Sleep(400);
                Press(0x1B);
                WaitHidden(app.Id);
                Thread.Sleep(600);
                Check(GetForegroundWindow() == pptWindow, "after Escape, focus returns to PowerPoint");
            }

            if (BringToFront(dummy))
            {
                Keys((0x11, false), (0xBC, false), (0xBC, true), (0x11, true));
                Check(FindWindow(app.Id, 1500) is null, "Ctrl+, in another program is not intercepted (settings stay closed)");
            }
            else
            {
                Report.AppendLine("SKIP  Ctrl+, in another program: Windows refused to bring the test window to the front (foreground lock); not verified in this run");
            }
        }
        catch (Exception ex)
        {
            Check(false, $"hotkey test failed: {ex.Message}");
        }
        finally
        {
            AppendBridgeLog(logStart);
            try
            {
                if (pres is not null)
                {
                    pres.Saved = -1;
                    pres.Close();
                }

                if (started && ppt is not null && (int)ppt.Presentations.Count == 0)
                {
                    ppt.Quit();
                }
            }
            catch
            {
                // ignore
            }

            ComInterop.FinalRelease((object?)ppt);
        }
    }

    private static int Finish(string root)
    {
        Report.AppendLine(_failures == 0 ? "RESULT: all checks passed" : $"RESULT: {_failures} check(s) failed");
        string path = Path.Combine(root, "testdata", "results", "ui-audit.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Report.ToString(), new UTF8Encoding(false));
        Console.Write(Report.ToString());
        return _failures == 0 ? 0 : 1;
    }
}
