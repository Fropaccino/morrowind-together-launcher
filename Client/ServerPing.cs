using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace TesVoice;

/// <summary>
/// The time to the server and back in milliseconds, or null when it can't be reached. It's the time that opening a
/// connection to the login port takes, which is one trip there and back. Many routers don't answer a real ping.
/// </summary>
public static class ServerPing
{
    public static Task<int?> Measure(string host, int port) => Task.Run(async () =>
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var addresses = await Dns.GetHostAddressesAsync(host.Trim(), limit.Token); // not part of the time
            var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
            // The faster of two, so that one lost packet or a busy moment on this PC doesn't show.
            double best = double.MaxValue;
            for (int i = 0; i < 2; i++)
            {
                using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                long start = Stopwatch.GetTimestamp();
                await socket.ConnectAsync(new IPEndPoint(address, port), limit.Token);
                best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            return (int?)Math.Max(1, (int)Math.Round(best));
        }
        catch { return null; }
    });
}
