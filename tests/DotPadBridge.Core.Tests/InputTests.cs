using DotPadBridge.Core.Input;
using DotPadBridge.Core.Layout;

namespace DotPadBridge.Core.Tests;

public class KeyMappingTests
{
    [Fact]
    public void Exact_mapping_kept_from_the_web_version()
    {
        Assert.Equal(BridgeActionKind.ToggleTimer, KeyActionMapper.Map(DotPadKeys.PanLeft | DotPadKeys.F1 | DotPadKeys.F3 | DotPadKeys.F4, DisplayMode.Previews).Kind);
        Assert.Equal(BridgeActionKind.ToggleTimer, KeyActionMapper.Map(DotPadKeys.PanLeft | DotPadKeys.F1 | DotPadKeys.F3 | DotPadKeys.F4, DisplayMode.Notes).Kind);
        Assert.Equal(BridgeActionKind.PreviousStep, KeyActionMapper.Map(DotPadKeys.F1 | DotPadKeys.F2, DisplayMode.Notes).Kind);
        Assert.Equal(BridgeActionKind.NextStep, KeyActionMapper.Map(DotPadKeys.F3 | DotPadKeys.F4, DisplayMode.Previews).Kind);
        Assert.Equal(BridgeActionKind.ToggleNotes, KeyActionMapper.Map(DotPadKeys.PanLeft | DotPadKeys.F2 | DotPadKeys.F3 | DotPadKeys.F4, DisplayMode.Previews).Kind);
        Assert.Equal(new BridgeAction(BridgeActionKind.Page, BufferRegion.Upcoming, -1), KeyActionMapper.Map(DotPadKeys.F2, DisplayMode.Previews));
        Assert.Equal(new BridgeAction(BridgeActionKind.Page, BufferRegion.Upcoming, 1), KeyActionMapper.Map(DotPadKeys.F3, DisplayMode.Previews));
        Assert.Equal(new BridgeAction(BridgeActionKind.Page, BufferRegion.Current, -1), KeyActionMapper.Map(DotPadKeys.PanLeft, DisplayMode.Previews));
        Assert.Equal(new BridgeAction(BridgeActionKind.Page, BufferRegion.Notes, 1), KeyActionMapper.Map(DotPadKeys.PanRight, DisplayMode.Notes));
    }

    [Fact]
    public void Left_panning_F1_F2_is_the_first_slide_and_right_panning_F3_F4_the_last_in_all_modes()
    {
        foreach (DisplayMode mode in Enum.GetValues<DisplayMode>())
        {
            Assert.Equal(BridgeActionKind.FirstSlide, KeyActionMapper.Map(DotPadKeys.PanLeft | DotPadKeys.F1 | DotPadKeys.F2, mode).Kind);
            Assert.Equal(BridgeActionKind.LastSlide, KeyActionMapper.Map(DotPadKeys.PanRight | DotPadKeys.F3 | DotPadKeys.F4, mode).Kind);
        }
    }

    [Theory]
    [InlineData(DotPadKeys.F1)]
    [InlineData(DotPadKeys.F4)]
    [InlineData(DotPadKeys.F1 | DotPadKeys.F2 | DotPadKeys.F3)]
    [InlineData(DotPadKeys.F2 | DotPadKeys.F3 | DotPadKeys.F4)]
    [InlineData(DotPadKeys.PanLeft | DotPadKeys.F2 | DotPadKeys.F3)]
    [InlineData(DotPadKeys.PanLeft | DotPadKeys.PanRight)]
    [InlineData(DotPadKeys.PanLeft | DotPadKeys.F1)]
    [InlineData(DotPadKeys.PanRight | DotPadKeys.F1 | DotPadKeys.F2)]
    [InlineData(DotPadKeys.PanLeft | DotPadKeys.F3 | DotPadKeys.F4)]
    [InlineData(DotPadKeys.PanLeft | DotPadKeys.PanRight | DotPadKeys.F1 | DotPadKeys.F2)]
    public void Other_keys_and_combinations_are_inert(DotPadKeys chord)
    {
        Assert.Equal(BridgeActionKind.None, KeyActionMapper.Map(chord, DisplayMode.Previews).Kind);
    }

    [Fact]
    public void Only_exact_F2_F3_switches_layout_in_every_mode()
    {
        foreach (DisplayMode mode in Enum.GetValues<DisplayMode>())
        {
            for (int mask = 0; mask < 64; mask++)
            {
                var chord = (DotPadKeys)mask;
                Assert.Equal(chord == (DotPadKeys.F2 | DotPadKeys.F3),
                    KeyActionMapper.Map(chord, mode).Kind == BridgeActionKind.TogglePreviewLayout);
            }
        }

        Assert.Equal(new BridgeAction(BridgeActionKind.Page, BufferRegion.Current, 1),
            KeyActionMapper.Map(DotPadKeys.PanRight, DisplayMode.CurrentOnly));
    }

    [Theory]
    [InlineData(DisplayMode.Notes)]
    [InlineData(DisplayMode.CurrentOnly)]
    public void F2_and_F3_alone_are_inert_outside_split_preview(DisplayMode mode)
    {
        Assert.Equal(BridgeActionKind.None, KeyActionMapper.Map(DotPadKeys.F2, mode).Kind);
        Assert.Equal(BridgeActionKind.None, KeyActionMapper.Map(DotPadKeys.F3, mode).Kind);
    }

    [Fact]
    public void Key_names_in_the_log_are_english_whatever_the_interface_language()
    {
        // The log is read by whoever supports the user, so it does not follow the window.
        Assert.Equal("Left panning+F1+F2", DotPadKeyNames.Describe(KeyActionMapper.FirstChord));
        Assert.Equal("Right panning+F3+F4", DotPadKeyNames.Describe(KeyActionMapper.LastChord));
        Assert.Equal("Left panning+Right panning", DotPadKeyNames.Describe(DotPadKeys.PanLeft | DotPadKeys.PanRight));
        Assert.Equal("none", DotPadKeyNames.Describe(DotPadKeys.None));
    }
}

public class ChordInputTests
{
    private static readonly DotPadKeys[] Notes = [DotPadKeys.PanLeft, DotPadKeys.F2, DotPadKeys.F3, DotPadKeys.F4];

    private static IEnumerable<T[]> Permutations<T>(T[] items) =>
        items.Length <= 1 ? [items] : items.SelectMany((x, i) => Permutations(items.Where((_, j) => j != i).ToArray()).Select(rest => (T[])[x, .. rest]));

    [Fact]
    public void Four_key_chord_fires_once_on_release_for_every_press_and_release_order()
    {
        foreach (var press in Permutations(Notes))
        {
            foreach (var release in Permutations(Notes))
            {
                var r = new ChordRecognizer();
                var fired = new List<DotPadKeys>();
                long t = 0;
                foreach (var k in press)
                {
                    r.KeyDown(k, t += 10);
                }

                foreach (var k in release)
                {
                    if (r.KeyUp(k, t += 10) is { } chord)
                    {
                        fired.Add(chord);
                    }
                }

                Assert.Equal([KeyActionMapper.NotesChord], fired);
            }
        }
    }

    [Fact]
    public void Member_keys_never_run_their_single_key_action_first()
    {
        var arbiter = new KeyInputArbiter();
        var fired = new List<DotPadKeys>();
        arbiter.ChordCompleted += (c, _) => fired.Add(c);
        arbiter.OnKeyDown(DotPadKeys.F2, 0);      // F2 alone would page "upcoming"...
        arbiter.OnKeyDown(DotPadKeys.PanLeft, 20); // ...and left panning would page "current"
        arbiter.OnKeyUp(DotPadKeys.F2, 40);        // releasing part of the chord fires nothing
        arbiter.OnKeyDown(DotPadKeys.F3, 50);
        arbiter.OnKeyDown(DotPadKeys.F4, 60);
        arbiter.OnKeyUp(DotPadKeys.PanLeft, 70);
        arbiter.OnKeyUp(DotPadKeys.F3, 80);
        Assert.Empty(fired);
        arbiter.OnKeyUp(DotPadKeys.F4, 90);
        Assert.Equal([KeyActionMapper.NotesChord], fired);
    }

    [Fact]
    public void Legacy_callbacks_are_ignored_once_individual_events_are_seen_so_nothing_runs_twice()
    {
        var arbiter = new KeyInputArbiter();
        var fired = new List<(DotPadKeys, KeySource)>();
        arbiter.ChordCompleted += (c, s) => fired.Add((c, s));
        // Possible SDK delivery order: down, down, legacy combo on release, then ups.
        arbiter.OnKeyDown(DotPadKeys.F3, 0);
        arbiter.OnKeyDown(DotPadKeys.F4, 5);
        arbiter.OnLegacy(DotPadKeys.F3 | DotPadKeys.F4);
        arbiter.OnKeyUp(DotPadKeys.F3, 100);
        arbiter.OnKeyUp(DotPadKeys.F4, 105);
        // ...and the opposite order for the next press.
        arbiter.OnKeyDown(DotPadKeys.F2, 200);
        arbiter.OnKeyUp(DotPadKeys.F2, 250);
        arbiter.OnLegacy(DotPadKeys.F2);
        Assert.Equal([(KeyActionMapper.NextChord, KeySource.IndividualKeys), (DotPadKeys.F2, KeySource.IndividualKeys)], fired);
        Assert.Equal(2, arbiter.DroppedLegacyEvents);
    }

    [Fact]
    public void Without_individual_events_legacy_codes_work_and_ELSE_is_ignored()
    {
        var arbiter = new KeyInputArbiter();
        var fired = new List<DotPadKeys>();
        arbiter.ChordCompleted += (c, _) => fired.Add(c);
        arbiter.OnLegacy(DotPadKeys.F1 | DotPadKeys.F2);
        arbiter.OnLegacy(null); // DOT_KEY_CODE_ELSE (e.g. a four-key chord on legacy-only firmware)
        Assert.Equal([KeyActionMapper.PreviousChord], fired);
        Assert.Equal(1, arbiter.IgnoredLegacyElse);
    }

    [Fact]
    public void Stuck_or_unmatched_keys_do_not_fire_and_reset_clears_state()
    {
        var r = new ChordRecognizer { StuckTimeoutMs = 1000 };
        Assert.Null(r.KeyUp(DotPadKeys.F1, 0)); // up without down
        r.KeyDown(DotPadKeys.F1, 0);
        Assert.Null(r.KeyUp(DotPadKeys.F1, 5000)); // held "forever": discarded
        r.KeyDown(DotPadKeys.F3, 6000);
        r.Reset();
        Assert.Null(r.KeyUp(DotPadKeys.F3, 6010));
    }
}
