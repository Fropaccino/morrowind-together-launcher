using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace TesVoice;

/// <summary>
/// Shows on the player's Discord profile that they play, and where ("Exploring Balmora", "Party of 3"). It talks to the
/// Discord app on this PC through its named pipe, so it needs no sign-in, and does nothing when Discord isn't open.
/// Discord takes the text away by itself when the pipe closes.
/// </summary>
public sealed class DiscordPresence : IDisposable
{
    /// <summary>What the server says about the player: two lines (blank when they aren't in game yet) and an invite link, if any.</summary>
    public record Lines(string First, string Second, string? Invite = null);

    const string GameName = "Morrowind Together";
    const string Picture = "https://raw.githubusercontent.com/Fropaccino/morrowind-together-launcher/main/Assets/discord-profile.png";
    const int Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4;
    static readonly TimeSpan Every = TimeSpan.FromSeconds(15); // Discord takes at most 5 updates in 20 seconds
    static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(5);

    CancellationTokenSource? current;

    /// <summary>
    /// Keeps the profile up to date until the game closes. on() is asked every second, so turning it off in Settings
    /// works straight away; ask() gets the lines from the server, or null when it can't be reached.
    /// </summary>
    public Task Follow(string clientId, Process game, Func<bool> on, Func<Task<Lines?>> ask)
    {
        Stop();
        if (clientId == "") return Task.CompletedTask;
        var cts = current = new CancellationTokenSource();
        return Task.Run(() => Run(clientId, game, on, ask, cts.Token));
    }

    static async Task Run(string clientId, Process game, Func<bool> on, Func<Task<Lines?>> ask, CancellationToken ct)
    {
        NamedPipeClientStream? pipe = null;
        var started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var next = DateTime.MinValue;
        try
        {
            while (!ct.IsCancellationRequested && !game.HasExited)
            {
                if (!on()) { pipe?.Dispose(); pipe = null; next = DateTime.MinValue; }
                else if (DateTime.UtcNow >= next)
                {
                    next = DateTime.UtcNow + Every;
                    try
                    {
                        pipe ??= await Connect(clientId, ct);
                        // Sent each time, also when nothing changed: that notices a Discord that was closed or restarted.
                        if (pipe != null) await Send(pipe, game.Id, Activity(await ask(), started), ct);
                    }
                    catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or JsonException or InvalidOperationException or UnauthorizedAccessException)
                    {
                        pipe?.Dispose(); pipe = null; // try again next time
                    }
                }
                await Task.Delay(1000, ct);
            }
        }
        catch (OperationCanceledException) { }
        finally { pipe?.Dispose(); }
    }

    internal static Dictionary<string, object> Activity(Lines? lines, long started)
    {
        var activity = new Dictionary<string, object>
        {
            ["type"] = 0, // "Playing"
            ["name"] = GameName,
            ["timestamps"] = new { start = started },
            ["assets"] = new { large_image = Picture, large_text = GameName },
        };
        // Discord refuses lines of one character or more than 128.
        if (Line(lines?.First) is string first) activity["details"] = first;
        if (Line(lines?.Second) is string second) activity["state"] = second;
        if (lines?.Invite is { Length: <= 512 } link && Uri.TryCreate(link, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps)
            activity["buttons"] = new[] { new { label = "Join the server", url = url.AbsoluteUri } };
        return activity;
    }

    static string? Line(string? text)
    {
        text = text?.Trim() ?? "";
        return text.Length < 2 ? null : text.Length > 128 ? text[..125] + "..." : text;
    }

    // Discord listens on discord-ipc-0, or a higher number when several versions of it are open.
    static async Task<NamedPipeClientStream?> Connect(string clientId, CancellationToken ct)
    {
        for (int i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(100, ct);
                using var limit = Limit(ct);
                await Write(pipe, Handshake, new { v = 1, client_id = clientId }, limit.Token);
                using var ready = await Read(pipe, limit.Token);
                return pipe;
            }
            catch (Exception e)
            {
                pipe.Dispose();
                if (ct.IsCancellationRequested || e is not (TimeoutException or IOException or OperationCanceledException or JsonException or UnauthorizedAccessException)) throw;
            }
        }
        return null;
    }

    static async Task Send(NamedPipeClientStream pipe, int pid, object activity, CancellationToken ct)
    {
        using var limit = Limit(ct);
        var nonce = Guid.NewGuid().ToString();
        await Write(pipe, Frame, new { cmd = "SET_ACTIVITY", args = new { pid, activity }, nonce }, limit.Token);
        while (true) // until the answer to this one
        {
            using var answer = await Read(pipe, limit.Token);
            if (answer.RootElement.TryGetProperty("nonce", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() == nonce) return;
        }
    }

    static CancellationTokenSource Limit(CancellationToken ct)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(AnswerTime);
        return limit;
    }

    static Task Write(Stream pipe, int kind, object message, CancellationToken ct) => Write(pipe, kind, JsonSerializer.SerializeToUtf8Bytes(message), ct);

    // A message: its kind and length (4 bytes each, little endian), then the JSON.
    static async Task Write(Stream pipe, int kind, byte[] json, CancellationToken ct)
    {
        var data = new byte[8 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(data, kind);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), json.Length);
        json.CopyTo(data, 8);
        await pipe.WriteAsync(data, ct);
    }

    static async Task<JsonDocument> Read(Stream pipe, CancellationToken ct)
    {
        var head = new byte[8];
        while (true)
        {
            await pipe.ReadExactlyAsync(head, ct);
            int kind = BinaryPrimitives.ReadInt32LittleEndian(head), length = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));
            if (length is < 0 or > 1 << 20) throw new IOException("Not Discord.");
            var json = new byte[length];
            await pipe.ReadExactlyAsync(json, ct);
            if (kind == Frame) return JsonDocument.Parse(json);
            if (kind == Ping) await Write(pipe, Pong, json, ct);
            else if (kind == Close) throw new IOException("Discord closed the connection: " + Encoding.UTF8.GetString(json));
        }
    }

    void Stop() { current?.Cancel(); current = null; }
    public void Dispose() => Stop();
}
