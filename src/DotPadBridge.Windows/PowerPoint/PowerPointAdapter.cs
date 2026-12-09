using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using DotPadBridge.Core.Content;
using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Localization;
using DotPadBridge.Core.Presentation;
using DotPadBridge.Core.Timing;
using DotPadBridge.Windows.Threading;

namespace DotPadBridge.Windows.PowerPoint;

public sealed record PresentationTargetInfo(string Key, string Name, string? FullName, bool ShowRunning, bool Fullscreen, bool PresenterView, int SlideCount);

public sealed record AdapterStatus(
    bool PowerPointRunning,
    string? TargetKey,
    string? TargetName,
    IReadOnlyList<PresentationTargetInfo> Targets,
    UiMessage? Problem,
    int BusyRejections,
    int Events,
    int Probes,
    int PollRecoveries);

/// <summary>
/// Follows the selected presentation in the running PowerPoint (separate process, late-bound
/// COM, no add-in, no macro, nothing written to the file).
/// <list type="bullet">
/// <item>Attaches through the Running Object Table only: it never starts PowerPoint and never
/// quits it. When no presentation is open it releases every COM reference, so closing
/// PowerPoint is not blocked by the bridge; it re-attaches by polling the ROT.</item>
/// <item>Events (show begin/end, next slide, next build, on next/previous, close, selection)
/// trigger a debounced state read plus a confirmation read ~350 ms later, because an event can
/// precede the visible change. A 1.5 s (show) / 3 s (otherwise) poll recovers missed events.</item>
/// <item>State comes from the target's own SlideShowWindow (the audience show) — presenter view
/// is a separate window and is never mistaken for it.</item>
/// <item>All COM work runs on one STA thread with a bounded-retry message filter; a re-entrancy
/// guard prevents nested reads while PowerPoint pumps messages during a call.</item>
/// </list>
/// </summary>
public sealed class PowerPointAdapter : IPresentationController, IDisposable
{
    private readonly StaWorker _sta;
    private readonly IMonotonicClock _clock;
    private readonly IBridgeLog _log;
    private readonly Dictionary<int, RawSlide> _showCache = [];
    private readonly Dictionary<int, (string Signature, RawSlide Slide)> _editCache = [];
    private BoundedRetryMessageFilter? _filter;
    private object? _app;
    private EApplicationSink? _sink;
    private object? _target;
    private string? _targetKey;
    private string? _targetName;
    private DispatcherTimer? _probeTimer;
    private DispatcherTimer? _confirmTimer;
    private DispatcherTimer? _pollTimer;
    private bool _working;
    private bool _probeAgain;
    private readonly Queue<Action> _deferred = new();
    private bool _showWasRunning;
    private long _showSession;
    private List<SlideEntry>? _slideTable;
    private PresentationSnapshot? _last;
    private string? _lastSignature;
    private IReadOnlyList<PresentationTargetInfo> _targets = [];
    private UiMessage? _problem;
    private int _events;
    private int _probes;
    private int _pollRecoveries;
    private int _pollsSinceTargets;
    private bool _disposed;

    public PowerPointAdapter(IMonotonicClock clock, IBridgeLog log)
    {
        _clock = clock;
        _log = log;
        _sta = new StaWorker("powerpoint-com", onStart: () => _filter = BoundedRetryMessageFilter.Register(), onStop: BoundedRetryMessageFilter.Revoke);
    }

    public event Action<PresentationSnapshot>? SnapshotProduced;

    public event Action<AdapterStatus>? StatusChanged;

    public LatencyStats KeyToCommand { get; } = new();

    public AdapterStatus Status => new(_app is not null, _targetKey, _targetName, _targets, _problem, _filter?.RejectedCalls ?? 0, _events, _probes, _pollRecoveries);

    /// <summary>Starts polling for PowerPoint. Does not select anything.</summary>
    public void Start()
    {
        _sta.Invoke(() =>
        {
            _probeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background, (_, _) => { _probeTimer!.Stop(); Guarded(Probe); }, _sta.Dispatcher);
            _confirmTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Background, (_, _) => { _confirmTimer!.Stop(); Guarded(Probe); }, _sta.Dispatcher);
            _pollTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => Guarded(Poll), _sta.Dispatcher);
            _probeTimer.Stop();
            _confirmTimer.Stop();
            _pollTimer.Start();
            Guarded(RefreshTargetsCore);
            Guarded(Probe);
        }, TimeSpan.FromSeconds(20));
    }

    /// <summary>Re-reads the list of open presentations.</summary>
    public void RefreshTargets() => _sta.Post(() => Guarded(RefreshTargetsCore));

    /// <summary>Selects the presentation to follow (key from <see cref="PresentationTargetInfo.Key"/>).</summary>
    public void SelectTarget(string? key) => _sta.Post(() => Guarded(() =>
    {
        ReleaseTarget();
        _targetKey = key;
        _showWasRunning = false;
        _showCache.Clear();
        _editCache.Clear();
        ResolveTarget();
        RefreshTargetsCore();
        Probe();
    }));

    public void Previous(long keyAtMs) => _sta.Post(() => Guarded(() => Navigate(false, keyAtMs)));

    public void Next(long keyAtMs) => _sta.Post(() => Guarded(() => Navigate(true, keyAtMs)));

    public void First(long keyAtMs) => _sta.Post(() => Guarded(() => Jump(true, keyAtMs)));

    public void Last(long keyAtMs) => _sta.Post(() => Guarded(() => Jump(false, keyAtMs)));

    // ------------------------------------------------------------------ STA internals

    private void Guarded(Action action)
    {
        if (_disposed)
        {
            return;
        }

        if (_working)
        {
            // PowerPoint pumped messages during an outgoing call: never nest COM work.
            if (action == Probe)
            {
                _probeAgain = true;
            }
            else
            {
                _deferred.Enqueue(action);
            }

            return;
        }

        _working = true;
        try
        {
            action();
        }
        catch (Exception ex) when (ComInterop.IsGone(ex))
        {
            _log.Warn("powerpoint", $"PowerPoint disconnected: {ex.GetType().Name}");
            Detach("PowerPoint connection lost");
            PublishPhase(PresentationPhase.NoPowerPoint);
        }
        catch (Exception ex) when (ComInterop.IsBusy(ex))
        {
            _problem = new UiMessage(TextId.PptBusy);
            _log.Warn("powerpoint", "PowerPoint busy; call rejected after bounded retry.");
            RaiseStatus();
            ScheduleProbe(500);
        }
        catch (Exception ex)
        {
            _problem = new UiMessage(TextId.PptReadFailed, UiMessage.FromException(ex));
            _log.Error("powerpoint", "COM work failed.", ex);
            RaiseStatus();
        }
        finally
        {
            _working = false;
        }

        while (_deferred.Count > 0 && !_working)
        {
            Guarded(_deferred.Dequeue());
        }

        if (_probeAgain && !_working)
        {
            _probeAgain = false;
            ScheduleProbe(10);
        }
    }

    private void ScheduleProbe(int delayMs = 40)
    {
        if (_probeTimer is null || _confirmTimer is null)
        {
            return;
        }

        _probeTimer.Stop();
        _probeTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _probeTimer.Start();
        _confirmTimer.Stop();
        _confirmTimer.Start();
    }

    private void OnEvent(PowerPointEvent e)
    {
        // Runs on the STA, possibly re-entrantly: only schedule work here.
        _events++;
        switch (e)
        {
            case PowerPointEvent.PresentationClose or PowerPointEvent.PresentationCloseFinal or PowerPointEvent.PresentationOpen or PowerPointEvent.NewPresentation:
                _sta.Post(() => Guarded(RefreshTargetsCore), DispatcherPriority.ApplicationIdle);
                ScheduleProbe(300);
                break;
            case PowerPointEvent.SlideShowBegin or PowerPointEvent.SlideShowEnd:
                _sta.Post(() => Guarded(RefreshTargetsCore), DispatcherPriority.ApplicationIdle);
                ScheduleProbe(60);
                break;
            case PowerPointEvent.ContentChanged:
                ScheduleProbe(250);
                break;
            default:
                ScheduleProbe();
                break;
        }
    }

    private bool Attach()
    {
        if (_app is not null)
        {
            return true;
        }

        object? app = ComInterop.TryGetRunningPowerPoint();
        if (app is null)
        {
            return false;
        }

        dynamic d = app;
        int count;
        try
        {
            count = (int)d.Presentations.Count;
        }
        catch
        {
            ComInterop.FinalRelease(app);
            return false;
        }

        if (count == 0)
        {
            // Holding a reference now would keep PowerPoint alive after the user closes it.
            ComInterop.FinalRelease(app);
            return false;
        }

        _app = app;
        _sink = new EApplicationSink(OnEvent);
        _sink.Advise(app);
        _problem = null;
        _log.Info("powerpoint", $"attached to running PowerPoint ({count} presentation(s))");
        ResolveTarget();
        return true;
    }

    private void ReleaseTarget()
    {
        ComInterop.FinalRelease(_target);
        _target = null;
        _slideTable = null;
    }

    private void Detach(string reason)
    {
        _sink?.Unadvise();
        _sink = null;
        ReleaseTarget();
        ComInterop.FinalRelease(_app);
        _app = null;
        _showCache.Clear();
        _editCache.Clear();
        _targets = [];
        _showWasRunning = false;
        _log.Info("powerpoint", $"detached: {reason}");
        // Make transient RCWs (property chains) release their references now.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        RaiseStatus();
    }

    private void Poll()
    {
        if (_app is null)
        {
            if (Attach())
            {
                RefreshTargetsCore();
                Probe();
            }
            else
            {
                PublishPhase(PresentationPhase.NoPowerPoint);
            }

            return;
        }

        dynamic app = _app;
        if ((int)app.Presentations.Count == 0)
        {
            Detach("no presentation is open");
            PublishPhase(PresentationPhase.NoPowerPoint);
            return;
        }

        PresentationSnapshot? before = _last;
        Probe();
        if (before is not null && _last is not null && before.ContentKey != _last.ContentKey)
        {
            _pollRecoveries++; // an event was missed (or arrived late)
        }

        // Keep the target list current even if a refresh was cut short by a closing presentation.
        if (!_showWasRunning || ++_pollsSinceTargets >= 5)
        {
            _pollsSinceTargets = 0;
            RefreshTargetsCore();
        }

        if (_pollTimer is not null)
        {
            _pollTimer.Interval = _showWasRunning ? TimeSpan.FromMilliseconds(1500) : TimeSpan.FromSeconds(3);
        }
    }

    private static string KeyOf(object presentationObject)
    {
        dynamic presentation = presentationObject;
        string path = (string)presentation.Path;
        string name = (string)presentation.Name;
        return string.IsNullOrEmpty(path) ? "unsaved:" + name : (string)presentation.FullName;
    }

    /// <summary>Collection item i (1-based) if it still exists; false when the collection shrank.</summary>
    private static bool TryItem(object collection, int index, out dynamic? item)
    {
        dynamic c = collection;
        try
        {
            if (index > (int)c.Count)
            {
                item = null;
                return false;
            }

            item = c.Item(index);
            return true;
        }
        catch (COMException ex) when (!ComInterop.IsGone(ex) && !ComInterop.IsBusy(ex))
        {
            item = null;
            return false;
        }
    }

    private static object? TryGetShowWindow(object presentationObject)
    {
        try
        {
            return (object)((dynamic)presentationObject).SlideShowWindow;
        }
        catch (COMException)
        {
            return null; // no slide show for this presentation
        }
    }

    private void RefreshTargetsCore()
    {
        if (!Attach())
        {
            _targets = [];
            RaiseStatus();
            return;
        }

        var list = new List<PresentationTargetInfo>();
        dynamic presentations = ((dynamic)_app!).Presentations;
        for (int i = 1; ; i++)
        {
            // The collection can shrink while a presentation closes ("Integer out of range",
            // measured): re-check the count each time and stop cleanly.
            if (!TryItem((object)presentations, i, out dynamic? p) || p is null)
            {
                break;
            }

            try
            {
                object? show = TryGetShowWindow((object)p);
                bool fullscreen = false;
                if (show is not null)
                {
                    fullscreen = WindowGeometry.Fullscreen(show).Fullscreen;
                    ComInterop.Release(show);
                }

                list.Add(new PresentationTargetInfo(KeyOf((object)p), (string)p.Name, string.IsNullOrEmpty((string)p.Path) ? null : (string)p.FullName,
                    show is not null, fullscreen, ComInterop.IsTrue((object)p.SlideShowSettings.ShowPresenterView), (int)p.Slides.Count));
            }
            catch (COMException ex) when (!ComInterop.IsGone(ex))
            {
                // A presentation being closed is still in the collection during PresentationClose
                // but its properties fail ("Object does not exist", measured): skip it, not an error.
            }
            finally
            {
                ComInterop.Release(p);
            }
        }

        _targets = list;
        if (_targetKey is not null && _target is null)
        {
            ResolveTarget();
        }

        RaiseStatus();
    }

    private void ResolveTarget()
    {
        if (_app is null || _targetKey is null || _target is not null)
        {
            return;
        }

        dynamic presentations = ((dynamic)_app).Presentations;
        int count = 0;
        for (int i = 1; ; i++)
        {
            if (!TryItem((object)presentations, i, out dynamic? p) || p is null)
            {
                break;
            }

            count = i;
            string key;
            try
            {
                key = KeyOf((object)p);
            }
            catch (COMException ex) when (!ComInterop.IsGone(ex))
            {
                ComInterop.Release(p); // closing presentation
                continue;
            }

            if (key == _targetKey)
            {
                _target = p;
                _targetName = (string)p.Name;
                _log.Info("powerpoint", $"target selected ({count} open)");
                return;
            }

            ComInterop.Release(p);
        }
    }

    private void PublishPhase(PresentationPhase phase) =>
        Publish(new PresentationSnapshot(phase, _targetName, ObservedAtMs: _clock.NowMs, Problem: _problem));

    private void Publish(PresentationSnapshot snapshot)
    {
        _probes++;
        string signature = $"{snapshot.ContentKey}|{snapshot.Position}/{snapshot.Total}|{snapshot.Fullscreen}|{snapshot.ShowState}|{snapshot.PresenterView}|{snapshot.Problem}|{snapshot.ReportedClickCount}";
        if (signature == _lastSignature)
        {
            return;
        }

        _lastSignature = signature;
        _last = snapshot;
        _log.Info("powerpoint", $"state {snapshot.Phase} slide={snapshot.Current?.SlideId} click={snapshot.ClickIndex}/{snapshot.ReportedClickCount} pos={snapshot.Position}/{snapshot.Total} next={snapshot.NextSlide.Kind} fullscreen={snapshot.Fullscreen}");
        try
        {
            SnapshotProduced?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            _log.Error("powerpoint", "Snapshot subscriber failed.", ex);
        }

        RaiseStatus();
    }

    private void RaiseStatus()
    {
        try
        {
            StatusChanged?.Invoke(Status);
        }
        catch (Exception ex)
        {
            _log.Error("powerpoint", "Status subscriber failed.", ex);
        }
    }

    private void Probe()
    {
        long observed = _clock.NowMs;
        if (!Attach())
        {
            PublishPhase(PresentationPhase.NoPowerPoint);
            return;
        }

        if (_targetKey is null)
        {
            PublishPhase(PresentationPhase.NoTarget);
            return;
        }

        ResolveTarget();
        if (_target is null)
        {
            PublishPhase(PresentationPhase.TargetClosed);
            return;
        }

        dynamic presentation = _target;
        try
        {
            _targetName = (string)presentation.Name;
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
            ReleaseTarget();
            PublishPhase(PresentationPhase.TargetClosed);
            return;
        }

        object? show = TryGetShowWindow((object)presentation);
        try
        {
            if (show is not null)
            {
                ProbeShow(presentation, (dynamic)show, observed);
            }
            else
            {
                ProbeEditing(presentation, observed);
            }
        }
        catch (COMException ex) when (!ComInterop.IsGone(ex) && !ComInterop.IsBusy(ex) && TargetIsClosing())
        {
            // The presentation closed in the middle of the read: that is a state, not an error.
            ReleaseTarget();
            PublishPhase(PresentationPhase.TargetClosed);
        }
        finally
        {
            ComInterop.Release(show);
        }
    }

    private bool TargetIsClosing()
    {
        try
        {
            _ = (string)((dynamic)_target!).Name;
            return false;
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
            return true;
        }
    }

    private List<SlideEntry> SlideTable(object presentationObject)
    {
        if (_slideTable is not null)
        {
            return _slideTable;
        }

        var table = new List<SlideEntry>();
        dynamic slides = ((dynamic)presentationObject).Slides;
        int count = (int)slides.Count;
        for (int i = 1; i <= count; i++)
        {
            dynamic slide = slides.Item(i);
            table.Add(new SlideEntry((int)slide.SlideID, (int)slide.SlideIndex, ComInterop.IsTrue((object)slide.SlideShowTransition.Hidden)));
            ComInterop.Release(slide);
        }

        _slideTable = table;
        return table;
    }

    private void ProbeShow(dynamic presentation, dynamic show, long observed)
    {
        if (!_showWasRunning)
        {
            _showWasRunning = true;
            _showSession++;
            _showCache.Clear();
            _slideTable = null;
            _log.Info("powerpoint", $"slide show session {_showSession} started");
        }

        dynamic view = show.View;
        int state = (int)view.State;
        bool fullscreen = WindowGeometry.Fullscreen((object)show).Fullscreen;
        dynamic settings = presentation.SlideShowSettings;
        bool presenterView = ComInterop.IsTrue((object)settings.ShowPresenterView);
        if (state == (int)ShowViewState.Done)
        {
            Publish(new PresentationSnapshot(PresentationPhase.ShowEnded, _targetName, ShowViewState.Done, Fullscreen: fullscreen, PresenterView: presenterView, ShowSession: _showSession, ObservedAtMs: observed, Problem: _problem));
            return;
        }

        dynamic slide = view.Slide;
        int slideId = (int)slide.SlideID;
        int clickIndex = (int)view.GetClickIndex();
        int clickCount = (int)view.GetClickCount();
        ShowPathInfo path = CurrentPath((object)presentation, (object)view);
        var (position, total) = ShowPath.Position(path, slideId, (int)slide.SlideIndex, path.Slides.Count);
        RawSlide current = ShowSlide((object)slide);
        var (resolution, nextId, reason) = ShowPath.Next(path, slideId);
        NextSlideInfo next = resolution switch
        {
            NextResolution.Known => NextSlideInfo.Of(ShowSlide((object)presentation.Slides.FindBySlideID(nextId))),
            NextResolution.EndOfShow => NextSlideInfo.End,
            _ => NextSlideInfo.Undetermined(reason ?? new UiMessage(TextId.PptOffCustomShow)),
        };
        _problem = null;
        Publish(new PresentationSnapshot(PresentationPhase.SlideShow, _targetName, (ShowViewState)state, current, clickIndex, clickCount, position, total,
            fullscreen, presenterView, next, _showSession, observed));
    }

    /// <summary>The slide sequence of the running show (see <see cref="ShowPath"/>).</summary>
    private ShowPathInfo CurrentPath(object presentationObject, object viewObject)
    {
        dynamic presentation = presentationObject;
        dynamic view = viewObject;
        dynamic settings = presentation.SlideShowSettings;
        List<SlideEntry> table = SlideTable(presentationObject);
        IReadOnlyList<int>? namedIds = null;
        string? namedName = null;
        if (ComInterop.IsTrue((object)view.IsNamedShow))
        {
            namedName = (string)view.SlideShowName;
            object ids = settings.NamedSlideShows.Item(namedName).SlideIDs;
            namedIds = ((Array)ids).Cast<object>().Select(o => Convert.ToInt32(o, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        }

        return ShowPath.Build(table, (int)settings.RangeType, (int)settings.StartingSlide, (int)settings.EndingSlide, namedIds, namedName, ComInterop.IsTrue((object)settings.LoopUntilStopped));
    }

    private RawSlide ShowSlide(object slideObject)
    {
        int id = (int)((dynamic)slideObject).SlideID;
        if (!_showCache.TryGetValue(id, out RawSlide? raw))
        {
            raw = SlideExtractor.Extract(slideObject);
            _showCache[id] = raw;
        }

        return raw;
    }

    /// <summary>Editing: re-read, but keep the previous object when nothing changed so nothing re-renders.</summary>
    private RawSlide EditSlide(object slideObject)
    {
        RawSlide fresh = SlideExtractor.Extract(slideObject);
        string signature = JsonSerializer.Serialize(fresh);
        if (_editCache.TryGetValue(fresh.SlideId, out var cached) && cached.Signature == signature)
        {
            return cached.Slide;
        }

        _editCache[fresh.SlideId] = (signature, fresh);
        return fresh;
    }

    private void ProbeEditing(dynamic presentation, long observed)
    {
        if (_showWasRunning)
        {
            _showWasRunning = false;
            _showCache.Clear();
            _log.Info("powerpoint", "slide show ended; following the editor");
        }

        _slideTable = null;
        dynamic windows = presentation.Windows;
        if ((int)windows.Count == 0)
        {
            Publish(new PresentationSnapshot(PresentationPhase.Editing, _targetName, ObservedAtMs: observed, Problem: new UiMessage(TextId.PptNoWindow)));
            return;
        }

        dynamic window = windows.Item(1);
        dynamic? slide = null;
        try
        {
            slide = window.View.Slide;
        }
        catch (COMException)
        {
            try
            {
                slide = window.Selection.SlideRange.Item(1);
            }
            catch (COMException)
            {
                slide = null;
            }
        }

        if (slide is null)
        {
            Publish(new PresentationSnapshot(PresentationPhase.Editing, _targetName, ObservedAtMs: observed));
            return;
        }

        int index = (int)slide.SlideIndex;
        int total = (int)presentation.Slides.Count;
        RawSlide current = EditSlide((object)slide);
        NextSlideInfo next = index < total ? NextSlideInfo.Of(EditSlide((object)presentation.Slides.Item(index + 1))) : NextSlideInfo.End;
        _problem = null;
        Publish(new PresentationSnapshot(PresentationPhase.Editing, _targetName, ShowViewState.None, current, 0, 0, index, total, false, false, next, 0, observed));
    }

    private void Navigate(bool forward, long keyAtMs)
    {
        if (!Attach() || _target is null)
        {
            return;
        }

        KeyToCommand.Add(_clock.NowMs - keyAtMs);
        dynamic presentation = _target;
        object? show = TryGetShowWindow((object)presentation);
        if (show is not null)
        {
            try
            {
                dynamic view = ((dynamic)show).View;
                if ((int)view.State == (int)ShowViewState.Done)
                {
                    if (!forward)
                    {
                        view.Previous();
                    }
                }
                else if (forward)
                {
                    view.Next();     // next build first, then next slide (PowerPoint's own order)
                }
                else
                {
                    view.Previous(); // previous build first, then previous slide
                }
            }
            finally
            {
                ComInterop.Release(show);
            }
        }
        else
        {
            dynamic windows = presentation.Windows;
            if ((int)windows.Count > 0)
            {
                dynamic view = windows.Item(1).View;
                int index = (int)view.Slide.SlideIndex;
                int target = Math.Clamp(index + (forward ? 1 : -1), 1, (int)presentation.Slides.Count);
                if (target != index)
                {
                    view.GotoSlide(target);
                }
            }
        }

        ScheduleProbe(30);
    }

    /// <summary>
    /// First or last slide. In a show: the first or last slide of the show path (hidden slides
    /// excluded, a custom show in its own order), reached with GotoSlide so that its builds
    /// start over. In the editor: slide 1 or the last slide of the file.
    /// </summary>
    private void Jump(bool first, long keyAtMs)
    {
        if (!Attach() || _target is null)
        {
            return;
        }

        KeyToCommand.Add(_clock.NowMs - keyAtMs);
        dynamic presentation = _target;
        object? show = TryGetShowWindow((object)presentation);
        if (show is not null)
        {
            try
            {
                dynamic view = ((dynamic)show).View;
                if ((int)view.State == (int)ShowViewState.Done)
                {
                    view.Previous(); // leave the end screen first (PowerPoint returns to the last slide)
                }

                int target = ShowPath.JumpTarget(CurrentPath((object)presentation, (object)view), first);
                if (target > 0)
                {
                    view.GotoSlide(target);
                }
            }
            finally
            {
                ComInterop.Release(show);
            }
        }
        else
        {
            dynamic windows = presentation.Windows;
            if ((int)windows.Count > 0)
            {
                dynamic view = windows.Item(1).View;
                int target = first ? 1 : (int)presentation.Slides.Count;
                if (target >= 1 && (int)view.Slide.SlideIndex != target)
                {
                    view.GotoSlide(target);
                }
            }
        }

        ScheduleProbe(30);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _sta.Invoke(() =>
            {
                _pollTimer?.Stop();
                _probeTimer?.Stop();
                _confirmTimer?.Stop();
                _disposed = true;
                Detach("program exit");
            }, TimeSpan.FromSeconds(10));
        }
        catch (Exception ex)
        {
            _log.Warn("powerpoint", $"Dispose: {ex.Message}");
        }

        _disposed = true;
        _sta.Dispose();
    }
}
