using System.Text;
using System.Windows.Threading;
using DotPadBridge.Core.Content;
using DotPadBridge.Testing;
using DotPadBridge.Windows.PowerPoint;
using DotPadBridge.Windows.Threading;

namespace DotPadBridge.DevTools;

/// <summary>
/// Measures how the installed PowerPoint actually behaves on the generated test decks
/// (windowed slide shows; one short full-screen run). Writes a report; touches only the
/// test decks, opened read-only and closed without saving.
/// </summary>
internal static class PowerPointExplore
{
    private const int MsoTrue = -1, MsoFalse = 0;

    public static int Run(string[] args)
    {
        string folder = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(TranslatorComparison.FindProjectRoot(), "testdata", "generated");
        string report = args.Length > 1 ? args[1] : Path.Combine(TranslatorComparison.FindProjectRoot(), "docs", "reference", "powerpoint-behaviour.txt");
        using var sta = new StaWorker("explore-sta");
        string text = sta.Invoke(() => Explore(folder), TimeSpan.FromMinutes(5));
        File.WriteAllText(report, text, new UTF8Encoding(false));
        Console.Write(text);
        Console.WriteLine($"Report: {report}");
        return 0;
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background, (s, _) => { ((DispatcherTimer)s!).Stop(); frame.Continue = false; }, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static string Explore(string folder)
    {
        var o = new StringBuilder();
        var events = new List<string>();
        dynamic app = TestDeckBuilder.GetOrStartPowerPoint(out bool started);
        o.AppendLine($"PowerPoint {app.Version} build {app.Build}; started by explorer: {started}; open presentations before: {app.Presentations.Count}");
        var sink = new EApplicationSink(e => events.Add(e.ToString()));
        sink.Advise((object)app);
        try
        {
            if (!File.Exists(Path.Combine(folder, TestDeckBuilder.MainDeck)))
            {
                TestDeckBuilder.BuildAll(app, folder);
                o.AppendLine($"Generated test decks in {folder}");
            }

            string path = Path.Combine(folder, TestDeckBuilder.MainDeck);
            dynamic pres = app.Presentations.Open(path, MsoTrue, MsoFalse, MsoTrue);
            try
            {
                o.AppendLine($"Saved before reading: {pres.Saved}");
                dynamic slides = pres.Slides;
                for (int i = 1; i <= (int)slides.Count; i++)
                {
                    RawSlide raw = SlideExtractor.Extract(slides.Item(i));
                    o.AppendLine($"-- slide {i} id={raw.SlideId} hidden={raw.Hidden} notes={raw.Notes.Count(n => n.Text.Length > 0)} clicks(model)={VisibilityModel.CountClicks(raw.Animation)} warnings={string.Join(";", raw.Animation.Warnings)}");
                    foreach (RawShape s in raw.Shapes)
                    {
                        o.AppendLine($"   shape id={s.Id} '{s.Name}' kind={s.Kind} ph={s.Placeholder} z={s.ZOrder} visible={s.Visible} decorative={s.Decorative} alt='{s.AltText}' paras=[{string.Join(" | ", s.Paragraphs.Select(p => $"{p.Index}:L{p.IndentLevel}:{p.Bullet}:{p.Text}"))}] children={s.ChildShapes.Count} table={(s.TableCells is null ? "-" : string.Join("/", s.TableCells.Select(r => string.Join(",", r.Select(c => string.Join(" ", c.Select(p => p.Text)))))))}");
                    }

                    foreach (AnimationEffect e in raw.Animation.MainSequence)
                    {
                        o.AppendLine($"   main effect shape={e.ShapeId} paragraph={e.Paragraph} trigger={e.Trigger} change={e.Change} after={e.AfterEffect} rewind={e.RewindAtEnd}");
                    }

                    foreach (AnimationEffect e in raw.Animation.InteractiveEffects)
                    {
                        o.AppendLine($"   interactive effect shape={e.ShapeId} paragraph={e.Paragraph} change={e.Change}");
                    }
                }

                o.AppendLine($"Saved after reading every slide (must stay True): {pres.Saved}");

                // Visible property during a show, click indices, Next/Previous and events.
                dynamic settings = pres.SlideShowSettings;
                settings.ShowType = 2; // window ("browsed by an individual")
                settings.RangeType = 1;
                dynamic show = settings.Run();
                Pump(1500);
                dynamic view = show.View;
                dynamic animated = pres.Slides.Item(2).Shapes.Placeholders(2);
                o.AppendLine($"Window show: IsFullScreen={show.IsFullScreen} fullscreen={WindowGeometry.Fullscreen((object)show)} screenClassWindows={WindowGeometry.SlideShowWindows().Count} presenterView={settings.ShowPresenterView}");
                for (int step = 0; step < 16; step++)
                {
                    int state = (int)view.State;
                    if (state == 5)
                    {
                        o.AppendLine($"step {step}: state=Done");
                        break;
                    }

                    o.AppendLine($"step {step}: slideId={view.Slide.SlideID} index={view.Slide.SlideIndex} click={view.GetClickIndex()}/{view.GetClickCount()} pos={view.CurrentShowPosition} state={state} named={view.IsNamedShow} | slide2 body Visible={animated.Visible} | events={string.Join(",", events)}");
                    events.Clear();
                    view.Next();
                    Pump(700);
                }

                o.AppendLine($"after-loop events={string.Join(",", events)}");
                events.Clear();
                for (int step = 0; step < 8; step++)
                {
                    view.Previous();
                    Pump(700);
                    o.AppendLine($"back {step}: slideId={view.Slide.SlideID} click={view.GetClickIndex()}/{view.GetClickCount()} pos={view.CurrentShowPosition} state={view.State} events={string.Join(",", events)}");
                    events.Clear();
                }

                view.GotoSlide(5); // hidden slide, direct jump
                Pump(700);
                o.AppendLine($"goto hidden 5: slideId={view.Slide.SlideID} index={view.Slide.SlideIndex} pos={view.CurrentShowPosition} events={string.Join(",", events)}");
                events.Clear();
                view.Next();
                Pump(700);
                o.AppendLine($"next after hidden: index={view.Slide.SlideIndex} pos={view.CurrentShowPosition}");
                view.Exit();
                Pump(800);
                o.AppendLine($"after exit events={string.Join(",", events)}");
                events.Clear();

                // Custom show
                settings.RangeType = 3;
                settings.SlideShowName = TestDeckBuilder.CustomShowName;
                show = settings.Run();
                Pump(1500);
                view = show.View;
                for (int step = 0; step < 4 && (int)view.State != 5; step++)
                {
                    o.AppendLine($"custom {step}: index={view.Slide.SlideIndex} pos={view.CurrentShowPosition} named={view.IsNamedShow} name={view.SlideShowName}");
                    view.Next();
                    Pump(700);
                }

                if ((int)view.State != 5 || true)
                {
                    try
                    {
                        view.Exit();
                    }
                    catch
                    {
                        // already ended
                    }
                }

                Pump(800);

                // Short full-screen run
                settings.RangeType = 1;
                settings.ShowType = 1;
                show = settings.Run();
                Pump(1500);
                o.AppendLine($"Fullscreen show: IsFullScreen={show.IsFullScreen} fullscreen={WindowGeometry.Fullscreen((object)show)} screenClassWindows={WindowGeometry.SlideShowWindows().Count} SlideShowWindows={app.SlideShowWindows.Count}");
                show.View.Exit();
                Pump(800);
            }
            finally
            {
                pres.Saved = MsoTrue; // only our read-only test copy: avoid any prompt
                pres.Close();
            }
        }
        finally
        {
            sink.Unadvise();
            o.AppendLine($"open presentations after: {app.Presentations.Count}");
            if (started && (int)app.Presentations.Count == 0)
            {
                app.Quit();
                o.AppendLine("PowerPoint quit (it was started by the explorer).");
            }

            ComInterop.FinalRelease((object)app);
        }

        return o.ToString();
    }
}
