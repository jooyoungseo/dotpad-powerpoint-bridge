using System.Collections.Concurrent;
using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Content;
using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Input;
using DotPadBridge.Core.Layout;
using DotPadBridge.Core.Localization;
using DotPadBridge.Core.Output;
using DotPadBridge.Core.Presentation;
using DotPadBridge.Core.Settings;
using DotPadBridge.Core.State;
using DotPadBridge.Core.Timing;

namespace DotPadBridge.Core.Engine;

public enum TimerCue
{
    Start,
    Resume,
    Pause,
}

/// <summary>Plays the timer cues. Implementations must never change volume, mute or speech.</summary>
public interface IAudioCues
{
    void Play(TimerCue cue);
}

public sealed record DeviceSession(long Generation, string Name, string Kind);

public enum MessageSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>A message for the user. The window renders <see cref="Message"/> in its language.</summary>
public sealed record EngineNotice(MessageSeverity Severity, UiMessage Message, DateTime At);

/// <summary>Everything the settings window shows. Immutable.</summary>
public sealed record EngineStatus(
    PresentationSnapshot Snapshot,
    DeviceSession? Device,
    DisplayMode Mode,
    TactileFrame? Frame,
    string StatusLineText,
    TimerSnapshot Timer,
    long? NextMilestoneInMs,
    IReadOnlyList<UnsupportedAnimation> Unsupported,
    bool HangulWithEnglishTable,
    int ModelClickCount,
    EngineNotice? Notice,
    BridgeSettings Settings,
    UiMessage StateToRequestLatency,
    int StaleRendersDiscarded);

/// <summary>
/// Orchestrates presentation state, DotPad keys, timer and output on one engine thread.
/// <para>
/// All inputs are posted messages; a batch of messages is applied, then the latest state is
/// rendered once. Translation runs synchronously inside the render; if new content-changing
/// input arrived meanwhile the result is discarded and the newer state rendered instead.
/// Status-only changes (clock minute, timer bar, fullscreen, slide counts) never re-translate,
/// never rewrite the graphic area, never change positions and never navigate.
/// Timer milestones only request vibration; they never touch reading positions or pins.
/// </para>
/// </summary>
public sealed class BridgeEngine : IDisposable
{
    private readonly IBrailleTranslator _translator;
    private readonly OutputScheduler _output;
    private readonly IPresentationController? _controller;
    private readonly IAudioCues? _audio;
    private readonly ILocalClock _localClock;
    private readonly IMonotonicClock _clock;
    private readonly IBridgeLog _log;
    private readonly BlockingCollection<object> _inbox = [];
    private readonly Thread _thread;
    private readonly Timer? _ticker;
    private readonly ReadingBufferState _buffers = new();
    private readonly PresentationTimer _timer;
    private readonly LatencyStats _stateToRequest = new();
    private int _pendingContent;
    private string? _lastPostedContentKey;
    private PresentationSnapshot _snapshot = new(PresentationPhase.NoPowerPoint);
    private BridgeSettings _settings;
    private DeviceSession? _device;
    private bool _contentDirty = true;
    private bool _statusDirty = true;
    private StatusLineContent? _lastStatus;
    private string _lastStatusText = string.Empty;
    private IReadOnlyList<UnsupportedAnimation> _unsupported = [];
    private bool _hangulWarning;
    private int _modelClickCount;
    private EngineNotice? _notice;
    private int _staleDiscarded;
    private volatile bool _stopped;

    public BridgeEngine(
        IBrailleTranslator translator,
        OutputScheduler output,
        IPresentationController? controller,
        IAudioCues? audio,
        BridgeSettings settings,
        IMonotonicClock? clock = null,
        ILocalClock? localClock = null,
        IBridgeLog? log = null,
        bool startTicker = true)
    {
        _translator = translator;
        _output = output;
        _controller = controller;
        _audio = audio;
        _settings = settings.Normalized();
        _clock = clock ?? SystemMonotonicClock.Instance;
        _localClock = localClock ?? SystemLocalClock.Instance;
        _log = log ?? NullLog.Instance;
        _timer = new PresentationTimer(_clock);
        _thread = new Thread(Run) { IsBackground = true, Name = "bridge-engine" };
        _thread.Start();
        if (startTicker)
        {
            _ticker = new Timer(_ => Post(new TickMessage()), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
    }

    public event Action<EngineStatus>? StatusChanged;

    /// <summary>Latest published status (any thread).</summary>
    public EngineStatus? LastStatus { get; private set; }

    // ------------------------------------------------------------------ inputs (any thread)

    public void PostSnapshot(PresentationSnapshot snapshot)
    {
        string key = snapshot.ContentKey;
        bool content = !string.Equals(Interlocked.Exchange(ref _lastPostedContentKey, key), key, StringComparison.Ordinal);
        Post(new SnapshotMessage(snapshot, content), content);
    }

    public void PostChord(DotPadKeys chord, long atMs) => Post(new ChordMessage(chord, atMs), true);

    public void PostDeviceConnected(DeviceSession session) => Post(new ConnectedMessage(session), true);

    public void PostDeviceLost(long generation, UiMessage reason) => Post(new LostMessage(generation, reason), true);

    public void PostSettings(BridgeSettings settings) => Post(new SettingsMessage(settings.Normalized()), true);

    public void PostToggleNotes() => Post(new ToggleNotesMessage(), true);

    public void PostToggleTimer() => Post(new ToggleTimerMessage());

    public void PostResetTimer() => Post(new ResetTimerMessage());

    public void PostTick() => Post(new TickMessage());

    /// <summary>Test helper: completes when every message posted so far has been processed.</summary>
    public Task Drain()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(new DrainMessage(done));
        return done.Task;
    }

    private void Post(object message, bool content = false)
    {
        if (_stopped)
        {
            return;
        }

        if (content)
        {
            Interlocked.Increment(ref _pendingContent);
        }

        try
        {
            _inbox.Add(content ? new Counted(message) : message);
        }
        catch (InvalidOperationException)
        {
            // Engine stopped.
        }
    }

    // ------------------------------------------------------------------ engine thread

    private void Run()
    {
        var drains = new List<TaskCompletionSource>();
        try
        {
            foreach (object first in _inbox.GetConsumingEnumerable())
            {
                Apply(first, drains);
                while (_inbox.TryTake(out object? next))
                {
                    Apply(next, drains);
                }

                if (_contentDirty)
                {
                    RenderContent();
                }

                if (_statusDirty && !_contentDirty)
                {
                    RenderStatus();
                }

                Publish();
                if (drains.Count > 0 && _inbox.Count == 0 && !_contentDirty)
                {
                    foreach (var d in drains)
                    {
                        d.TrySetResult();
                    }

                    drains.Clear();
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error("engine", "Engine loop stopped unexpectedly.", ex);
        }
        finally
        {
            foreach (var d in drains)
            {
                d.TrySetResult();
            }
        }
    }

    private void Apply(object message, List<TaskCompletionSource> drains)
    {
        if (message is Counted counted)
        {
            Interlocked.Decrement(ref _pendingContent);
            message = counted.Inner;
        }

        try
        {
            switch (message)
            {
                case SnapshotMessage s:
                    ApplySnapshot(s);
                    break;
                case ChordMessage c:
                    ApplyChord(c);
                    break;
                case ConnectedMessage c:
                    _device = c.Session;
                    _output.Activate(c.Session.Generation);
                    _buffers.ResetForNewConnection();
                    _buffers.OnSlide(_snapshot.SlideKey);
                    _lastStatus = null;
                    _contentDirty = true;
                    Notice(MessageSeverity.Info, TextId.NoticeDeviceConnected, c.Session.Name);
                    break;
                case LostMessage l when _device is { } d && d.Generation == l.Generation:
                    _device = null;
                    _output.Deactivate();
                    _lastStatus = null;
                    Notice(MessageSeverity.Warning, TextId.NoticeDeviceLost, l.Reason);
                    break;
                case LostMessage:
                    break;
                case SettingsMessage s:
                    ApplySettings(s.Settings);
                    break;
                case ToggleNotesMessage:
                    ToggleNotes();
                    break;
                case ToggleTimerMessage:
                    ToggleTimer();
                    break;
                case ResetTimerMessage:
                    _timer.Reset();
                    _statusDirty = true;
                    Notice(MessageSeverity.Info, TextId.NoticeTimerReset);
                    break;
                case TickMessage:
                    ApplyTick();
                    break;
                case DrainMessage d:
                    drains.Add(d.Done);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Error("engine", $"Failed to apply {message.GetType().Name}.", ex);
            Notice(MessageSeverity.Error, TextId.NoticeEngineError, UiMessage.FromException(ex));
        }
    }

    private void ApplySnapshot(SnapshotMessage message)
    {
        PresentationSnapshot previous = _snapshot;
        _snapshot = message.Snapshot;
        if (_buffers.OnSlide(_snapshot.SlideKey))
        {
            // A real slide change resets all positions. Notes mode survives only if notes exist.
            if (_buffers.Mode == DisplayMode.Notes && _snapshot.Current is { HasNotes: false })
            {
                _buffers.SetMode(_buffers.PreviewMode);
                Vibrate(VibrationPattern.NoNotes, "no notes");
                Notice(MessageSeverity.Info, TextId.NoticeNoNotesBack);
            }
        }

        if (message.ContentChanged || previous.Phase != _snapshot.Phase)
        {
            _contentDirty = true;
        }

        _statusDirty = true;
        if (_snapshot.Problem is { } problem && problem != previous.Problem)
        {
            Notice(MessageSeverity.Warning, problem);
        }
    }

    private void ApplyChord(ChordMessage message)
    {
        if (_device is null)
        {
            return;
        }

        BridgeAction action = KeyActionMapper.Map(message.Chord, _buffers.Mode);
        _log.Info("keys", $"{DotPadKeyNames.Describe(message.Chord)} -> {action.Kind} {action.Region} {action.Delta}");
        switch (action.Kind)
        {
            case BridgeActionKind.ToggleTimer:
                ToggleTimer();
                break;
            case BridgeActionKind.ToggleNotes:
                ToggleNotes();
                break;
            case BridgeActionKind.TogglePreviewLayout:
                _buffers.TogglePreviewLayout();
                _contentDirty = true;
                break;
            case BridgeActionKind.PreviousStep when CanNavigate:
                _controller?.Previous(message.AtMs);
                break;
            case BridgeActionKind.NextStep when CanNavigate:
                _controller?.Next(message.AtMs);
                break;
            case BridgeActionKind.FirstSlide when CanNavigate:
                _controller?.First(message.AtMs);
                break;
            case BridgeActionKind.LastSlide when CanNavigate:
                _controller?.Last(message.AtMs);
                break;
            case BridgeActionKind.Page:
                if (_buffers.Page(action.Region, action.Delta))
                {
                    _contentDirty = true;
                }

                break;
        }
    }

    private bool CanNavigate => _snapshot.Phase is PresentationPhase.SlideShow or PresentationPhase.Editing;

    private void ApplySettings(BridgeSettings settings)
    {
        BridgeSettings old = _settings;
        _settings = settings;
        if (old.Table.Id != settings.Table.Id || old.KoreanEngine != settings.KoreanEngine)
        {
            // Same as jy-a11y changeBrailleTable: positions reset, everything retranslated.
            _buffers.ResetOffsets();
            _contentDirty = true;
        }

        if (old.ReadingOrder != settings.ReadingOrder || old.ColumnsSideBySide != settings.ColumnsSideBySide)
        {
            _contentDirty = true;
        }

        if (old.Duration.Text != settings.Duration.Text)
        {
            // A changed duration resets the timer; an unchanged save never does.
            _timer.Reset();
            Notice(MessageSeverity.Info, TextId.NoticeDurationSaved, new UiDuration(settings.Duration.Milliseconds));
        }

        _statusDirty = true;
    }

    private void ToggleNotes()
    {
        if (_device is null)
        {
            return;
        }

        if (_buffers.Mode == DisplayMode.Notes)
        {
            _buffers.SetMode(_buffers.PreviewMode);
            _contentDirty = true;
            return;
        }

        if (_snapshot.Current is { HasNotes: true })
        {
            _buffers.SetMode(DisplayMode.Notes);
            _contentDirty = true;
            return;
        }

        Vibrate(VibrationPattern.NoNotes, "no notes");
        Notice(MessageSeverity.Info, TextId.NoticeNoNotesStay);
    }

    private void ToggleTimer()
    {
        TimerSnapshot state = _timer.State;
        TimerCue? cue = null;
        if (state.Running)
        {
            var (paused, milestone) = _timer.Pause();
            if (milestone is { } m)
            {
                Nudge(m);
            }

            if (paused)
            {
                cue = TimerCue.Pause;
                Notice(MessageSeverity.Info, TextId.NoticeTimerPaused);
            }
        }
        else if (state.Paused)
        {
            _timer.Resume();
            cue = TimerCue.Resume;
            Notice(MessageSeverity.Info, TextId.NoticeTimerResumed);
        }
        else
        {
            _timer.Start(_settings.Duration.Milliseconds);
            cue = TimerCue.Start;
            Notice(MessageSeverity.Info, TextId.NoticeTimerStarted, new UiDuration(_settings.Duration.Milliseconds));
        }

        if (cue is { } c && _settings.AudioCues)
        {
            try
            {
                _audio?.Play(c);
            }
            catch (Exception ex)
            {
                // Audio failure never stops the timer or the device.
                Notice(MessageSeverity.Warning, TextId.NoticeAudioFailed, UiMessage.FromException(ex));
            }
        }

        _statusDirty = true;
    }

    private void ApplyTick()
    {
        if (_timer.Tick() is { } milestone)
        {
            Nudge(milestone);
        }

        _statusDirty = true;
    }

    private void Nudge(int percent)
    {
        if (_device is null)
        {
            // Missed while disconnected: never replayed later.
            Notice(MessageSeverity.Info, TextId.NoticeMilestoneNoDevice, percent);
            return;
        }

        if (Vibrate(VibrationPattern.TimerMilestone(percent), $"timer {percent}%"))
        {
            Notice(MessageSeverity.Info, TextId.NoticeMilestoneVibrated, percent, new UiCount(percent / 25, TextId.ShortVibrationOne, TextId.ShortVibrationMany));
        }
        else
        {
            Notice(MessageSeverity.Info, TextId.NoticeMilestoneBusy, percent);
        }
    }

    private bool Vibrate(VibrationPattern pattern, string reason)
    {
        if (_device is not { } device)
        {
            return false;
        }

        bool accepted = _output.TrySubmitVibration(device.Generation, pattern);
        _log.Info("vibrate", $"{reason}: {pattern} accepted={accepted}");
        return accepted;
    }

    private void Notice(MessageSeverity severity, TextId id, params object?[] args) => Notice(severity, new UiMessage(id, args));

    /// <summary>The window shows the message in its language; the log line is English.</summary>
    private void Notice(MessageSeverity severity, UiMessage message)
    {
        _notice = new EngineNotice(severity, message, _localClock.Now);
        if (severity != MessageSeverity.Info)
        {
            _log.Warn("notice", message.ToString());
        }
    }

    // ------------------------------------------------------------------ rendering

    private string Lang => _settings.Table.LanguageTag;

    private TextBlock Message(DeviceMessage message) => new(BridgeMessages.Get(message, Lang), TextKind.Message);

    private (IReadOnlyList<LayoutBlock> Current, IReadOnlyList<LayoutBlock> Upcoming, IReadOnlyList<LayoutBlock> Notes) BuildBlocks()
    {
        var options = new ReadingOptions(_settings.ReadingOrder, _settings.ColumnsSideBySide);
        PresentationSnapshot s = _snapshot;
        _unsupported = [];
        _hangulWarning = false;
        _modelClickCount = 0;
        switch (s.Phase)
        {
            case PresentationPhase.NoPowerPoint:
                return ([Message(DeviceMessage.NoPowerPoint)], [], []);
            case PresentationPhase.NoTarget:
                return ([Message(DeviceMessage.SelectPresentation)], [], []);
            case PresentationPhase.TargetClosed:
                return ([Message(DeviceMessage.TargetClosed)], [], []);
            case PresentationPhase.ShowEnded:
                return ([Message(DeviceMessage.ShowEnded)], [], []);
        }

        if (s.Current is not { } slide)
        {
            return ([Message(DeviceMessage.SelectPresentation)], [], []);
        }

        VisibilityState visibility = s.Phase == PresentationPhase.SlideShow
            ? VisibilityModel.Compute(slide, s.ClickIndex)
            : VisibilityState.Everything;
        _modelClickCount = visibility.ClickCount;
        SlideLayout current = SlideLayoutBuilder.Build(slide, visibility, options);
        var unsupported = current.Unsupported.ToList();
        if (s.Phase == PresentationPhase.SlideShow && s.ReportedClickCount != visibility.ClickCount && !unsupported.Contains(UnsupportedAnimation.ExtractionIncomplete))
        {
            // PowerPoint counts clicks differently than our model: do not claim exact sync.
            unsupported.Add(UnsupportedAnimation.ExtractionIncomplete);
        }

        var currentBlocks = current.Blocks.ToList();
        if (unsupported.Count > 0)
        {
            currentBlocks.Add(Message(DeviceMessage.AnimationsNotTracked));
        }

        IReadOnlyList<LayoutBlock> upcoming = s.NextSlide.Kind switch
        {
            NextSlideKind.Known when s.NextSlide.Slide is { } next =>
                SlideLayoutBuilder.Build(next, s.Phase == PresentationPhase.SlideShow ? VisibilityModel.Compute(next, 0) : VisibilityState.Everything, options).Blocks,
            NextSlideKind.Unknown => [Message(DeviceMessage.NextUnknown)],
            _ => [],
        };

        _unsupported = unsupported;
        _hangulWarning = !_settings.Table.IsKorean && (current.ContainsHangul || slide.Notes.Any(p => TextNormalization.ContainsHangul(p.Text)));
        return (currentBlocks, upcoming, SlideLayoutBuilder.BuildNotes(slide.Notes));
    }

    private byte[] Translate(string leaf)
    {
        string normalized = TextNormalization.Normalize(leaf);
        return normalized.Length == 0 ? [] : _translator.Translate(_settings.Table.Id, _settings.KoreanEngine, normalized);
    }

    private void RenderContent()
    {
        if (_device is not { } device)
        {
            _contentDirty = false;
            return;
        }

        long started = _clock.NowMs;
        try
        {
            var (currentBlocks, upcomingBlocks, notesBlocks) = BuildBlocks();
            byte[] current = PreviewFormatter.Flatten(PreviewFormatter.Format(currentBlocks, Translate));
            byte[] upcoming = PreviewFormatter.Flatten(PreviewFormatter.Format(upcomingBlocks, Translate));
            byte[] notes = PreviewFormatter.Flatten(PreviewFormatter.Format(notesBlocks, Translate));
            TactileFrame frame = FrameComposer.Compose(current, upcoming, notes, _buffers.Mode, _buffers.Offsets, _buffers.PreviewMode);
            if (Volatile.Read(ref _pendingContent) > 0)
            {
                // Newer input is waiting: this result is already stale. Render the latest instead.
                _staleDiscarded++;
                return;
            }

            _buffers.ApplyFrame(frame);
            StatusLineContent status = BuildStatus();
            _output.SubmitFrame(device.Generation, frame.Graphic, DeviceCells(status));
            _lastStatus = status;
            if (_snapshot.ObservedAtMs > 0)
            {
                _stateToRequest.Add(_clock.NowMs - _snapshot.ObservedAtMs);
            }

            _log.Content("render", () => $"current={BrailleCells.ToUnicodeBraille(current)} upcoming={BrailleCells.ToUnicodeBraille(upcoming)}");
            _log.Info("render", $"frame mode={frame.Mode} current={frame.Current.Offset + 1}/{frame.Current.Count} upcoming={frame.Upcoming.Offset + 1}/{frame.Upcoming.Count} notes={frame.Notes.Offset + 1}/{frame.Notes.Count} in {_clock.NowMs - started}ms");
            _contentDirty = false;
            _statusDirty = false;
        }
        catch (Exception ex)
        {
            // Never leave the previous slide's pins labelled as the new slide.
            _log.Error("render", "Rendering failed; clearing the graphic area.", ex);
            try
            {
                _output.SubmitFrame(device.Generation, new byte[TactileGeometry.GraphicBytes], DeviceCells(SafeStatus()));
            }
            catch
            {
                // reported below
            }

            Notice(MessageSeverity.Error, TextId.NoticeRenderFailed, UiMessage.FromException(ex));
            _contentDirty = false;
        }
    }

    private void RenderStatus()
    {
        _statusDirty = false;
        if (_device is not { } device)
        {
            _lastStatusText = SafeStatus().Text;
            return;
        }

        try
        {
            StatusLineContent status = BuildStatus();
            _lastStatusText = status.Text;
            if (!status.SameCells(_lastStatus))
            {
                _output.SubmitStatus(device.Generation, DeviceCells(status));
                _lastStatus = status;
            }
        }
        catch (Exception ex)
        {
            Notice(MessageSeverity.Error, TextId.NoticeStatusLineFailed, UiMessage.FromException(ex));
        }
    }

    private StatusLineContent BuildStatus()
    {
        PresentationSnapshot s = _snapshot;
        bool slideInfo = s.Phase is PresentationPhase.SlideShow or PresentationPhase.Editing && s.Total > 0;
        int total = slideInfo ? s.Total : 0;
        int current = slideInfo ? Math.Clamp(s.Position, 0, total) : 0;
        TimerSnapshot t = _timer.State;
        TimerIndicator? indicator = t.NeverStarted ? null : new TimerIndicator(t.Running, t.Paused, t.Percent);
        var status = StatusLine.Build(_localClock.Now, current, total, s.Phase == PresentationPhase.SlideShow && s.Fullscreen, indicator);
        _lastStatusText = status.Text;
        return status;
    }

    private StatusLineContent SafeStatus()
    {
        try
        {
            return BuildStatus();
        }
        catch
        {
            return new StatusLineContent(string.Empty, new byte[StatusLine.CellCount]);
        }
    }

    /// <summary>
    /// Cells for DOT_PAD_BRAILLE_DISPLAY_DATA: standard braille order, unconverted.
    /// jy-a11y sends its status line in graphic order, but only together with the web SDK's
    /// DisplayMode.GraphicMode; the Windows function has no such mode and takes braille cells.
    /// Graphic order moved dots 4-5-6-7 on a real DotPad 320X (f read as h, 3 as 5).
    /// </summary>
    private static byte[] DeviceCells(StatusLineContent status) => (byte[])status.StandardCells.Clone();

    private void Publish()
    {
        TimerSnapshot timer = _timer.State;
        var status = new EngineStatus(
            _snapshot,
            _device,
            _buffers.Mode,
            _buffers.LastFrame,
            _lastStatusText,
            timer,
            timer.Running ? _timer.UntilNextMilestoneMs() : null,
            _unsupported,
            _hangulWarning,
            _modelClickCount,
            _notice,
            _settings,
            _stateToRequest.ToMessage(),
            _staleDiscarded);
        LastStatus = status;
        try
        {
            StatusChanged?.Invoke(status);
        }
        catch (Exception ex)
        {
            _log.Error("engine", "Status subscriber failed.", ex);
        }
    }

    public void Dispose()
    {
        _stopped = true;
        _ticker?.Dispose();
        _inbox.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(2));
        _inbox.Dispose();
    }

    private sealed record Counted(object Inner);

    private sealed record SnapshotMessage(PresentationSnapshot Snapshot, bool ContentChanged);

    private sealed record ChordMessage(DotPadKeys Chord, long AtMs);

    private sealed record ConnectedMessage(DeviceSession Session);

    private sealed record LostMessage(long Generation, UiMessage Reason);

    private sealed record SettingsMessage(BridgeSettings Settings);

    private sealed record ToggleNotesMessage;

    private sealed record ToggleTimerMessage;

    private sealed record ResetTimerMessage;

    private sealed record TickMessage;

    private sealed record DrainMessage(TaskCompletionSource Done);
}
