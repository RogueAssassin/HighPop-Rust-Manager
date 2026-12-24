using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using HighPop.Models;

namespace HighPop.Services;

/// <summary>
/// Lightweight embedded HTTP server exposing a REST API + single-page UI.
/// Uses HttpListener (no ASP.NET Core dependency).
/// </summary>
public class WebApiService : IDisposable
{
    private HttpListener?  _listener;
    private CancellationTokenSource? _cts;
    private Task?          _serverTask;
    private readonly Dictionary<string, DateTime> _lastPublicWake = new();
    private static readonly TimeSpan PublicWakeCooldown = TimeSpan.FromSeconds(60);

    public bool   IsRunning   { get; private set; }
    public int    Port        { get; private set; } = 8765;
    // Fallback single token (used when UserService is not available)
    public string Token       { get; private set; } = string.Empty;

    // Injected for user management
    public UserService? Users { get; set; }

    // Callbacks wired by MainViewModel
    public Func<IEnumerable<GameServer>>?                   GetServers    { get; set; }
    public Func<string, Task>?                              StartServer   { get; set; }
    public Func<string, Task>?                              StopServer    { get; set; }
    public Func<string, Task>?                              RestartServer { get; set; }
    public Func<string, Task>?                              UpdateServer  { get; set; }
    public Func<string, Task>?                              BackupServer  { get; set; }
    public Func<string, string, Task>?                      SendCmd       { get; set; }
    public Func<SystemMetrics>?                             GetMetrics    { get; set; }
    public Func<(double inKbs, double outKbs)>?             GetNetwork    { get; set; }
    /// <summary>Returns log lines for a server starting at the given offset index.</summary>
    public Func<string, int, (List<string> lines, List<string> types, int nextOffset)>? GetLog { get; set; }
    /// <summary>Returns uptime string for a running server, or null.</summary>
    public Func<string, string?>? GetUptime { get; set; }
    /// <summary>Returns online player list for a server (name, steamId, ping, connectedSeconds).</summary>
    public Func<string, IEnumerable<Models.OnlinePlayer>>? GetOnlinePlayers { get; set; }
    /// <summary>Returns list of backup entries for a server.</summary>
    public Func<string, IEnumerable<(string fileName, string sizeText, DateTime createdAt)>>? GetBackups { get; set; }
    /// <summary>Restores a backup by filename for a server. Returns error message or null on success.</summary>
    public Func<string, string, Task<string?>>? RestoreBackup { get; set; }
    public Func<string, int, IEnumerable<(DateTime time, double cpu, long memMb)>>? GetPerfSamples { get; set; }
    /// <summary>Save a note for a server. Returns error or null on success.</summary>
    public Func<string, string, Task<string?>>? SaveNote { get; set; }
    /// <summary>Returns all scheduled tasks.</summary>
    public Func<IEnumerable<ScheduledTask>>? GetScheduledTasks { get; set; }
    /// <summary>Manually trigger a scheduled task by id. Returns error or null on success.</summary>
    public Func<string, Task<string?>>? RunScheduledTask { get; set; }
    /// <summary>Returns all log lines for a server (for download).</summary>
    public Func<string, IEnumerable<string>>? GetFullLog { get; set; }

    /// <summary>True when listener bound to all interfaces (reachable from network); false = localhost only.</summary>
    public bool BoundToAllInterfaces { get; private set; }

    /// <summary>True when the web dashboard and full REST API are enabled. False = slave-only mode (master/slave comms still work).</summary>
    public bool DashboardEnabled { get; set; } = false;

    public void Start(int port, string token, bool allowRemote = false)
    {
        if (port is <= 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "Web API port must be between 1 and 65535.");
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Web API cannot start without an access token.");
        Stop();
        Port  = port;
        Token = token;

        if (!allowRemote)
        {
            // Default: answer only on this machine. Needs no firewall rule and no administrator rights.
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{port}/");
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            BoundToAllInterfaces = false;
            _cts        = new CancellationTokenSource();
            _serverTask = Task.Run(() => ListenLoop(_cts.Token));
            IsRunning   = true;
            return;
        }

        // Ensure Windows Firewall allows inbound traffic on this port
        AddFirewallRule(port);

        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://+:{port}/");
        try
        {
            _listener.Start();
            BoundToAllInterfaces = true;
        }
        catch (HttpListenerException)
        {
            // Try to register the URL ACL so non-admin processes can bind to all interfaces
            RegisterUrlAcl(port);

            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://+:{port}/");
            try
            {
                _listener.Start();
                BoundToAllInterfaces = true;
            }
            catch
            {
                // Still failing — fall back to localhost only
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://localhost:{port}/");
                _listener.Start();
                BoundToAllInterfaces = false;
            }
        }

        _cts        = new CancellationTokenSource();
        _serverTask = Task.Run(() => ListenLoop(_cts.Token));
        IsRunning   = true;
    }

    private int _firewallPort;

    private void AddFirewallRule(int port)
    {
        if (!OperatingSystem.IsWindows()) return; // Windows Firewall only; on Linux open the port yourself
        try
        {
            var name = FirewallRuleName(port);
            // Remove old rule first (ignore errors), then add fresh. The API is plain HTTP with a
            // bearer token, so the rule only admits the local network (master/slave on a LAN).
            // Reaching it from the internet needs a deliberate rule, ideally behind a VPN or TLS proxy.
            RunNetsh($"advfirewall firewall delete rule name=\"{name}\"");
            RunNetsh($"advfirewall firewall add rule name=\"{name}\" dir=in action=allow protocol=TCP localport={port} remoteip=LocalSubnet");
            _firewallPort = port;
        }
        catch { }
    }

    private void RemoveFirewallRule()
    {
        if (_firewallPort == 0) return;
        try { RunNetsh($"advfirewall firewall delete rule name=\"{FirewallRuleName(_firewallPort)}\""); }
        catch { }
        _firewallPort = 0;
    }

    private static string FirewallRuleName(int port) => $"HighPop Web API port {port}";

    private static void RegisterUrlAcl(int port)
    {
        if (!OperatingSystem.IsWindows()) return; // URL ACLs are a Windows HTTP.sys concept
        // "Everyone" is localized on non-English Windows — try English first,
        // then the built-in SID-backed alias that netsh accepts on all locales.
        foreach (var user in new[] { "Everyone", "\\Everyone", "NT AUTHORITY\\Authenticated Users" })
        {
            try
            {
                RunNetsh($"http add urlacl url=http://+:{port}/ user=\"{user}\"");
                return; // stop on first success
            }
            catch { }
        }
    }

    private static void RunNetsh(string args)
    {
        using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("netsh", args)
        {
            UseShellExecute        = false,
            CreateNoWindow         = true,
            RedirectStandardOutput = true,
        });
        proc?.WaitForExit(4000);
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        _listener = null;
        // Do not leave an allow rule behind for a port the API no longer listens on.
        RemoveFirewallRule();
        IsRunning = false;
    }

    private async Task ListenLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener!.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleRequest(ctx), ct)
                    .ContinueWith(t => Console.WriteLine($"[HighPop] API request error: {t.Exception?.InnerException?.Message}"),
                        TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    private const long MaxRequestBodyBytes = 64 * 1024;
    private const int  MaxAuthFailures     = 10;
    private static readonly TimeSpan AuthFailureWindow = TimeSpan.FromMinutes(10);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Count, DateTime FirstUtc)> _authFailures = new();

    /// <summary>Counts a failed token for this address; true when the address is now locked out.</summary>
    private bool RegisterAuthFailure(string remote)
    {
        var now = DateTime.UtcNow;
        var entry = _authFailures.AddOrUpdate(remote, (1, now), (_, e) =>
            now - e.FirstUtc > AuthFailureWindow ? (1, now) : (e.Count + 1, e.FirstUtc));
        return entry.Count > MaxAuthFailures;
    }

    private bool IsAuthLocked(string remote)
        => _authFailures.TryGetValue(remote, out var e)
           && e.Count > MaxAuthFailures
           && DateTime.UtcNow - e.FirstUtc <= AuthFailureWindow;

    private async Task HandleRequest(HttpListenerContext ctx)
    {
        var req  = ctx.Request;
        var resp = ctx.Response;
        resp.Headers["Access-Control-Allow-Origin"]  = "*";
        resp.Headers["Access-Control-Allow-Methods"] = "GET,POST,OPTIONS";
        resp.Headers["Access-Control-Allow-Headers"] = "Authorization,Content-Type";

        if (req.HttpMethod == "OPTIONS") { resp.StatusCode = 204; resp.Close(); return; }

        var path = req.Url?.AbsolutePath.TrimEnd('/') ?? "/";

        if (req.HttpMethod == "GET" && path == "/favicon.ico")
        {
            await SendLogoAsync(resp);
            return;
        }

        // Dashboard sign-in with a user name and password. Returns that user's token, so the page then
        // talks to /api exactly as it does after pasting a token. Shares the token lock-out: misses
        // cost half a second each and an address with too many is refused for ten minutes.
        if (req.HttpMethod == "POST" && path == "/auth/login")
        {
            if (!DashboardEnabled) { resp.StatusCode = 403; await SendJson(resp, new { error = "Disabled" }); return; }
            var from = req.RemoteEndPoint?.Address?.ToString() ?? "?";
            if (IsAuthLocked(from))
            {
                resp.StatusCode = 429;
                await SendJson(resp, new { error = "Too many failed attempts. Try again later." });
                return;
            }
            if (req.ContentLength64 < 0 || req.ContentLength64 > 4096)
            {
                resp.StatusCode = 413;
                await SendJson(resp, new { error = "Request body too large" });
                return;
            }
            string loginName = string.Empty, loginPassword = string.Empty;
            try
            {
                using var loginReader = new System.IO.StreamReader(req.InputStream);
                using var loginDoc = JsonDocument.Parse(await loginReader.ReadToEndAsync());
                loginName = loginDoc.RootElement.TryGetProperty("username", out var u) ? u.GetString() ?? "" : "";
                loginPassword = loginDoc.RootElement.TryGetProperty("password", out var p) ? p.GetString() ?? "" : "";
            }
            catch (JsonException) { /* treated as a failed sign-in below */ }

            WgsUser? loginUser = null;
            if (loginName.Length > 0 && loginPassword.Length > 0 && Users != null
                && Users.ValidatePassword(loginName.Trim(), loginPassword, out loginUser) && loginUser != null)
            {
                _authFailures.TryRemove(from, out _);
                await SendJson(resp, new { token = loginUser.Token, username = loginUser.Username, role = loginUser.RoleLabel });
                return;
            }
            var lockedNow = RegisterAuthFailure(from);
            await Task.Delay(500);
            resp.StatusCode = lockedNow ? 429 : 401;
            await SendJson(resp, new { error = lockedNow ? "Too many failed attempts. Try again later." : "Wrong user name or password" });
            return;
        }

        // Serve UI page — only when dashboard is explicitly enabled
        if (path == "" || path == "/" || path == "/ui")
        {
            if (!DashboardEnabled)
            {
                resp.StatusCode = 403;
                await SendHtml(resp, "<html><body style='font-family:sans-serif;background:#111316;color:#9299A4;display:flex;align-items:center;justify-content:center;height:100vh;margin:0'><p>Web dashboard is disabled. Enable it in HighPop Settings → Web Remote Control.</p></body></html>");
                return;
            }
            await SendHtml(resp, BuildUiHtml());
            return;
        }

        // Public, read-only, shareable status page — no auth token needed (no controls on it),
        // gated by the same DashboardEnabled flag since it's the same "I want this exposed" choice.
        var statusMatch = System.Text.RegularExpressions.Regex.Match(path, @"^/status/([^/]+)$");
        if (req.HttpMethod == "GET" && statusMatch.Success)
        {
            if (!DashboardEnabled) { resp.StatusCode = 403; resp.Close(); return; }
            var srv = GetServers?.Invoke().FirstOrDefault(s => s.Id == statusMatch.Groups[1].Value);
            if (srv == null) { resp.StatusCode = 404; await SendHtml(resp, "<html><body style='background:#111316;color:#9299A4;font-family:sans-serif'>Server not found.</body></html>"); return; }
            await SendHtml(resp, BuildStatusHtml(srv));
            return;
        }

        // Public "wake server" trigger from the status page — no auth, but gated by the
        // server's own WakeOnDemand opt-in flag, only works while stopped, and rate-limited
        // per server so the unauthenticated link can't be used to spam start/stop.
        var wakeMatch = System.Text.RegularExpressions.Regex.Match(path, @"^/status/([^/]+)/wake$");
        if (req.HttpMethod == "POST" && wakeMatch.Success)
        {
            if (!DashboardEnabled) { resp.StatusCode = 403; await SendJson(resp, new { error = "Disabled" }); return; }
            var id  = wakeMatch.Groups[1].Value;
            var srv = GetServers?.Invoke().FirstOrDefault(s => s.Id == id);
            if (srv == null) { resp.StatusCode = 404; await SendJson(resp, new { error = "Not found" }); return; }
            if (!srv.WakeOnDemand) { resp.StatusCode = 403; await SendJson(resp, new { error = "Wake on demand is not enabled for this server" }); return; }
            if (srv.Status != ServerStatus.Stopped) { await SendJson(resp, new { ok = true, alreadyRunning = true }); return; }

            bool tooSoon;
            lock (_lastPublicWake)
            {
                tooSoon = _lastPublicWake.TryGetValue(id, out var last) && DateTime.UtcNow - last < PublicWakeCooldown;
                if (!tooSoon) _lastPublicWake[id] = DateTime.UtcNow;
            }
            if (tooSoon)
            {
                resp.StatusCode = 429;
                await SendJson(resp, new { error = "Please wait a moment before trying again" });
                return;
            }

            await (StartServer?.Invoke(id) ?? Task.CompletedTask);
            await SendJson(resp, new { ok = true });
            return;
        }

        // Auth check for API
        // Two accepted forms:
        //   1. Config API token (Token property) → full access (master↔slave, legacy)
        //   2. User-database token → role-based access (web dashboard)
        WgsUser? authedUser = null;
        if (path.StartsWith("/api"))
        {
            var raw   = req.Headers["Authorization"] ?? string.Empty;
            var token = raw.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? raw[7..] : raw;

            bool isApiToken  = token.Length > 0
                && TokensEqual(token, Token);
            bool isUserToken = !isApiToken && (Users?.ValidateToken(token, out authedUser) ?? false);

            var remote = req.RemoteEndPoint?.Address?.ToString() ?? "?";
            if (!isApiToken && !isUserToken)
            {
                // Slow down token guessing: every miss costs half a second, and an address with
                // too many misses is refused for the rest of the window.
                var locked = RegisterAuthFailure(remote);
                await Task.Delay(500);
                resp.StatusCode = locked ? 429 : 401;
                await SendJson(resp, new { error = locked ? "Too many failed attempts. Try again later." : "Unauthorized" });
                return;
            }
            if (IsAuthLocked(remote))
            {
                resp.StatusCode = 429;
                await SendJson(resp, new { error = "Too many failed attempts. Try again later." });
                return;
            }
            _authFailures.TryRemove(remote, out _);

            // Bodies here are small JSON documents; refuse anything large or unsized.
            if (req.HasEntityBody && (req.ContentLength64 < 0 || req.ContentLength64 > MaxRequestBodyBytes))
            {
                resp.StatusCode = 413;
                await SendJson(resp, new { error = "Request body too large" });
                return;
            }
            // isApiToken → authedUser == null → full access (no Viewer restriction)
        }

        // Viewer role can't change server state (only applies to user-account logins)
        bool isViewer = authedUser?.Role == UserRole.Viewer;

        try
        {
            if (req.HttpMethod == "GET" && path == "/api/servers")
            {
                var servers = GetServers?.Invoke() ?? [];
                await SendJson(resp, servers.Select(s => new {
                    s.Id, s.DisplayName, s.GameId, Status = s.Status.ToString(),
                    s.ServerPort, s.MaxPlayers, s.CurrentPlayers,
                    Notes = s.Notes ?? "" }));
                return;
            }

            // GET /api/servers/{id}
            var idMatch = System.Text.RegularExpressions.Regex.Match(path, @"^/api/servers/([^/]+)$");
            if (req.HttpMethod == "GET" && idMatch.Success)
            {
                var sid = idMatch.Groups[1].Value;
                var srv = GetServers?.Invoke().FirstOrDefault(s => s.Id == sid);
                if (srv == null) { resp.StatusCode = 404; await SendJson(resp, new { error = "Not found" }); return; }
                var uptime  = GetUptime?.Invoke(sid);
                var players = GetOnlinePlayers?.Invoke(sid)?.Select(p => new {
                    p.Name, p.SteamId, p.Ping, p.ConnectedSeconds, p.ConnectedText }) ?? [];
                await SendJson(resp, new {
                    srv.Id, srv.DisplayName, srv.GameId, Status = srv.Status.ToString(),
                    srv.ServerPort, srv.MaxPlayers, srv.CurrentPlayers,
                    Uptime = uptime ?? "--:--:--",
                    Players = players,
                    Notes  = srv.Notes ?? "",
                });
                return;
            }

            // GET /api/servers/{id}/log?offset=N
            var logParts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (req.HttpMethod == "GET" && logParts.Length == 4
                && logParts[0] == "api" && logParts[1] == "servers" && logParts[3] == "log")
            {
                var serverId = logParts[2];
                int.TryParse(req.QueryString["offset"], out var offset);
                offset = Math.Max(0, offset);
                var result = GetLog?.Invoke(serverId, offset) ?? (new List<string>(), new List<string>(), offset);
                await SendJson(resp, new { lines = result.lines, types = result.types, nextOffset = result.nextOffset });
                return;
            }

            // GET /api/servers/{id}/perf?minutes=N
            if (req.HttpMethod == "GET" && logParts.Length == 4
                && logParts[0] == "api" && logParts[1] == "servers" && logParts[3] == "perf")
            {
                var serverId = logParts[2];
                int.TryParse(req.QueryString["minutes"], out var minutes);
                if (minutes <= 0) minutes = 5;
                minutes = Math.Min(minutes, 24 * 60);
                var samples = GetPerfSamples?.Invoke(serverId, minutes) ?? [];
                await SendJson(resp, samples.Select(s => new { t = s.time, cpu = Math.Round(s.cpu, 1), mem = s.memMb }));
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/system")
            {
                var m = GetMetrics?.Invoke();
                var net = GetNetwork?.Invoke();
                await SendJson(resp, m != null ? new {
                    CpuPercent   = Math.Round(m.CpuPercent, 1),
                    MemUsedGb    = Math.Round(m.MemUsedGb, 1),
                    MemTotalGb   = Math.Round(m.MemTotalGb, 1),
                    NetworkInKbs  = net.HasValue ? Math.Round(net.Value.inKbs  / 1024, 1) : (double?)null,
                    NetworkOutKbs = net.HasValue ? Math.Round(net.Value.outKbs / 1024, 1) : (double?)null,
                } : new object());
                return;
            }

            // GET /api/servers/{id}/backups
            var backupParts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (req.HttpMethod == "GET" && backupParts.Length == 4
                && backupParts[0] == "api" && backupParts[1] == "servers" && backupParts[3] == "backups")
            {
                var serverId = backupParts[2];
                var backups  = GetBackups?.Invoke(serverId) ?? [];
                await SendJson(resp, backups.Select(b => new {
                    b.fileName,
                    b.sizeText,
                    createdAt = b.createdAt.ToString("yyyy-MM-dd HH:mm:ss")
                }));
                return;
            }

            // POST /api/servers/{id}/restore  body: { "fileName": "..." }
            if (req.HttpMethod == "POST" && backupParts.Length == 4
                && backupParts[0] == "api" && backupParts[1] == "servers" && backupParts[3] == "restore")
            {
                if (isViewer) { resp.StatusCode = 403; await SendJson(resp, new { error = "Forbidden" }); return; }
                var serverId = backupParts[2];
                using var reader2 = new System.IO.StreamReader(req.InputStream);
                var body2 = await reader2.ReadToEndAsync();
                var doc2  = JsonDocument.Parse(body2.Length > 0 ? body2 : "{}");
                var fileName = doc2.RootElement.TryGetProperty("fileName", out var fn) ? fn.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(fileName)) { resp.StatusCode = 400; await SendJson(resp, new { error = "fileName required" }); return; }
                // Reject path traversal: must be a bare filename with no directory component
                if (fileName != System.IO.Path.GetFileName(fileName)
                    || fileName.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
                {
                    resp.StatusCode = 400;
                    await SendJson(resp, new { error = "Invalid fileName" });
                    return;
                }
                var err = RestoreBackup != null ? await RestoreBackup(serverId, fileName) : "Restore not available";
                if (err != null) { resp.StatusCode = 400; await SendJson(resp, new { error = err }); return; }
                Users?.WriteAudit(authedUser?.Username ?? "api", "restore", $"server={serverId} file={fileName}");
                await SendJson(resp, new { ok = true });
                return;
            }

            // GET /api/servers/{id}/log/download — full log as text file
            var dlParts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (req.HttpMethod == "GET" && dlParts.Length == 5
                && dlParts[0] == "api" && dlParts[1] == "servers" && dlParts[3] == "log" && dlParts[4] == "download")
            {
                var serverId = dlParts[2];
                var lines    = GetFullLog?.Invoke(serverId) ?? [];
                var text     = string.Join("\n", lines);
                var bytes    = System.Text.Encoding.UTF8.GetBytes(text);
                resp.ContentType     = "text/plain; charset=utf-8";
                resp.ContentLength64 = bytes.Length;
                var safeName = new string(serverId.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray());
                resp.Headers["Content-Disposition"] = $"attachment; filename=\"{safeName}_console.log\"";
                await resp.OutputStream.WriteAsync(bytes);
                resp.Close();
                return;
            }

            // GET /api/scheduled-tasks
            if (req.HttpMethod == "GET" && path == "/api/scheduled-tasks")
            {
                var tasks = GetScheduledTasks?.Invoke() ?? [];
                await SendJson(resp, tasks.Select(t => new {
                    t.Id, t.ServerId, t.ServerName,
                    action    = t.ActionText,
                    frequency = t.FrequencyText,
                    t.IsEnabled,
                    lastRun = t.LastRun?.ToString("yyyy-MM-dd HH:mm"),
                    nextRun = t.NextRun?.ToString("yyyy-MM-dd HH:mm")
                }));
                return;
            }

            // POST /api/scheduled-tasks/{id}/run
            var stParts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (req.HttpMethod == "POST" && stParts.Length == 4
                && stParts[0] == "api" && stParts[1] == "scheduled-tasks" && stParts[3] == "run")
            {
                if (isViewer) { resp.StatusCode = 403; await SendJson(resp, new { error = "Forbidden" }); return; }
                var taskId = stParts[2];
                var err    = RunScheduledTask != null ? await RunScheduledTask(taskId) : "Not available";
                if (err != null) { resp.StatusCode = 400; await SendJson(resp, new { error = err }); return; }
                Users?.WriteAudit(authedUser?.Username ?? "api", "run_scheduled_task", $"id={taskId}");
                await SendJson(resp, new { ok = true });
                return;
            }

            // PATCH /api/servers/{id}/notes  body: { "notes": "..." }
            var notesParts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (req.HttpMethod == "PATCH" && notesParts.Length == 4
                && notesParts[0] == "api" && notesParts[1] == "servers" && notesParts[3] == "notes")
            {
                if (isViewer) { resp.StatusCode = 403; await SendJson(resp, new { error = "Forbidden" }); return; }
                var serverId = notesParts[2];
                using var nr = new System.IO.StreamReader(req.InputStream);
                var nbody    = await nr.ReadToEndAsync();
                var ndoc     = JsonDocument.Parse(nbody.Length > 0 ? nbody : "{}");
                var notes    = ndoc.RootElement.TryGetProperty("notes", out var nv) ? nv.GetString() ?? "" : "";
                if (notes.Length > 2000) notes = notes[..2000];
                var nerr = SaveNote != null ? await SaveNote(serverId, notes) : "Not available";
                if (nerr != null) { resp.StatusCode = 400; await SendJson(resp, new { error = nerr }); return; }
                await SendJson(resp, new { ok = true });
                return;
            }

            // POST /api/servers/{id}/{action}
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (req.HttpMethod == "POST" && parts.Length >= 3 && parts[0] == "api" && parts[1] == "servers")
            {
                var id     = parts[2];
                var action = parts.Length >= 4 ? parts[3] : string.Empty;

                // Viewers may not start, stop, back up or send commands
                var writeActions = new[] { "start", "stop", "restart", "update", "cmd", "backup" };
                if (isViewer && Array.IndexOf(writeActions, action) >= 0)
                {
                    resp.StatusCode = 403;
                    await SendJson(resp, new { error = "Forbidden: Viewer role cannot modify server state" });
                    return;
                }

                switch (action)
                {
                    case "start":   await (StartServer?.Invoke(id) ?? Task.CompletedTask); break;
                    case "stop":    await (StopServer?.Invoke(id)  ?? Task.CompletedTask); break;
                    case "restart": await (RestartServer?.Invoke(id) ?? Task.CompletedTask); break;
                    case "update":  await (UpdateServer?.Invoke(id) ?? Task.CompletedTask); break;
                    case "backup":  await (BackupServer?.Invoke(id) ?? Task.CompletedTask); break;
                    case "cmd":
                        using (var reader = new System.IO.StreamReader(req.InputStream))
                        {
                            var body = await reader.ReadToEndAsync();
                            var doc  = JsonDocument.Parse(body.Length > 0 ? body : "{}");
                            var cmd  = doc.RootElement.TryGetProperty("command", out var c) ? c.GetString() ?? "" : "";
                            if (!string.IsNullOrEmpty(cmd))
                                Users?.WriteAudit(authedUser?.Username ?? "api", "console_cmd",
                                    $"server={id} cmd={cmd}");
                            await (SendCmd?.Invoke(id, cmd) ?? Task.CompletedTask);
                        }
                        break;
                    default:
                        resp.StatusCode = 404;
                        await SendJson(resp, new { error = "Unknown action" });
                        return;
                }
                if (action != "cmd")
                    Users?.WriteAudit(authedUser?.Username ?? "api", action, $"server={id}");
                await SendJson(resp, new { ok = true });
                return;
            }

            resp.StatusCode = 404;
            await SendJson(resp, new { error = "Not found" });
        }
        catch (Exception ex)
        {
            // Details stay in the local log; callers only learn that the request failed.
            System.Diagnostics.Trace.TraceError($"Web API {req.HttpMethod} {path} failed: {ex}");
            resp.StatusCode = 500;
            try { await SendJson(resp, new { error = "Internal error" }); } catch { }
        }
        finally
        {
            try { resp.Close(); } catch { }
        }
    }

    private static async Task SendJson(HttpListenerResponse resp, object data)
    {
        var json  = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = false });
        var bytes = Encoding.UTF8.GetBytes(json);
        resp.ContentType     = "application/json";
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
        resp.Close();
    }

    private static bool TokensEqual(string left, string right)
    {
        if (left.Length != right.Length) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));
    }

    private static byte[]? _logoBytes;

    private static async Task SendLogoAsync(HttpListenerResponse resp)
    {
        try
        {
            _logoBytes ??= ReadLogoBytes();
            if (_logoBytes == null) { resp.StatusCode = 404; resp.Close(); return; }
            resp.ContentType     = "image/x-icon";
            resp.ContentLength64 = _logoBytes.Length;
            resp.Headers["Cache-Control"] = "public, max-age=86400";
            await resp.OutputStream.WriteAsync(_logoBytes);
            resp.Close();
        }
        catch { resp.StatusCode = 500; resp.Close(); }
    }

    private static byte[]? ReadLogoBytes()
    {
        // favicon.ico ships as a WPF "Resource" (pack URI), bundled inside the exe rather than
        // copied to the publish folder as a loose file. Using the same icon as the app's own
        // window/taskbar icon, not the "HighPop" text logo, since the shield reads more clearly at
        // the small sizes browser tabs and inline headers render it at.
        try
        {
            using var stream = typeof(WebApiService).Assembly.GetManifestResourceStream("HighPop.assets.brand.highpop.ico");
            if (stream == null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    private static async Task SendHtml(HttpListenerResponse resp, string html)
    {
        var bytes = Encoding.UTF8.GetBytes(html);
        resp.ContentType     = "text/html; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
        resp.Close();
    }

    /// <summary>Simple, read-only, shareable status page — no controls, safe to post in Discord.</summary>
    private string BuildStatusHtml(Models.GameServer srv)
    {
        var plugin   = Games.GameRegistry.Get(srv.GameId);
        var gameName = plugin?.GameName ?? srv.GameId;
        var isRunning = srv.Status == Models.ServerStatus.Running;
        var uptime   = isRunning ? (GetUptime?.Invoke(srv.Id) ?? "--:--:--") : null;
        var players  = isRunning ? (GetOnlinePlayers?.Invoke(srv.Id)?.ToList() ?? []) : [];
        string Esc(string s) => System.Net.WebUtility.HtmlEncode(s);

        var playerRows = players.Count > 0
            ? string.Join("", players.Select(p => $"<li>{Esc(p.Name)}</li>"))
            : "<li style=\"color:#8b949e\">No players online</li>";

        var showWakeButton = !isRunning && srv.WakeOnDemand;
        var wakeButtonHtml = showWakeButton ? BuildWakeButtonHtml(srv.Id) : "";

        return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<link rel="icon" type="image/x-icon" href="/favicon.ico">
<title>{{Esc(srv.DisplayName)}} — Server Status</title>
<style>
body{font-family:-apple-system,Segoe UI,sans-serif;background:#111316;color:#B4BAC3;margin:0;padding:40px 16px;display:flex;justify-content:center}
.card{background:#16191D;border:1px solid #2E343D;border-radius:6px;padding:28px 32px;max-width:420px;width:100%}
h1{font-size:20px;margin:0 0 4px;color:#E8EAED}
.sub{color:#9299A4;font-size:13px;margin-bottom:18px}
.dot{display:inline-block;width:9px;height:9px;border-radius:50%;margin-right:6px;background:{{(isRunning ? "#4CB782" : "#6e7681")}}}
.stat{display:flex;justify-content:space-between;padding:8px 0;border-top:1px solid #242930;font-size:14px}
ul{list-style:none;padding:0;margin:10px 0 0}
li{padding:4px 0;font-size:13px;color:#E8EAED}
.footer{margin-top:18px;font-size:11px;color:#6e7681;text-align:center}
.wake-btn{width:100%;margin-top:16px;background:#2F6AB5;border:none;border-radius:6px;padding:10px;color:#fff;font-size:14px;font-weight:600;cursor:pointer}
.wake-btn:disabled{background:#2E343D;color:#9299A4;cursor:default}
.wake-msg{margin-top:8px;font-size:12px;color:#9299A4;text-align:center;min-height:16px}
</style>
</head>
<body>
<div class="card">
  <h1><img src="/favicon.ico" alt="HighPop" style="height:24px;vertical-align:middle;margin-right:8px;border-radius:4px"/>{{Esc(srv.DisplayName)}}</h1>
  <div class="sub">{{Esc(gameName)}}</div>
  <div class="stat"><span><span class="dot"></span>Status</span><span>{{(isRunning ? "Online" : "Offline")}}</span></div>
  {{(isRunning ? $"""<div class="stat"><span>Uptime</span><span>{uptime}</span></div>""" : "")}}
  <div class="stat"><span>Players</span><span>{{players.Count}}/{{srv.MaxPlayers}}</span></div>
  <ul>{{playerRows}}</ul>
  {{wakeButtonHtml}}
  <div class="footer">Powered by HighPop Rust Manager</div>
</div>
</body>
</html>
""";
    }

    private static string BuildWakeButtonHtml(string serverId)
    {
        var escId = System.Net.WebUtility.HtmlEncode(serverId);
        return $$"""
  <button class="wake-btn" id="wakeBtn" onclick="wake()">Wake server</button>
  <div class="wake-msg" id="wakeMsg"></div>
  <script>
  function wake(){
    var btn=document.getElementById('wakeBtn'), msg=document.getElementById('wakeMsg');
    btn.disabled=true; btn.textContent='Starting...';
    fetch('/status/{{escId}}/wake',{method:'POST'})
      .then(function(r){return r.json().then(function(j){return {ok:r.ok,j:j};});})
      .then(function(res){
        if(res.ok){msg.textContent='Starting up — give it a minute, then connect normally.';}
        else{btn.disabled=false; btn.textContent='Wake server'; msg.textContent=res.j.error||'Could not start the server.';}
      })
      .catch(function(){btn.disabled=false; btn.textContent='Wake server'; msg.textContent='Request failed.';});
  }
  </script>
""";
    }

    private string BuildUiHtml() => $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<link rel="icon" type="image/x-icon" href="/favicon.ico">
<title>HighPop Dashboard</title>
<style>
*{box-sizing:border-box;margin:0;padding:0}
body{font-family:'Segoe UI',system-ui,sans-serif;background:#111316;color:#E8EAED;min-height:100vh}
/* Header */
.hdr{background:#16191D;border-bottom:1px solid #2E343D;padding:12px 24px;display:flex;align-items:center;gap:12px;position:sticky;top:0;z-index:20}
.hdr-title{font-size:16px;font-weight:700;letter-spacing:-.3px}
.hdr-right{margin-left:auto;display:flex;align-items:center;gap:10px;font-size:12px;color:#9299A4}
.badge{border-radius:6px;padding:3px 10px;font-size:12px;border:1px solid #2E343D;color:#9299A4;background:#242930}
.badge.ok{border-color:#238636;color:#4CB782;background:#0d2116}
.badge.err{border-color:#B4443F;color:#E5716B;background:#2a0f0f}
/* Auth */
.auth-wrap{display:flex;align-items:center;justify-content:center;min-height:calc(100vh - 80px)}
.auth-card{background:#16191D;border:1px solid #2E343D;border-radius:6px;padding:36px 40px;width:380px}
.auth-card h2{font-size:18px;margin-bottom:20px}
.field{margin-bottom:14px}
.field label{display:block;font-size:12px;color:#9299A4;margin-bottom:5px}
.field input{width:100%;background:#111316;border:1px solid #2E343D;border-radius:6px;padding:9px 12px;color:#E8EAED;font-size:14px;outline:none;transition:border-color .15s}
.field input:focus{border-color:#6EA8E8}
.btn-full{width:100%;background:#2F6AB5;border:none;border-radius:6px;padding:10px;color:#fff;cursor:pointer;font-size:14px;font-weight:600}
.btn-full:hover{background:#3A7BC8}
.auth-msg{min-height:18px;margin:12px 0 0;font-size:12px;color:#E5736F}
.auth-alt{display:block;margin-top:10px;font-size:12px;color:#6EA8E8;text-decoration:none}
.auth-alt:hover{text-decoration:underline}
/* Main layout */
.main{padding:20px 24px;max-width:1440px;margin:0 auto}
/* System bar */
.sysbar{display:grid;grid-template-columns:repeat(auto-fill,minmax(140px,1fr));gap:10px;margin-bottom:22px}
.sysc{background:#16191D;border:1px solid #2E343D;border-radius:8px;padding:14px 16px}
.sysc .lbl{font-size:10px;color:#9299A4;margin-bottom:4px}
.sysc .val{font-size:20px;font-weight:700}
.sysc .sub{font-size:11px;color:#9299A4;margin-top:2px}
/* Section header */
.sec-hdr{display:flex;align-items:center;justify-content:space-between;margin-bottom:14px}
.sec-hdr h2{font-size:13px;font-weight:600;color:#9299A4;}
.sortsel{background:#16191D;color:#B4BAC3;border:1px solid #2E343D;border-radius:6px;padding:5px 8px;font-size:12px;cursor:pointer}
/* Server grid */
.srv-grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(460px,1fr));gap:14px}
.srv{background:#16191D;border:1px solid #2E343D;border-radius:6px;overflow:hidden;transition:border-color .15s}
.srv:hover{border-color:#6EA8E866}
/* Server card top */
.srv-top{padding:16px 16px 12px}
.srv-hdr{display:flex;align-items:flex-start;gap:10px}
.dot{width:9px;height:9px;border-radius:50%;margin-top:5px;flex-shrink:0;}
.dot.Running{color:#4CB782;background:#4CB782}
.dot.Stopped,.dot.NotInstalled{color:#9299A4;background:#9299A4}
.dot.Error{color:#E5716B;background:#E5716B}
.dot.Starting,.dot.Stopping,.dot.Installing,.dot.Updating{color:#E0A93A;background:#E0A93A}
.srv-name{font-weight:600;font-size:14px}
.srv-meta{font-size:11px;color:#9299A4;margin-top:2px}
.srv-uptime{font-size:11px;color:#4CB782;font-family:Consolas,monospace;margin-top:2px}
/* Stats row */
.srv-stats{display:flex;gap:16px;margin-top:10px;flex-wrap:wrap}
.stat{font-size:11px;color:#9299A4;display:flex;flex-direction:column;gap:2px}
.stat span{color:#E8EAED;font-weight:600;font-size:13px}
/* Mini perf sparkline */
.spark{width:100%;height:28px;margin-top:8px;display:none}
/* Player pills */
.players-row{margin-top:8px;display:flex;flex-wrap:wrap;gap:4px;min-height:0}
.player-pill{background:#242930;border:1px solid #2E343D;border-radius:4px;padding:2px 7px;font-size:11px;color:#B4BAC3}
.player-pill .ping{color:#9299A4;font-size:10px}
/* Action buttons */
.srv-btns{padding:10px 16px;display:grid;grid-template-columns:repeat(6,minmax(0,1fr));gap:5px;border-top:1px solid #242930}
.btn{border:none;border-radius:6px;padding:5px 4px;cursor:pointer;font-size:12px;font-weight:500;transition:opacity .15s;white-space:nowrap;text-align:center;min-width:0;overflow:hidden;text-overflow:ellipsis}
@media(max-width:500px){
  .srv-btns{grid-template-columns:repeat(3,minmax(0,1fr))}
}
.btn:disabled{opacity:.35;cursor:not-allowed}
.btn:hover:not(:disabled){opacity:.85}
.bg{background:#2E7D57;color:#fff}
.br{background:#B4443F;color:#fff}
.bb{background:#2F6AB5;color:#fff}
.bo{background:#242930;color:#E8EAED;border:1px solid #2E343D}
/* Console row */
.con-row{padding:8px 16px 10px;display:flex;gap:6px;border-top:1px solid #242930}
.con-row input{flex:1;background:#111316;border:1px solid #2E343D;border-radius:6px;padding:5px 10px;color:#E8EAED;font-size:12px;font-family:Consolas,monospace;outline:none;transition:border-color .15s}
.con-row input:focus{border-color:#6EA8E8}
/* Log panel */
.log-toggle{background:none;border:none;color:#9299A4;font-size:11px;cursor:pointer;padding:4px 16px 8px;display:block;width:100%;text-align:left}
.log-toggle:hover{color:#E8EAED}
.log-box{display:none;background:#111316;border-top:1px solid #242930;padding:10px 14px;max-height:200px;overflow-y:auto;font-family:Consolas,monospace;font-size:11px;line-height:1.5}
.log-box.open{display:block}
.log-line{color:#9299A4;white-space:pre-wrap;word-break:break-all}
.log-line.System{color:#6EA8E8}
.log-line.Warning{color:#d29922}
.log-line.Error{color:#E5716B}
/* Backup row */
#bkrow_* div:last-child{border-bottom:none}
/* Toast */
.toast{position:fixed;bottom:20px;right:20px;background:#238636;color:#fff;padding:10px 18px;border-radius:8px;font-size:13px;opacity:0;transition:opacity .25s;pointer-events:none;z-index:99}
.toast.show{opacity:1}
.toast.err-t{background:#B4443F}
/* Notes */
.notes-wrap{padding:6px 16px 10px;border-top:1px solid #242930}
.notes-toggle{background:none;border:none;color:#9299A4;font-size:11px;cursor:pointer;padding:4px 16px 8px;display:block;width:100%;text-align:left}
.notes-toggle:hover{color:#E8EAED}
.notes-area{display:none;flex-direction:column;gap:5px}
.notes-area.open{display:flex}
.notes-area textarea{width:100%;background:#111316;border:1px solid #2E343D;border-radius:6px;padding:7px 10px;color:#E8EAED;font-size:12px;font-family:'Segoe UI',system-ui,sans-serif;resize:vertical;min-height:64px;outline:none;transition:border-color .15s}
.notes-area textarea:focus{border-color:#6EA8E8}
.notes-save{align-self:flex-end;background:#238636;border:none;border-radius:6px;padding:4px 14px;color:#fff;font-size:12px;cursor:pointer}
.notes-save:hover{background:#2ea043}
/* Scheduled tasks */
.sched-section{margin-top:22px}
.sched-list{display:flex;flex-direction:column;gap:8px}
.sched-item{background:#16191D;border:1px solid #2E343D;border-radius:8px;padding:12px 16px;display:flex;align-items:center;gap:10px;flex-wrap:wrap}
.sched-item .si-name{font-size:13px;font-weight:600;flex:1;min-width:120px}
.sched-item .si-meta{font-size:11px;color:#9299A4;display:flex;gap:14px;flex-wrap:wrap}
.sched-item .si-tag{background:#242930;border:1px solid #2E343D;border-radius:4px;padding:2px 8px;font-size:11px;color:#B4BAC3}
.sched-item .si-disabled{opacity:.45}
/* Player list panel */
.players-panel{padding:6px 16px 10px;border-top:1px solid #242930;display:none}
.players-panel.open{display:block}
.players-toggle{background:none;border:none;color:#9299A4;font-size:11px;cursor:pointer;padding:4px 16px 8px;display:block;width:100%;text-align:left}
.players-toggle:hover{color:#E8EAED}
.player-row{display:flex;gap:8px;padding:4px 0;border-bottom:1px solid #24293018;font-size:12px;align-items:center}
.player-row:last-child{border-bottom:none}
.player-row .pn{color:#E8EAED;flex:1}
.player-row .pp{color:#9299A4;font-size:11px;width:48px;text-align:right}
.player-row .pt{color:#9299A4;font-size:11px;width:64px;text-align:right}
/* Responsive */
@media(max-width:640px){
  .hdr{padding:10px 14px}
  .main{padding:12px 14px}
  .sysbar{grid-template-columns:repeat(2,1fr)}
  .srv-grid{grid-template-columns:1fr}
  .btn{font-size:11px}
  .sched-item{flex-direction:column;align-items:flex-start}
  .si-meta{flex-direction:column;gap:4px}
}
@media(max-width:360px){
  .sysbar{grid-template-columns:1fr 1fr}
  .hdr-title{font-size:14px}
}
</style>
</head>
<body>
<div class="hdr">
  <div class="hdr-title"><img src="/favicon.ico" alt="HighPop" style="height:28px;vertical-align:middle;margin-right:8px"/>Dashboard</div>
  <div class="hdr-right">
    <span id="refreshTxt"></span>
    <span class="badge" id="conBadge">Not signed in</span>
  </div>
</div>

<!-- Auth screen -->
<div id="authWrap" class="auth-wrap">
  <div class="auth-card">
    <h2><img src="/favicon.ico" alt="HighPop" style="height:32px;vertical-align:middle;margin-right:8px"/>Dashboard</h2>
    <div id="userFields">
      <div class="field"><label>User name</label>
        <input type="text" id="userInp" autocomplete="username" placeholder="admin"
               onkeydown="if(event.key==='Enter')document.getElementById('passInp').focus()">
      </div>
      <div class="field"><label>Password</label>
        <input type="password" id="passInp" autocomplete="current-password"
               onkeydown="if(event.key==='Enter')connect()">
      </div>
    </div>
    <div id="tokenFields" style="display:none">
      <div class="field"><label>Access Token</label>
        <input type="password" id="tokInp" placeholder="Enter token…"
               onkeydown="if(event.key==='Enter')connect()">
      </div>
    </div>
    <button class="btn-full" onclick="connect()">Connect</button>
    <p id="authMsg" class="auth-msg" role="alert"></p>
    <a href="#" class="auth-alt" id="authAlt" onclick="toggleLoginMode();return false">Use an access token instead</a>
  </div>
</div>

<!-- App -->
<div id="appWrap" style="display:none">
  <div class="main">
    <!-- System metrics -->
    <div class="sysbar">
      <div class="sysc"><div class="lbl">CPU</div><div class="val" id="sCpu">—</div></div>
      <div class="sysc"><div class="lbl">Memory</div><div class="val" id="sMem">—</div><div class="sub" id="sMemSub"></div></div>
      <div class="sysc"><div class="lbl">Running</div><div class="val" id="sRun">—</div><div class="sub" id="sTotal"></div></div>
      <div class="sysc"><div class="lbl">BW ↓</div><div class="val" id="sNetIn">—</div></div>
      <div class="sysc"><div class="lbl">BW ↑</div><div class="val" id="sNetOut">—</div></div>
    </div>
    <!-- Servers -->
    <div class="sec-hdr">
      <h2>Servers</h2>
      <select class="sortsel" id="sortSel" onchange="setSortMode(this.value)">
        <option value="name-asc">A → Z</option>
        <option value="name-desc">Z → A</option>
        <option value="game-asc">Game</option>
        <option value="status">Status</option>
      </select>
    </div>
    <div class="srv-grid" id="srvGrid"></div>

    <!-- Scheduled tasks -->
    <div class="sched-section" id="schedSection" style="display:none">
      <div class="sec-hdr" style="margin-top:10px">
        <h2>Scheduled Tasks</h2>
      </div>
      <div class="sched-list" id="schedList"></div>
    </div>
  </div>
</div>

<div class="toast" id="toast"></div>

<script>
let TOKEN='', refreshIv=null, logOffsets={}, logOpen={};

// ── Auth ──────────────────────────────────────────────────────────────────
let LOGIN_MODE=localStorage.getItem('highpop_login_mode')||'user';
function setLoginMode(m){
  LOGIN_MODE=m;localStorage.setItem('highpop_login_mode',m);
  document.getElementById('userFields').style.display=m==='user'?'':'none';
  document.getElementById('tokenFields').style.display=m==='token'?'':'none';
  document.getElementById('authAlt').textContent=m==='user'?'Use an access token instead':'Sign in with a user name instead';
  authMessage('');
}
function toggleLoginMode(){setLoginMode(LOGIN_MODE==='user'?'token':'user');}
function authMessage(t){document.getElementById('authMsg').textContent=t||'';}
async function connect(){
  authMessage('');
  const badge=document.getElementById('conBadge');
  if(LOGIN_MODE==='user'){
    const u=(document.getElementById('userInp').value||'').trim(),p=document.getElementById('passInp').value||'';
    if(!u||!p){authMessage('Enter your user name and password.');return;}
    badge.textContent='Signing in…';
    try{
      const r=await fetch('/auth/login',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({username:u,password:p})});
      const j=await r.json().catch(()=>({}));
      if(!r.ok){badge.textContent='Not signed in';authMessage(j.error||'Sign-in failed.');return;}
      TOKEN=j.token;localStorage.setItem('highpop_token',TOKEN);localStorage.setItem('highpop_user',u);
      document.getElementById('passInp').value='';
    }catch(e){badge.textContent='Not signed in';authMessage('Could not reach HighPop.');return;}
  }else{
    TOKEN=(document.getElementById('tokInp').value||'').trim();
    if(!TOKEN){authMessage('Enter an access token.');return;}
    localStorage.setItem('highpop_token',TOKEN);
  }
  badge.textContent='Connecting…';
  loadAll();
}
(function(){
  const t=localStorage.getItem('highpop_token')||localStorage.getItem('wgs_token');
  if(t){TOKEN=t;document.getElementById('tokInp').value=t;}
  const u=localStorage.getItem('highpop_user');
  if(u)document.getElementById('userInp').value=u;
  setLoginMode(LOGIN_MODE);
})();

// ── API ───────────────────────────────────────────────────────────────────
async function api(path,method,body){
  const r=await fetch('/api/'+path,{
    method:method||'GET',
    headers:{'Authorization':'Bearer '+TOKEN,'Content-Type':'application/json'},
    body:body?JSON.stringify(body):null
  });
  if(!r.ok)throw r.status;
  return r.json();
}

// ── Main refresh ─────────────────────────────────────────────────────────
async function loadAll(){
  try{
    const[sv,sys]=await Promise.all([api('servers'),api('system')]);
    loadScheduled();
    document.getElementById('conBadge').textContent='Connected';
    document.getElementById('conBadge').className='badge ok';
    document.getElementById('authWrap').style.display='none';
    document.getElementById('appWrap').style.display='';
    const sortSel=document.getElementById('sortSel');
    if(sortSel&&sortSel.value!==sortMode)sortSel.value=sortMode;
    renderSys(sys,sv);
    renderServers(sv);
    document.getElementById('refreshTxt').textContent='Updated '+new Date().toLocaleTimeString('en');
    if(!refreshIv)refreshIv=setInterval(loadAll,5000);
  }catch(e){
    const badge=document.getElementById('conBadge');
    if(e===401||e===429){
      // Rejected, not unreachable: go back to the sign-in screen and say why.
      if(refreshIv){clearInterval(refreshIv);refreshIv=null;}
      document.getElementById('appWrap').style.display='none';
      document.getElementById('authWrap').style.display='';
      badge.textContent='Not signed in';badge.className='badge';
      authMessage(e===429?'Too many failed attempts. Try again later.':'That token or sign-in was not accepted.');
    }else{
      badge.textContent='No connection';badge.className='badge err';
    }
  }
}

// ── System bar ───────────────────────────────────────────────────────────
function fmtNet(v){if(v==null)return'—';return v<1024?v.toFixed(0)+' KB/s':(v/1024).toFixed(1)+' MB/s';}
function renderSys(s,sv){
  document.getElementById('sCpu').textContent  =s.CpuPercent!=null?s.CpuPercent.toFixed(1)+'%':'—';
  document.getElementById('sMem').textContent  =s.MemUsedGb!=null?s.MemUsedGb.toFixed(1)+' GB':'—';
  document.getElementById('sMemSub').textContent=s.MemTotalGb?'/ '+s.MemTotalGb.toFixed(1)+' GB':'';
  const run=sv.filter(x=>x.Status==='Running').length;
  document.getElementById('sRun').textContent   =run;
  document.getElementById('sTotal').textContent ='/ '+sv.length+' total';
  document.getElementById('sNetIn').textContent =fmtNet(s.NetworkInKbs);
  document.getElementById('sNetOut').textContent=fmtNet(s.NetworkOutKbs);
}

// ── Server cards ──────────────────────────────────────────────────────────
function sc(s){return{Running:'Running',Stopped:'Stopped',NotInstalled:'Stopped',
  Error:'Error',Starting:'Starting',Stopping:'Stopping',
  Installing:'Installing',Updating:'Updating'}[s]||'Stopped';}
function esc(s){return(s||'').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;');}
function statusLabel(s){return{Running:'Running',Stopped:'Stopped',NotInstalled:'Not installed',
  Error:'Error',Starting:'Starting…',Stopping:'Stopping…',
  Installing:'Installing…',Updating:'Updating…'}[s]||s;}

let sortMode=localStorage.getItem('highpopSortMode')||localStorage.getItem('wgsSortMode')||'name-asc';
function setSortMode(v){sortMode=v;localStorage.setItem('highpopSortMode',v);if(lastServerList)renderServers(lastServerList);}

const statusOrder={Running:0,Starting:1,Updating:1,Installing:1,Stopping:2,Stopped:3,Error:4,NotInstalled:5};
function sortServers(list){
  const arr=[...list];
  switch(sortMode){
    case 'name-desc': arr.sort((a,b)=>b.DisplayName.localeCompare(a.DisplayName)); break;
    case 'game-asc':  arr.sort((a,b)=>a.GameId.localeCompare(b.GameId)); break;
    case 'status':    arr.sort((a,b)=>(statusOrder[a.Status]??9)-(statusOrder[b.Status]??9)); break;
    default:          arr.sort((a,b)=>a.DisplayName.localeCompare(b.DisplayName));
  }
  return arr;
}

let lastServerList=null;
function renderServers(list){
  lastServerList=list;
  const sorted=sortServers(list);
  const grid=document.getElementById('srvGrid');
  const existing=new Set([...grid.querySelectorAll('.srv')].map(el=>el.dataset.id));
  const incoming=new Set(sorted.map(s=>s.Id));
  // Remove stale cards
  existing.forEach(id=>{if(!incoming.has(id))document.querySelector('.srv[data-id="'+id+'"]')?.remove();});
  sorted.forEach(s=>upsertCard(s));
  // Reorder DOM to match sort order (appendChild moves existing nodes)
  sorted.forEach(s=>{
    const card=grid.querySelector('.srv[data-id="'+s.Id+'"]');
    if(card)grid.appendChild(card);
  });
}

function upsertCard(s){
  const grid=document.getElementById('srvGrid');
  let card=grid.querySelector('.srv[data-id="'+s.Id+'"]');
  const isNew=!card;

  const isRun=s.Status==='Running',isStop=!isRun&&s.Status!=='Starting'&&s.Status!=='Stopping';
  const isBusy=s.Status==='Starting'||s.Status==='Stopping'||s.Status==='Installing'||s.Status==='Updating';

  if(isNew){
    card=document.createElement('div');card.className='srv';card.dataset.id=s.Id;
    card.innerHTML=`
<div class="srv-top">
  <div class="srv-hdr">
    <div class="dot" id="dot_${s.Id}"></div>
    <div style="flex:1">
      <div class="srv-name">${esc(s.DisplayName)}</div>
      <div class="srv-meta" id="meta_${s.Id}"></div>
      <div class="srv-uptime" id="up_${s.Id}" style="display:none"></div>
    </div>
  </div>
  <div class="srv-stats">
    <div class="stat"><span id="pl_${s.Id}">${s.CurrentPlayers}/${s.MaxPlayers}</span>Players</div>
    <div class="stat"><span>${s.ServerPort}</span>Port</div>
  </div>
  <svg class="spark" id="spark_${s.Id}" viewBox="0 0 100 28" preserveAspectRatio="none"></svg>
  <div class="players-row" id="plrow_${s.Id}"></div>
</div>
<div class="srv-btns">
  <button class="btn bg" id="btn_start_${s.Id}" onclick="act('${s.Id}','start')">Start</button>
  <button class="btn br" id="btn_stop_${s.Id}"  onclick="act('${s.Id}','stop')">Stop</button>
  <button class="btn bb" id="btn_restart_${s.Id}" onclick="act('${s.Id}','restart')">Restart</button>
  <button class="btn bo" onclick="act('${s.Id}','update')">Update</button>
  <button class="btn bo" onclick="act('${s.Id}','backup')">Backup</button>
  <button class="btn bo" onclick="toggleBackups('${s.Id}')">Backups</button>
</div>
<div id="bkrow_${s.Id}" style="display:none;padding:6px 16px;border-top:1px solid #242930"></div>
<button class="players-toggle" id="pltog_${s.Id}" onclick="togglePlayers('${s.Id}')">▼ Players (0)</button>
<div class="players-panel" id="plpanel_${s.Id}"></div>
<div class="con-row">
  <input id="c_${s.Id}" placeholder="Console command…">
  <button class="btn bo" onclick="sendCmd('${s.Id}')">Send</button>
</div>
<div style="display:flex;align-items:center;border-top:1px solid #242930">
  <button class="log-toggle" style="padding:4px 16px 8px;flex:1;text-align:left;border-top:none" onclick="toggleLog('${s.Id}')">▼ Console Log</button>
  <button onclick="downloadLog('${s.Id}')" style="background:none;border:none;color:#9299A4;font-size:11px;cursor:pointer;padding:4px 16px 8px" title="Download full log">⬇ Download</button>
</div>
<div class="log-box" id="log_${s.Id}"></div>
<button class="notes-toggle" onclick="toggleNotes('${s.Id}')">Notes</button>
<div class="notes-wrap" style="padding-top:0">
  <div class="notes-area" id="notes_${s.Id}">
    <textarea id="ntxt_${s.Id}" placeholder="Server notes…" rows="3"></textarea>
    <button class="notes-save" onclick="saveNotes('${s.Id}')">Save</button>
  </div>
</div>
`;
    grid.appendChild(card);
  }

  // Update only dynamic fields — never rebuild the whole card
  const dot=document.getElementById('dot_'+s.Id);
  if(dot){dot.className='dot '+sc(s.Status);}
  const meta=document.getElementById('meta_'+s.Id);
  if(meta)meta.textContent=s.GameId+' · '+statusLabel(s.Status);
  const upEl=document.getElementById('up_'+s.Id);
  if(upEl)upEl.style.display=isRun?'block':'none';
  const btnStart=document.getElementById('btn_start_'+s.Id);
  if(btnStart)btnStart.disabled=isRun||isBusy;
  const btnStop=document.getElementById('btn_stop_'+s.Id);
  if(btnStop)btnStop.disabled=isStop;
  const btnRestart=document.getElementById('btn_restart_'+s.Id);
  if(btnRestart)btnRestart.disabled=!isRun;

  // Players toggle — only useful when running
  const pltogEl=document.getElementById('pltog_'+s.Id);
  if(pltogEl)pltogEl.style.display=isRun?'block':'none';
  if(!isRun){const pp=document.getElementById('plpanel_'+s.Id);if(pp)pp.classList.remove('open');}
  if(isRun){fetchDetail(s.Id);fetchPerf(s.Id);}
  else{
    const sp=document.getElementById('spark_'+s.Id);if(sp)sp.style.display='none';
    // Load notes for stopped servers once
    if(_serverNotes[s.Id]==null&&s.Notes!=null){
      _serverNotes[s.Id]=s.Notes;
      const ntxt=document.getElementById('ntxt_'+s.Id);
      if(ntxt)ntxt.value=s.Notes;
    }
  }
  if(isNew&&logOpen[s.Id])openLog(s.Id);
}

// ── Server detail (uptime + players) ─────────────────────────────────────
const _serverNotes={};
async function fetchDetail(id){
  try{
    const d=await api('servers/'+id);
    const el=document.getElementById('up_'+id);
    if(el){el.textContent='Uptime: '+d.Uptime;el.style.display='block';}
    const plEl=document.getElementById('pl_'+id);
    if(plEl)plEl.textContent=d.Players.length+'/'+d.MaxPlayers;
    // Old pills row (hidden, kept for compat)
    const row=document.getElementById('plrow_'+id);
    if(row)row.innerHTML='';
    // Player toggle label
    const pltog=document.getElementById('pltog_'+id);
    if(pltog)pltog.textContent=(d.Players.length>0?'▼':'▼')+' Players ('+d.Players.length+')';
    // Player panel (if open)
    const plpanel=document.getElementById('plpanel_'+id);
    if(plpanel&&plpanel.classList.contains('open'))renderPlayerPanel(id,d.Players,d.MaxPlayers);
    // Notes — init once
    const ntxt=document.getElementById('ntxt_'+id);
    if(ntxt&&_serverNotes[id]==null){_serverNotes[id]=d.Notes||'';ntxt.value=_serverNotes[id];}
  }catch(e){}
}

function renderPlayerPanel(id,players,maxPlayers){
  const plpanel=document.getElementById('plpanel_'+id);
  if(!plpanel)return;
  if(players.length===0){plpanel.innerHTML='<div style="font-size:12px;color:#9299A4;padding:2px 0">No players online.</div>';return;}
  plpanel.innerHTML='<div class="player-row" style="font-size:10px;color:#9299A4;font-weight:600"><span class="pn">Name</span><span class="pp">Ping</span><span class="pt">Connected</span></div>'+
    players.map(p=>`<div class="player-row"><span class="pn">${esc(p.Name)}</span><span class="pp">${p.Ping>0?p.Ping+'ms':'—'}</span><span class="pt">${p.ConnectedText||'—'}</span></div>`).join('');
}

function togglePlayers(id){
  const panel=document.getElementById('plpanel_'+id);
  const tog=document.getElementById('pltog_'+id);
  if(!panel)return;
  if(panel.classList.contains('open')){panel.classList.remove('open');return;}
  panel.classList.add('open');
  // Refresh immediately
  api('servers/'+id).then(d=>{
    const pltog=document.getElementById('pltog_'+id);
    if(pltog)pltog.textContent='▼ Players ('+d.Players.length+')';
    renderPlayerPanel(id,d.Players,d.MaxPlayers);
  }).catch(()=>{});
}

// ── Log download ──────────────────────────────────────────────────────────
async function downloadLog(id){
  try{
    const r=await fetch('/api/servers/'+id+'/log/download',{
      headers:{'Authorization':'Bearer '+TOKEN}
    });
    if(!r.ok){toast('Download failed: '+r.status,true);return;}
    const text=await r.text();
    const blob=new Blob([text],{type:'text/plain'});
    const url=URL.createObjectURL(blob);
    const a=document.createElement('a');
    a.href=url;a.download=id+'_console.log';
    document.body.appendChild(a);a.click();
    setTimeout(()=>{URL.revokeObjectURL(url);a.remove();},1000);
  }catch(e){toast('Download failed',true);}
}

// ── Notes ─────────────────────────────────────────────────────────────────
function toggleNotes(id){
  const area=document.getElementById('notes_'+id);
  if(!area)return;
  area.classList.toggle('open');
}
async function saveNotes(id){
  const ntxt=document.getElementById('ntxt_'+id);
  if(!ntxt)return;
  try{
    await api('servers/'+id+'/notes','PATCH',{notes:ntxt.value});
    _serverNotes[id]=ntxt.value;
    toast('Notes saved');
  }catch(e){toast('Save failed',true);}
}

// ── Scheduled tasks ───────────────────────────────────────────────────────
async function loadScheduled(){
  try{
    const tasks=await api('scheduled-tasks');
    const sec=document.getElementById('schedSection');
    const list=document.getElementById('schedList');
    if(!tasks||tasks.length===0){if(sec)sec.style.display='none';return;}
    if(sec)sec.style.display='';
    list.innerHTML=tasks.map(t=>`
<div class="sched-item${t.IsEnabled?'':' si-disabled'}">
  <div class="si-name">${esc(t.serverName)} — ${esc(t.action)}</div>
  <div class="si-meta">
    <span>${esc(t.frequency)}</span>
    ${t.lastRun?`<span>Last: ${esc(t.lastRun)}</span>`:''}
    ${t.nextRun?`<span>Next: ${esc(t.nextRun)}</span>`:''}
    ${!t.IsEnabled?'<span style="color:#E5716B">Disabled</span>':''}
  </div>
  <button class="btn bo" style="white-space:nowrap" onclick="runTask('${t.Id}')">Run now</button>
</div>`).join('');
  }catch(e){}
}
async function runTask(id){
  if(!confirm('Run this scheduled task now?'))return;
  try{await api('scheduled-tasks/'+id+'/run','POST');toast('Task triggered');}
  catch(e){toast('Failed: '+e,true);}
}

// ── Mini CPU sparkline ────────────────────────────────────────────────────
async function fetchPerf(id){
  try{
    const samples=await api('servers/'+id+'/perf?minutes=5');
    const sp=document.getElementById('spark_'+id);
    if(!sp)return;
    if(!samples||samples.length<2){sp.style.display='none';return;}
    sp.style.display='block';
    const w=100,h=28,n=samples.length;
    const pts=samples.map((s,i)=>{
      const x=n>1?(i/(n-1))*w:0;
      const y=h-(Math.max(0,Math.min(100,s.cpu))/100)*h;
      return x.toFixed(1)+','+y.toFixed(1);
    }).join(' ');
    sp.innerHTML=`<polyline points="${pts}" fill="none" stroke="#6EA8E8" stroke-width="1.5" vector-effect="non-scaling-stroke"/>`;
  }catch(e){}
}

// ── Log viewer ────────────────────────────────────────────────────────────
function toggleLog(id){
  const box=document.getElementById('log_'+id);
  if(!box)return;
  if(box.classList.contains('open')){box.classList.remove('open');logOpen[id]=false;}
  else{openLog(id);}
}
function openLog(id){
  const box=document.getElementById('log_'+id);
  if(!box)return;
  box.classList.add('open');
  logOpen[id]=true;
  pollLog(id);
}
async function pollLog(id){
  const box=document.getElementById('log_'+id);
  if(!box||!box.classList.contains('open'))return;
  try{
    const offset=logOffsets[id]||0;
    const r=await api('servers/'+id+'/log?offset='+offset);
    if(r.lines&&r.lines.length>0){
      r.lines.forEach((line,i)=>{
        const div=document.createElement('div');
        div.className='log-line '+(r.types[i]||'');
        div.textContent=line;
        box.appendChild(div);
      });
      box.scrollTop=box.scrollHeight;
      // Keep max 300 lines
      while(box.children.length>300)box.removeChild(box.firstChild);
    }
    logOffsets[id]=r.nextOffset;
  }catch(e){}
  setTimeout(()=>pollLog(id),2000);
}

// ── Backup list ───────────────────────────────────────────────────────────
async function toggleBackups(id){
  const row=document.getElementById('bkrow_'+id);
  if(!row)return;
  if(row.style.display!=='none'){row.style.display='none';return;}
  row.style.display='';
  row.innerHTML='<span style="font-size:12px;color:#9299A4">Loading…</span>';
  try{
    const list=await api('servers/'+id+'/backups');
    if(!list||list.length===0){row.innerHTML='<span style="font-size:12px;color:#9299A4">No backups found.</span>';return;}
    row.innerHTML=list.map(b=>`
<div style="display:flex;align-items:center;gap:8px;padding:3px 0;border-bottom:1px solid #24293026">
  <span style="font-size:11px;color:#B4BAC3;flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap" title="${esc(b.fileName)}">${esc(b.fileName)}</span>
  <span style="font-size:11px;color:#9299A4;white-space:nowrap">${esc(b.sizeText)}</span>
  <span style="font-size:11px;color:#9299A4;white-space:nowrap">${esc(b.createdAt)}</span>
  <button class="btn bo" style="padding:2px 8px;font-size:11px" onclick="restoreBackup('${id}','${esc(b.fileName)}')">Restore</button>
</div>`).join('');
  }catch(e){row.innerHTML='<span style="font-size:12px;color:#E5716B">Error loading backups</span>';}
}
async function restoreBackup(id,fileName){
  if(!confirm('Restore backup "'+fileName+'"? This will overwrite current server files.'))return;
  try{await api('servers/'+id+'/restore','POST',{fileName});toast('Restore started');}
  catch(e){toast('Restore failed: '+e,true);}
}

// ── Actions ───────────────────────────────────────────────────────────────
async function act(id,a){
  try{await api('servers/'+id+'/'+a,'POST');toast(a);setTimeout(loadAll,1500);}
  catch(e){toast('Error: '+e,true);}
}
async function sendCmd(id){
  const el=document.getElementById('c_'+id);
  if(!el||!el.value.trim())return;
  try{await api('servers/'+id+'/cmd','POST',{command:el.value});el.value='';toast('Sent');}
  catch(e){toast('Error',true);}
}

// ── Toast ─────────────────────────────────────────────────────────────────
function toast(msg,err){
  const t=document.getElementById('toast');
  t.textContent=msg;
  t.className='toast'+(err?' err-t':'')+' show';
  clearTimeout(t._tid);
  t._tid=setTimeout(()=>{t.className='toast'+(err?' err-t':'');},2500);
}

// ── Boot ──────────────────────────────────────────────────────────────────
if(TOKEN)loadAll();
</script>
</body>
</html>
""";

    public void Dispose() => Stop();
}
