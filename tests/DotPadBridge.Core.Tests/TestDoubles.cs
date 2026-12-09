using System.Collections.Concurrent;
using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Content;
using DotPadBridge.Core.Engine;
using DotPadBridge.Core.Layout;
using DotPadBridge.Core.Output;
using DotPadBridge.Core.Presentation;
using DotPadBridge.Core.Timing;

namespace DotPadBridge.Core.Tests;

/// <summary>Fake clock; tests advance it explicitly.</summary>
public sealed class FakeClock : IMonotonicClock, ILocalClock
{
    private long _ms = 1_000_000;

    public long NowMs => Interlocked.Read(ref _ms);

    public DateTime Local { get; set; } = new(2026, 11, 23, 9, 30, 0);

    public DateTime Now => Local;

    public void Advance(long ms) => Interlocked.Add(ref _ms, ms);
}

/// <summary>
/// Deterministic translator: space → blank cell, every other character → one nonblank cell
/// (like jy-a11y tests' spaceCells/hx). Optionally slow, to provoke stale results.
/// </summary>
public sealed class FakeTranslator : IBrailleTranslator
{
    public ConcurrentQueue<(BrailleTableId Table, string Text)> Calls { get; } = new();

    public int DelayMs { get; set; }

    public Func<BrailleTableId, string, byte[]>? Override { get; set; }

    public string ConfigurationKey(BrailleTableId table, KoreanEngine koreanEngine) => "fake:" + table + ":" + koreanEngine;

    public byte[] Translate(BrailleTableId table, KoreanEngine koreanEngine, string normalizedText)
    {
        Calls.Enqueue((table, normalizedText));
        if (DelayMs > 0)
        {
            Thread.Sleep(DelayMs);
        }

        if (Override is { } o)
        {
            return o(table, normalizedText);
        }

        return Cells(normalizedText, table == BrailleTableId.KoreanContracted ? (byte)0x3F : (byte)0x01);
    }

    public static byte[] Cells(string text, byte mark = 0x01) => text.Select(c => c == ' ' ? (byte)0 : mark).ToArray();
}

public sealed class RecordingDevice : IDotPadOutputDevice
{
    private readonly object _lock = new();
    private readonly SemaphoreSlim _complete = new(0);

    public List<(long Generation, byte[] Graphic)> Graphics { get; } = [];

    public List<(long Generation, byte[] Cells)> Statuses { get; } = [];

    public List<(long Generation, VibrationPattern Pattern)> Vibrations { get; } = [];

    public bool AutoComplete { get; set; } = true;

    public int VibrateDelayMs { get; set; }

    public long RefusedGeneration { get; set; } = -1;

    public bool WriteGraphic(long generation, byte[] graphic)
    {
        if (generation == RefusedGeneration)
        {
            return false;
        }

        lock (_lock)
        {
            Graphics.Add((generation, graphic));
        }

        if (AutoComplete)
        {
            _complete.Release();
        }

        return true;
    }

    public bool WriteStatus(long generation, byte[] deviceCells)
    {
        lock (_lock)
        {
            Statuses.Add((generation, deviceCells));
        }

        return true;
    }

    public bool Vibrate(long generation, VibrationPattern pattern)
    {
        if (VibrateDelayMs > 0)
        {
            Thread.Sleep(VibrateDelayMs);
        }

        lock (_lock)
        {
            Vibrations.Add((generation, pattern));
        }

        return true;
    }

    public bool WaitDisplayComplete(long generation, long sinceMs, TimeSpan timeout) => _complete.Wait(timeout);

    public int GraphicCount
    {
        get
        {
            lock (_lock)
            {
                return Graphics.Count;
            }
        }
    }

    public int StatusCount
    {
        get
        {
            lock (_lock)
            {
                return Statuses.Count;
            }
        }
    }

    public int VibrationCount
    {
        get
        {
            lock (_lock)
            {
                return Vibrations.Count;
            }
        }
    }

    public byte[] LastGraphic
    {
        get
        {
            lock (_lock)
            {
                return Graphics[^1].Graphic;
            }
        }
    }

    public byte[] LastStatus
    {
        get
        {
            lock (_lock)
            {
                return Statuses[^1].Cells;
            }
        }
    }
}

public sealed class RecordingController : IPresentationController
{
    public ConcurrentQueue<string> Commands { get; } = new();

    public void Previous(long keyAtMs) => Commands.Enqueue("previous");

    public void Next(long keyAtMs) => Commands.Enqueue("next");

    public void First(long keyAtMs) => Commands.Enqueue("first");

    public void Last(long keyAtMs) => Commands.Enqueue("last");
}

public sealed class RecordingAudio : IAudioCues
{
    public ConcurrentQueue<TimerCue> Cues { get; } = new();

    public bool Throw { get; set; }

    public void Play(TimerCue cue)
    {
        if (Throw)
        {
            throw new InvalidOperationException("no audio device");
        }

        Cues.Enqueue(cue);
    }
}

/// <summary>Builders for slides in tests.</summary>
public static class Slides
{
    public static RawParagraph P(int index, string text, int level = 1, BulletKind bullet = BulletKind.None, int number = 0, TextAlignment align = TextAlignment.Left) =>
        new(index, text, level, bullet, number, 3, align);

    public static RawShape Text(int id, string name, Bounds bounds, int z, PlaceholderKind placeholder, params RawParagraph[] paragraphs) =>
        new(id, name, ShapeKind.Text, bounds, z, paragraphs, placeholder);

    public static RawShape Title(int id, string text, int z = 0) =>
        Text(id, "Title", new Bounds(50, 20, 860, 80), z, PlaceholderKind.Title, P(1, text));

    public static RawShape Body(int id, Bounds bounds, int z, params RawParagraph[] paragraphs) =>
        Text(id, "Body", bounds, z, PlaceholderKind.Body, paragraphs);

    public static RawSlide Slide(int id, int index, IReadOnlyList<RawShape> shapes, AnimationTimeline? animation = null, params RawParagraph[] notes) =>
        new(id, index, shapes, animation ?? AnimationTimeline.Empty, notes);

    public static AnimationTimeline Timeline(params AnimationEffect[] main) => new(main, [], []);

    public static AnimationEffect Click(int shape, int paragraph = 0, VisibilityChange change = VisibilityChange.Show) =>
        new(shape, paragraph, EffectTrigger.OnPageClick, change);

    public static AnimationEffect With(int shape, int paragraph = 0, VisibilityChange change = VisibilityChange.Show) =>
        new(shape, paragraph, EffectTrigger.WithPrevious, change);

    public static AnimationEffect After(int shape, int paragraph = 0, VisibilityChange change = VisibilityChange.Show) =>
        new(shape, paragraph, EffectTrigger.AfterPrevious, change);

    public static PresentationSnapshot Show(RawSlide current, int click = 0, RawSlide? next = null, int position = 1, int total = 3, long session = 1, bool fullscreen = true) =>
        new(PresentationPhase.SlideShow, "deck.pptx", ShowViewState.Running, current, click, VisibilityModel.CountClicks(current.Animation), position, total, fullscreen, false,
            next is null ? NextSlideInfo.End : NextSlideInfo.Of(next), session, 0);
}
