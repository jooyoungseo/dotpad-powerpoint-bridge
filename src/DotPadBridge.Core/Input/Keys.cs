using DotPadBridge.Core.Layout;

namespace DotPadBridge.Core.Input;

/// <summary>DotPad X hardware keys as a set.</summary>
[Flags]
public enum DotPadKeys
{
    None = 0,
    F1 = 1,
    F2 = 2,
    F3 = 4,
    F4 = 8,
    PanLeft = 16,
    PanRight = 32,
}

/// <summary>Key names for the log: always English, whatever the interface language.</summary>
public static class DotPadKeyNames
{
    public static string Describe(DotPadKeys keys)
    {
        if (keys == DotPadKeys.None)
        {
            return "none";
        }

        var parts = new List<string>();
        if (keys.HasFlag(DotPadKeys.PanLeft))
        {
            parts.Add("Left panning");
        }

        if (keys.HasFlag(DotPadKeys.PanRight))
        {
            parts.Add("Right panning");
        }

        foreach (var (flag, name) in new[] { (DotPadKeys.F1, "F1"), (DotPadKeys.F2, "F2"), (DotPadKeys.F3, "F3"), (DotPadKeys.F4, "F4") })
        {
            if (keys.HasFlag(flag))
            {
                parts.Add(name);
            }
        }

        return string.Join("+", parts);
    }
}

public enum BridgeActionKind
{
    None,
    PreviousStep,
    NextStep,
    FirstSlide,
    LastSlide,
    Page,
    ToggleNotes,
    ToggleTimer,
    TogglePreviewLayout,
}

public sealed record BridgeAction(BridgeActionKind Kind, BufferRegion Region = BufferRegion.Current, int Delta = 0)
{
    public static readonly BridgeAction None = new(BridgeActionKind.None);
}

/// <summary>
/// Key mapping kept from jy-a11y core.js keyAction (timer chord checked first):
/// <list type="bullet">
/// <item>Left panning + F1 + F3 + F4: timer start / pause / resume (all modes).</item>
/// <item>F1 + F2: previous step; F3 + F4: next step (animation builds before slides, all modes).</item>
/// <item>Left panning + F1 + F2: first slide; right panning + F3 + F4: last slide (all modes;
/// jy-a11y 1.3.11 LPF12 / RPF34).</item>
/// <item>Left panning + F2 + F3 + F4: toggle speaker notes.</item>
/// <item>F2 + F3: switch preview layouts, leaving notes if open.</item>
/// <item>Left / right panning page the current slide in either preview. F2 / F3 page the upcoming slide only in split view.</item>
/// <item>Notes: left / right panning page the notes; F2 / F3 are inert. F1 and F4 alone are always inert.</item>
/// </list>
/// </summary>
public static class KeyActionMapper
{
    public const DotPadKeys TimerChord = DotPadKeys.PanLeft | DotPadKeys.F1 | DotPadKeys.F3 | DotPadKeys.F4;
    public const DotPadKeys NotesChord = DotPadKeys.PanLeft | DotPadKeys.F2 | DotPadKeys.F3 | DotPadKeys.F4;
    public const DotPadKeys PreviewLayoutChord = DotPadKeys.F2 | DotPadKeys.F3;
    public const DotPadKeys PreviousChord = DotPadKeys.F1 | DotPadKeys.F2;
    public const DotPadKeys NextChord = DotPadKeys.F3 | DotPadKeys.F4;
    public const DotPadKeys FirstChord = DotPadKeys.PanLeft | DotPadKeys.F1 | DotPadKeys.F2;
    public const DotPadKeys LastChord = DotPadKeys.PanRight | DotPadKeys.F3 | DotPadKeys.F4;

    public static BridgeAction Map(DotPadKeys chord, DisplayMode mode)
    {
        if (chord == TimerChord)
        {
            return new BridgeAction(BridgeActionKind.ToggleTimer);
        }

        if (chord == PreviousChord)
        {
            return new BridgeAction(BridgeActionKind.PreviousStep);
        }

        if (chord == NextChord)
        {
            return new BridgeAction(BridgeActionKind.NextStep);
        }

        if (chord == NotesChord)
        {
            return new BridgeAction(BridgeActionKind.ToggleNotes);
        }

        if (chord == PreviewLayoutChord)
        {
            return new BridgeAction(BridgeActionKind.TogglePreviewLayout);
        }

        if (chord == FirstChord)
        {
            return new BridgeAction(BridgeActionKind.FirstSlide);
        }

        if (chord == LastChord)
        {
            return new BridgeAction(BridgeActionKind.LastSlide);
        }

        if (mode == DisplayMode.Previews && chord is DotPadKeys.F2 or DotPadKeys.F3)
        {
            return new BridgeAction(BridgeActionKind.Page, BufferRegion.Upcoming, chord == DotPadKeys.F2 ? -1 : 1);
        }

        if (chord is DotPadKeys.PanLeft or DotPadKeys.PanRight)
        {
            return new BridgeAction(BridgeActionKind.Page, mode == DisplayMode.Notes ? BufferRegion.Notes : BufferRegion.Current, chord == DotPadKeys.PanLeft ? -1 : 1);
        }

        return BridgeAction.None;
    }
}
