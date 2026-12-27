using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace TesVoice;

/// <summary>UDP link to TesVoiceRelay: keepalive, sends mic frames, receives positioned voice.</summary>
public sealed class VoiceConnection : IDisposable
{
    readonly UdpClient udp;
    readonly string name;
    readonly CancellationTokenSource cts = new();
    ushort seq;

    public event Action<byte, float, float, byte[]>? VoiceReceived; // speaker, gain, pan, opus
    readonly ConcurrentDictionary<byte, string> speakerNames = new();
    /// <summary>The character with this speaker number, or null (relays before 2026-12-27 don't say).</summary>
    public string? NameOf(byte speaker) => speakerNames.GetValueOrDefault(speaker);

    public DateTime LastStatus { get; private set; } = DateTime.MinValue;
    public bool MatchedInGame { get; private set; }
    public int PlayersInGame { get; private set; }
    public string LinkedName { get; private set; } = "";

    byte range;
    /// <summary>Whisper / normal / shout. Changing it tells the relay straight away.</summary>
    public byte Range
    {
        get => range;
        set { range = value; try { udp.Send(Protocol.BuildHello(name, range)); } catch (SocketException) { } catch (ObjectDisposedException) { } }
    }

    public VoiceConnection(string host, int port, string characterName, byte range = Protocol.RangeNormal)
    {
        name = characterName;
        this.range = range;
        var addresses = Dns.GetHostAddresses(host);
        var ip = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
        udp = new UdpClient(ip.AddressFamily);
        if (OperatingSystem.IsWindows()) udp.Client.IOControl(-1744830452, new byte[] { 0 }, null);
        udp.Connect(new IPEndPoint(ip, port));
        _ = Task.Run(ReceiveLoop);
        _ = Task.Run(HelloLoop);
    }

    public bool Connected => DateTime.UtcNow - LastStatus < TimeSpan.FromSeconds(6);

    public void SendVoice(byte[] opus)
    {
        try { udp.Send(Protocol.BuildVoiceUp(seq++, opus)); } catch (SocketException) { }
    }

    async Task HelloLoop()
    {
        while (!cts.IsCancellationRequested)
        {
            try { await udp.SendAsync(Protocol.BuildHello(name, range)); } catch (SocketException) { } catch (ObjectDisposedException) { return; }
            try { await Task.Delay(2000, cts.Token); } catch (TaskCanceledException) { return; }
        }
    }

    async Task ReceiveLoop()
    {
        while (!cts.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(cts.Token); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { await Task.Delay(200); continue; }

            var p = r.Buffer;
            if (Protocol.ParseStatus(p, out var matched, out var count, out var linked))
            {
                LastStatus = DateTime.UtcNow;
                MatchedInGame = matched;
                PlayersInGame = count;
                LinkedName = linked;
            }
            else if (Protocol.ParseSpeaker(p, out var speaker, out var speakerName))
            {
                speakerNames[speaker] = speakerName;
            }
            else
            {
                HandleVoice(p);
            }
        }
    }

    void HandleVoice(byte[] p)
    {
        if (Protocol.ParseVoiceDown(p, out var spk, out _, out var gain, out var pan, out var opus))
            VoiceReceived?.Invoke(spk, gain, pan, opus.ToArray());
    }

    public void Dispose()
    {
        cts.Cancel();
        udp.Dispose();
    }
}
