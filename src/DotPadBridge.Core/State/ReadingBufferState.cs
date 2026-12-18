using DotPadBridge.Core.Layout;

namespace DotPadBridge.Core.State;

/// <summary>
/// Mode and the three independent page positions (current, upcoming, notes).
/// <list type="bullet">
/// <item>A real slide change resets all three positions (jy-a11y refresh()).</item>
/// <item>A build change on the same slide keeps positions; rendering only clamps a position
/// that falls out of range because content shrank (FrameComposer clamps).</item>
/// <item>Paging one region never touches the others; toggling notes keeps preview positions.</item>
/// </list>
/// Engine-thread only.
/// </summary>
public sealed class ReadingBufferState
{
    // Remember the first cell of the last explicitly selected page. Rounding it to
    // an eight-row page and back must not walk the reader backwards on each toggle.
    private int _currentAnchor;

    public DisplayMode PreviewMode { get; private set; } = DisplayMode.Previews;

    public DisplayMode Mode { get; private set; } = DisplayMode.Previews;

    private int CurrentCapacity => TactileGeometry.CurrentPageCapacity(PreviewMode);

    public BufferOffsets Offsets { get; private set; } = BufferOffsets.Zero;

    public string? SlideKey { get; private set; }

    public TactileFrame? LastFrame { get; private set; }

    /// <summary>Records the slide being shown. Returns true (and resets positions) if it changed.</summary>
    public bool OnSlide(string? slideKey)
    {
        if (string.Equals(slideKey, SlideKey, StringComparison.Ordinal))
        {
            return false;
        }

        SlideKey = slideKey;
        ResetOffsets();
        return true;
    }

    /// <summary>Moves one region by whole pages, clamped to the last rendered page count.</summary>
    public bool Page(BufferRegion region, int delta)
    {
        // A layout toggle and a pan can arrive in the same batch, before a new frame.
        int count = region == BufferRegion.Current
            ? PageInfo.PageCount(LastFrame?.Current.Cells ?? 0, CurrentCapacity)
            : LastFrame?.Get(region).Count ?? 1;
        int current = Offsets.Get(region);
        int next = Math.Clamp(current + delta, 0, Math.Max(0, count - 1));
        if (next == current)
        {
            return false;
        }

        if (region == BufferRegion.Current)
        {
            _currentAnchor = next * CurrentCapacity;
        }

        Offsets = Offsets.With(region, next);
        return true;
    }

    public void SetMode(DisplayMode mode)
    {
        Mode = mode;
        if (mode != DisplayMode.Notes)
        {
            PreviewMode = mode;
            Offsets = Offsets with { Current = _currentAnchor / CurrentCapacity };
        }
    }

    public void TogglePreviewLayout() =>
        SetMode(PreviewMode == DisplayMode.Previews ? DisplayMode.CurrentOnly : DisplayMode.Previews);

    /// <summary>Stores a rendered frame and adopts its (clamped) positions.</summary>
    public void ApplyFrame(TactileFrame frame)
    {
        LastFrame = frame;
        // A build may remove the anchored row, even if its page still exists.
        if (_currentAnchor >= frame.Current.Cells)
        {
            _currentAnchor = frame.Current.Offset * frame.Current.Capacity;
        }

        Offsets = new BufferOffsets(frame.Current.Offset, frame.Upcoming.Offset, frame.Notes.Offset);
    }

    /// <summary>Back to previews at page 1 (new device connection, as jy-a11y connect()).</summary>
    public void ResetForNewConnection()
    {
        ResetOffsets();
        SetMode(DisplayMode.Previews);
        SlideKey = null;
        LastFrame = null;
    }

    /// <summary>Positions reset, mode kept (braille table changed).</summary>
    public void ResetOffsets()
    {
        _currentAnchor = 0;
        Offsets = BufferOffsets.Zero;
    }
}
