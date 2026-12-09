namespace DotPadBridge.Core.Content;

/// <summary>MsoAnimTriggerType values (verified in MSPPT.OLB).</summary>
public enum EffectTrigger
{
    Other = 0,
    OnPageClick = 1,
    WithPrevious = 2,
    AfterPrevious = 3,
    OnShapeClick = 4,
    OnMediaBookmark = 5,
}

/// <summary>What an effect does to visibility, derived by the adapter from the effect's
/// "set visibility" behaviour (entrance → Show, exit → Hide) or its Exit flag.</summary>
public enum VisibilityChange
{
    None,
    Show,
    Hide,
}

/// <summary>MsoAnimAfterEffect values (verified in MSPPT.OLB).</summary>
public enum AfterEffectKind
{
    None = 0,
    Dim = 1,
    Hide = 2,
    HideOnNextClick = 3,
}

/// <param name="ShapeId">Target shape id (top-level or group shape).</param>
/// <param name="Paragraph">0 = whole shape; otherwise the 1-based paragraph (by-paragraph builds).</param>
public sealed record AnimationEffect(
    int ShapeId,
    int Paragraph,
    EffectTrigger Trigger,
    VisibilityChange Change,
    AfterEffectKind AfterEffect = AfterEffectKind.None,
    bool RewindAtEnd = false);

public sealed record AnimationTimeline(
    IReadOnlyList<AnimationEffect> MainSequence,
    IReadOnlyList<AnimationEffect> InteractiveEffects,
    IReadOnlyList<string> Warnings)
{
    public static readonly AnimationTimeline Empty = new([], [], []);
}

public enum UnsupportedAnimation
{
    /// <summary>Effects started by clicking a shape or a media bookmark (interactive sequences).</summary>
    Triggers,

    /// <summary>A main-sequence effect with a trigger other than click / with / after previous.</summary>
    UnknownTrigger,

    /// <summary>An entrance or exit that rewinds when done.</summary>
    Rewind,

    /// <summary>A chart or SmartArt built element by element.</summary>
    SubElementBuild,

    /// <summary>The adapter could not read part of the timeline.</summary>
    ExtractionIncomplete,
}

/// <summary>
/// Visibility of shapes and paragraphs at a given click index.
/// <para>
/// Click groups: every OnPageClick effect starts a new group; WithPrevious/AfterPrevious
/// belong to the group they follow; effects before the first click form group 0 and play
/// automatically when the slide starts. After k clicks (SlideShowView.GetClickIndex = k),
/// effects of groups 0…k have started. With/after-previous effects (including delays) are
/// treated as visible from the moment their group starts.
/// </para>
/// <para>
/// A target whose first effect is an entrance starts hidden. Paragraph builds hide each
/// paragraph until its own effect; paragraphs without an effect follow their outline parent.
/// Unsupported cases never pre-expose text: trigger-entrances stay hidden and element-wise
/// chart/SmartArt builds appear only after their last group. Such cases are reported so the
/// display does not claim perfect synchronisation.
/// </para>
/// </summary>
public sealed class VisibilityState
{
    private readonly Dictionary<(int Shape, int Paragraph), bool> _visible;
    private readonly Dictionary<int, HashSet<int>> _animatedParagraphs;

    internal VisibilityState(int clickIndex, int clickCount, Dictionary<(int, int), bool> visible, Dictionary<int, HashSet<int>> animatedParagraphs, IReadOnlyList<UnsupportedAnimation> unsupported, bool allVisible)
    {
        ClickIndex = clickIndex;
        ClickCount = clickCount;
        _visible = visible;
        _animatedParagraphs = animatedParagraphs;
        Unsupported = unsupported;
        AllVisible = allVisible;
    }

    public int ClickIndex { get; }

    public int ClickCount { get; }

    public bool AllVisible { get; }

    public IReadOnlyList<UnsupportedAnimation> Unsupported { get; }

    /// <summary>Everything visible (editing view, or no animation tracking).</summary>
    public static VisibilityState Everything { get; } = new(0, 0, [], [], [], allVisible: true);

    public bool IsShapeVisible(int shapeId) => AllVisible || !_visible.TryGetValue((shapeId, 0), out bool v) || v;

    /// <summary>Visibility of paragraph <paramref name="index"/> (1-based) of a shape.</summary>
    public bool IsParagraphVisible(int shapeId, IReadOnlyList<RawParagraph> paragraphs, int index)
    {
        if (AllVisible)
        {
            return true;
        }

        if (!IsShapeVisible(shapeId))
        {
            return false;
        }

        if (!_animatedParagraphs.TryGetValue(shapeId, out var animated) || animated.Count == 0)
        {
            return true;
        }

        int target = ResolveAnimatedParagraph(paragraphs, index, animated);
        return target == 0 || !_visible.TryGetValue((shapeId, target), out bool v) || v;
    }

    /// <summary>The paragraph whose effects govern <paramref name="index"/>: itself, or its outline parent.</summary>
    internal static int ResolveAnimatedParagraph(IReadOnlyList<RawParagraph> paragraphs, int index, HashSet<int> animated)
    {
        if (animated.Contains(index))
        {
            return index;
        }

        RawParagraph? self = paragraphs.FirstOrDefault(p => p.Index == index);
        int level = self?.IndentLevel ?? 1;
        foreach (RawParagraph candidate in paragraphs.Where(p => p.Index < index).OrderByDescending(p => p.Index))
        {
            if (candidate.IndentLevel < level)
            {
                if (animated.Contains(candidate.Index))
                {
                    return candidate.Index;
                }

                level = candidate.IndentLevel;
            }
        }

        return 0;
    }
}

public static class VisibilityModel
{
    /// <summary>Number of click groups (the value GetClickCount is expected to report).</summary>
    public static int CountClicks(AnimationTimeline timeline) =>
        timeline.MainSequence.Count(e => e.Trigger == EffectTrigger.OnPageClick);

    public static VisibilityState Compute(RawSlide slide, int clickIndex)
    {
        AnimationTimeline timeline = slide.Animation;
        var unsupported = new HashSet<UnsupportedAnimation>();
        if (timeline.Warnings.Count > 0)
        {
            unsupported.Add(UnsupportedAnimation.ExtractionIncomplete);
        }

        // 1. Click group of each main-sequence effect.
        var groups = new int[timeline.MainSequence.Count];
        int group = 0;
        for (int i = 0; i < timeline.MainSequence.Count; i++)
        {
            AnimationEffect effect = timeline.MainSequence[i];
            if (effect.Trigger == EffectTrigger.OnPageClick)
            {
                group++;
            }
            else if (effect.Trigger is not (EffectTrigger.WithPrevious or EffectTrigger.AfterPrevious))
            {
                unsupported.Add(UnsupportedAnimation.UnknownTrigger);
            }

            groups[i] = group;
            if (effect.RewindAtEnd && effect.Change != VisibilityChange.None)
            {
                unsupported.Add(UnsupportedAnimation.Rewind);
            }
        }

        int clickCount = group;
        // GetClickIndex is -1 when PowerPoint has stepped back before the automatic (group 0)
        // effects of the slide (measured): then not even group 0 has played.
        int k = Math.Clamp(clickIndex, -1, Math.Max(clickCount, 0));

        // 2. Initial state: a target whose first effect (main or interactive) shows it starts hidden.
        var visible = new Dictionary<(int, int), bool>();
        var animatedParagraphs = new Dictionary<int, HashSet<int>>();
        foreach (AnimationEffect effect in timeline.MainSequence.Concat(timeline.InteractiveEffects))
        {
            var key = (effect.ShapeId, effect.Paragraph);
            if (effect.Paragraph > 0)
            {
                if (!animatedParagraphs.TryGetValue(effect.ShapeId, out var set))
                {
                    animatedParagraphs[effect.ShapeId] = set = [];
                }

                set.Add(effect.Paragraph);
            }

            if (!visible.ContainsKey(key) && effect.Change != VisibilityChange.None)
            {
                visible[key] = effect.Change != VisibilityChange.Show;
            }
        }

        // 3. Element-wise builds of charts/SmartArt: several shape-level entrances on one target.
        var kinds = Flatten(slide.Shapes).ToDictionary(s => s.Id, s => s.Kind);
        var subElementTargets = timeline.MainSequence
            .Where(e => e.Paragraph == 0 && e.Change == VisibilityChange.Show && kinds.TryGetValue(e.ShapeId, out var kind) && kind is ShapeKind.Chart or ShapeKind.SmartArt)
            .GroupBy(e => e.ShapeId)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();
        if (subElementTargets.Count > 0)
        {
            unsupported.Add(UnsupportedAnimation.SubElementBuild);
        }

        // 4. Replay events of groups 0..k in order; hide-on-next-click lands at the start of the next group.
        var events = new List<(int Group, int Order, (int, int) Key, VisibilityChange Change)>();
        for (int i = 0; i < timeline.MainSequence.Count; i++)
        {
            AnimationEffect effect = timeline.MainSequence[i];
            var key = (effect.ShapeId, effect.Paragraph);
            if (subElementTargets.Contains(effect.ShapeId) && effect.Paragraph == 0)
            {
                continue; // handled below: visible only after the last group
            }

            if (effect.Change != VisibilityChange.None)
            {
                events.Add((groups[i], i * 2, key, effect.Change));
            }

            if (effect.AfterEffect == AfterEffectKind.Hide)
            {
                events.Add((groups[i], i * 2 + 1, key, VisibilityChange.Hide));
            }
            else if (effect.AfterEffect == AfterEffectKind.HideOnNextClick)
            {
                events.Add((groups[i] + 1, -1, key, VisibilityChange.Hide));
            }
        }

        foreach (var e in events.Where(e => e.Group <= k).OrderBy(e => e.Group).ThenBy(e => e.Order))
        {
            visible[e.Key] = e.Change == VisibilityChange.Show;
        }

        foreach (int shapeId in subElementTargets)
        {
            int last = timeline.MainSequence.Select((e, i) => (e, i)).Where(x => x.e.ShapeId == shapeId && x.e.Paragraph == 0).Max(x => groups[x.i]);
            visible[(shapeId, 0)] = k >= last;
        }

        // 5. Interactive (trigger) effects cannot be tracked: their entrances stay hidden.
        if (timeline.InteractiveEffects.Any(e => e.Change != VisibilityChange.None))
        {
            unsupported.Add(UnsupportedAnimation.Triggers);
        }

        return new VisibilityState(k, clickCount, visible, animatedParagraphs, [.. unsupported.OrderBy(u => u)], allVisible: false);
    }

    internal static IEnumerable<RawShape> Flatten(IEnumerable<RawShape> shapes)
    {
        foreach (RawShape shape in shapes)
        {
            yield return shape;
            foreach (RawShape child in Flatten(shape.ChildShapes))
            {
                yield return child;
            }
        }
    }
}
