using DotPadBridge.Core.Content;
using DotPadBridge.Core.Localization;

namespace DotPadBridge.Core.Presentation;

public enum PresentationPhase
{
    /// <summary>PowerPoint is not running (or not reachable from this process).</summary>
    NoPowerPoint,

    /// <summary>No presentation selected yet.</summary>
    NoTarget,

    /// <summary>The selected presentation was closed.</summary>
    TargetClosed,

    /// <summary>Target open, no slide show: follows the editor's selected slide (everything visible).</summary>
    Editing,

    /// <summary>The target's slide show is running.</summary>
    SlideShow,

    /// <summary>The show reached its end (black "end of slide show" screen).</summary>
    ShowEnded,
}

/// <summary>PpSlideShowState values (verified in MSPPT.OLB), plus None.</summary>
public enum ShowViewState
{
    None = 0,
    Running = 1,
    Paused = 2,
    BlackScreen = 3,
    WhiteScreen = 4,
    Done = 5,
}

public enum NextSlideKind
{
    /// <summary>Not applicable (no show, or nothing selected).</summary>
    None,

    /// <summary>The next slide on the show path is known.</summary>
    Known,

    /// <summary>The current slide is the last one on the show path.</summary>
    EndOfShow,

    /// <summary>The path cannot be determined (shown on the device as a message).</summary>
    Unknown,
}

public sealed record NextSlideInfo(NextSlideKind Kind, RawSlide? Slide = null, UiMessage? Reason = null)
{
    public static readonly NextSlideInfo NotApplicable = new(NextSlideKind.None);

    public static readonly NextSlideInfo End = new(NextSlideKind.EndOfShow);

    public static NextSlideInfo Of(RawSlide slide) => new(NextSlideKind.Known, slide);

    public static NextSlideInfo Undetermined(UiMessage reason) => new(NextSlideKind.Unknown, null, reason);
}

/// <summary>
/// Immutable state of the selected presentation as read from PowerPoint's object model.
/// Produced on the PowerPoint STA thread; consumed by the engine.
/// </summary>
public sealed record PresentationSnapshot(
    PresentationPhase Phase,
    string? TargetName = null,
    ShowViewState ShowState = ShowViewState.None,
    RawSlide? Current = null,
    int ClickIndex = 0,
    int ReportedClickCount = 0,
    int Position = 0,
    int Total = 0,
    bool Fullscreen = false,
    bool PresenterView = false,
    NextSlideInfo? Next = null,
    long ShowSession = 0,
    long ObservedAtMs = 0,
    UiMessage? Problem = null)
{
    public NextSlideInfo NextSlide => Next ?? NextSlideInfo.NotApplicable;

    /// <summary>Identity used to reset reading positions when the slide really changes.</summary>
    public string? SlideKey => Current is null ? null : $"{Phase}:{ShowSession}:{Current.SlideId}";

    /// <summary>Everything that affects the graphic area (but not the status line).</summary>
    public string ContentKey =>
        $"{Phase}|{ShowSession}|{Current?.SlideId}|{(Phase == PresentationPhase.SlideShow ? ClickIndex : -1)}|{NextSlide.Kind}|{NextSlide.Slide?.SlideId}|{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Current)}|{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(NextSlide.Slide)}";
}

/// <summary>Commands the engine sends to PowerPoint (implemented on the STA thread).</summary>
public interface IPresentationController
{
    /// <summary>Previous step: previous build, then previous slide. <paramref name="keyAtMs"/> is for latency metrics.</summary>
    void Previous(long keyAtMs);

    /// <summary>Next step: next build, then next slide.</summary>
    void Next(long keyAtMs);

    /// <summary>First slide: PowerPoint's own Home in a show, slide 1 in the editor.</summary>
    void First(long keyAtMs);

    /// <summary>Last slide: PowerPoint's own End in a show, the last slide in the editor.</summary>
    void Last(long keyAtMs);
}
