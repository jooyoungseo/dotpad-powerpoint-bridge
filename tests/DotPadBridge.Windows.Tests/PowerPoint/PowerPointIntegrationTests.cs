using System.Diagnostics;
using System.Text.Json;
using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Content;
using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Engine;
using DotPadBridge.Core.Layout;
using DotPadBridge.Core.Output;
using DotPadBridge.Core.Presentation;
using DotPadBridge.Core.Settings;
using DotPadBridge.Core.Timing;
using DotPadBridge.Testing;
using DotPadBridge.Windows.Louis;
using DotPadBridge.Windows.PowerPoint;
using DotPadBridge.Windows.Threading;

namespace DotPadBridge.Windows.Tests.PowerPoint;

[CollectionDefinition("PowerPoint", DisableParallelization = true)]
public sealed class PowerPointCollection : ICollectionFixture<PowerPointFixture>;

/// <summary>
/// Fresh test decks in a temp folder and a PowerPoint to run them in. If PowerPoint was not
/// running, the fixture starts it and quits it afterwards; a user's PowerPoint is never quit
/// and only the test decks are opened and closed.
/// </summary>
public sealed class PowerPointFixture : IDisposable
{
    private const int MsoTrue = -1, MsoFalse = 0;
    private readonly List<object> _opened = [];

    public PowerPointFixture()
    {
        if (!ComInterop.IsPowerPointInstalled())
        {
            Reason = "PowerPoint is not installed";
            return;
        }

        Folder = Path.Combine(Path.GetTempPath(), "dpb-ppt-" + Guid.NewGuid().ToString("N")[..8]);
        App = TestDeckBuilder.GetOrStartPowerPoint(out bool started);
        Started = started;
        TestDeckBuilder.BuildAll(App, Folder);
    }

    public string? Reason { get; }

    public dynamic? App { get; }

    public bool Started { get; }

    public string Folder { get; } = string.Empty;

    public string MainPath => Path.Combine(Folder, TestDeckBuilder.MainDeck);

    public string SecondPath => Path.Combine(Folder, TestDeckBuilder.SecondDeck);

    public dynamic Open(string path)
    {
        dynamic pres = App!.Presentations.Open(path, MsoTrue, MsoFalse, MsoTrue);
        _opened.Add(pres);
        return pres;
    }

    public void CloseAll()
    {
        foreach (dynamic pres in _opened)
        {
            try
            {
                try
                {
                    ((dynamic)pres.SlideShowWindow).View.Exit();
                }
                catch
                {
                    // no show
                }

                pres.Saved = MsoTrue; // test copy only: no save prompt
                pres.Close();
            }
            catch
            {
                // already closed
            }
        }

        _opened.Clear();
    }

    public void Dispose()
    {
        CloseAll();
        if (App is not null)
        {
            if (Started && (int)App.Presentations.Count == 0)
            {
                App.Quit();
            }

            ComInterop.FinalRelease((object)App);
        }

        try
        {
            Directory.Delete(Folder, true);
        }
        catch
        {
            // PowerPoint may still hold the file briefly
        }
    }
}

[Collection("PowerPoint")]
[Trait("Category", "PowerPoint")]
public sealed class PowerPointIntegrationTests : IDisposable
{
    private const int ShowWindow = 2, ShowSpeaker = 1, RangeAll = 1, RangeSlides = 2, RangeNamed = 3;
    private readonly PowerPointFixture _fx;
    private readonly PowerPointAdapter _adapter;
    private readonly List<PresentationSnapshot> _snapshots = [];
    private readonly object _lock = new();

    public PowerPointIntegrationTests(PowerPointFixture fx)
    {
        _fx = fx;
        if (fx.Reason is not null)
        {
            Assert.Skip(fx.Reason);
        }

        _adapter = new PowerPointAdapter(SystemMonotonicClock.Instance, NullLog.Instance);
        _adapter.SnapshotProduced += s =>
        {
            lock (_lock)
            {
                _snapshots.Add(s);
            }
        };
    }

    private PresentationSnapshot? Latest
    {
        get
        {
            lock (_lock)
            {
                return _snapshots.Count == 0 ? null : _snapshots[^1];
            }
        }
    }

    private async Task<PresentationSnapshot> WaitFor(Func<PresentationSnapshot, bool> predicate, string what, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Latest is { } s && predicate(s))
            {
                return s;
            }

            await Task.Delay(25);
        }

        var last = Latest;
        throw new Xunit.Sdk.XunitException($"Timed out waiting for {what}. Last: {last?.Phase} slide={last?.Current?.SlideId} click={last?.ClickIndex} pos={last?.Position}/{last?.Total} next={last?.NextSlide.Kind}:{last?.NextSlide.Slide?.SlideId}");
    }

    private static List<string> Texts(RawSlide slide, int click, ReadingOrderMode mode = ReadingOrderMode.Auto) =>
        SlideLayoutBuilder.Build(slide, click == int.MaxValue ? VisibilityState.Everything : VisibilityModel.Compute(slide, click), new ReadingOptions(mode))
            .Blocks.OfType<TextBlock>().SelectMany(b => b.Text.Split('\n')).ToList();

    private async Task<dynamic> OpenAndFollow()
    {
        dynamic pres = _fx.Open(_fx.MainPath);
        _adapter.Start();
        _adapter.SelectTarget(_fx.MainPath);
        await WaitFor(s => s.Phase == PresentationPhase.Editing && s.Current is not null, "editing snapshot");
        return pres;
    }

    private static dynamic Run(dynamic pres, int showType = ShowWindow, int range = RangeAll, string? name = null)
    {
        dynamic settings = pres.SlideShowSettings;
        settings.ShowType = showType;
        settings.RangeType = range;
        if (name is not null)
        {
            settings.SlideShowName = name;
        }

        return settings.Run();
    }

    [Fact]
    public async Task Editing_view_is_followed_and_reading_never_marks_the_presentation_modified()
    {
        dynamic pres = await OpenAndFollow();
        var s = Latest!;
        Assert.Equal(256, s.Current!.SlideId);
        Assert.Equal((1, 7), (s.Position, s.Total));
        Assert.Equal(NextSlideKind.Known, s.NextSlide.Kind);
        Assert.Equal(["DotPad 브리지 테스트", "PowerPoint 발표 연동"], Texts(s.Current, int.MaxValue));
        Assert.True(s.Current.HasNotes);
        Assert.Equal(-1, (int)pres.Saved);
        _adapter.Next(Environment.TickCount64); // DotPad F3+F4 in the editor moves the selected slide
        await WaitFor(x => x.Current?.SlideId == 257, "editor next slide");
        Assert.Equal(-1, (int)pres.Saved);
        Assert.Contains(_adapter.Status.Targets, t => t.Key == _fx.MainPath && !t.ShowRunning);
    }

    [Fact]
    public async Task Click_builds_follow_dotpad_and_powerpoint_navigation_forward_and_back()
    {
        dynamic pres = await OpenAndFollow();
        dynamic show = Run(pres);
        var first = await WaitFor(s => s.Phase == PresentationPhase.SlideShow && s.Current?.SlideId == 256, "show on slide 1");
        Assert.Equal((1, 6), (first.Position, first.Total)); // hidden slide excluded from the path
        Assert.Equal(257, first.NextSlide.Slide!.SlideId);
        Assert.False(first.Fullscreen);

        _adapter.Next(Environment.TickCount64); // DotPad path
        var s2 = await WaitFor(s => s.Current?.SlideId == 257, "slide 2");
        Assert.Equal(3, s2.ReportedClickCount);
        Assert.Equal(VisibilityModel.CountClicks(s2.Current!.Animation), s2.ReportedClickCount);
        Assert.Equal(["목록과 단계 표시"], Texts(s2.Current!, s2.ClickIndex));

        show.View.Next(); // keyboard/clicker path: PowerPoint itself
        var c1 = await WaitFor(s => s.Current?.SlideId == 257 && s.ClickIndex == 1, "click 1");
        Assert.Equal(["목록과 단계 표시", "첫째 항목"], Texts(c1.Current!, 1));
        _adapter.Next(Environment.TickCount64);
        var c2 = await WaitFor(s => s.ClickIndex == 2, "click 2");
        Assert.Equal(["목록과 단계 표시", "첫째 항목", "둘째 항목", "세부 항목"], Texts(c2.Current!, 2)); // level 2 travels with its parent
        _adapter.Previous(Environment.TickCount64);
        var back = await WaitFor(s => s.Current?.SlideId == 257 && s.ClickIndex == 1, "back to click 1");
        Assert.Equal(["목록과 단계 표시", "첫째 항목"], Texts(back.Current!, back.ClickIndex));
        _adapter.Previous(Environment.TickCount64);
        _adapter.Previous(Environment.TickCount64);
        var slide1 = await WaitFor(s => s.Current?.SlideId == 256, "back to slide 1");
        Assert.Equal(0, slide1.ClickIndex);
        _adapter.Next(Environment.TickCount64);
        _adapter.Next(Environment.TickCount64);
        _adapter.Next(Environment.TickCount64);
        _adapter.Next(Environment.TickCount64);
        await WaitFor(s => s.Current?.SlideId == 257 && s.ClickIndex == 3, "all builds shown");
        show.View.Exit();
    }

    [Fact]
    public async Task Columns_groups_tables_alt_text_and_notes_are_read_in_a_sensible_order()
    {
        dynamic pres = await OpenAndFollow();
        dynamic show = Run(pres);
        await WaitFor(s => s.Phase == PresentationPhase.SlideShow, "show");
        show.View.GotoSlide(3);
        var s3 = await WaitFor(s => s.Current?.SlideId == 258, "slide 3");
        Assert.Equal(["두 열 배치", "중간 설명", "왼쪽 열 첫 줄", "왼쪽 열 둘째 줄", "오른쪽 열 첫 줄", "아래 각주"], Texts(s3.Current!, 0));
        Assert.Equal(["두 열 배치", "왼쪽 열 첫 줄", "왼쪽 열 둘째 줄", "오른쪽 열 첫 줄", "중간 설명", "아래 각주"], Texts(s3.Current!, 0, ReadingOrderMode.ShapeOrder));
        Assert.False(s3.Current!.HasNotes);
        show.View.GotoSlide(4);
        var s4 = await WaitFor(s => s.Current?.SlideId == 259, "slide 4");
        Assert.Equal(["그룹, 표, 그림", "그룹 위", "그룹 아래", "이름", "점수", "김", "90", "막대 그래프: 세 개의 막대"], Texts(s4.Current!, 0));
        Assert.True(s4.Current!.HasNotes);
        Assert.Equal(261, s4.NextSlide.Slide!.SlideId); // hidden slide 5 skipped
        show.View.Exit();
    }

    [Fact]
    public async Task Auto_exit_emphasis_and_trigger_effects_never_preexpose_and_are_flagged()
    {
        dynamic pres = await OpenAndFollow();
        dynamic show = Run(pres);
        await WaitFor(s => s.Phase == PresentationPhase.SlideShow, "show");
        show.View.GotoSlide(6);
        var s6 = await WaitFor(s => s.Current?.SlideId == 261, "slide 6");
        Assert.Equal(2, s6.ReportedClickCount);
        var state0 = VisibilityModel.Compute(s6.Current!, 0);
        Assert.Contains(UnsupportedAnimation.Triggers, state0.Unsupported);
        Assert.Equal(["여러 효과", "자동 표시", "클릭하면 사라짐", "강조 효과"], Texts(s6.Current!, 0));
        show.View.Next();
        var after = await WaitFor(s => s.Current?.SlideId == 261 && s.ClickIndex == 1, "exit played");
        Assert.Equal(["여러 효과", "자동 표시", "강조 효과"], Texts(after.Current!, after.ClickIndex));
        show.View.Previous();
        show.View.Previous();
        var before = await WaitFor(s => s.Current?.SlideId == 261 && s.ClickIndex == -1, "before the automatic group");
        Assert.Equal(["여러 효과", "클릭하면 사라짐", "강조 효과"], Texts(before.Current!, before.ClickIndex));
        show.View.Exit();
    }

    [Fact]
    public async Task Hidden_slide_jump_custom_show_end_restart_and_fullscreen_paths()
    {
        dynamic pres = await OpenAndFollow();
        dynamic show = Run(pres);
        var run1 = await WaitFor(s => s.Phase == PresentationPhase.SlideShow, "show 1");
        show.View.GotoSlide(5);
        var hidden = await WaitFor(s => s.Current?.SlideId == 260, "hidden slide");
        Assert.Equal((5, 7), (hidden.Position, hidden.Total)); // off the path: absolute number
        Assert.Equal(261, hidden.NextSlide.Slide!.SlideId);  // PowerPoint continues by index
        show.View.GotoSlide(7);
        await WaitFor(s => s.Current?.SlideId == 262 && s.NextSlide.Kind == NextSlideKind.EndOfShow, "last slide");
        show.View.Next();
        await WaitFor(s => s.Phase == PresentationPhase.ShowEnded, "end of show");
        show.View.Exit();
        await WaitFor(s => s.Phase == PresentationPhase.Editing, "back to editing");

        show = Run(pres, ShowWindow, RangeNamed, TestDeckBuilder.CustomShowName);
        var c1 = await WaitFor(s => s.Phase == PresentationPhase.SlideShow && s.ShowSession > run1.ShowSession, "custom show restart");
        Assert.Equal((1, 3), (c1.Position, c1.Total));
        Assert.Equal(258, c1.NextSlide.Slide!.SlideId);
        _adapter.Next(Environment.TickCount64);
        var c2 = await WaitFor(s => s.Current?.SlideId == 258, "custom 2");
        Assert.Equal((2, 3), (c2.Position, c2.Total));
        Assert.Equal(262, c2.NextSlide.Slide!.SlideId);
        _adapter.Next(Environment.TickCount64);
        var c3 = await WaitFor(s => s.Current?.SlideId == 262, "custom 3");
        Assert.Equal(NextSlideKind.EndOfShow, c3.NextSlide.Kind);
        show.View.Exit();
        await WaitFor(s => s.Phase == PresentationPhase.Editing, "editing again");

        show = Run(pres, ShowSpeaker, RangeAll);
        var full = await WaitFor(s => s.Phase == PresentationPhase.SlideShow && s.Fullscreen, "full screen show");
        Assert.True(full.Fullscreen);
        show.View.Exit();
        await WaitFor(s => s.Phase == PresentationPhase.Editing, "editing after full screen");
    }

    [Fact]
    public async Task First_and_last_slide_commands_reach_the_ends_of_the_show_path()
    {
        dynamic pres = await OpenAndFollow();

        // Editor: slide 1 and the last slide of the file (a hidden slide is an ordinary slide here).
        _adapter.Last(Environment.TickCount64);
        await WaitFor(s => s.Phase == PresentationPhase.Editing && s.Current?.SlideId == 262, "editor last slide");
        _adapter.First(Environment.TickCount64);
        await WaitFor(s => s.Phase == PresentationPhase.Editing && s.Current?.SlideId == 256, "editor first slide");

        // All slides: from a half-built slide 2 to the last slide, then to the first.
        dynamic show = Run(pres);
        await WaitFor(s => s.Phase == PresentationPhase.SlideShow && s.Current?.SlideId == 256, "show on slide 1");
        _adapter.Next(Environment.TickCount64);
        await WaitFor(s => s.Current?.SlideId == 257, "slide 2");
        _adapter.Next(Environment.TickCount64);
        await WaitFor(s => s.Current?.SlideId == 257 && s.ClickIndex == 1, "slide 2 with one build shown");
        _adapter.Last(Environment.TickCount64);
        var last = await WaitFor(s => s.Current?.SlideId == 262, "last slide of the show");
        Assert.Equal((6, 6), (last.Position, last.Total));
        _adapter.First(Environment.TickCount64);
        var first = await WaitFor(s => s.Current?.SlideId == 256, "first slide of the show");
        Assert.Equal((1, 6), (first.Position, first.Total));

        // From the end screen: the first slide, and from the end screen again: the last slide.
        show.View.GotoSlide(7);
        await WaitFor(s => s.Current?.SlideId == 262, "slide 7");
        show.View.Next();
        await WaitFor(s => s.Phase == PresentationPhase.ShowEnded, "end of show");
        _adapter.First(Environment.TickCount64);
        await WaitFor(s => s.Phase == PresentationPhase.SlideShow && s.Current?.SlideId == 256, "first slide from the end screen");
        show.View.GotoSlide(7);
        await WaitFor(s => s.Current?.SlideId == 262, "slide 7 again");
        show.View.Next();
        await WaitFor(s => s.Phase == PresentationPhase.ShowEnded, "end of show again");
        _adapter.Last(Environment.TickCount64);
        await WaitFor(s => s.Phase == PresentationPhase.SlideShow && s.Current?.SlideId == 262, "last slide from the end screen");
        show.View.Exit();
        await WaitFor(s => s.Phase == PresentationPhase.Editing, "editing after the full show");

        // Custom show of slides 3, 4, 6: its own ends, not the ends of the file.
        show = Run(pres, ShowWindow, RangeNamed, TestDeckBuilder.MiddleShowName);
        var middle = await WaitFor(s => s.Phase == PresentationPhase.SlideShow && s.Current?.SlideId == 258, "custom show start");
        Assert.Equal((1, 3), (middle.Position, middle.Total));
        _adapter.Last(Environment.TickCount64);
        var middleLast = await WaitFor(s => s.Current?.SlideId == 261, "last slide of the custom show");
        Assert.Equal((3, 3), (middleLast.Position, middleLast.Total));
        show.View.Next(); // one build on that slide
        await WaitFor(s => s.Current?.SlideId == 261 && s.ClickIndex == 1, "one build on the last slide");
        _adapter.First(Environment.TickCount64);
        await WaitFor(s => s.Current?.SlideId == 258, "first slide of the custom show");
        _adapter.Last(Environment.TickCount64);
        await WaitFor(s => s.Current?.SlideId == 261 && s.ClickIndex == 0, "the last slide again, with its builds started over");
        show.View.Exit();
        await WaitFor(s => s.Phase == PresentationPhase.Editing, "editing after the custom show");

        // Slide range 2–6 (slide 5 is hidden): the ends are slides 2 and 6.
        dynamic settings = pres.SlideShowSettings;
        settings.StartingSlide = 2;
        settings.EndingSlide = 6;
        show = Run(pres, ShowWindow, RangeSlides);
        await WaitFor(s => s.Phase == PresentationPhase.SlideShow && s.Current?.SlideId == 257, "range show start");
        _adapter.Last(Environment.TickCount64);
        var rangeLast = await WaitFor(s => s.Current?.SlideId == 261, "last slide of the range");
        Assert.Equal((4, 4), (rangeLast.Position, rangeLast.Total));
        _adapter.First(Environment.TickCount64);
        await WaitFor(s => s.Current?.SlideId == 257, "first slide of the range");
        show.View.Exit();
    }

    [Fact]
    public async Task Another_presentations_show_does_not_change_the_selected_target()
    {
        dynamic main = await OpenAndFollow();
        dynamic second = _fx.Open(_fx.SecondPath);
        _adapter.RefreshTargets();
        var sw = Stopwatch.StartNew();
        while (!_adapter.Status.Targets.Any(t => t.Key == _fx.SecondPath) && sw.ElapsedMilliseconds < 8000)
        {
            await Task.Delay(50); // opening a deck + the open event + an idle-priority refresh
        }

        Assert.Contains(_adapter.Status.Targets, t => t.Key == _fx.SecondPath);
        Assert.Contains(_adapter.Status.Targets, t => t.Key == _fx.MainPath);
        dynamic show = Run(second);
        await Task.Delay(1500);
        Assert.Equal(PresentationPhase.Editing, Latest!.Phase);
        Assert.Equal(256, Latest!.Current!.SlideId);
        show.View.Exit();
        await Task.Delay(500);
        second.Saved = -1;
        second.Close(); // closing another presentation is not an error for the followed one
        sw.Restart();
        while (_adapter.Status.Targets.Any(t => t.Key == _fx.SecondPath) && sw.ElapsedMilliseconds < 8000)
        {
            await Task.Delay(50);
        }

        Assert.DoesNotContain(_adapter.Status.Targets, t => t.Key == _fx.SecondPath);
        Assert.True(_adapter.Status.Problem is null, $"unexpected problem: {_adapter.Status.Problem}");
        Assert.Equal(PresentationPhase.Editing, Latest!.Phase);
    }

    [Fact]
    public async Task End_to_end_with_real_translation_and_latency_measurements()
    {
        dynamic pres = await OpenAndFollow();
        using var worker = new StaWorker("e2e-native");
        var louis = LiblouisLibrary.Load(AppContext.BaseDirectory);
        var translator = new CachingTranslator(new NativeBrailleTranslator(worker, louis, null, Path.Combine(AppContext.BaseDirectory, "tables")));
        var device = new CompletingDevice();
        using var output = new OutputScheduler(device, SystemMonotonicClock.Instance, NullLog.Instance);
        using var engine = new BridgeEngine(translator, output, _adapter, null, new BridgeSettings { BrailleTable = "ko-g2" }, startTicker: false);
        _adapter.SnapshotProduced += engine.PostSnapshot;
        engine.PostDeviceConnected(new DeviceSession(1, "mock", "mock"));
        dynamic show = Run(pres);
        await WaitFor(s => s.Phase == PresentationPhase.SlideShow, "show");
        for (int i = 0; i < 4; i++)
        {
            engine.PostChord(Core.Input.KeyActionMapper.NextChord, Environment.TickCount64);
            await Task.Delay(400);
        }

        await WaitFor(s => s.Current?.SlideId == 257 && s.ClickIndex == 3, "slide 2 fully built via engine chords");
        await engine.Drain();
        await Task.Delay(300);
        Assert.True(device.Frames >= 2);
        Assert.Equal(PresentationPhase.SlideShow, engine.LastStatus!.Snapshot.Phase);
        string results = JsonSerializer.Serialize(new
        {
            measuredAt = DateTime.Now,
            stateChangeToOutputRequest = engine.LastStatus!.StateToRequestLatency.ToString(),
            dotpadKeyToPowerPointCommand = _adapter.KeyToCommand.Describe(),
            outputRequestToSdkReturn = output.RequestToSdkReturn.Describe(),
            outputRequestToCompletionCallback = output.RequestToComplete.Describe() + " (mock device completes immediately; not a hardware measurement)",
            frames = device.Frames,
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        TestContext.Current.TestOutputHelper?.WriteLine(results);
        string root = AppContext.BaseDirectory;
        var dir = new DirectoryInfo(root);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DotPadPowerPointBridge.sln")))
        {
            dir = dir.Parent;
        }

        if (dir is not null)
        {
            Directory.CreateDirectory(Path.Combine(dir.FullName, "testdata", "results"));
            File.WriteAllText(Path.Combine(dir.FullName, "testdata", "results", "latency-powerpoint.json"), results);
        }

        show.View.Exit();
    }

    [Fact]
    public async Task Closing_every_presentation_releases_powerpoint()
    {
        await OpenAndFollow();
        Assert.True(_adapter.Status.PowerPointRunning);
        _fx.CloseAll();
        var sw = Stopwatch.StartNew();
        while (_adapter.Status.PowerPointRunning && sw.ElapsedMilliseconds < 10_000)
        {
            await Task.Delay(100);
        }

        Assert.False(_adapter.Status.PowerPointRunning); // no COM reference kept: PowerPoint can exit
        await WaitFor(s => s.Phase == PresentationPhase.NoPowerPoint, "no PowerPoint phase");
        Assert.Null(_adapter.Status.Problem); // closing is not reported as a COM failure
    }

    public void Dispose()
    {
        _adapter?.Dispose();
        _fx.CloseAll();
    }

    private sealed class CompletingDevice : IDotPadOutputDevice
    {
        private int _frames;

        public int Frames => Volatile.Read(ref _frames);

        public bool WriteGraphic(long generation, byte[] graphic)
        {
            Interlocked.Increment(ref _frames);
            return true;
        }

        public bool WriteStatus(long generation, byte[] deviceCells) => true;

        public bool Vibrate(long generation, VibrationPattern pattern) => true;

        public bool WaitDisplayComplete(long generation, long sinceMs, TimeSpan timeout) => true;
    }
}
