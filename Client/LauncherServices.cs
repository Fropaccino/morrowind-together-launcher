using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace TesVoice;

/// <summary>Talks to the relay's sign-in service (Discord login, character list, Play authorisation).</summary>
public sealed class AuthClient
{
    readonly HttpClient http;
    readonly string baseUrl;

    /// <summary>The server answered, but isn't the one this launcher knows at that address.</summary>
    public bool WrongIdentity { get; private set; }

    /// <summary>
    /// Always HTTPS. The server's certificate is its own, not from a certificate authority, so checkPin gets
    /// the SHA-256 of its public key and says if that's the server we know.
    /// </summary>
    public AuthClient(string host, int port, Func<string, bool> checkPin)
    {
        baseUrl = $"https://{host}:{port}";
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) =>
        {
            if (cert == null) return false;
            using var c = new System.Security.Cryptography.X509Certificates.X509Certificate2(cert);
            var pin = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(c.PublicKey.ExportSubjectPublicKeyInfo()));
            bool ok = checkPin(pin);
            WrongIdentity = !ok;
            return ok;
        };
        http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.Add("X-Launcher-Version", LauncherUpdater.Current.ToString());
        http.DefaultRequestHeaders.Add("X-Launcher-Hash", LauncherUpdater.OwnHash);
    }

    public record ServerConfig(bool Enabled, string DiscordClientId, string RedirectUri, string Scope, string? LauncherHash = null);
    public record Me(string DiscordName, List<string> Characters, List<CharacterDetails>? Details = null);
    public record CharacterDetails(string Name, int Level, string Race, string Class, long Played, long LastPlayed);

    public record ContentFile(string Name, List<string> Crcs);
    public record ContentDownload(string Title, string Url, string Folder, string? Note = null);
    /// <summary>A mod with only meshes/textures (no plugin): the launcher checks it's in mods\&lt;Folder&gt; and loads it.</summary>
    public record AssetMod(string Title, string Url, string Folder, bool Required = true, List<string>? Settings = null, List<string>? Needs = null, string? Note = null, List<string>? Parts = null);
    public record ContentInfo(List<ContentFile> Files, Dictionary<string, ContentDownload> Downloads, List<AssetMod>? Assets = null);

    /// <summary>The server's required plugin list (from requiredDataFiles.json), or null if unavailable.</summary>
    public async Task<ContentInfo?> GetContent()
    {
        try { return await http.GetFromJsonAsync<ContentInfo>(baseUrl + "/api/content", JsonOpts); }
        catch { return null; }
    }

    public record StatusPlayer(string Name, bool Voice, int Rank = 0);
    public record ServerStatus(List<StatusPlayer> Players, string News);

    /// <summary>Who's online and the server news, or null if the server can't be reached.</summary>
    public async Task<ServerStatus?> GetStatus()
    {
        try { return await http.GetFromJsonAsync<ServerStatus>(baseUrl + "/api/status", JsonOpts); }
        catch { return null; }
    }

    /// <summary>What to show on the player's Discord profile, or null if the server can't be reached (or is older than this).</summary>
    public async Task<DiscordPresence.Lines?> GetProfileLines(string token, string character)
    {
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/profile?character=" + Uri.EscapeDataString(character));
            msg.Headers.Authorization = new("Bearer", token);
            using var r = await http.SendAsync(msg);
            return r.IsSuccessStatusCode ? await r.Content.ReadFromJsonAsync<DiscordPresence.Lines>(JsonOpts) : null;
        }
        catch { return null; }
    }

    public async Task<ServerConfig?> GetConfig()
    {
        try { return await http.GetFromJsonAsync<ServerConfig>(baseUrl + "/api/config", JsonOpts); }
        catch { return null; }
    }

    static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    static async Task<string> ErrorText(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        try { using var d = JsonDocument.Parse(body); if (d.RootElement.TryGetProperty("detail", out var x)) return x.GetString() ?? body; } catch { }
        return string.IsNullOrWhiteSpace(body) ? $"{(int)r.StatusCode} {r.ReasonPhrase}" : body;
    }

    /// <summary>Full Discord sign-in: opens the browser, catches the redirect on 127.0.0.1, returns (token, name).</summary>
    public async Task<(string token, string discordName)> SignIn(ServerConfig cfg, CancellationToken ct)
    {
        var redirect = new Uri(cfg.RedirectUri);
        var state = Guid.NewGuid().ToString("N");
        var listener = new TcpListener(IPAddress.Loopback, redirect.Port);
        listener.Start();
        try
        {
            var url = "https://discord.com/oauth2/authorize?response_type=code" +
                      "&client_id=" + Uri.EscapeDataString(cfg.DiscordClientId) +
                      "&redirect_uri=" + Uri.EscapeDataString(cfg.RedirectUri) +
                      "&scope=" + Uri.EscapeDataString(cfg.Scope) +
                      "&state=" + state;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            string? code = null;
            while (code == null)
            {
                using var client = await listener.AcceptTcpClientAsync(ct);
                using var stream = client.GetStream();
                var buf = new byte[8192];
                int n = await stream.ReadAsync(buf, ct);
                var firstLine = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0]; // GET /callback?code=..&state=.. HTTP/1.1
                var path = firstLine.Split(' ').ElementAtOrDefault(1) ?? "";
                var query = System.Web.HttpUtility.ParseQueryString(path.Contains('?') ? path[(path.IndexOf('?') + 1)..] : "");
                string page;
                if (!path.StartsWith(redirect.AbsolutePath)) { page = ""; }
                else if (query["state"] != state) page = "Sign-in failed (state mismatch). Please try again from the launcher.";
                else if (query["error"] != null) page = "Sign-in was cancelled. You can close this tab.";
                else { code = query["code"]; page = "Signed in! You can close this tab and go back to the Morrowind Together launcher."; }
                var html = $"<html><body style='font-family:Georgia,serif;background:#140f0c;color:#ece2ce;text-align:center;padding-top:90px'><h2 style=\"color:#d6ae62;font-size:28px\">Morrowind Together</h2><p>{page}</p></body></html>";
                var bytes = Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(html)}\r\nConnection: close\r\n\r\n{html}");
                await stream.WriteAsync(bytes, ct);
                if (query["error"] != null) throw new OperationCanceledException("Sign-in was cancelled in the browser.");
            }

            var resp = await http.PostAsJsonAsync(baseUrl + "/api/login", new { code }, ct);
            if (!resp.IsSuccessStatusCode) throw new Exception(await ErrorText(resp));
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return (doc.RootElement.GetProperty("token").GetString()!, doc.RootElement.GetProperty("discordName").GetString()!);
        }
        finally { listener.Stop(); }
    }

    public async Task<Me?> GetMe(string token)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/me");
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp = await http.SendAsync(msg);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) return null;
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<Me>(JsonOpts);
    }

    /// <summary>Deletes one of this Discord account's characters on the server. Returns an error or null.</summary>
    public async Task<string?> DeleteCharacter(string token, string character)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/api/delete") { Content = JsonContent.Create(new { character }) };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            var resp = await http.SendAsync(msg);
            if (resp.StatusCode == HttpStatusCode.Unauthorized) return "Your Discord sign-in has expired. Please sign in again.";
            if (resp.StatusCode == HttpStatusCode.NotFound) return "The server is on an older version that can't delete characters yet.";
            return resp.IsSuccessStatusCode ? null : await ErrorText(resp);
        }
        catch (Exception ex) { return "Couldn't reach the server: " + ex.Message; }
    }

    /// <summary>F7 in game: asks the server to open the staff menu for this character.</summary>
    public Task RequestAdminMenu(string token, string character) => RequestMenu("/api/adminmenu", token, character);
    /// <summary>The player menu key in game: the same for the player menu.</summary>
    public Task RequestPlayerMenu(string token, string character) => RequestMenu("/api/playermenu", token, character);

    async Task RequestMenu(string path, string token, string character)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, baseUrl + path) { Content = JsonContent.Create(new { character }) };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try { using var _ = await http.SendAsync(msg); } catch { }
    }

    /// <summary>"Report a problem": the player's text and their game log (gzip) for the staff. Returns an error or null.</summary>
    public async Task<string?> SendReport(string token, string character, string text, byte[]? log)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/api/report") { Content = JsonContent.Create(new { character, text, log }) };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var resp = await http.SendAsync(msg);
            if (resp.StatusCode == HttpStatusCode.Unauthorized) return "Your Discord sign-in has expired. Please sign in again.";
            if (resp.StatusCode == HttpStatusCode.NotFound) return "The server is on an older version that can't take reports yet.";
            return resp.IsSuccessStatusCode ? null : await ErrorText(resp);
        }
        catch (Exception) { return "Couldn't reach the server. Is it online? You can also tell the staff on Discord."; }
    }

    /// <summary>Tells the server this Discord account is about to log in as the character. Returns an error or null.</summary>
    public async Task<string?> AuthorisePlay(string token, string character)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/api/play") { Content = JsonContent.Create(new { character }) };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp = await http.SendAsync(msg);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) return "Your Discord sign-in has expired. Please sign in again.";
        return resp.IsSuccessStatusCode ? null : await ErrorText(resp);
    }
}

/// <summary>Installs the TesVoice add-on (TesVoice.esp + icon) and enables it in the player's openmw.cfg.</summary>
/// <summary>
/// Makes the in-game chat readable: TES3MP's chat uses a tiny blocky font ("Russo", size 11).
/// Switches it to the game's own font (which follows the UI text size setting) and gives the
/// chat window a bigger default size. Keeps .original backups. Safe to run every launch.
/// </summary>
public static class ChatStyle
{
    public static void Ensure(string tes3mpFolder)
    {
        try
        {
            var mygui = Path.Combine(tes3mpFolder, "resources", "mygui");
            foreach (var name in new[] { "tes3mp_chat.layout", "tes3mp_chat.skin.xml" })
            {
                var path = Path.Combine(mygui, name);
                if (!File.Exists(path)) continue;
                var text = File.ReadAllText(path);
                if (!text.Contains("value=\"Russo\"")) continue;
                if (!File.Exists(path + ".original")) File.Copy(path, path + ".original");
                File.WriteAllText(path, text.Replace("value=\"Russo\"", "value=\"Default\""));
            }

            // Bigger list window (server menus such as backgrounds, trading and looting), only if it still
            // has TES3MP's default 400x400 size.
            var list = Path.Combine(mygui, "tes3mp_dialog_list.layout");
            if (File.Exists(list))
            {
                var text = File.ReadAllText(list);
                if (text.Contains("position=\"0 0 400 400\""))
                {
                    if (!File.Exists(list + ".original")) File.Copy(list, list + ".original");
                    text = text.Replace("position=\"0 0 400 400\"", "position=\"0 0 900 600\"")
                               .Replace("position=\"13 8 368 48\"", "position=\"13 8 868 48\"")
                               .Replace("position=\"13 56 368 290\"", "position=\"13 56 868 490\"")
                               .Replace("position=\"0 362 392 24\"", "position=\"0 562 892 24\"");
                    File.WriteAllText(list, text);
                }
            }

            // Bigger chat window, only if it still has TES3MP's default size.
            var cfg = Path.Combine(tes3mpFolder, "tes3mp-client-default.cfg");
            if (File.Exists(cfg))
            {
                var lines = File.ReadAllLines(cfg);
                bool inChat = false, inGeneral = false, changed = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    var t = lines[i].Trim();
                    if (t.StartsWith("["))
                    {
                        inChat = t.Equals("[Chat]", StringComparison.OrdinalIgnoreCase);
                        inGeneral = t.Equals("[General]", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }
                    // Log level 0 (TES3MP's default) writes a line for every actor and object update,
                    // which costs frame time. Level 1 drops those but keeps the lines NameTyper waits
                    // for ("New global map tile", "Sending ID_PLAYER_BASEINFO"): don't go to 2 or higher.
                    if (inGeneral && t.Replace(" ", "") == "logLevel=0") { lines[i] = "logLevel = 1"; changed = true; }
                    if (!inChat) continue;
                    if (t.Replace(" ", "") == "w=390") { lines[i] = "w = 600"; changed = true; }
                    else if (t.Replace(" ", "") == "h=250") { lines[i] = "h = 330"; changed = true; }
                    else if (t.Replace(" ", "") == "delay=5.0") { lines[i] = "delay = 10.0"; changed = true; }
                }
                if (changed)
                {
                    if (!File.Exists(cfg + ".original")) File.Copy(cfg, cfg + ".original");
                    File.WriteAllLines(cfg, lines);
                }
            }
        }
        catch (Exception) { /* cosmetic only: never block Play */ }
    }
}

public static class AddonInstaller
{
    static readonly string[] Files =
    {
        "TesVoice.esp", "meshes/tesvoice/speaking.nif", "textures/tesvoice_speaking.tga", "icons/tesvoice/speaking.tga"
    };

    public static string UserConfigPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "OpenMW", "openmw.cfg");

    /// <summary>Returns null on success, or a message for the player.</summary>
    public static string? Ensure(string tes3mpFolder)
    {
        var dataDir = Path.Combine(tes3mpFolder, "data");
        var asm = Assembly.GetExecutingAssembly();
        foreach (var f in Files)
        {
            var target = Path.Combine(dataDir, f.Replace('/', Path.DirectorySeparatorChar));
            using var res = asm.GetManifestResourceStream("addon/" + f);
            if (res == null) continue;
            using var ms = new MemoryStream();
            res.CopyTo(ms);
            var bytes = ms.ToArray();
            if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try { File.WriteAllBytes(target, bytes); }
            catch (IOException) { return "Close the game before pressing Play, so the launcher can update its game files."; }
        }

        var cfgPath = UserConfigPath;
        if (!File.Exists(cfgPath))
            return "Morrowind isn't set up for TES3MP yet. Click Install game: it finds your Morrowind and sets it up.";
        var lines = File.ReadAllLines(cfgPath).ToList();
        if (lines.Any(l => l.Trim().Equals("content=TesVoice.esp", StringComparison.OrdinalIgnoreCase))) return null;
        int insertAt = lines.FindLastIndex(l => l.TrimStart().StartsWith("content=", StringComparison.OrdinalIgnoreCase));
        int bloodmoon = lines.FindIndex(l => l.Trim().Equals("content=Bloodmoon.esm", StringComparison.OrdinalIgnoreCase));
        if (bloodmoon >= 0) insertAt = bloodmoon;
        lines.Insert(insertAt < 0 ? lines.Count : insertAt + 1, "content=TesVoice.esp");
        File.Copy(cfgPath, cfgPath + ".tesvoice-backup", true);
        File.WriteAllLines(cfgPath, lines);
        return null;
    }
}

/// <summary>
/// Gets the character name into the game. Our own build (from build 23) reads it from NameVariable and
/// shows no name box; it says so in its log. Other builds have no option for the name, so there we watch
/// the client log for the moment the world loads, then type it into the "Name" box.
/// </summary>
public static class NameTyper
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion U; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public KEYBDINPUT ki; [FieldOffset(0)] public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_UNICODE = 4, KEYEVENTF_SCANCODE = 8;
    const ushort SC_BACKSPACE = 0x0E, SC_ENTER = 0x1C;

    /// <summary>Environment variable with the character name, read by our game (apps/openmw/mwmp/Main.cpp).</summary>
    public const string NameVariable = "MT_CHARACTER_NAME";
    const string NameTaken = "Character name from the launcher:";
    public const string LoggingIn = "Logging you in...";

    public static string LogDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "OpenMW");

    public static async Task Run(Process game, string name, Action<string> status, CancellationToken ct)
    {
        var started = DateTime.Now.AddSeconds(-5);
        string? log = null;
        long readPos = 0;
        var text = new StringBuilder();
        var deadline = DateTime.Now.AddMinutes(3);

        async Task<bool> WaitFor(string marker, TimeSpan timeout)
        {
            var until = DateTime.Now + timeout;
            while (DateTime.Now < until && !ct.IsCancellationRequested && !game.HasExited)
            {
                log ??= Directory.Exists(LogDir)
                    ? new DirectoryInfo(LogDir).GetFiles("tes3mp-client-*.log").Where(f => f.CreationTime >= started).OrderByDescending(f => f.CreationTime).FirstOrDefault()?.FullName
                    : null;
                if (log != null)
                {
                    using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    fs.Seek(readPos, SeekOrigin.Begin);
                    using var sr = new StreamReader(fs);
                    text.Append(await sr.ReadToEndAsync());
                    readPos = fs.Position;
                    if (text.ToString().Contains(marker)) return true;
                }
                await Task.Delay(100, ct);
            }
            return false;
        }

        status("Waiting for the game to load...");
        if (!await WaitFor("New global map tile", deadline - DateTime.Now)) { status("The game is taking long to load. If it asks for a name, type your character's name."); return; }

        // The game writes this line while it starts, so it's there by now if there won't be a name box.
        if (text.ToString().Contains(NameTaken))
        {
            status(LoggingIn);
            return;
        }

        // The name box opens a moment after the map loads. Type early and retry quickly:
        // each try clears the box first, so a try that lands too early does no harm.
        status("Entering your name...");
        await Task.Delay(300, ct);
        for (int attempt = 0; attempt < 12; attempt++)
        {
            if (game.HasExited) return;
            if (!IsGameForeground(game))
            {
                Focus(game);
                await Task.Delay(100, ct);
                if (!IsGameForeground(game)) { status("Click the game window so the launcher can enter your name..."); await Task.Delay(500, ct); continue; }
            }
            await TypeName(name, ct);
            if (await WaitFor("Sending ID_PLAYER_BASEINFO to server", TimeSpan.FromMilliseconds(attempt < 4 ? 500 : 1200)))
            {
                status("Entered your name. " + LoggingIn);
                return;
            }
        }
        status("Couldn't enter your name automatically. Type it in the game.");
    }

    static void Focus(Process game)
    {
        game.Refresh();
        if (game.MainWindowHandle != IntPtr.Zero) SetForegroundWindow(game.MainWindowHandle);
    }

    static bool IsGameForeground(Process game)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid == game.Id;
    }

    // The game (SDL) reads hardware scan codes, so Backspace and Enter are sent as scan codes;
    // a virtual-key-only Enter is ignored by the game, which is why OK wasn't pressed before.
    static async Task TypeName(string name, CancellationToken ct)
    {
        var inputs = new List<INPUT>();
        for (int i = 0; i < 32; i++) { inputs.Add(Key(0, SC_BACKSPACE, KEYEVENTF_SCANCODE)); inputs.Add(Key(0, SC_BACKSPACE, KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP)); }
        foreach (var ch in name) { inputs.Add(Key(0, ch, KEYEVENTF_UNICODE)); inputs.Add(Key(0, ch, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP)); }
        Send(inputs);
        await Task.Delay(60, ct); // let the game draw the text before confirming
        Send(new List<INPUT> { Key(0, SC_ENTER, KEYEVENTF_SCANCODE) });
        await Task.Delay(30, ct);
        Send(new List<INPUT> { Key(0, SC_ENTER, KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP) });
    }

    static void Send(List<INPUT> inputs) => SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());

    static INPUT Key(ushort vk, ushort scan, uint flags) =>
        new() { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } } };
}


/// <summary>
/// Makes the player's game match the server's plugin list: finds each required plugin (in the
/// configured data folders or under &lt;TES3MP&gt;\mods), checks it's the server's version, adds its
/// folder as a data= line and writes the content= lines in the server's order.
/// </summary>
public static class ContentSetup
{
    public sealed record Problem(string Message, string? Url, string? FolderToCreate);

    static readonly HashSet<string> BaseGame = new(StringComparer.OrdinalIgnoreCase) { "Morrowind.esm", "Tribunal.esm", "Bloodmoon.esm" };

    public static Problem? Ensure(string tes3mpFolder, AuthClient.ContentInfo info, Dictionary<string, string> crcCache, Action<string> status)
    {
        var cfgPath = AddonInstaller.UserConfigPath;
        if (!File.Exists(cfgPath))
            return new("Morrowind isn't set up for TES3MP yet. Click Install game: it finds your Morrowind and sets it up.", null, null);
        var original = File.ReadAllLines(cfgPath).ToList();
        var lines = new List<string>(original);

        var dataDirs = lines.Where(IsData).Select(l => Unquote(l.Substring(l.IndexOf('=') + 1))).ToList();
        dataDirs.Insert(0, Path.Combine(tes3mpFolder, "data"));
        var modsDir = Path.Combine(tes3mpFolder, "mods");
        var newDataDirs = new List<string>();

        foreach (var file in info.Files)
        {
            if (file.Name.Equals("TesVoice.esp", StringComparison.OrdinalIgnoreCase)) continue; // installed by the launcher
            // OpenMW uses the copy in the LAST data folder that has the file (later folders win).
            var path = dataDirs.Concat(newDataDirs).Select(d => Path.Combine(d, file.Name)).LastOrDefault(File.Exists);
            info.Downloads.TryGetValue(file.Name, out var dl);
            if (path == null && !BaseGame.Contains(file.Name) && Directory.Exists(modsDir))
            {
                path = FindUnder(modsDir, file.Name, 4);
                if (path != null) newDataDirs.Add(Path.GetDirectoryName(path)!);
            }
            if (path == null)
            {
                if (BaseGame.Contains(file.Name))
                    return new($"{file.Name} wasn't found. Run openmw-launcher.exe in your TES3MP folder once, point it at your Morrowind install, then try again.", null, null);
                var title = dl?.Title ?? file.Name;
                var folder = Path.Combine(modsDir, dl?.Folder ?? Path.GetFileNameWithoutExtension(file.Name));
                return new($"This server needs {title} ({file.Name}).\n\nDownload it, then extract it into:\n{folder}\n\nPress Play again when it's there.", dl?.Url, folder);
            }
            if (BaseGame.Contains(file.Name) || file.Crcs.Count == 0) continue;

            status($"Checking {file.Name}...");
            var crc = Crc(path, crcCache);
            if (!file.Crcs.Any(c => c.Equals(crc, StringComparison.OrdinalIgnoreCase)) && Directory.Exists(modsDir))
            {
                // Often an older copy from an earlier mod setup (e.g. in Data Files) is found first. If the
                // right version is in mods\, add its folder last so the game uses that one instead.
                var good = FindAllUnder(modsDir, file.Name, 4).FirstOrDefault(p =>
                    !p.Equals(path, StringComparison.OrdinalIgnoreCase) && file.Crcs.Any(c => c.Equals(Crc(p, crcCache), StringComparison.OrdinalIgnoreCase)));
                if (good != null)
                {
                    var dir = Path.GetDirectoryName(good)!;
                    // Re-add it at the end even if it's already listed earlier, so it wins.
                    lines.RemoveAll(l => IsData(l) && SameDir(Unquote(l.Substring(l.IndexOf('=') + 1)), dir));
                    newDataDirs.RemoveAll(d => SameDir(d, dir));
                    newDataDirs.Add(dir);
                    path = good; crc = Crc(good, crcCache);
                }
            }
            if (!file.Crcs.Any(c => c.Equals(crc, StringComparison.OrdinalIgnoreCase)))
            {
                var title = dl?.Title ?? file.Name;
                return new($"Your {file.Name} is a different version from the server's.\n\nDownload the current {title} and extract it over your copy in:\n{Path.GetDirectoryName(path)}", dl?.Url, null);
            }
        }

        // Asset-only mods (meshes/textures, no plugin) in mods\<Folder>. They go after the plugin
        // folders so their files replace the ones from Tamriel_Data etc.
        var assetDirs = new List<string>();
        var modSettings = new List<string>();
        foreach (var asset in info.Assets ?? new())
        {
            var folder = Path.Combine(modsDir, asset.Folder);
            var root = FindAssetRoot(folder, 2);
            var missing = root == null ? null : MissingParts(root, asset);
            if (root != null && missing != null)
            {
                if (!asset.Required) continue;
                var note = string.IsNullOrWhiteSpace(asset.Note) ? "" : asset.Note.Trim() + "\n\n";
                return new($"{asset.Title} isn't complete: its {missing} folder is missing from\n{root}\n\n{note}Download the rest of it (Get mods can unpack it for you), then press Play again.", asset.Url, folder);
            }
            if (root == null)
            {
                if (!asset.Required) continue;
                return new($"This server needs {asset.Title}.\n\nDownload its main files, then extract them into:\n{folder}\n\n(the meshes and textures folders go directly inside it). Press Play again when it's there.", asset.Url, folder);
            }
            assetDirs.Add(root);
            foreach (var setting in asset.Settings ?? new()) modSettings.Add(setting);
        }
        var characterWidth = SlimCharacters.Width(modSettings);
        modSettings.RemoveAll(s => s.StartsWith("Launcher|", StringComparison.OrdinalIgnoreCase)); // for the launcher, not the game
        GraphicsConfig.SetUpNewPlayer(tes3mpFolder);
        ApplyModSettings(tes3mpFolder, modSettings);

        // data= lines for newly found folders, after the existing ones.
        if (newDataDirs.Count > 0)
        {
            int at = lines.FindLastIndex(IsData);
            at = at < 0 ? 0 : at + 1;
            foreach (var d in newDataDirs) lines.Insert(at++, $"data=\"{d.Replace('\\', '/')}\"");
        }
        foreach (var d in assetDirs)
        {
            var norm = Path.GetFullPath(d).TrimEnd('\\', '/');
            bool present = lines.Where(IsData).Any(l =>
            {
                try { return Path.GetFullPath(Unquote(l.Substring(l.IndexOf('=') + 1))).TrimEnd('\\', '/').Equals(norm, StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            });
            if (present) continue;
            int at = lines.FindLastIndex(IsData);
            at = at < 0 ? 0 : at + 1;
            lines.Insert(at, $"data=\"{d.Replace('\\', '/')}\"");
        }

        // OpenMW 0.47 puts "textures\" in front of every texture path in a mesh, so meshes that use
        // "bookart\..." images (OAAB's wall maps) show up pink. Copy those images to
        // mods\_BookartFix\textures\bookart and add that folder.
        try
        {
            var fixDir = Path.Combine(modsDir, "_BookartFix");
            var archives = lines.Where(l => l.TrimStart().StartsWith("fallback-archive=", StringComparison.OrdinalIgnoreCase))
                .Select(l => Unquote(l.Substring(l.IndexOf('=') + 1))).ToList();
            var allDirs = dataDirs.Concat(newDataDirs).Concat(assetDirs).Where(d => !SameDir(d, fixDir)).ToList();
            if (BookartFix.Build(fixDir, allDirs, archives, status))
            {
                bool present = lines.Where(IsData).Any(l => SameDir(Unquote(l.Substring(l.IndexOf('=') + 1)), fixDir));
                if (!present)
                {
                    int at = lines.FindLastIndex(IsData);
                    at = at < 0 ? 0 : at + 1;
                    lines.Insert(at, $"data=\"{fixDir.Replace('\\', '/')}\"");
                }
            }
        }
        catch { }

        // Narrower collision boxes for people, when the server asks for them. The folder goes last, so its skeletons win.
        try
        {
            var slimDir = Path.Combine(modsDir, SlimCharacters.FolderName);
            var archives = lines.Where(l => l.TrimStart().StartsWith("fallback-archive=", StringComparison.OrdinalIgnoreCase))
                .Select(l => Unquote(l.Substring(l.IndexOf('=') + 1))).ToList();
            lines.RemoveAll(l => IsData(l) && Path.GetFileName(Unquote(l.Substring(l.IndexOf('=') + 1)).TrimEnd('\\', '/')).Equals(SlimCharacters.FolderName, StringComparison.OrdinalIgnoreCase)); // an earlier install's too
            var allDirs = lines.Where(IsData).Select(l => Unquote(l.Substring(l.IndexOf('=') + 1))).Prepend(Path.Combine(tes3mpFolder, "data")).ToList();
            if (characterWidth is float width)
            {
                if (SlimCharacters.Build(slimDir, allDirs, archives, width))
                    lines.Insert(lines.FindLastIndex(IsData) + 1, $"data=\"{slimDir.Replace('\\', '/')}\"");
                else status("Couldn't set up the narrower characters. The game still works, but doorways may be blocked more often.");
            }
        }
        catch { }

        // Archive-invalidation BSAs (made by the original game's tools/mod managers) are empty
        // dummies that OpenMW can't read ("Could not find file \dummy.dds in BSA"). OpenMW doesn't
        // need them, so drop them from the archive list.
        lines.RemoveAll(l => l.TrimStart().StartsWith("fallback-archive=", StringComparison.OrdinalIgnoreCase) &&
                             l.Contains("invalidation", StringComparison.OrdinalIgnoreCase));

        // content= lines: exactly the server's list, in its order (TES3MP requires a match).
        int first = lines.FindIndex(IsContent);
        lines.RemoveAll(IsContent);
        if (first < 0 || first > lines.Count) first = lines.Count;
        lines.InsertRange(first, info.Files.Select(f => "content=" + f.Name));

        if (!lines.SequenceEqual(original))
        {
            File.Copy(cfgPath, cfgPath + ".launcher-backup", true);
            File.WriteAllLines(cfgPath, lines);
        }
        return null;
    }

    /// <summary>
    /// Some asset mods only work with an OpenMW option turned on (Weapon Sheathing needs
    /// [Game] weapon sheathing and use additional anim sources). The server lists them as
    /// "Section|key=value"; only the ones that differ are written to settings.cfg.
    /// </summary>
    static void ApplyModSettings(string tes3mpFolder, List<string> settings)
    {
        if (settings.Count == 0) return;
        try
        {
            var cfg = new GraphicsConfig(tes3mpFolder);
            bool changed = false;
            foreach (var s in settings)
            {
                int bar = s.IndexOf('|'), eq = s.IndexOf('=');
                if (bar <= 0 || eq <= bar + 1) continue;
                string section = s[..bar].Trim(), key = s[(bar + 1)..eq].Trim(), value = s[(eq + 1)..].Trim();
                if (section.Length == 0 || key.Length == 0 || section.Contains(']') || key.Contains('\n') || value.Contains('\n')) continue;
                if (cfg.Get(section, key).Equals(value, StringComparison.OrdinalIgnoreCase)) continue;
                cfg.Set(section, key, value);
                changed = true;
            }
            if (changed) cfg.Save();
        }
        catch { }
    }

    /// <summary>
    /// Creates &lt;TES3MP&gt;\mods\&lt;Folder&gt; for every mod the server needs, with a shortcut to its
    /// download page, so players only have to extract each download into the right folder.
    /// Folders that already have files in them are left alone.
    /// </summary>
    /// <summary>What PrepareModFolders did: a line for the launcher's status, or null when there's nothing to say.</summary>
    public sealed record FolderReport(int Created, int Failed, string? Message);

    public static FolderReport PrepareModFolders(string tes3mpFolder, AuthClient.ContentInfo info)
    {
        if (string.IsNullOrWhiteSpace(tes3mpFolder) || !File.Exists(Path.Combine(tes3mpFolder, "tes3mp.exe")))
            return new(0, 0, "Set your TES3MP folder in Settings, or click Install game to get it.");
        var mods = Path.Combine(tes3mpFolder, "mods");
        var wanted = info.Downloads.Values.Select(d => (d.Title, d.Url, d.Folder))
            .Concat((info.Assets ?? new()).Select(a => (a.Title, a.Url, a.Folder)));
        int created = 0, failed = 0;
        Exception? firstError = null;
        foreach (var (title, url, folder) in wanted)
        {
            if (string.IsNullOrWhiteSpace(folder) || folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            try
            {
                var dir = Path.Combine(mods, folder);
                bool isNew = !Directory.Exists(dir);
                if (!isNew && Directory.EnumerateFileSystemEntries(dir).Any(e => !e.EndsWith(".url", StringComparison.OrdinalIgnoreCase))) continue;
                Directory.CreateDirectory(dir);
                if (!Directory.Exists(dir)) throw new IOException("the folder wasn't created");
                if (isNew) created++;
                if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    var safe = string.Concat(title.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
                    var link = Path.Combine(dir, $"Download {safe} here.url");
                    if (!File.Exists(link)) File.WriteAllText(link, $"[InternetShortcut]\r\nURL={url}\r\n");
                }
            }
            catch (Exception ex) { failed++; firstError ??= ex; }
        }
        if (failed > 0)
        {
            string why = firstError is UnauthorizedAccessException || firstError is IOException
                ? "Windows didn't allow it. If TES3MP is in Program Files, move it somewhere like C:\\Games\\TES3MP. If Windows Security said it blocked a change (Controlled folder access), allow Morrowind Together Launcher there, or move TES3MP out of Documents or Desktop."
                : firstError?.Message ?? "";
            return new(created, failed, $"Couldn't make {(failed == 1 ? "a mod folder" : $"{failed} mod folders")} in {mods}. {why}");
        }
        return new(created, 0, created == 0 ? null
            : created == 1 ? $"Made a mod folder in {mods}, with a download link inside."
            : $"Made {created} mod folders in {mods}, each with a download link inside.");
    }

    /// <summary>
    /// Looks for tes3mp.exe in the usual places (and a folder or two down), for players who haven't
    /// picked their TES3MP folder yet or picked the folder above it.
    /// </summary>
    public static string? FindTes3mp(string? hint)
    {
        static string? Search(string dir, int depth)
        {
            try
            {
                if (!Directory.Exists(dir)) return null;
                if (File.Exists(Path.Combine(dir, "tes3mp.exe"))) return dir;
                if (depth == 0) return null;
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (name.StartsWith("$") || name.Equals("Windows", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".")) continue;
                    var found = Search(sub, depth - 1);
                    if (found != null) return found;
                }
            }
            catch { }
            return null;
        }
        if (!string.IsNullOrWhiteSpace(hint))
        {
            var near = Search(hint, 2);
            if (near != null) return near;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var places = new List<(string, int)>
        {
            (Path.Combine(home, "Desktop"), 2), (Path.Combine(home, "Downloads"), 2), (Path.Combine(home, "Documents"), 2),
            (Path.Combine(home, "OneDrive", "Desktop"), 2), (Path.Combine(home, "OneDrive", "Documents"), 2), (home, 1),
        };
        foreach (var drive in DriveInfo.GetDrives())
        {
            try { if (drive.DriveType == DriveType.Fixed && drive.IsReady) places.Add((drive.RootDirectory.FullName, 2)); } catch { }
        }
        foreach (var (dir, depth) in places)
        {
            var found = Search(dir, depth);
            if (found != null) return found;
        }
        return null;
    }

    internal static bool IsData(string l) => l.TrimStart().StartsWith("data=", StringComparison.OrdinalIgnoreCase);
    static bool IsContent(string l) => l.TrimStart().StartsWith("content=", StringComparison.OrdinalIgnoreCase);

    internal static string Unquote(string v)
    {
        v = v.Trim();
        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"') v = v[1..^1].Replace("&&", "&").Replace("&\"", "\"");
        return v;
    }

    /// <summary>The folder (dir itself or one a level or two down) that holds meshes\ or textures\.</summary>
    /// <summary>The first folder the asset mod needs (its Needs list) that isn't in root, or null when all are there.</summary>
    internal static string? MissingParts(string root, AuthClient.AssetMod asset)
    {
        foreach (var need in asset.Needs ?? new())
        {
            if (string.IsNullOrWhiteSpace(need) || need.Contains("..")) continue;
            if (!Directory.Exists(Path.Combine(root, need))) return need;
        }
        return null;
    }

    internal static string? FindAssetRoot(string dir, int depth)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            if (Directory.Exists(Path.Combine(dir, "meshes")) || Directory.Exists(Path.Combine(dir, "textures"))) return dir;
            if (depth == 0) return null;
            foreach (var sub in Directory.GetDirectories(dir))
            {
                var found = FindAssetRoot(sub, depth - 1);
                if (found != null) return found;
            }
        }
        catch { }
        return null;
    }

    static bool SameDir(string a, string b)
    {
        try { return Path.GetFullPath(a).TrimEnd('\\', '/').Equals(Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    internal static List<string> FindAllUnder(string dir, string fileName, int depth)
    {
        var found = new List<string>();
        try
        {
            var direct = Path.Combine(dir, fileName);
            if (File.Exists(direct)) found.Add(direct);
            if (depth > 0) foreach (var sub in Directory.GetDirectories(dir)) found.AddRange(FindAllUnder(sub, fileName, depth - 1));
        }
        catch { }
        return found;
    }

    static string? FindUnder(string dir, string fileName, int depth)
    {
        try
        {
            var direct = Path.Combine(dir, fileName);
            if (File.Exists(direct)) return direct;
            if (depth == 0) return null;
            foreach (var sub in Directory.GetDirectories(dir))
            {
                var found = FindUnder(sub, fileName, depth - 1);
                if (found != null) return found;
            }
        }
        catch { }
        return null;
    }

    internal static string Crc(string path, Dictionary<string, string> cache)
    {
        var fi = new FileInfo(path);
        var key = $"{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        lock (cache) if (cache.TryGetValue(key, out var hit)) return hit;
        var crc = new System.IO.Hashing.Crc32();
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
            crc.Append(fs);
        var value = "0x" + crc.GetCurrentHashAsUInt32().ToString("X8");
        lock (cache)
        {
            foreach (var old in cache.Keys.Where(k => k.StartsWith(fi.FullName.ToLowerInvariant() + "|")).ToList()) cache.Remove(old);
            cache[key] = value;
        }
        return value;
    }
}

/// <summary>
/// Copies every "bookart\..." image (from the game's BSAs and loose bookart folders) to
/// &lt;fixDir&gt;\textures\bookart, where OpenMW 0.47 looks for them when a mesh uses them.
/// </summary>
public static class BookartFix
{
    public static bool Build(string fixDir, List<string> dataDirs, List<string> archives, Action<string> status)
    {
        var target = Path.Combine(fixDir, "textures", "bookart");
        var files = new Dictionary<string, Func<byte[]>>(StringComparer.OrdinalIgnoreCase);
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        // BSAs first (later archives win), then loose folders (later data folders win), like OpenMW.
        foreach (var name in archives)
        {
            var bsa = dataDirs.Select(d => Path.Combine(d, name)).LastOrDefault(File.Exists);
            if (bsa == null) continue;
            try
            {
                foreach (var (rel, offset, size) in ReadBsa(bsa, "bookart\\"))
                {
                    var path = bsa; long off = offset; int len = size;
                    files[rel] = () =>
                    {
                        using var fs = File.OpenRead(path);
                        fs.Seek(off, SeekOrigin.Begin);
                        var buf = new byte[len];
                        fs.ReadExactly(buf);
                        return buf;
                    };
                    sizes[rel] = len;
                }
            }
            catch { }
        }
        foreach (var dir in dataDirs)
        {
            try
            {
                var src = Path.Combine(dir, "bookart");
                if (!Directory.Exists(src)) continue;
                foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(src, f);
                    var path = f;
                    files[rel] = () => File.ReadAllBytes(path);
                    sizes[rel] = new FileInfo(f).Length;
                }
            }
            catch { }
        }
        if (files.Count == 0) return false;

        bool told = false;
        foreach (var (rel, read) in files)
        {
            try
            {
                var dest = Path.Combine(target, rel);
                var fi = new FileInfo(dest);
                if (fi.Exists && fi.Length == sizes[rel]) continue;
                if (!told) { status("Setting up book and map pictures..."); told = true; }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.WriteAllBytes(dest, read());
            }
            catch { }
        }
        return Directory.Exists(target);
    }

    /// <summary>Entries under a folder ("bookart\") in a Morrowind (TES3) BSA: path below it, data offset, size.</summary>
    internal static IEnumerable<(string Rel, long Offset, int Size)> ReadBsa(string path, string folder)
    {
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);
        if (br.ReadUInt32() != 0x100) yield break;
        uint hashOffset = br.ReadUInt32();
        int count = br.ReadInt32();
        if (count <= 0 || count > 1_000_000) yield break;
        var recs = new (int Size, int Offset)[count];
        for (int i = 0; i < count; i++) recs[i] = (br.ReadInt32(), br.ReadInt32());
        var nameOffs = new int[count];
        for (int i = 0; i < count; i++) nameOffs[i] = br.ReadInt32();
        var names = br.ReadBytes((int)hashOffset - count * 12);
        long dataStart = 12 + hashOffset + count * 8L;
        for (int i = 0; i < count; i++)
        {
            int start = nameOffs[i], end = Array.IndexOf(names, (byte)0, start);
            if (start < 0 || start >= names.Length) continue;
            if (end < 0) end = names.Length;
            var name = System.Text.Encoding.Latin1.GetString(names, start, end - start);
            if (!name.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;
            var rel = name.Substring(folder.Length);
            if (rel.Length == 0 || rel.Contains("..")) continue;
            yield return (rel, dataStart + recs[i].Offset, recs[i].Size);
        }
    }
}
