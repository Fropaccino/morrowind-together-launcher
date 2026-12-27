using System;
using System.Buffers.Binary;
using System.Text;

namespace TesVoice;

/// <summary>
/// Wire format shared by the relay and the player app (all UDP).
///   HELLO      client->relay  [1][u8 nameLen][name utf8][u8 range]     keepalive, every 2 s and when range changes
///              range: 0 whisper, 1 normal, 2 shout (older launchers leave it out = normal)
///   VOICE_UP   client->relay  [2][u16 seq][opus frame]                 20 ms mono 48 kHz
///   VOICE_DOWN relay->client  [3][u8 speaker][u16 seq][f32 gain][f32 pan][opus frame]
///   STATUS     relay->client  [4][u8 matchedInGame][u8 playersInGame][u8 nameLen][linked character name]
///   SPEAKER    relay->client  [5][u8 speaker][u8 nameLen][name utf8]      who that speaker number is, twice a second while
///              they talk (older launchers skip it)
///   HELLO's name is optional: the relay links a voice user to the in-game player on the
///   same IP address, and only uses the name to choose between players sharing one IP.
/// </summary>
public static class Protocol
{
    public const byte Hello = 1, VoiceUp = 2, VoiceDown = 3, Status = 4, Speaker = 5;
    public const int SampleRate = 48000;
    public const int FrameSamples = 960; // 20 ms
    public const int DefaultVoicePort = 25566;
    public const int DefaultFeedPort = 25570;

    public const byte RangeWhisper = 0, RangeNormal = 1, RangeShout = 2;
    public static string RangeName(int range) => range switch { RangeWhisper => "Whisper", RangeShout => "Shout", _ => "Normal" };

    public static byte[] BuildHello(string name, byte range = RangeNormal)
    {
        var n = Encoding.UTF8.GetBytes(name);
        if (n.Length > 255) Array.Resize(ref n, 255);
        var p = new byte[3 + n.Length];
        p[0] = Hello; p[1] = (byte)n.Length;
        n.CopyTo(p, 2);
        p[2 + n.Length] = range;
        return p;
    }

    public static byte ParseHelloRange(ReadOnlySpan<byte> p)
    {
        if (p.Length < 2 || p.Length < 3 + p[1]) return RangeNormal;
        var r = p[2 + p[1]];
        return r <= RangeShout ? r : RangeNormal;
    }

    public static string? ParseHello(ReadOnlySpan<byte> p)
    {
        if (p.Length < 2 || p[0] != Hello || p.Length < 2 + p[1]) return null;
        if (p[1] == 0) return "";
        return Encoding.UTF8.GetString(p.Slice(2, p[1])).Trim();
    }

    public static byte[] BuildStatus(bool matched, int playersInGame, string? linkedName)
    {
        var n = Encoding.UTF8.GetBytes(linkedName ?? "");
        if (n.Length > 255) Array.Resize(ref n, 255);
        var p = new byte[4 + n.Length];
        p[0] = Status; p[1] = (byte)(matched ? 1 : 0); p[2] = (byte)Math.Min(playersInGame, 255); p[3] = (byte)n.Length;
        n.CopyTo(p, 4);
        return p;
    }

    public static bool ParseStatus(ReadOnlySpan<byte> p, out bool matched, out int playersInGame, out string linkedName)
    {
        matched = false; playersInGame = 0; linkedName = "";
        if (p.Length < 3 || p[0] != Status) return false;
        matched = p[1] == 1; playersInGame = p[2];
        if (p.Length >= 4 && p.Length >= 4 + p[3]) linkedName = Encoding.UTF8.GetString(p.Slice(4, p[3]));
        return true;
    }

    public static byte[] BuildSpeaker(byte speaker, string name)
    {
        var n = Encoding.UTF8.GetBytes(name);
        if (n.Length > 255) Array.Resize(ref n, 255);
        var p = new byte[3 + n.Length];
        p[0] = Speaker; p[1] = speaker; p[2] = (byte)n.Length;
        n.CopyTo(p, 3);
        return p;
    }

    public static bool ParseSpeaker(ReadOnlySpan<byte> p, out byte speaker, out string name)
    {
        speaker = 0; name = "";
        if (p.Length < 3 || p[0] != Speaker || p.Length < 3 + p[2]) return false;
        speaker = p[1];
        name = Encoding.UTF8.GetString(p.Slice(3, p[2]));
        return true;
    }

    public static byte[] BuildVoiceUp(ushort seq, ReadOnlySpan<byte> opus)
    {
        var p = new byte[3 + opus.Length];
        p[0] = VoiceUp;
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(1), seq);
        opus.CopyTo(p.AsSpan(3));
        return p;
    }

    public static byte[] BuildVoiceDown(byte speaker, ushort seq, float gain, float pan, ReadOnlySpan<byte> opus)
    {
        var p = new byte[12 + opus.Length];
        p[0] = VoiceDown; p[1] = speaker;
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(2), seq);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(4), gain);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(8), pan);
        opus.CopyTo(p.AsSpan(12));
        return p;
    }

    public static bool ParseVoiceDown(ReadOnlySpan<byte> p, out byte speaker, out ushort seq,
        out float gain, out float pan, out ReadOnlySpan<byte> opus)
    {
        speaker = 0; seq = 0; gain = 0; pan = 0; opus = default;
        if (p.Length < 13 || p[0] != VoiceDown) return false;
        speaker = p[1];
        seq = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(2));
        gain = BinaryPrimitives.ReadSingleLittleEndian(p.Slice(4));
        pan = BinaryPrimitives.ReadSingleLittleEndian(p.Slice(8));
        opus = p.Slice(12);
        return true;
    }
}
