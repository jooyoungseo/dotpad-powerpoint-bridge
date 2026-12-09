using DotPadBridge.Core.Localization;

namespace DotPadBridge.Windows.PowerPoint;

public sealed record SlideEntry(int SlideId, int Index, bool Hidden);

/// <param name="Sequence">Slide ids in show order.</param>
/// <param name="IndexBased">All slides / slide range (ordered by slide index), not a custom show.</param>
/// <param name="Description">For the log only (English); the window does not show it.</param>
/// <param name="FirstSlideIndex">Index-based shows: the slide index PowerPoint counts as position 1
/// (1 for all slides, the starting slide for a slide range).</param>
public sealed record ShowPathInfo(IReadOnlyList<int> Sequence, bool Loop, string Description, bool IndexBased, IReadOnlyList<SlideEntry> Slides, int FirstSlideIndex = 1);

public enum NextResolution
{
    Known,
    EndOfShow,
    Unknown,
}

/// <summary>
/// The slide sequence of a running show, from the presentation's slide show settings or the
/// running view's named show. Never assumes "slide number + 1":
/// <list type="bullet">
/// <item>All slides: every slide except hidden ones.</item>
/// <item>Slide range: StartingSlide…EndingSlide except hidden ones.</item>
/// <item>Custom (named) show: its SlideIDs in order.</item>
/// <item>Loop until Esc wraps to the first slide.</item>
/// </list>
/// Measured with PowerPoint 16.0.20430: after a direct jump to a hidden slide, Next goes to the
/// next slide by index, so for index-based paths the next on-path slide after the current index
/// is known. In a custom show, a slide that is not part of it (reached through a hyperlink or
/// another show) gives an unknown next slide, shown as such on the device.
/// </summary>
public static class ShowPath
{
    public const int PpShowAll = 1, PpShowSlideRange = 2, PpShowNamedSlideShow = 3;

    public static ShowPathInfo Build(IReadOnlyList<SlideEntry> slides, int rangeType, int startingSlide, int endingSlide, IReadOnlyList<int>? namedShowIds, string? namedShowName, bool loop)
    {
        if (namedShowIds is not null)
        {
            var known = slides.Select(s => s.SlideId).ToHashSet();
            return new ShowPathInfo(namedShowIds.Where(known.Contains).ToList(), loop, $"custom show \"{namedShowName}\"", false, slides);
        }

        if (rangeType == PpShowSlideRange && startingSlide >= 1 && endingSlide >= startingSlide)
        {
            return new ShowPathInfo(slides.Where(s => s.Index >= startingSlide && s.Index <= endingSlide && !s.Hidden).Select(s => s.SlideId).ToList(), loop,
                $"slides {startingSlide}–{endingSlide}", true, slides, startingSlide);
        }

        return new ShowPathInfo(slides.Where(s => !s.Hidden).Select(s => s.SlideId).ToList(), loop, "all slides (hidden slides excluded)", true, slides);
    }

    public static (NextResolution Resolution, int NextSlideId, UiMessage? Reason) Next(ShowPathInfo path, int currentSlideId)
    {
        int at = IndexOf(path.Sequence, currentSlideId);
        if (at < 0)
        {
            SlideEntry? current = path.Slides.FirstOrDefault(s => s.SlideId == currentSlideId);
            if (path.IndexBased && current is not null)
            {
                var indexOf = path.Slides.ToDictionary(s => s.SlideId, s => s.Index);
                foreach (int id in path.Sequence)
                {
                    if (indexOf.TryGetValue(id, out int index) && index > current.Index)
                    {
                        return (NextResolution.Known, id, null);
                    }
                }

                return path.Loop && path.Sequence.Count > 0 ? (NextResolution.Known, path.Sequence[0], null) : (NextResolution.EndOfShow, 0, null);
            }

            return (NextResolution.Unknown, 0, new UiMessage(TextId.PptOffCustomShow));
        }

        if (at + 1 < path.Sequence.Count)
        {
            return (NextResolution.Known, path.Sequence[at + 1], null);
        }

        return path.Loop && path.Sequence.Count > 0
            ? (NextResolution.Known, path.Sequence[0], null)
            : (NextResolution.EndOfShow, 0, null);
    }

    /// <summary>1-based position on the path and the path length (status line current/total).</summary>
    public static (int Position, int Total) Position(ShowPathInfo path, int currentSlideId, int fallbackIndex, int slideCount)
    {
        int at = IndexOf(path.Sequence, currentSlideId);
        if (at >= 0)
        {
            return (at + 1, path.Sequence.Count);
        }

        // Off the path (e.g. a hidden slide): show the absolute slide number of the presentation.
        return (Math.Clamp(fallbackIndex, 0, slideCount), slideCount);
    }

    /// <summary>
    /// The SlideShowView.GotoSlide argument that reaches the first or last slide of the path,
    /// or 0 when the path is empty. GotoSlide counts like CurrentShowPosition: the slides of the
    /// running show from 1, hidden ones included. Measured with PowerPoint 16.0.20430: in a show
    /// of slides 2–6, GotoSlide(5) shows slide 6 and GotoSlide(6) is out of range; in a custom
    /// show the number is the position inside that show. Hidden slides are not on an index-based
    /// path, so they are never a target.
    /// </summary>
    public static int JumpTarget(ShowPathInfo path, bool first)
    {
        if (path.Sequence.Count == 0)
        {
            return 0;
        }

        if (!path.IndexBased)
        {
            return first ? 1 : path.Sequence.Count;
        }

        int id = first ? path.Sequence[0] : path.Sequence[^1];
        int index = path.Slides.FirstOrDefault(s => s.SlideId == id)?.Index ?? 0;
        return index == 0 ? 0 : index - path.FirstSlideIndex + 1;
    }

    private static int IndexOf(IReadOnlyList<int> sequence, int id)
    {
        for (int i = 0; i < sequence.Count; i++)
        {
            if (sequence[i] == id)
            {
                return i;
            }
        }

        return -1;
    }
}
