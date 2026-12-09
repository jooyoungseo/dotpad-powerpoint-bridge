using System.Media;
using DotPadBridge.Core.Engine;

namespace DotPadBridge.Windows.Audio;

/// <summary>
/// Timer cues ported from jy-a11y controller.js playTimerCue: a 240 ms sine two-tone,
/// start/resume rising 660 → 880 Hz, pause falling 440 → 330 Hz, frequency switch at 110 ms,
/// gain 0.08 with a 10 ms attack, hold to 190 ms and release to 230 ms.
/// Played asynchronously through the default output with PlaySound; system volume, mute
/// state and screen-reader speech are never changed. Failures are reported to the caller,
/// which keeps the timer and the device running.
/// </summary>
public sealed class AudioCuePlayer : IAudioCues, IDisposable
{
    public const int SampleRate = 44_100;

    private readonly Dictionary<TimerCue, byte[]> _wavs;
    private SoundPlayer? _current;

    public AudioCuePlayer()
    {
        _wavs = new Dictionary<TimerCue, byte[]>
        {
            [TimerCue.Start] = BuildWav(660, 880),
            [TimerCue.Resume] = BuildWav(660, 880),
            [TimerCue.Pause] = BuildWav(440, 330),
        };
    }

    public void Play(TimerCue cue)
    {
        var player = new SoundPlayer(new MemoryStream(_wavs[cue], writable: false));
        player.Play(); // asynchronous; throws if no device / invalid data
        _current?.Dispose();
        _current = player;
    }

    /// <summary>16-bit mono PCM samples of one cue (exposed for tests).</summary>
    public static short[] Synthesize(double firstHz, double secondHz)
    {
        int total = (int)(SampleRate * 0.24);
        var samples = new short[total];
        double phase = 0;
        for (int i = 0; i < total; i++)
        {
            double t = i / (double)SampleRate;
            double frequency = t < 0.11 ? firstHz : secondHz;
            double gain = t < 0.01 ? 0.08 * (t / 0.01)
                : t < 0.19 ? 0.08
                : t < 0.23 ? 0.08 * (1 - (t - 0.19) / 0.04)
                : 0;
            samples[i] = (short)Math.Round(Math.Sin(phase) * gain * short.MaxValue);
            phase += 2 * Math.PI * frequency / SampleRate; // continuous phase at the switch
        }

        return samples;
    }

    private static byte[] BuildWav(double firstHz, double secondHz)
    {
        short[] samples = Synthesize(firstHz, secondHz);
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        int dataBytes = samples.Length * 2;
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + dataBytes);
        w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1); // PCM
        w.Write((short)1); // mono
        w.Write(SampleRate);
        w.Write(SampleRate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8.ToArray());
        w.Write(dataBytes);
        foreach (short s in samples)
        {
            w.Write(s);
        }

        w.Flush();
        return stream.ToArray();
    }

    public void Dispose() => _current?.Dispose();
}
