using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Concentus;
using Concentus.Enums;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace TesVoice;

/// <summary>Mic capture + Opus encode, and per-speaker Opus decode + positional mix + playback.</summary>
public sealed class AudioEngine : IDisposable
{
    const int Rate = Protocol.SampleRate, Frame = Protocol.FrameSamples;

    WaveInEvent? waveIn;
    WaveOutEvent? waveOut;
    // Left, right, and what goes to the echo of the room (see RoomEcho)
    static readonly WaveFormat VoiceFormat = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 3);
    readonly MixingSampleProvider mixer = new(VoiceFormat) { ReadFully = true };
    readonly RoomEcho room;
    VolumeSampleProvider? master;
    readonly IOpusEncoder encoder;
    readonly short[] frame = new short[Frame];
    int frameFill;
    readonly byte[] opusOut = new byte[1275];
    readonly ConcurrentDictionary<byte, Speaker> speakers = new();

    public Func<bool> IsTalking { get; set; } = () => false;
    public event Action<byte[]>? FrameEncoded;
    public float InputLevel { get; private set; }

    sealed class Speaker
    {
        public required IOpusDecoder Decoder;
        public required BufferedWaveProvider Buffer;
        public readonly VoiceMuffler Muffler = new();
        public DateTime LastHeard;
    }

    public AudioEngine()
    {
        room = new RoomEcho(mixer);
        encoder = OpusCodecFactory.CreateEncoder(Rate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        encoder.Bitrate = 24000;
    }

    public static List<string> InputDevices()
    {
        var list = new List<string>();
        try { for (int i = 0; i < WaveInEvent.DeviceCount; i++) list.Add(WaveInEvent.GetCapabilities(i).ProductName); }
        catch (NAudio.MmException) { }
        return list;
    }

    public float Volume
    {
        get => master?.Volume ?? 1f;
        set { if (master != null) master.Volume = value; }
    }

    /// <summary>What's wrong with the sound devices, for the status line, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>A device is missing or went away (unplugged headset): call Start again to pick it up.</summary>
    public bool NeedsRestart { get; private set; }

    /// <summary>
    /// Opens the speakers and the microphone. Either can be missing, switched off, in use by another
    /// program or blocked in Windows' privacy settings: that only turns that half of voice chat off.
    /// The launcher itself must still open, because it's how people sign in and play.
    /// </summary>
    public void Start(int micDevice, float volume)
    {
        Stop();
        Problem = null;
        NeedsRestart = false;
        master = new VolumeSampleProvider(room) { Volume = volume };
        try
        {
            var o = new WaveOutEvent { DesiredLatency = 100 };
            waveOut = o;
            o.Init(master);
            o.PlaybackStopped += (_, _) => { if (waveOut == o) NeedsRestart = true; };
            o.Play();
        }
        catch (Exception)
        {
            try { waveOut?.Dispose(); } catch { }
            waveOut = null;
            Problem = "No speakers or headphones found, so you can't hear voice chat.";
            NeedsRestart = true;
        }

        try
        {
            if (WaveInEvent.DeviceCount == 0) return;
            var m = new WaveInEvent
            {
                DeviceNumber = Math.Clamp(micDevice, 0, WaveInEvent.DeviceCount - 1),
                WaveFormat = new WaveFormat(Rate, 16, 1),
                BufferMilliseconds = 20
            };
            waveIn = m;
            m.DataAvailable += OnMicData;
            m.RecordingStopped += (_, _) => { if (waveIn == m) NeedsRestart = true; };
            m.StartRecording();
        }
        catch (Exception)
        {
            try { if (waveIn != null) { waveIn.DataAvailable -= OnMicData; waveIn.Dispose(); } } catch { }
            waveIn = null;
            InputLevel = 0;
            Problem = (Problem == null ? "" : Problem + " ") +
                "Your microphone couldn't be opened. Check Windows Settings > Privacy > Microphone, and that no other program has it to itself.";
            NeedsRestart = true;
        }
    }

    public void Stop()
    {
        // Cleared first, so the "stopped" events these raise aren't taken for a lost device.
        var (i, o) = (waveIn, waveOut);
        waveIn = null; waveOut = null;
        try { if (i != null) { i.DataAvailable -= OnMicData; i.StopRecording(); i.Dispose(); } } catch { }
        try { o?.Stop(); o?.Dispose(); } catch { }
        mixer.RemoveAllMixerInputs();
        speakers.Clear();
    }

    void OnMicData(object? sender, WaveInEventArgs e)
    {
        for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
        {
            frame[frameFill++] = BitConverter.ToInt16(e.Buffer, i);
            if (frameFill < Frame) continue;
            frameFill = 0;

            int peak = 0;
            foreach (var s in frame) peak = Math.Max(peak, Math.Abs((int)s));
            InputLevel = peak / 32768f;

            if (!IsTalking()) continue;
            int len = encoder.Encode(frame, Frame, opusOut, opusOut.Length);
            if (len > 0) FrameEncoded?.Invoke(opusOut.AsSpan(0, len).ToArray());
        }
    }

    /// <summary>The place we're in, for the echo of the voices we hear.</summary>
    public void SetRoom(VoiceRoom place) => room.SetRoom(place);

    public void PlayVoice(byte speakerId, float gain, float pan, ReadOnlySpan<byte> opus, VoicePath path = default)
    {
        var spk = speakers.GetOrAdd(speakerId, _ =>
        {
            var buf = new BufferedWaveProvider(VoiceFormat)
            {
                BufferDuration = TimeSpan.FromMilliseconds(600),
                DiscardOnBufferOverflow = true,
                ReadFully = true
            };
            mixer.AddMixerInput(buf.ToSampleProvider());
            return new Speaker { Decoder = OpusCodecFactory.CreateDecoder(Rate, 1), Buffer = buf };
        });
        spk.LastHeard = DateTime.UtcNow;

        var pcm = new short[Frame];
        int n;
        try { n = spk.Decoder.Decode(opus, pcm, Frame, false); }
        catch { return; }

        // Constant-power pan: pan -1 = left, +1 = right.
        double angle = (Math.Clamp(pan, -1f, 1f) + 1) * Math.PI / 4;
        float gl = gain * (float)Math.Cos(angle) * 1.414f, gr = gain * (float)Math.Sin(angle) * 1.414f;
        // An echo fills the whole place, so it fades less with distance than the voice itself.
        float ge = MathF.Pow(Math.Max(0, gain), 0.7f);

        var voice = new float[n];
        for (int i = 0; i < n; i++) voice[i] = pcm[i] / 32768f;
        spk.Muffler.Process(voice, path);

        var samples = new float[n * 3];
        for (int i = 0; i < n; i++)
        {
            samples[i * 3] = Math.Clamp(voice[i] * gl, -1f, 1f);
            samples[i * 3 + 1] = Math.Clamp(voice[i] * gr, -1f, 1f);
            samples[i * 3 + 2] = voice[i] * ge;
        }
        var bytes = MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
        // Keep latency low: if a burst piled up, drop the backlog.
        if (spk.Buffer.BufferedDuration > TimeSpan.FromMilliseconds(300)) spk.Buffer.ClearBuffer();
        spk.Buffer.AddSamples(bytes, 0, bytes.Length);
    }

    /// <summary>Speakers heard in the last half second, for the "who's talking" display.</summary>
    public int ActiveSpeakers => speakers.Values.Count(s => DateTime.UtcNow - s.LastHeard < TimeSpan.FromMilliseconds(500));

    public void Dispose() => Stop();
}
