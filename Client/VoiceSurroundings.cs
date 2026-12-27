using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TesVoice;

/// <summary>
/// Hears from our game, on this PC, how voices should sound where the player is. The game gets the port in the
/// environment variable <see cref="PortVariable"/> and sends this text five times a second:
///   VE1
///   [echo 0-100]|[distance to the walls]|[1 if we're under water]
///   [name]|[how much is in the way, 0-100]|[1 if they're under water]     for each player nearby
/// Game builds before 24 send nothing. Then, and while the game loads, voices sound as they are.
/// </summary>
public sealed class VoiceSurroundings : IDisposable
{
    public const string PortVariable = "MT_VOICE_PORT";

    sealed record State(DateTime Time, VoiceRoom Room, bool UnderWater, Dictionary<string, VoicePath> Players);
    static readonly State Nothing = new(DateTime.MinValue, default, false, []);

    readonly UdpClient udp = new(new IPEndPoint(IPAddress.Loopback, 0));
    readonly CancellationTokenSource cts = new();
    volatile State state = Nothing;

    public int Port => ((IPEndPoint)udp.Client.LocalEndPoint!).Port;

    public VoiceSurroundings() => _ = Task.Run(ReceiveLoop);

    State Current => state is var s && DateTime.UtcNow - s.Time < TimeSpan.FromSeconds(2) ? s : Nothing;

    public VoiceRoom Room => Current is var s && s.UnderWater ? s.Room with { Echo = s.Room.Echo * 0.5f } : s.Room;

    public VoicePath PathTo(string? name)
    {
        var s = Current;
        var path = name != null && s.Players.TryGetValue(name, out var p) ? p : default;
        return s.UnderWater ? path with { UnderWater = true } : path;
    }

    async Task ReceiveLoop()
    {
        while (!cts.IsCancellationRequested)
        {
            try
            {
                var r = await udp.ReceiveAsync(cts.Token);
                if (Parse(Encoding.UTF8.GetString(r.Buffer)) is { } s) state = s;
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { await Task.Delay(200); }
        }
    }

    static State? Parse(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2 || lines[0] != "VE1") return null;
        var room = lines[1].Split('|');
        if (room.Length < 3 || !Number(room[0], out var echo) || !Number(room[1], out var distance)) return null;

        var players = new Dictionary<string, VoicePath>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(2))
        {
            var p = line.Split('|');
            if (p.Length >= 3 && Number(p[^2], out var wall)) players[string.Join('|', p[..^2])] = new(wall / 100, p[^1] == "1");
        }
        return new(DateTime.UtcNow, new(echo / 100, distance), room[2] == "1", players);
    }

    static bool Number(string s, out float value) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    public void Dispose()
    {
        cts.Cancel();
        udp.Dispose();
    }
}
