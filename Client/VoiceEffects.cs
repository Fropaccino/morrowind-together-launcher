using NAudio.Wave;

namespace TesVoice;

/// <summary>
/// What stands between us and someone who talks. Wall: 0 = nothing in the way, 1 = behind a wall.
/// UnderWater: they or we are.
/// </summary>
public readonly record struct VoicePath(float Wall, bool UnderWater);

/// <summary>Where we are. Echo: 0 = none (outside, a house), 1 = bare rock or stone. WallDistance: in game units, about 70 to a metre.</summary>
public readonly record struct VoiceRoom(float Echo, float WallDistance);

/// <summary>Makes one voice duller and quieter for walls and water. Without either, the voice isn't changed at all.</summary>
sealed class VoiceMuffler
{
    const float Open = 18000f, BehindWall = 1100f, UnderWater = 850f; // Hz: what's above gets lost
    const int Step = 48; // samples between changes of the filter, 1 ms

    float cutoff = Open, volume = 1f;
    float b0 = 1, b1, b2, a1, a2, z1, z2;

    public void Process(Span<float> voice, VoicePath path)
    {
        float wall = Math.Clamp(path.Wall, 0f, 1f);
        float targetCutoff = Open * MathF.Pow(BehindWall / Open, wall), targetVolume = 1f - 0.25f * wall;
        if (path.UnderWater) { targetCutoff = Math.Min(targetCutoff, UnderWater); targetVolume *= 0.85f; }

        if (cutoff >= Open && targetCutoff >= Open && volume >= 1f) { z1 = z2 = 0; return; }

        for (int i = 0; i < voice.Length; i += Step)
        {
            // Around a tenth of a second from one to the other, so walking past a doorway doesn't click
            cutoff *= MathF.Pow(targetCutoff / cutoff, 0.01f);
            volume += (targetVolume - volume) * 0.01f;
            if (cutoff > Open * 0.98f && targetCutoff >= Open) { cutoff = Open; volume = 1f; }
            Tune();
            foreach (ref float s in voice.Slice(i, Math.Min(Step, voice.Length - i)))
            {
                float o = b0 * s + z1;
                z1 = b1 * s - a1 * o + z2;
                z2 = b2 * s - a2 * o;
                s = o * volume;
            }
        }
    }

    // Second order Butterworth low-pass
    void Tune()
    {
        float w = 2 * MathF.PI * cutoff / Protocol.SampleRate, cos = MathF.Cos(w), alpha = MathF.Sin(w) / 1.41421356f, a0 = 1 + alpha;
        b0 = b2 = (1 - cos) / 2 / a0;
        b1 = (1 - cos) / a0;
        a1 = -2 * cos / a0;
        a2 = (1 - alpha) / a0;
    }
}

/// <summary>
/// Plays all voices in the room we're in. The source has three channels: left, right, and what each voice
/// gives to the echo. The echo is a Freeverb: 8 comb and 4 all-pass filters per ear.
/// </summary>
sealed class RoomEcho(ISampleProvider source) : ISampleProvider
{
    const int Rate = Protocol.SampleRate;
    static readonly int[] CombSizes = [1215, 1293, 1390, 1476, 1548, 1623, 1695, 1760], PassSizes = [605, 480, 371, 245];
    const int EarOffset = 25; // the right ear's filters are a little longer, which makes the echo wide

    readonly Comb[][] combs = [MakeCombs(0), MakeCombs(EarOffset)];
    readonly AllPass[][] passes = [MakePasses(0), MakePasses(EarOffset)];
    readonly float[] delay = new float[8192];
    int delayPos, silentFor = int.MaxValue / 2;
    float delayNow = 500, levelNow, seconds = 0.6f;
    float[] input = [];

    static Comb[] MakeCombs(int extra) => CombSizes.Select(s => new Comb(s + extra)).ToArray();
    static AllPass[] MakePasses(int extra) => PassSizes.Select(s => new AllPass(s + extra)).ToArray();

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

    /// <summary>Written by the network thread, read by the sound thread.</summary>
    public void SetRoom(VoiceRoom room)
    {
        float size = Math.Clamp((room.WallDistance - 90f) / 500f, 0f, 1f);
        Volatile.Write(ref targetLevel, Math.Clamp(room.Echo, 0f, 1f) * (0.55f + 0.45f * size));
        Volatile.Write(ref targetSeconds, 0.5f + 1.5f * size);
        // To the wall and back, at the speed of sound
        Volatile.Write(ref targetDelay, Math.Clamp(2 * room.WallDistance / 70f / 343f, 0.006f, 0.06f) * Rate);
    }
    float targetLevel, targetSeconds = 0.6f, targetDelay = 500;

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / 2;
        if (input.Length < frames * 3) input = new float[frames * 3];
        int read = source.Read(input, 0, frames * 3) / 3;

        float level = Volatile.Read(ref targetLevel), wantedDelay = Volatile.Read(ref targetDelay);
        seconds += (Volatile.Read(ref targetSeconds) - seconds) * 0.2f;
        foreach (var ear in combs) foreach (var c in ear) c.Ring(seconds);
        float loudness = Loudness / MathF.Sqrt(seconds); // a longer echo piles up louder

        for (int i = 0; i < read; i++)
        {
            float left = input[i * 3], right = input[i * 3 + 1], send = input[i * 3 + 2];

            // Nothing left to hear: don't keep calculating silence. 4 s is longer than any echo here.
            silentFor = send != 0 ? 0 : Math.Min(silentFor + 1, int.MaxValue / 2);
            levelNow += (level - levelNow) * 0.0001f;
            if (silentFor < Rate * 4 && (levelNow > 0.0005f || level > 0))
            {
                delay[delayPos] = send;
                delayNow += Math.Clamp(wantedDelay - delayNow, -0.01f, 0.01f);
                int whole = (int)delayNow;
                float part = delayNow - whole;
                float x = delay[(delayPos - whole) & 8191] * (1 - part) + delay[(delayPos - whole - 1) & 8191] * part;
                delayPos = (delayPos + 1) & 8191;

                left += Ear(0, x) * levelNow * loudness;
                right += Ear(1, x) * levelNow * loudness;
            }
            buffer[offset + i * 2] = left;
            buffer[offset + i * 2 + 1] = right;
        }
        return read * 2;
    }

    float Ear(int ear, float x)
    {
        float sum = 0;
        foreach (var c in combs[ear]) sum += c.Next(x);
        foreach (var p in passes[ear]) sum = p.Next(sum);
        return sum;
    }

    /// <summary>Puts the full echo of a big cave at about a third of the voice itself, close by.</summary>
    const float Loudness = 0.0145f;

    sealed class Comb(int size)
    {
        const float Dull = 0.35f; // rock swallows the high notes first
        readonly float[] ring = new float[size];
        int pos;
        float feedback, low;

        public void Ring(float seconds) => feedback = MathF.Pow(10, -3f * size / Rate / seconds);

        public float Next(float x)
        {
            float o = ring[pos];
            low = o * (1 - Dull) + low * Dull + 1e-20f;
            ring[pos] = x + low * feedback;
            if (++pos == size) pos = 0;
            return o;
        }
    }

    sealed class AllPass(int size)
    {
        readonly float[] ring = new float[size];
        int pos;

        public float Next(float x)
        {
            float o = ring[pos];
            ring[pos] = x + o * 0.5f + 1e-20f;
            if (++pos == size) pos = 0;
            return o - x;
        }
    }
}
