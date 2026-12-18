using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Content;
using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Engine;
using DotPadBridge.Core.Input;
using DotPadBridge.Core.Layout;
using DotPadBridge.Core.Localization;
using DotPadBridge.Core.Output;
using DotPadBridge.Core.Presentation;
using DotPadBridge.Core.Settings;
using static DotPadBridge.Core.Tests.Slides;

namespace DotPadBridge.Core.Tests;

public class OutputSchedulerTests
{
    private static async Task Settle(Func<bool> done, int timeoutMs = 3000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!done() && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Latest_frame_wins_queue_never_grows_and_identical_content_is_not_rewritten()
    {
        var device = new RecordingDevice { AutoComplete = false };
        using var output = new OutputScheduler(device, new FakeClock(), NullLog.Instance) { CompletionTimeout = TimeSpan.FromMilliseconds(300) };
        output.Activate(1);
        output.SubmitFrame(1, [1], [9]);
        await Settle(() => device.GraphicCount == 1); // worker now waits for display-complete
        for (byte i = 2; i <= 50; i++)
        {
            output.SubmitFrame(1, [i], [9]);
        }

        await Settle(() => device.GraphicCount == 2, 2000);
        await Task.Delay(400);
        Assert.Equal(2, device.GraphicCount); // 48 superseded frames were never written
        Assert.Equal([50], device.LastGraphic);
        output.SubmitFrame(1, [50], [9]);
        await Task.Delay(400);
        Assert.Equal(2, device.GraphicCount);
        Assert.True(output.SkippedIdentical >= 1);
    }

    [Fact]
    public async Task Work_for_an_old_generation_never_reaches_a_new_connection()
    {
        var device = new RecordingDevice();
        using var output = new OutputScheduler(device, new FakeClock(), NullLog.Instance);
        output.Activate(1);
        output.Activate(2); // reconnect
        output.SubmitFrame(1, [1], [1]);
        output.SubmitStatus(1, [1]);
        Assert.False(output.TrySubmitVibration(1, VibrationPattern.NoNotes));
        output.SubmitFrame(2, [2], [2]);
        await Settle(() => device.GraphicCount == 1);
        await Task.Delay(100);
        Assert.All(device.Graphics, g => Assert.Equal(2, g.Generation));
        Assert.All(device.Statuses, s => Assert.Equal(2, s.Generation));
        Assert.True(output.DroppedStale >= 2);
    }

    [Fact]
    public async Task Status_only_updates_do_not_touch_the_graphic_area()
    {
        var device = new RecordingDevice();
        using var output = new OutputScheduler(device, new FakeClock(), NullLog.Instance);
        output.Activate(7);
        output.SubmitFrame(7, [1, 2], [3]);
        await Settle(() => device.StatusCount == 1);
        output.SubmitStatus(7, [4]);
        output.SubmitStatus(7, [5]);
        await Settle(() => device.LastStatus.SequenceEqual(new byte[] { 5 }));
        Assert.Equal(1, device.GraphicCount);
    }

    [Fact]
    public async Task Only_one_vibration_may_be_pending_so_bursts_are_impossible()
    {
        var device = new RecordingDevice { VibrateDelayMs = 200 };
        using var output = new OutputScheduler(device, new FakeClock(), NullLog.Instance);
        output.Activate(1);
        Assert.True(output.TrySubmitVibration(1, VibrationPattern.TimerMilestone(25)));
        await Task.Delay(50);
        Assert.False(output.TrySubmitVibration(1, VibrationPattern.TimerMilestone(50)));
        await Settle(() => device.VibrationCount == 1);
        await Task.Delay(250);
        Assert.Equal(new VibrationPattern(70, 120, 1), Assert.Single(device.Vibrations).Pattern);
    }

    [Fact]
    public async Task Missing_completion_callbacks_switch_to_a_bounded_interval()
    {
        var device = new RecordingDevice { AutoComplete = false };
        using var output = new OutputScheduler(device, new FakeClock(), NullLog.Instance) { CompletionTimeout = TimeSpan.FromMilliseconds(50), CompletionTimeoutsBeforeFallback = 2 };
        output.Activate(1);
        for (byte i = 1; i <= 3; i++)
        {
            output.SubmitFrame(1, [i], [i]);
            await Settle(() => device.GraphicCount == i);
            await Task.Delay(80);
        }

        Assert.True(output.CompletionFallbackActive);
    }

    [Fact]
    public void Vibration_patterns_match_the_web_version()
    {
        Assert.Equal(new VibrationPattern(70, 120, 4), VibrationPattern.TimerMilestone(100));
        Assert.Equal(new VibrationPattern(70, 50, 2), VibrationPattern.NoNotes);
    }
}

public sealed class EngineHarness : IDisposable
{
    public FakeClock Clock { get; } = new();

    public FakeTranslator Translator { get; } = new();

    public RecordingDevice Device { get; } = new();

    public RecordingController Controller { get; } = new();

    public RecordingAudio Audio { get; } = new();

    public OutputScheduler Output { get; }

    public BridgeEngine Engine { get; }

    public EngineHarness(BridgeSettings? settings = null)
    {
        Output = new OutputScheduler(Device, Clock, NullLog.Instance);
        Engine = new BridgeEngine(Translator, Output, Controller, Audio, settings ?? new BridgeSettings(), Clock, Clock, NullLog.Instance, startTicker: false);
    }

    public async Task Connect(long generation = 1)
    {
        Engine.PostDeviceConnected(new DeviceSession(generation, "DotPad320-TEST", "ble"));
        await Engine.Drain();
    }

    public async Task Send(PresentationSnapshot snapshot)
    {
        Engine.PostSnapshot(snapshot);
        await Engine.Drain();
    }

    public async Task Chord(DotPadKeys chord)
    {
        Engine.PostChord(chord, Clock.NowMs);
        await Engine.Drain();
    }

    public async Task<int> GraphicsAfterSettle()
    {
        await Task.Delay(150);
        return Device.GraphicCount;
    }

    public EngineStatus Status => Engine.LastStatus!;

    public void Dispose()
    {
        Engine.Dispose();
        Output.Dispose();
    }
}

public class EngineTests
{
    private static RawSlide LongSlide(int id, int index, string word, params RawParagraph[] notes) =>
        Slide(id, index, [Title(2, $"Slide {index}"), Body(3, new Bounds(50, 120, 860, 380), 1,
            Enumerable.Range(1, 12).Select(i => P(i, $"{word} {i}", bullet: BulletKind.Unnumbered)).ToArray())], null, notes);

    [Fact]
    public async Task Status_only_updates_never_retranslate_rewrite_graphics_or_move_positions()
    {
        using var h = new EngineHarness();
        await h.Connect();
        var slide = LongSlide(256, 1, "item");
        var next = LongSlide(257, 2, "next"); // the adapter caches slide objects; reuse them here too
        await h.Send(Show(slide, next: next));
        await h.Chord(DotPadKeys.PanRight); // current page 2
        int graphics = await h.GraphicsAfterSettle();
        int translations = h.Translator.Calls.Count;
        int offset = h.Status.Frame!.Current.Offset;

        h.Clock.Local = h.Clock.Local.AddMinutes(1); // clock minute changes
        h.Engine.PostTick();
        await h.Engine.Drain();
        await h.Send(Show(slide, next: next, fullscreen: false, position: 1, total: 4)); // fullscreen + count change only
        await Task.Delay(150);

        Assert.Equal(graphics, h.Device.GraphicCount);
        Assert.Equal(translations, h.Translator.Calls.Count);
        Assert.Equal(offset, h.Status.Frame!.Current.Offset);
        Assert.True(h.Device.StatusCount >= 2);
        Assert.Equal("0931 1/4", h.Status.StatusLineText);
        Assert.Empty(h.Controller.Commands);
    }

    private static async Task StatusSettles(EngineHarness h, byte[] expected)
    {
        var until = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < until && !(h.Device.StatusCount > 0 && h.Device.LastStatus.AsSpan().SequenceEqual(expected)))
        {
            await Task.Delay(10);
        }

        Assert.True(h.Device.StatusCount > 0, "no status line was written");
        Assert.Equal(Convert.ToHexString(expected), Convert.ToHexString(h.Device.LastStatus));
    }

    [Fact]
    public async Task Status_line_reaches_the_device_in_standard_braille_order()
    {
        // DOT_PAD_BRAILLE_DISPLAY_DATA takes braille cells: dot 1 = bit 0 … dot 8 = bit 7.
        // jy-a11y may send graphic order only because it passes DisplayMode.GraphicMode to the
        // web SDK; the Windows function has no such mode. Graphic order moved dots 4-5-6-7 on a
        // real DotPad 320X (f read as h, 3 as 5, the timer outline was broken).
        using var h = new EngineHarness(new BridgeSettings { TimerDuration = "00:01" });
        await h.Connect();
        await h.Send(Show(LongSlide(256, 1, "a"))); // fullscreen show at 09:30, slide 1 of 3

        byte[] expected = new byte[StatusLine.CellCount];
        byte[] prefix = [0x0B, 0x34, 0x14, 0x12, 0x34, 0x00, 0x02, 0x0C, 0x12]; // f0930 1/3
        prefix.CopyTo(expected, 0);
        await StatusSettles(h, expected);

        await h.Chord(KeyActionMapper.TimerChord); // running timer: outline in the last four cells
        byte[] outline = [0xCF, 0xC9, 0xC9, 0xF9]; // dots 123478, 1478, 1478, 145678
        outline.CopyTo(expected, StatusLine.CellCount - StatusLine.TimerCells);
        await StatusSettles(h, expected);
    }

    [Fact]
    public async Task Slide_change_resets_all_positions_but_a_build_change_keeps_and_clamps()
    {
        using var h = new EngineHarness();
        await h.Connect();
        var animated = Slide(256, 1, [Title(2, "Build"), Body(3, new Bounds(50, 120, 860, 380), 1,
            Enumerable.Range(1, 12).Select(i => P(i, $"point {i}", bullet: BulletKind.Unnumbered)).ToArray())],
            Timeline([.. Enumerable.Range(1, 12).Select(i => Click(3, i))]));
        await h.Send(Show(animated, click: 12, next: LongSlide(257, 2, "n")));
        await h.Chord(DotPadKeys.PanRight);
        await h.Chord(DotPadKeys.F3); // upcoming page 2
        Assert.Equal(1, h.Status.Frame!.Current.Offset);
        Assert.Equal(1, h.Status.Frame!.Upcoming.Offset);

        await h.Send(Show(animated, click: 11, next: LongSlide(257, 2, "n"))); // build back: still 3 pages
        Assert.Equal(1, h.Status.Frame!.Current.Offset);
        await h.Send(Show(animated, click: 2, next: LongSlide(257, 2, "n"))); // content shrank to one page: clamp
        Assert.Equal(0, h.Status.Frame!.Current.Offset);
        Assert.Equal(1, h.Status.Frame!.Upcoming.Offset); // other buffer untouched

        await h.Send(Show(LongSlide(257, 2, "n"), position: 2, next: LongSlide(258, 3, "m")));
        Assert.Equal(BufferOffsets.Zero, new BufferOffsets(h.Status.Frame!.Current.Offset, h.Status.Frame!.Upcoming.Offset, h.Status.Frame!.Notes.Offset));
    }

    [Fact]
    public async Task Navigation_chords_go_to_PowerPoint_and_unanimated_content_is_never_preexposed()
    {
        using var h = new EngineHarness();
        await h.Connect();
        var slide = Slide(256, 1, [Title(2, "T"), Body(3, new Bounds(50, 120, 860, 380), 1, P(1, "hidden until click"))], Timeline(Click(3)));
        await h.Send(Show(slide));
        Assert.DoesNotContain(h.Translator.Calls, c => c.Text.Contains("hidden", StringComparison.Ordinal));
        await h.Chord(DotPadKeys.F3 | DotPadKeys.F4);
        await h.Chord(DotPadKeys.F1 | DotPadKeys.F2);
        Assert.Equal(["next", "previous"], h.Controller.Commands);
        await h.Send(Show(slide, click: 1));
        Assert.Contains(h.Translator.Calls, c => c.Text == "hidden until click");
    }

    [Fact]
    public async Task First_and_last_slide_chords_go_to_PowerPoint_only_while_a_presentation_is_followed()
    {
        using var h = new EngineHarness();
        await h.Connect();
        await h.Chord(KeyActionMapper.FirstChord); // no presentation yet: nothing to navigate
        await h.Chord(KeyActionMapper.LastChord);
        Assert.Empty(h.Controller.Commands);
        await h.Send(Show(LongSlide(257, 2, "b"), position: 2, next: LongSlide(258, 3, "c")));
        await h.Chord(KeyActionMapper.LastChord);
        await h.Chord(KeyActionMapper.FirstChord);
        Assert.Equal(["last", "first"], h.Controller.Commands);
    }

    [Fact]
    public async Task Preview_layout_tracks_the_current_cell_and_keeps_upcoming_timer_and_status_independent()
    {
        using var h = new EngineHarness(new BridgeSettings { TimerDuration = "00:01" });
        await h.Connect();
        await h.Send(Show(LongSlide(256, 1, "item"), next: LongSlide(257, 2, "next")));
        await h.Chord(KeyActionMapper.TimerChord);
        await h.Chord(DotPadKeys.F3);
        await h.Chord(DotPadKeys.PanRight);
        var split = h.Status;
        Assert.Equal(DisplayMode.Previews, split.Mode);
        Assert.Equal(1, split.Frame!.Current.Offset);
        Assert.Equal(1, split.Frame.Upcoming.Offset);

        await h.Chord(DotPadKeys.F2 | DotPadKeys.F3);
        var full = h.Status.Frame!;
        Assert.Equal(DisplayMode.CurrentOnly, full.Mode);
        Assert.Equal(160, full.Current.Capacity);
        Assert.Equal(0, full.Current.Offset); // cell 100 is on the first full page
        await h.Chord(DotPadKeys.F2);
        Assert.Same(full, h.Status.Frame);
        await h.Chord(DotPadKeys.F3);
        Assert.Same(full, h.Status.Frame);
        await h.Chord(KeyActionMapper.PreviewLayoutChord);
        Assert.Equal(split.Frame.Graphic, h.Status.Frame!.Graphic);
        Assert.Equal(1, h.Status.Frame.Current.Offset); // no rounding drift
        Assert.Equal(1, h.Status.Frame.Upcoming.Offset);

        await h.Chord(KeyActionMapper.PreviewLayoutChord);
        await h.Chord(DotPadKeys.PanRight); // full page 2 starts at cell 160
        Assert.Equal(1, h.Status.Frame!.Current.Offset);
        await h.Chord(KeyActionMapper.PreviewLayoutChord);
        Assert.Equal(1, h.Status.Frame!.Current.Offset);
        await h.Chord(DotPadKeys.F2);
        Assert.Equal(0, h.Status.Frame!.Upcoming.Offset);
        await h.Chord(KeyActionMapper.PreviewLayoutChord);
        Assert.Equal(1, h.Status.Frame!.Current.Offset); // paging upcoming did not move the anchor
        Assert.Equal(split.Timer, h.Status.Timer);
        Assert.Equal(split.StatusLineText, h.Status.StatusLineText);
        Assert.Equal([TimerCue.Start], h.Audio.Cues);
        Assert.Empty(h.Controller.Commands);
    }

    [Fact]
    public async Task Notes_chord_restores_the_selected_layout_but_F2_F3_returns_to_the_other_layout()
    {
        using var h = new EngineHarness();
        await h.Connect();
        await h.Send(Show(LongSlide(256, 1, "item", P(1, new string('n', 200)))));
        await h.Chord(KeyActionMapper.NotesChord);
        await h.Chord(DotPadKeys.PanRight);
        Assert.Equal(1, h.Status.Frame!.Notes.Offset);
        await h.Chord(KeyActionMapper.PreviewLayoutChord);
        Assert.Equal(DisplayMode.CurrentOnly, h.Status.Mode);
        await h.Chord(DotPadKeys.PanRight);
        await h.Chord(KeyActionMapper.NotesChord);
        Assert.Equal(DisplayMode.Notes, h.Status.Mode);
        Assert.Equal(1, h.Status.Frame!.Notes.Offset);
        Assert.Equal(160, h.Status.Frame.Current.Capacity);
        await h.Chord(KeyActionMapper.NotesChord);
        Assert.Equal(DisplayMode.CurrentOnly, h.Status.Mode);
        Assert.Equal(1, h.Status.Frame!.Current.Offset);
        await h.Chord(KeyActionMapper.NotesChord);
        await h.Chord(KeyActionMapper.PreviewLayoutChord);
        Assert.Equal(DisplayMode.Previews, h.Status.Mode);
        Assert.Equal(100, h.Status.Frame!.Current.Capacity);
        Assert.Equal(1, h.Status.Frame.Current.Offset);
    }

    [Fact]
    public async Task Current_only_survives_slide_changes_and_missing_notes_until_reconnect()
    {
        using var h = new EngineHarness();
        await h.Connect();
        await h.Send(Show(LongSlide(256, 1, "a")));
        await h.Chord(KeyActionMapper.PreviewLayoutChord);
        await h.Chord(DotPadKeys.PanRight);
        Assert.Equal(1, h.Status.Frame!.Current.Offset);
        await h.Send(Show(LongSlide(257, 2, "b", P(1, "notes")), position: 2));
        Assert.Equal(DisplayMode.CurrentOnly, h.Status.Mode);
        Assert.Equal(0, h.Status.Frame!.Current.Offset);
        await h.Chord(KeyActionMapper.NotesChord);
        Assert.Equal(DisplayMode.Notes, h.Status.Mode);
        await h.Send(Show(LongSlide(258, 3, "c"), position: 3));
        Assert.Equal(DisplayMode.CurrentOnly, h.Status.Mode);
        await h.Chord(KeyActionMapper.NotesChord);
        Assert.Equal(DisplayMode.CurrentOnly, h.Status.Mode);
        h.Engine.PostDeviceLost(1, new UiMessage(TextId.LostDevice));
        await h.Connect(2);
        Assert.Equal(DisplayMode.Previews, h.Status.Mode);
        Assert.Equal(100, h.Status.Frame!.Current.Capacity);
        Assert.Equal(0, h.Status.Frame.Current.Offset);
    }

    [Fact]
    public async Task Notes_toggle_without_notes_vibrates_and_keeps_previews()
    {
        using var h = new EngineHarness();
        await h.Connect();
        await h.Send(Show(LongSlide(256, 1, "a")));
        await h.Chord(KeyActionMapper.NotesChord);
        await Task.Delay(150);
        Assert.Equal(DisplayMode.Previews, h.Status.Mode);
        Assert.Equal(VibrationPattern.NoNotes, Assert.Single(h.Device.Vibrations).Pattern);

        await h.Send(Show(LongSlide(257, 2, "b", P(1, "remember to smile")), position: 2, next: LongSlide(258, 3, "c")));
        await h.Chord(KeyActionMapper.NotesChord);
        Assert.Equal(DisplayMode.Notes, h.Status.Mode);
        await h.Send(Show(LongSlide(258, 3, "c"), position: 3)); // next slide has no notes
        await Task.Delay(150);
        Assert.Equal(DisplayMode.Previews, h.Status.Mode);
        Assert.Equal(2, h.Device.VibrationCount);
    }

    [Fact]
    public async Task Timer_chord_starts_pauses_and_resumes_with_cues_and_milestones_vibrate_motor_only()
    {
        using var h = new EngineHarness(new BridgeSettings { TimerDuration = "00:01" });
        await h.Connect();
        await h.Send(Show(LongSlide(256, 1, "a")));
        int graphics = await h.GraphicsAfterSettle();
        await h.Chord(KeyActionMapper.TimerChord);
        h.Clock.Advance(16_000);
        h.Engine.PostTick();
        await h.Engine.Drain();
        await h.Chord(KeyActionMapper.TimerChord); // pause
        h.Clock.Advance(600_000);
        h.Engine.PostTick();
        await h.Engine.Drain();
        await h.Chord(KeyActionMapper.TimerChord); // resume
        await Task.Delay(200);
        Assert.Equal([TimerCue.Start, TimerCue.Pause, TimerCue.Resume], h.Audio.Cues);
        Assert.Equal(16_000, h.Status.Timer.ElapsedMs);
        Assert.Equal(new VibrationPattern(70, 120, 1), Assert.Single(h.Device.Vibrations).Pattern);
        Assert.Equal(graphics, h.Device.GraphicCount); // timer never rewrote the graphic area
    }

    [Fact]
    public async Task Missed_milestones_while_disconnected_are_not_replayed_and_audio_failure_is_harmless()
    {
        using var h = new EngineHarness(new BridgeSettings { TimerDuration = "00:01" });
        h.Audio.Throw = true;
        await h.Connect();
        await h.Chord(KeyActionMapper.TimerChord);
        Assert.True(h.Status.Timer.Running); // audio threw, timer still started
        h.Engine.PostDeviceLost(1, new UiMessage(TextId.LostDevice));
        await h.Engine.Drain();
        h.Clock.Advance(50_000);
        h.Engine.PostTick();
        await h.Engine.Drain();
        await h.Connect(2);
        h.Clock.Advance(1000);
        h.Engine.PostTick();
        await h.Engine.Drain();
        await Task.Delay(150);
        Assert.Empty(h.Device.Vibrations);
    }

    [Fact]
    public async Task Saving_unchanged_duration_keeps_a_running_timer_and_a_change_resets_it()
    {
        using var h = new EngineHarness(new BridgeSettings { TimerDuration = "00:10" });
        await h.Connect();
        await h.Chord(KeyActionMapper.TimerChord);
        h.Clock.Advance(5000);
        h.Engine.PostSettings(new BridgeSettings { TimerDuration = "0010" }); // same duration, other spelling
        await h.Engine.Drain();
        Assert.True(h.Status.Timer.Running);
        h.Engine.PostSettings(new BridgeSettings { TimerDuration = "00:20" });
        await h.Engine.Drain();
        Assert.True(h.Status.Timer.NeverStarted);
        Assert.Equal(new UiMessage(TextId.NoticeDurationSaved, new UiDuration(1_200_000)), h.Status.Notice!.Message);
    }

    [Fact]
    public async Task Notices_carry_message_keys_not_sentences()
    {
        // The window renders a notice in its language of the moment, so the engine must not
        // hand over a finished sentence.
        using var h = new EngineHarness(new BridgeSettings { TimerDuration = "01:30" });
        await h.Connect();
        Assert.Equal(new UiMessage(TextId.NoticeDeviceConnected, "DotPad320-TEST"), h.Status.Notice!.Message);
        Assert.Equal(MessageSeverity.Info, h.Status.Notice.Severity);

        await h.Chord(KeyActionMapper.TimerChord);
        Assert.Equal(new UiMessage(TextId.NoticeTimerStarted, new UiDuration(5_400_000)), h.Status.Notice!.Message);
        await h.Chord(KeyActionMapper.TimerChord);
        Assert.Equal(TextId.NoticeTimerPaused, h.Status.Notice!.Message.Id);

        h.Engine.PostDeviceLost(1, new UiMessage(TextId.LostByUser));
        await h.Engine.Drain();
        EngineNotice lost = h.Status.Notice!;
        Assert.Equal(new UiMessage(TextId.NoticeDeviceLost, new UiMessage(TextId.LostByUser)), lost.Message);
        Assert.Equal(MessageSeverity.Warning, lost.Severity);
        Assert.Contains("disconnected by the user", lost.Message.Render(UiLanguage.English), StringComparison.Ordinal);
        Assert.Contains("사용자가 연결을 해제함", lost.Message.Render(UiLanguage.Korean), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_presentation_problem_becomes_a_warning_notice_once()
    {
        using var h = new EngineHarness();
        await h.Connect();
        var busy = new PresentationSnapshot(PresentationPhase.Editing, "deck.pptx", Problem: new UiMessage(TextId.PptBusy));
        await h.Send(busy);
        EngineNotice first = h.Status.Notice!;
        Assert.Equal(TextId.PptBusy, first.Message.Id);
        Assert.Equal(MessageSeverity.Warning, first.Severity);
        await h.Send(busy with { ObservedAtMs = 5, Problem = new UiMessage(TextId.PptBusy) }); // the same problem again, as a new object
        Assert.Same(first, h.Status.Notice);
    }

    [Fact]
    public async Task A_translation_failure_notice_keeps_the_error_translatable()
    {
        using var h = new EngineHarness();
        h.Translator.Override = (_, _) => throw new LocalizedException(new UiMessage(TextId.LouisTranslateFailed));
        await h.Connect();
        await h.Send(Show(LongSlide(256, 1, "a")));
        EngineNotice notice = h.Status.Notice!;
        Assert.Equal(MessageSeverity.Error, notice.Severity);
        Assert.Equal(new UiMessage(TextId.NoticeRenderFailed, new UiMessage(TextId.LouisTranslateFailed)), notice.Message);
        Assert.Contains(UiText.Get(TextId.LouisTranslateFailed, UiLanguage.Korean), notice.Message.Render(UiLanguage.Korean), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Latency_reaches_the_window_as_a_message_not_a_sentence()
    {
        using var h = new EngineHarness();
        await h.Connect();
        Assert.Equal(new UiMessage(TextId.LatencyNone), h.Status.StateToRequestLatency);
        var stats = new LatencyStats();
        stats.Add(10);
        stats.Add(30);
        Assert.Equal(new UiMessage(TextId.LatencySummary, 2L, 30L, 10L, 20L, 30L), stats.ToMessage());
        Assert.Equal("samples 2, last 30 ms, min 10 ms, mean 20 ms, max 30 ms", stats.Describe()); // logs and result files stay English
    }

    [Fact]
    public async Task Table_change_while_a_translation_is_running_never_outputs_the_old_table()
    {
        using var h = new EngineHarness();
        await h.Connect();
        h.Translator.DelayMs = 40;
        h.Engine.PostSnapshot(Show(LongSlide(256, 1, "word")));
        await Task.Delay(60); // render with the English table is in progress
        h.Engine.PostSettings(new BridgeSettings { BrailleTable = "ko-g2" });
        await h.Engine.Drain();
        await Task.Delay(200);
        // FakeTranslator marks Korean cells as 0x3F (standard) = graphic 0x77.
        byte[] last = h.Device.LastGraphic;
        Assert.DoesNotContain(last, b => b == 0x01); // 0x01 (English mark) never in the final frame
        Assert.True(h.Status.StaleRendersDiscarded >= 1 || h.Device.GraphicCount == 1);
    }

    [Fact]
    public async Task Unknown_next_shows_a_message_and_end_of_show_leaves_the_upcoming_buffer_blank()
    {
        using var h = new EngineHarness(new BridgeSettings { BrailleTable = "ko-g2" });
        await h.Connect();
        var slide = LongSlide(256, 1, "a");
        await h.Send(Show(slide) with { Next = NextSlideInfo.Undetermined(new UiMessage(TextId.PptOffCustomShow)) });
        Assert.Contains(h.Translator.Calls, c => c.Text == BridgeMessages.Get(DeviceMessage.NextUnknown, "ko"));
        await h.Send(Show(slide) with { Next = NextSlideInfo.End, ShowSession = 2 });
        Assert.Equal(0, h.Status.Frame!.Upcoming.Cells);
    }

    [Fact]
    public async Task Hangul_with_an_english_table_is_flagged_not_silently_substituted()
    {
        using var h = new EngineHarness();
        await h.Connect();
        await h.Send(Show(Slide(256, 1, [Title(2, "점자 발표")])));
        Assert.True(h.Status.HangulWithEnglishTable);
        Assert.All(h.Translator.Calls, c => Assert.Equal(BrailleTableId.EnglishUebContracted, c.Table));
    }

    [Fact]
    public async Task Unsupported_animations_are_announced_on_the_display()
    {
        using var h = new EngineHarness();
        await h.Connect();
        var slide = Slide(256, 1, [Title(2, "T"), Body(3, new Bounds(50, 120, 860, 300), 1, P(1, "x"))],
            new AnimationTimeline([], [new AnimationEffect(3, 0, EffectTrigger.OnShapeClick, VisibilityChange.Show)], []));
        await h.Send(Show(slide));
        Assert.Contains(UnsupportedAnimation.Triggers, h.Status.Unsupported);
        Assert.Contains(h.Translator.Calls, c => c.Text == BridgeMessages.Get(DeviceMessage.AnimationsNotTracked, "en"));
    }
}

public class SettingsStoreTests
{
    [Fact]
    public void Defaults_round_trip_and_corrupt_files_fall_back_to_defaults()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dpb-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir, NullLog.Instance);
            var defaults = store.Load();
            Assert.Equal("en-ueb-g2", defaults.BrailleTable);
            Assert.Equal("00:30", defaults.TimerDuration);
            store.Save(defaults with { BrailleTable = "ko-g2", TimerDuration = "0130", ColumnsSideBySide = true });
            var loaded = store.Load();
            Assert.Equal("ko-g2", loaded.BrailleTable);
            Assert.Equal("01:30", loaded.TimerDuration);
            Assert.True(loaded.ColumnsSideBySide);
            File.WriteAllText(store.FilePath, "{ not json");
            Assert.Equal(new BridgeSettings(), store.Load());
            Assert.True(File.Exists(store.FilePath + ".bad"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_0_9_0_settings_file_with_the_retired_status_order_key_still_loads()
    {
        // 0.9.0 stored "StatusCellOrder". The key is gone; such a file must keep its other values.
        string dir = Path.Combine(Path.GetTempPath(), "dpb-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var store = new SettingsStore(dir, NullLog.Instance);
            File.WriteAllText(store.FilePath, """
                {
                  "SchemaVersion": 1,
                  "BrailleTable": "ko-g2",
                  "TimerDuration": "00:45",
                  "StatusCellOrder": "Graphic",
                  "LastConnectionKind": "Bluetooth",
                  "LastDeviceName": "DotPad320X_TEST"
                }
                """);
            var loaded = store.Load();
            Assert.Equal("ko-g2", loaded.BrailleTable);
            Assert.Equal("00:45", loaded.TimerDuration);
            Assert.Equal("DotPad320X_TEST", loaded.LastDeviceName);
            Assert.False(File.Exists(store.FilePath + ".bad"));
            store.Save(loaded);
            Assert.DoesNotContain("StatusCellOrder", File.ReadAllText(store.FilePath));
            Assert.Equal(UiLanguageSetting.System, loaded.Language); // a file from before 0.10.0 follows Windows
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Language_round_trips_and_defaults_to_following_windows()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dpb-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir, NullLog.Instance);
            Assert.Equal(UiLanguageSetting.System, store.Load().Language);
            store.Save(new BridgeSettings { Language = UiLanguageSetting.Korean });
            Assert.Contains("\"Language\": \"Korean\"", File.ReadAllText(store.FilePath));
            Assert.Equal(UiLanguageSetting.Korean, store.Load().Language);
            store.Save(store.Load() with { Language = UiLanguageSetting.English });
            Assert.Equal(UiLanguageSetting.English, store.Load().Language);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("\"Klingon\"")]
    [InlineData("7")]
    [InlineData("null")]
    [InlineData("{ \"name\": \"Korean\" }")]
    public void An_unknown_language_value_keeps_the_other_settings(string value)
    {
        // A newer or hand-edited file must not cost the user the braille table and the timer.
        string dir = Path.Combine(Path.GetTempPath(), "dpb-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var store = new SettingsStore(dir, NullLog.Instance);
            File.WriteAllText(store.FilePath, $$"""
                {
                  "BrailleTable": "ko-g2",
                  "Language": {{value}},
                  "TimerDuration": "00:45"
                }
                """);
            var loaded = store.Load();
            Assert.Equal("ko-g2", loaded.BrailleTable);
            Assert.Equal("00:45", loaded.TimerDuration);
            Assert.Equal(UiLanguageSetting.System, loaded.Language);
            Assert.False(File.Exists(store.FilePath + ".bad"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_language_written_in_lower_case_is_still_understood()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dpb-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var store = new SettingsStore(dir, NullLog.Instance);
            File.WriteAllText(store.FilePath, """{ "Language": "korean" }""");
            Assert.Equal(UiLanguageSetting.Korean, store.Load().Language);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
