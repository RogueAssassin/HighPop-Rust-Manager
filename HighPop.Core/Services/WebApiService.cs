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
public partial class WebApiService : IDisposable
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

    /// <summary>Process monitor for RustDedicated and for HighPop itself.</summary>
    public PerformanceMonitorService? Perf { get; set; }

    // Callbacks wired by MainViewModel
    public Func<IEnumerable<GameServer>>?                   GetServers    { get; set; }
    public Func<string, Task>?                              StartServer   { get; set; }
    public Func<string, Task>?                              StopServer    { get; set; }
    public Func<string, Task>?                              RestartServer { get; set; }
    public Func<string, Task>?                              UpdateServer  { get; set; }
    public Func<string, Task>?                              BackupServer  { get; set; }
    public Func<string, string, Task>?                      SendCmd       { get; set; }
    /// <summary>Runs a command and returns Rust's reply (ban list, ConVar values).</summary>
    public Func<string, string, Task<(bool Ok, string Reply)>>? Query { get; set; }
    public Func<SystemMetrics>?                             GetMetrics    { get; set; }
    public Func<(double inKbs, double outKbs)>?             GetNetwork    { get; set; }
    /// <summary>Returns log lines for a server starting at the given offset index.</summary>
    public Func<string, long, (List<string> lines, List<string> types, long nextOffset)>? GetLog { get; set; }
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
        foreach (var id in _countdowns.Keys) DropCountdown(id);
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

    private static object? TotalsJson(ProcessTotals? t) => t == null ? null : new
    {
        t.Processes,
        CpuPercent = t.CpuPercent,   // share of the whole machine
        CpuCores   = t.CpuCores,     // share of one core; 100 means one core fully used
        MemoryMb   = t.MemoryMb,     // working set
        PrivateMb  = t.PrivateMb,
        t.Threads,
    };

    /// <summary>RustDedicated's own CPU and memory for one server, or null when it is not running.</summary>
    private object? UsageFor(string serverId)
    {
        var m = Perf?.Get(serverId);
        if (m == null || !m.Alive) return null;
        return new
        {
            m.Pid,
            CpuPercent = Math.Round(m.CurrentCpu, 1),
            CpuCores   = Math.Round(m.CurrentCpuCore, 1),
            MemoryMb   = m.CurrentMemMb,
            PrivateMb  = m.PrivateMb,
            m.Threads,
        };
    }

    /// <summary>Builds a Rust player action command; returns an error message, or null on success.</summary>
    private static string? TryAction(RustPlayerAction action, string target, out string? command)
    {
        command = null;
        if (string.IsNullOrWhiteSpace(target)) return "Choose a player.";
        if (!RustPlayerCommands.TryPlayerAction(action, target, out var built, out var error)) return error;
        command = built;
        return null;
    }

    private async Task HandleRequest(HttpListenerContext ctx)
    {
        var req  = ctx.Request;
        var resp = ctx.Response;
        resp.Headers["Access-Control-Allow-Origin"]  = "*";
        resp.Headers["Access-Control-Allow-Methods"] = "GET,POST,OPTIONS";
        resp.Headers["Access-Control-Allow-Headers"] = "Authorization,Content-Type";

        if (req.HttpMethod == "OPTIONS") { resp.StatusCode = 204; resp.Close(); return; }

        // Collapse repeated slashes before anything reads the path. The routes below ignore empty
        // segments, so "//api/..." once reached them without passing the sign-in check.
        var path = "/" + string.Join('/', (req.Url?.AbsolutePath ?? "/").Split('/', StringSplitOptions.RemoveEmptyEntries));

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
                await SendHtml(resp, "<html><body style='font-family:sans-serif;background:#0a0a0b;color:#8e8e96;display:flex;align-items:center;justify-content:center;height:100vh;margin:0'><p>Web dashboard is disabled. Enable it in HighPop Settings → Web Remote Control.</p></body></html>");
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
            if (srv == null) { resp.StatusCode = 404; await SendHtml(resp, "<html><body style='background:#0a0a0b;color:#8e8e96;font-family:sans-serif'>Server not found.</body></html>"); return; }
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
            // isApiToken → authedUser == null → full access
        }

        // The API token is full access; a signed-in account gets what its role allows.
        var role = authedUser?.Role ?? UserRole.Admin;
        var isAdmin = role == UserRole.Admin;
        if (path.StartsWith("/api", StringComparison.Ordinal)
            && !WebAccess.Allows(role, WebAccess.Required(req.HttpMethod, path)))
        {
            resp.StatusCode = 403;
            await SendJson(resp, new { error = "Your account does not have access to this." });
            return;
        }

        try
        {
            if (req.HttpMethod == "GET" && path == "/api/me")
            {
                await SendJson(resp, new { username = authedUser?.Username ?? "api token", role = role.ToString() });
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/servers")
            {
                var servers = GetServers?.Invoke() ?? [];
                await SendJson(resp, servers.Select(s => new {
                    s.Id, s.DisplayName, s.GameId, Status = s.Status.ToString(),
                    Countdown = CountdownFor(s.Id),
                    s.ServerPort, s.MaxPlayers, s.CurrentPlayers,
                    Notes = s.Notes ?? "",
                    Usage = UsageFor(s.Id) }));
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
                    p.Name, p.SteamId, p.Ping, p.ConnectedSeconds, p.ConnectedText,
                    Health = p.Health, Violation = p.ViolationLevel, FamilyShare = p.IsFamilyShared,
                    Owner = p.IsFamilyShared ? p.OwnerSteamId : "",
                    Address = isAdmin ? p.Address : "" }) ?? [];
                await SendJson(resp, new {
                    srv.Id, srv.DisplayName, srv.GameId, Status = srv.Status.ToString(),
                    srv.ServerPort, srv.MaxPlayers, srv.CurrentPlayers,
                    Uptime = uptime ?? "--:--:--",
                    Players = players,
                    Notes  = srv.Notes ?? "",
                    Usage  = UsageFor(sid),
                });
                return;
            }

            // GET /api/servers/{id}/log?offset=N
            var logParts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (req.HttpMethod == "GET" && logParts.Length == 4
                && logParts[0] == "api" && logParts[1] == "servers" && logParts[3] == "log")
            {
                var serverId = logParts[2];
                long.TryParse(req.QueryString["offset"], out var offset);
                offset = Math.Max(0, offset);
                var result = GetLog?.Invoke(serverId, offset) ?? (new List<string>(), new List<string>(), offset);
                var shown = isAdmin ? result.lines : result.lines.Select(WebAccess.HideAddresses).ToList();
                await SendJson(resp, new { lines = shown, types = result.types, nextOffset = result.nextOffset });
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

            if (await HandleManagementAsync(req, resp, path, authedUser?.Username ?? "api", isAdmin)) return;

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
                    Cores        = Environment.ProcessorCount,
                    Rust         = TotalsJson(Perf?.GetServerTotals()),
                    HighPop      = TotalsJson(Perf?.GetSelfTotals()),
                    HighPopUptime = Perf != null ? (int)Perf.ManagerUptime.TotalSeconds : 0,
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
                var text     = string.Join("\n", isAdmin ? lines : lines.Select(WebAccess.HideAddresses));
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

            // GET /api/items?category=&q=   Rust item catalog for the Give menu
            if (req.HttpMethod == "GET" && path == "/api/items")
            {
                var items = RustItemCatalog.Filter(req.QueryString["category"], req.QueryString["q"])
                    .Take(400)
                    .Select(i => new { i.ShortName, i.DisplayName, i.Category, i.DefaultAmount });
                await SendJson(resp, new { Categories = RustItemCatalog.Categories, Items = items });
                return;
            }

            // POST /api/servers/{id}/player   body: { action, steamId, name, reason, duration, shortName, amount, skin, destination }
            var playerParts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (req.HttpMethod == "POST" && playerParts.Length == 4
                && playerParts[0] == "api" && playerParts[1] == "servers" && playerParts[3] == "player")
            {
                var serverId = playerParts[2];
                var target = GetServers?.Invoke().FirstOrDefault(s => s.Id == serverId);
                if (target == null) { resp.StatusCode = 404; await SendJson(resp, new { error = "Not found" }); return; }
                if (target.Status != ServerStatus.Running) { resp.StatusCode = 409; await SendJson(resp, new { error = "The server is not running." }); return; }
                if (target.GameId != "rust") { resp.StatusCode = 400; await SendJson(resp, new { error = "Player tools are only available for Rust servers." }); return; }

                JsonElement body;
                try
                {
                    using var pr = new System.IO.StreamReader(req.InputStream);
                    var text = await pr.ReadToEndAsync();
                    body = JsonDocument.Parse(text.Length > 0 ? text : "{}").RootElement.Clone();
                }
                catch (JsonException) { resp.StatusCode = 400; await SendJson(resp, new { error = "Invalid JSON" }); return; }

                string Str(string key) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                int Int(string key, int fallback) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var v) && v.TryGetInt32(out var n) ? n : fallback;
                ulong Ulong(string key) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var v) && v.TryGetUInt64(out var n) ? n : 0;

                var act   = Str("action").ToLowerInvariant();
                var sid   = Str("steamId").Trim();
                var pname = RustModerationCommands.CleanQuoted(Str("name"));
                var who   = RustModerationCommands.IsSteamId(sid) ? sid : pname;
                string? cmd = null, err = null;
                Action? record = null;   // kept in the staff records once the command is sent
                var summary = act;
                if (!WebAccess.AllowsPlayerAction(role, act))
                {
                    resp.StatusCode = 403;
                    await SendJson(resp, new { error = "Your account cannot do that to players." });
                    return;
                }

                switch (act)
                {
                    case "kick":
                        if (who.Length == 0) { err = "Choose a player."; break; }
                        cmd = $"kick \"{who}\" \"{(Str("reason").Length == 0 ? "Kicked by admin" : RustModerationCommands.CleanQuoted(Str("reason")))}\"";
                        break;
                    case "ban":
                        if (!RustModerationCommands.TryBuildBan(sid, pname, Str("reason"), Str("duration"), DateTime.UtcNow,
                                out var banCmd, out var length, out var expires, out var banErr)) { err = banErr; break; }
                        cmd = banCmd;
                        record = () => Moderation?.RecordBan(serverId, sid, pname, Str("reason"), length, expires);
                        break;
                    case "unban":
                        if (!RustModerationCommands.IsSteamId(sid)) { err = "A 17-digit Steam64 ID is required."; break; }
                        cmd = RustModerationCommands.Unban(sid);
                        record = () => Moderation?.RecordUnban(serverId, sid, pname);
                        break;
                    case "mute":            err = TryAction(RustPlayerAction.Mute, who, out cmd); break;
                    case "unmute":          err = TryAction(RustPlayerAction.Unmute, who, out cmd); break;
                    case "kill":            err = TryAction(RustPlayerAction.Kill, who, out cmd); break;
                    case "clearinventory":  err = TryAction(RustPlayerAction.ClearInventory, who, out cmd); break;
                    case "unlockblueprints":err = TryAction(RustPlayerAction.UnlockBlueprints, who, out cmd); break;
                    case "teaminfo":        err = TryAction(RustPlayerAction.TeamInfo, who, out cmd); break;
                    case "resetblueprints": err = TryAction(RustPlayerAction.ResetBlueprints, who, out cmd); break;
                    case "loadout":
                        if (!RustPlayerCommands.TryDeployLoadout(Str("loadout"), who, out var kitCmd, out var kitErr)) err = kitErr; else cmd = kitCmd;
                        break;
                    case "give":
                        if (!RustPlayerCommands.TryGive(who, Str("shortName"), Int("amount", 1), Ulong("skin"), out var giveCmd, out var giveErr)) err = giveErr; else cmd = giveCmd;
                        break;
                    case "giveall":
                        if (!RustPlayerCommands.TryGiveAll(Str("shortName"), Int("amount", 1), out var allCmd, out var allErr)) err = allErr; else cmd = allCmd;
                        break;
                    case "teleport":
                        var dest = Str("destination").Trim();
                        if (!RustPlayerCommands.TryTeleport(who, RustModerationCommands.IsSteamId(dest) ? dest : RustModerationCommands.CleanQuoted(dest), out var tpCmd, out var tpErr)) err = tpErr; else cmd = tpCmd;
                        break;
                    case "skipqueue":
                        if (!RustPlayerCommands.TrySkipQueue(sid, out var sqCmd, out var sqErr)) err = sqErr; else cmd = sqCmd;
                        break;
                    case "kickall":
                        var why = RustModerationCommands.CleanQuoted(Str("reason"));
                        cmd = $"kickall \"{(why.Length == 0 ? "Kicked by admin" : why)}\"";
                        break;
                    case "moderator":
                    case "owner":
                        if (!RustModerationCommands.IsSteamId(sid)) { err = "A 17-digit Steam64 ID is required."; break; }
                        cmd = $"{act}id {sid} \"{(pname.Length == 0 ? sid : pname)}\" \"Added from the HighPop dashboard\"";
                        break;
                    case "removemoderator":
                    case "removeowner":
                        if (!RustModerationCommands.IsSteamId(sid)) { err = "A 17-digit Steam64 ID is required."; break; }
                        cmd = $"{act} {sid}";
                        break;
                    case "message":
                        var msg = RustModerationCommands.CleanQuoted(Str("reason"));
                        if (msg.Length == 0) { err = "Type a message."; break; }
                        cmd = $"say \"{msg}\"";
                        break;
                    default:
                        err = "Unknown player action.";
                        break;
                }

                if (err != null || string.IsNullOrEmpty(cmd))
                {
                    resp.StatusCode = 400;
                    await SendJson(resp, new { error = err ?? "Nothing to send." });
                    return;
                }
                Users?.WriteAudit(authedUser?.Username ?? "api", "player_" + act, $"server={serverId} target={who} cmd={cmd}");
                await (SendCmd?.Invoke(serverId, cmd) ?? Task.CompletedTask);
                record?.Invoke();
                // Role changes only survive a restart once Rust writes users.cfg.
                if (act is "moderator" or "owner" or "removemoderator" or "removeowner")
                    await (SendCmd?.Invoke(serverId, "server.writecfg") ?? Task.CompletedTask);
                await SendJson(resp, new { ok = true, action = summary });
                return;
            }

            // POST /api/servers/{id}/{action}
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (req.HttpMethod == "POST" && parts.Length >= 3 && parts[0] == "api" && parts[1] == "servers")
            {
                var id     = parts[2];
                var action = parts.Length >= 4 ? parts[3] : string.Empty;

                switch (action)
                {
                    case "start":   await (StartServer?.Invoke(id) ?? Task.CompletedTask); break;
                    case "stop":
                    case "restart":
                        var warn = 0;
                        using (var reader = new System.IO.StreamReader(req.InputStream))
                        {
                            var body = await reader.ReadToEndAsync();
                            try
                            {
                                using var doc = JsonDocument.Parse(body.Length > 0 ? body : "{}");
                                if (doc.RootElement.TryGetProperty("warnMinutes", out var w)) warn = w.GetInt32();
                            }
                            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
                            {
                                resp.StatusCode = 400;
                                await SendJson(resp, new { error = "warnMinutes must be a whole number." });
                                return;
                            }
                        }
                        if (warn > 0 && GetServers?.Invoke().FirstOrDefault(s => s.Id == id) is { Status: ServerStatus.Running } running)
                            StartCountdown(running, action, warn);
                        else
                        {
                            DropCountdown(id);
                            var now = action == "stop" ? StopServer : RestartServer;
                            await (now?.Invoke(id) ?? Task.CompletedTask);
                        }
                        break;
                    case "cancel-countdown": Wipes?.Cancel(id); await CancelCountdownAsync(id); break;
                    case "wipe":
                        if (!await StartWipeAsync(req, resp, id, authedUser?.Username ?? "api")) return;
                        break;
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
body{font-family:-apple-system,Segoe UI,sans-serif;background:#0a0a0b;color:#b4b4ba;margin:0;padding:40px 16px;display:flex;justify-content:center}
.card{background:#030304;border:1px solid #232326;border-radius:3px;padding:28px 32px;max-width:420px;width:100%}
h1{font-size:20px;margin:0 0 4px;color:#f5f5f6}
.sub{color:#8e8e96;font-size:13px;margin-bottom:18px}
.dot{display:inline-block;width:9px;height:9px;border-radius:50%;margin-right:6px;background:{{(isRunning ? "#3ecf8e" : "#6e7681")}}}
.stat{display:flex;justify-content:space-between;padding:8px 0;border-top:1px solid #1e1e21;font-size:14px}
ul{list-style:none;padding:0;margin:10px 0 0}
li{padding:4px 0;font-size:13px;color:#f5f5f6}
.footer{margin-top:18px;font-size:11px;color:#6e7681;text-align:center}
.wake-btn{width:100%;margin-top:16px;background:#ff5a32;border:none;border-radius:3px;padding:10px;color:#fff;font-size:14px;font-weight:600;cursor:pointer}
.wake-btn:disabled{background:#232326;color:#8e8e96;cursor:default}
.wake-msg{margin-top:8px;font-size:12px;color:#8e8e96;text-align:center;min-height:16px}
</style>
</head>
<body>
<div class="card">
  <h1><img src="/favicon.ico" alt="HighPop" style="height:24px;vertical-align:middle;margin-right:8px;border-radius:2px"/>{{Esc(srv.DisplayName)}}</h1>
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
body{font-family:Figtree,system-ui,-apple-system,'Segoe UI',Roboto,sans-serif;background:#0a0a0b;color:#f5f5f6;min-height:100vh}
/* Header */
.hdr{background:#030304;border-bottom:1px solid #232326;padding:12px 24px;display:flex;align-items:center;gap:12px;position:sticky;top:0;z-index:20}
.hdr-title{font-size:16px;font-weight:700;letter-spacing:-.3px}
.hdr-right{margin-left:auto;display:flex;align-items:center;gap:10px;font-size:12px;color:#8e8e96}
.badge{border-radius:3px;padding:3px 10px;font-size:12px;border:1px solid #232326;color:#8e8e96;background:#1e1e21}
.badge.ok{border-color:#238636;color:#3ecf8e;background:#0d2116}
.badge.err{border-color:#B4443F;color:#ff7a75;background:#2a0f0f}
/* Auth */
.auth-wrap{display:flex;align-items:center;justify-content:center;min-height:calc(100vh - 80px)}
.auth-card{background:#030304;border:1px solid #232326;border-radius:3px;padding:36px 40px;width:380px}
.auth-card h2{font-size:18px;margin-bottom:20px}
.field{margin-bottom:14px}
.field label{display:block;font-size:12px;color:#8e8e96;margin-bottom:5px}
.field input{width:100%;background:#0a0a0b;border:1px solid #232326;border-radius:3px;padding:9px 12px;color:#f5f5f6;font-size:14px;outline:none;transition:border-color .15s}
.field input:focus{border-color:#ff5a32}
.btn-full{width:100%;background:#ff5a32;border:none;border-radius:3px;padding:10px;color:#0a0a0b;cursor:pointer;font-size:14px;font-weight:600}
.btn-full:hover{background:#ff7450}
.auth-msg{min-height:18px;margin:12px 0 0;font-size:12px;color:#ff7a75}
.auth-alt{display:block;margin-top:10px;font-size:12px;color:#ff5a32;text-decoration:none}
.auth-alt:hover{text-decoration:underline}
/* Main layout */
.main{padding:20px 24px;max-width:1440px;margin:0 auto}
/* System bar */
.sysbar{display:grid;grid-template-columns:repeat(auto-fill,minmax(140px,1fr));gap:10px;margin-bottom:22px}
.sysc{background:#030304;border:1px solid #232326;border-radius:3px;padding:14px 16px}
.sysc .lbl{font-size:10px;color:#8e8e96;margin-bottom:4px}
.sysc .val{font-size:20px;font-weight:700}
.sysc .sub{font-size:11px;color:#8e8e96;margin-top:2px}
/* Section header */
.sec-hdr{display:flex;align-items:center;justify-content:space-between;margin-bottom:14px}
.sec-hdr h2{font-size:13px;font-weight:600;color:#8e8e96;}
.sortsel{background:#030304;color:#b4b4ba;border:1px solid #232326;border-radius:3px;padding:5px 8px;font-size:12px;cursor:pointer}
/* Server grid */
.srv-grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(460px,1fr));gap:14px}
.srv{background:#030304;border:1px solid #232326;border-radius:3px;overflow:hidden;transition:border-color .15s}
.srv:hover{border-color:#ff5a3266}
/* Server card top */
.srv-top{padding:16px 16px 12px}
.srv-hdr{display:flex;align-items:flex-start;gap:10px}
.dot{width:9px;height:9px;border-radius:50%;margin-top:5px;flex-shrink:0;}
.dot.Running{color:#3ecf8e;background:#3ecf8e}
.dot.Stopped,.dot.NotInstalled{color:#8e8e96;background:#8e8e96}
.dot.Error{color:#ff7a75;background:#ff7a75}
.dot.Starting,.dot.Stopping,.dot.Installing,.dot.Updating{color:#f0b340;background:#f0b340}
.srv-name{font-weight:600;font-size:14px}
.srv-meta{font-size:11px;color:#8e8e96;margin-top:2px}
.srv-uptime{font-size:11px;color:#3ecf8e;font-family:'JetBrains Mono',ui-monospace,Consolas,monospace;margin-top:2px}
/* Stats row */
.srv-stats{display:flex;gap:16px;margin-top:10px;flex-wrap:wrap}
.stat{font-size:11px;color:#8e8e96;display:flex;flex-direction:column;gap:2px}
.stat span{color:#f5f5f6;font-weight:600;font-size:13px}
/* Mini perf sparkline */
.spark{width:100%;height:28px;margin-top:8px;display:none}
/* Player pills */
.players-row{margin-top:8px;display:flex;flex-wrap:wrap;gap:4px;min-height:0}
.player-pill{background:#1e1e21;border:1px solid #232326;border-radius:2px;padding:2px 7px;font-size:11px;color:#b4b4ba}
.player-pill .ping{color:#8e8e96;font-size:10px}
/* Action buttons */
.srv-btns{padding:10px 16px;display:grid;grid-template-columns:repeat(6,minmax(0,1fr));gap:5px;border-top:1px solid #1e1e21}
.btn{border:none;border-radius:3px;padding:5px 4px;cursor:pointer;font-size:12px;font-weight:500;transition:opacity .15s;white-space:nowrap;text-align:center;min-width:0;overflow:hidden;text-overflow:ellipsis}
@media(max-width:500px){
  .srv-btns{grid-template-columns:repeat(3,minmax(0,1fr))}
}
.btn:disabled{opacity:.35;cursor:not-allowed}
.btn:hover:not(:disabled){opacity:.85}
.bg{background:#2E7D57;color:#fff}
.br{background:#B4443F;color:#fff}
.bb{background:#ff5a32;color:#0a0a0b;font-weight:600}
.bo{background:#1e1e21;color:#f5f5f6;border:1px solid #232326}
/* Console row */
.con-row{padding:8px 16px 10px;display:flex;gap:6px;border-top:1px solid #1e1e21}
.con-row input{flex:1;background:#0a0a0b;border:1px solid #232326;border-radius:3px;padding:5px 10px;color:#f5f5f6;font-size:12px;font-family:'JetBrains Mono',ui-monospace,Consolas,monospace;outline:none;transition:border-color .15s}
.con-row input:focus{border-color:#ff5a32}
/* Log panel */
.log-toggle{background:none;border:none;color:#8e8e96;font-size:11px;cursor:pointer;padding:4px 16px 8px;display:block;width:100%;text-align:left}
.log-toggle:hover{color:#f5f5f6}
.log-box{display:none;background:#0a0a0b;border-top:1px solid #1e1e21;padding:10px 14px;max-height:200px;overflow-y:auto;font-family:'JetBrains Mono',ui-monospace,Consolas,monospace;font-size:11px;line-height:1.5}
.log-box.open{display:block}
.perf-grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(380px,100%),1fr));gap:10px;margin-top:10px}
.perf-card{background:#0a0a0b;border:1px solid #1e1e21;border-radius:3px;padding:10px 12px;min-width:0}
.perf-card h5{font-size:12px;color:#f5f5f6;margin-bottom:4px}
.perf-card svg{width:100%;height:110px;display:block;border-bottom:1px solid #232326}
.perf-key{display:flex;gap:12px;flex-wrap:wrap;font-size:11px;margin-bottom:6px}
.perf-axis{display:flex;justify-content:space-between;font-size:10px;color:#8e8e96;margin-top:2px}
.profile{border:1px solid #232326;border-radius:3px;padding:12px;margin-top:12px}
.pt-row input{background:#0a0a0b;border:1px solid #232326;border-radius:3px;color:#f5f5f6;font-size:12px;padding:5px 9px;color-scheme:dark}
.prof-head{display:flex;justify-content:space-between;align-items:center;gap:8px}
.prof-line{display:flex;gap:10px;align-items:center;flex-wrap:wrap;margin:6px 0;font-size:12px}
.prof-line a{color:#6cb2ff}
.profile textarea{width:100%;background:#0a0a0b;border:1px solid #232326;border-radius:3px;color:#f5f5f6;font:inherit;font-size:12px;padding:8px;margin:4px 0;color-scheme:dark}
.rec{display:flex;justify-content:space-between;align-items:center;gap:10px;padding:6px 0;border-bottom:1px solid #1e1e21;font-size:12px;word-break:break-word}
.con-filter{display:flex;gap:6px;align-items:center;flex-wrap:wrap;margin-bottom:8px}
.con-filter input{flex:1;min-width:160px;background:#0a0a0b;border:1px solid #232326;border-radius:3px;padding:6px 9px;color:#f5f5f6;font-size:12px;color-scheme:dark}
.con-filter .hint{margin:0}
.chip{background:none;border:1px solid #232326;border-radius:3px;color:#8e8e96;padding:5px 10px;font-size:12px;cursor:pointer}
.chip.on{color:#f5f5f6;border-color:#ff5a32}
.countdown{display:flex;gap:10px;align-items:center;flex-wrap:wrap;padding:8px 18px;border-top:1px solid #1e1e21;color:#f0b340;font-size:13px}
.log-line{color:#8e8e96;white-space:pre-wrap;word-break:break-all}
.log-wait{color:#6b7380;font-style:italic}
.log-line.System{color:#6cb2ff}
.log-line.Warning{color:#f0b340}
.log-line.Error{color:#ff7a75}
/* Backup row */
#bkrow_* div:last-child{border-bottom:none}
/* Toast */
.toast{position:fixed;bottom:20px;right:20px;background:#238636;color:#fff;padding:10px 18px;border-radius:3px;font-size:13px;opacity:0;transition:opacity .25s;pointer-events:none;z-index:99}
.toast.show{opacity:1}
.toast.err-t{background:#B4443F}
/* Notes */
.notes-wrap{padding:6px 16px 10px;border-top:1px solid #1e1e21}
.notes-toggle{background:none;border:none;color:#8e8e96;font-size:11px;cursor:pointer;padding:4px 16px 8px;display:block;width:100%;text-align:left}
.notes-toggle:hover{color:#f5f5f6}
.notes-area{display:none;flex-direction:column;gap:5px}
.notes-area.open{display:flex}
.notes-area textarea{width:100%;background:#0a0a0b;border:1px solid #232326;border-radius:3px;padding:7px 10px;color:#f5f5f6;font-size:12px;font-family:Figtree,system-ui,-apple-system,'Segoe UI',Roboto,sans-serif;resize:vertical;min-height:64px;outline:none;transition:border-color .15s}
.notes-area textarea:focus{border-color:#ff5a32}
.notes-save{align-self:flex-end;background:#238636;border:none;border-radius:3px;padding:4px 14px;color:#fff;font-size:12px;cursor:pointer}
.notes-save:hover{background:#2ea043}
/* Scheduled tasks */
.sched-section{margin-top:22px}
.sched-list{display:flex;flex-direction:column;gap:8px}
.sched-item{background:#030304;border:1px solid #232326;border-radius:3px;padding:12px 16px;display:flex;align-items:center;gap:10px;flex-wrap:wrap}
.sched-item .si-name{font-size:13px;font-weight:600;flex:1;min-width:120px}
.sched-item .si-meta{font-size:11px;color:#8e8e96;display:flex;gap:14px;flex-wrap:wrap}
.sched-item .si-tag{background:#1e1e21;border:1px solid #232326;border-radius:2px;padding:2px 8px;font-size:11px;color:#b4b4ba}
.sched-item .si-disabled{opacity:.45}
/* Player list panel */
.players-panel{padding:6px 16px 10px;border-top:1px solid #1e1e21;display:none}
.players-panel.open{display:block}
.players-toggle{background:none;border:none;color:#8e8e96;font-size:11px;cursor:pointer;padding:4px 16px 8px;display:block;width:100%;text-align:left}
.players-toggle:hover{color:#f5f5f6}
.player-row{display:flex;gap:8px;padding:4px 0;border-bottom:1px solid #1e1e2118;font-size:12px;align-items:center}
.player-row:last-child{border-bottom:none}
.player-row .pn{color:#f5f5f6;flex:1}
.player-row .pp{color:#8e8e96;font-size:11px;width:48px;text-align:right}
.player-row .pt{color:#8e8e96;font-size:11px;width:64px;text-align:right}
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
/* Master-detail layout */
.split{display:grid;grid-template-columns:290px minmax(0,1fr);gap:16px;align-items:start}
.srv-side{background:#030304;border:1px solid #232326;border-radius:3px;overflow:hidden;position:sticky;top:12px}
.side-hdr{display:flex;gap:8px;padding:10px;border-bottom:1px solid #1e1e21}
.side-hdr input{flex:1;min-width:0;background:#0a0a0b;border:1px solid #232326;border-radius:3px;padding:6px 9px;color:#f5f5f6;font-size:12px;outline:none}
.side-hdr input:focus{border-color:#ff5a32}
.srv-row{display:flex;align-items:center;gap:10px;padding:10px 12px;cursor:pointer;border-left:3px solid transparent;border-bottom:1px solid #1e1e21}
.srv-row:hover{background:#161618}
.srv-row.sel{background:#161618;border-left-color:#ff5a32}
.srv-row .dot{margin-top:0}
.srv-row .rn{flex:1;min-width:0}
.srv-row .rn b{display:block;font-size:13px;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.srv-row .rn span{font-size:11px;color:#8e8e96}
.srv-row .rp{font-size:12px;color:#b4b4ba;font-variant-numeric:tabular-nums}
.side-empty{padding:16px;font-size:12px;color:#8e8e96}
.srv{display:none}
.srv.sel{display:block}
.d-head{display:flex;align-items:center;gap:12px;padding:16px 18px;flex-wrap:wrap}
.d-title{flex:1;min-width:160px}
.d-actions{display:flex;gap:6px;flex-wrap:wrap}
.d-actions .btn{padding:6px 12px}
.tabs{display:flex;gap:2px;padding:0 12px;border-top:1px solid #1e1e21;border-bottom:1px solid #1e1e21;background:#0a0a0b;flex-wrap:wrap}
.tab{background:none;border:none;border-bottom:2px solid transparent;color:#8e8e96;padding:10px 10px;font-size:13px;cursor:pointer;white-space:nowrap}
.tab:hover{color:#f5f5f6}
.tab.on{color:#f5f5f6;border-bottom-color:#ff5a32}
.pane{display:none;padding:16px 18px}
.pane.on{display:block}
.ov-grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(130px,1fr));gap:10px;margin-bottom:12px}
.ov-grid .stat{background:#0a0a0b;border:1px solid #1e1e21;border-radius:3px;padding:10px 12px}
.ov-grid .stat span{display:block;font-size:16px;margin-bottom:2px}
.pane .spark{height:48px}
.ptool-bar{display:flex;gap:8px;align-items:center;margin-bottom:10px;flex-wrap:wrap}
.ptool-bar input,.pt-grid input,.pt-grid select,.modal input,.modal select{background:#0a0a0b;border:1px solid #232326;border-radius:3px;padding:6px 9px;color:#f5f5f6;font-size:12px;outline:none;min-width:0}
.ptool-bar input:focus,.pt-grid input:focus,.pt-grid select:focus,.modal input:focus{border-color:#ff5a32}
.ptool-bar .grow{flex:1;min-width:140px}
table.pl{width:100%;border-collapse:collapse;font-size:12px}
table.pl th{text-align:left;font-size:10px;font-weight:600;color:#8e8e96;padding:6px 8px;border-bottom:1px solid #232326}
table.pl td{padding:7px 8px;border-bottom:1px solid #1e1e21;vertical-align:middle}
table.pl tr.picked td{background:#21120e}
table.pl .nm{font-weight:600;color:#f5f5f6}
table.pl .id{font-family:'JetBrains Mono',ui-monospace,Consolas,monospace;color:#8e8e96;font-size:11px}
table.pl td.ac{text-align:right;white-space:nowrap}
.flag{display:inline-block;font-size:10px;border-radius:2px;padding:1px 6px;margin-left:6px;border:1px solid #232326;color:#f0b340}
.flag.bad{color:#ff7a75;border-color:#B4443F}
.btn.sm{padding:3px 9px;font-size:11px}
body[data-role="Viewer"] .mod,body[data-role="Viewer"] .adm,body[data-role="Moderator"] .adm{display:none!important}
.pt-box{margin-top:16px;border:1px solid #1e1e21;border-radius:3px;background:#0a0a0b}
.pt-box>summary{cursor:pointer;padding:10px 14px;font-size:13px;font-weight:600;list-style:none}
.pt-box>summary::-webkit-details-marker{display:none}
.pt-box[open]>summary{border-bottom:1px solid #1e1e21}
.pt-inner{padding:14px;display:grid;gap:16px}
.pt-sec h4{font-size:11px;color:#8e8e96;font-weight:600;margin-bottom:8px}
.pt-grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(150px,1fr));gap:8px;align-items:end}
.pt-grid label{display:block;font-size:11px;color:#8e8e96;margin-bottom:3px}
.pt-grid input,.pt-grid select{width:100%}
.pt-row{display:flex;gap:6px;flex-wrap:wrap;margin-top:8px}
.itemsel,select,.log-box,textarea{color-scheme:dark}
.itemsel{width:100%;background:#0a0a0b;border:1px solid #232326;border-radius:3px;color:#f5f5f6;font-size:12px;padding:4px}
.itemsel option{padding:3px 6px}
.hint{font-size:11px;color:#8e8e96;margin-top:6px}
.con-pane .log-box{max-height:420px;min-height:220px;border:1px solid #1e1e21;border-radius:3px}
.con-pane .con-row{padding:10px 0 0;border-top:none}
.modal-bg{position:fixed;inset:0;background:rgba(0,0,0,.6);display:flex;align-items:center;justify-content:center;z-index:120}
.modal{background:#030304;border:1px solid #232326;border-radius:3px;padding:20px;width:min(420px,92vw)}
.modal h3{font-size:15px;margin-bottom:12px}
.modal label{display:block;font-size:12px;color:#8e8e96;margin:10px 0 4px}
.modal input,.modal select{width:100%}
.modal .mrow{display:flex;gap:8px;justify-content:flex-end;margin-top:16px}
.empty{font-size:12px;color:#8e8e96;padding:10px 0}
.sysc.hl{border-top:2px solid #ff5a32}
.sysc .val{font-variant-numeric:tabular-nums}
.ov-grid .stat small{display:block;font-size:10px;color:#8e8e96;margin-top:2px}
.sub-h{font-size:13px;font-weight:600;margin:16px 0 8px}
.sub-h:first-child{margin-top:0}
.lrow{display:flex;gap:10px;align-items:center;padding:6px 0;border-bottom:1px solid #1e1e21}
.lrow code{flex:1;font-family:'JetBrains Mono',ui-monospace,Consolas,monospace;font-size:11px;color:#b4b4ba;word-break:break-all}
.srow{display:grid;grid-template-columns:minmax(0,1fr) 140px auto;gap:10px;align-items:center;padding:7px 0;border-bottom:1px solid #1e1e21;font-size:12px}
.srow small{display:block;color:#8e8e96;font-family:'JetBrains Mono',ui-monospace,Consolas,monospace;font-size:10px}
.srow input,.srow select{background:#0a0a0b;border:1px solid #232326;border-radius:3px;padding:6px 9px;color:#f5f5f6;font-size:12px;min-width:0;color-scheme:dark}
.kv{display:grid;grid-template-columns:minmax(130px,200px) minmax(0,1fr);font-size:12px}
.kv dt{color:#8e8e96;padding:5px 0;border-bottom:1px solid #1e1e21}
.kv dd{padding:5px 0;border-bottom:1px solid #1e1e21;word-break:break-all}
.cmdline{background:#0a0a0b;border:1px solid #1e1e21;border-radius:3px;padding:10px;font-family:'JetBrains Mono',ui-monospace,Consolas,monospace;font-size:11px;color:#b4b4ba;white-space:pre-wrap;word-break:break-all}
.quick-cmds{display:flex;gap:6px;align-items:center;flex-wrap:wrap;margin-top:10px;font-size:11px;color:#8e8e96}
.con-pane .con-row{align-items:center}
.con-row select{background:#0a0a0b;border:1px solid #232326;border-radius:3px;padding:5px 8px;color:#f5f5f6;font-size:12px;outline:none}
.con-pane .hint{margin-top:8px}
@media(max-width:860px){
.split{grid-template-columns:minmax(0,1fr)}
.srv-side{position:static}
}
</style>
</head>
<body>
<div class="hdr">
  <div class="hdr-title"><img src="/favicon.ico" alt="HighPop" style="height:28px;vertical-align:middle;margin-right:8px"/>Dashboard</div>
  <div class="hdr-right">
    <span id="refreshTxt"></span>
    <span class="badge" id="conBadge">Not signed in</span>
    <span id="whoTxt"></span>
    <button class="btn bo sm" id="logoutBtn" onclick="logout()" style="display:none">Log out</button>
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
      <div class="sysc hl"><div class="lbl">RustDedicated CPU</div><div class="val" id="sRustCpu">—</div><div class="sub" id="sRustCpuSub"></div></div>
      <div class="sysc hl"><div class="lbl">RustDedicated memory</div><div class="val" id="sRustMem">—</div><div class="sub" id="sRustMemSub"></div></div>
      <div class="sysc"><div class="lbl">HighPop itself</div><div class="val" id="sHpMem">—</div><div class="sub" id="sHpSub"></div></div>
      <div class="sysc"><div class="lbl">Servers running</div><div class="val" id="sRun">—</div><div class="sub" id="sTotal"></div></div>
      <div class="sysc"><div class="lbl">Network</div><div class="val net">↓ <span id="sNetIn">—</span></div><div class="sub">↑ <span id="sNetOut">—</span></div></div>
    </div>
    <!-- Servers: list on the left, selected server on the right -->
    <div class="split">
      <aside class="srv-side">
        <div class="side-hdr">
          <input id="srvFilter" placeholder="Find a server…" oninput="renderList()">
          <select class="sortsel" id="sortSel" onchange="setSortMode(this.value)" aria-label="Sort servers">
            <option value="name-asc">A → Z</option>
            <option value="name-desc">Z → A</option>
            <option value="game-asc">Game</option>
            <option value="status">Status</option>
          </select>
        </div>
        <div id="srvList"></div>
      </aside>
      <section id="srvGrid"></section>
    </div>

    <!-- Scheduled tasks -->
    <div class="sched-section adm" id="schedSection" style="display:none">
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
    // A read that never answers would stop the console's next poll, so give up on it.
    signal:(method||'GET')==='GET'?AbortSignal.timeout(20000):undefined,
    headers:{'Authorization':'Bearer '+TOKEN,'Content-Type':'application/json'},
    body:body?JSON.stringify(body):null
  });
  if(!r.ok)throw r.status;
  return r.json();
}

let ROLE='';
async function loadMe(){
  const me=await api('me');
  ROLE=me.role;document.body.dataset.role=ROLE;
  document.getElementById('whoTxt').textContent=me.username+' · '+(ROLE==='Admin'?'Administrator':ROLE);
  document.getElementById('logoutBtn').style.display='';
}
function logout(){
  localStorage.removeItem('highpop_token');localStorage.removeItem('wgs_token');
  location.reload();
}

// ── Main refresh ─────────────────────────────────────────────────────────
async function loadAll(){
  try{
    if(!ROLE)await loadMe();
    const[sv,sys]=await Promise.all([api('servers'),api('system')]);
    if(ROLE==='Admin')loadScheduled();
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
      ROLE='';document.getElementById('whoTxt').textContent='';document.getElementById('logoutBtn').style.display='none';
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
function fmtMb(mb){return mb==null?'—':mb>=1024?(mb/1024).toFixed(2)+' GB':mb+' MB';}
function setText(id,v){const el=document.getElementById(id);if(el)el.textContent=v;}
function renderSys(s,sv){
  const r=s.Rust,h=s.HighPop,cores=s.Cores||1;
  const run=sv.filter(x=>x.Status==='Running').length;
  setText('sRustCpu',r&&r.Processes?r.CpuPercent.toFixed(1)+'%':'—');
  setText('sRustCpuSub',r&&r.Processes?(r.CpuCores/100).toFixed(2)+' of '+cores+' cores':'No server running');
  setText('sRustMem',r&&r.Processes?fmtMb(r.MemoryMb):'—');
  setText('sRustMemSub',r&&r.Processes?fmtMb(r.PrivateMb)+' committed':'');
  setText('sHpMem',h&&h.Processes?fmtMb(h.MemoryMb):'—');
  setText('sHpSub',h&&h.Processes?h.CpuPercent.toFixed(1)+'% CPU':'');
  setText('sRun',run);
  setText('sTotal','of '+sv.length);
  setText('sNetIn',fmtNet(s.NetworkInKbs));
  setText('sNetOut',fmtNet(s.NetworkOutKbs));
}
function renderUsage(id,u){
  setText('ov_cpu_'+id,u?u.CpuPercent.toFixed(1)+'%':'—');
  setText('ov_cpusub_'+id,u?(u.CpuCores/100).toFixed(2)+' cores · '+u.Threads+' threads':'');
  setText('ov_mem_'+id,u?fmtMb(u.MemoryMb):'—');
  setText('ov_memsub_'+id,u?fmtMb(u.PrivateMb)+' committed · PID '+u.Pid:'');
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

let lastServerList=null, selId=localStorage.getItem('highpopSel')||'';
const tabOf={}, playersCache={}, pickedOf={};
function renderServers(list){
  lastServerList=list;
  const sorted=sortServers(list);
  if(!sorted.some(s=>s.Id===selId))selId=sorted.length?sorted[0].Id:'';
  const grid=document.getElementById('srvGrid');
  const incoming=new Set(sorted.map(s=>s.Id));
  [...grid.querySelectorAll('.srv')].forEach(el=>{if(!incoming.has(el.dataset.id))el.remove();});
  sorted.forEach(s=>upsertCard(s));
  grid.querySelectorAll('.srv').forEach(el=>el.classList.toggle('sel',el.dataset.id===selId));
  if(!sorted.length)grid.innerHTML='<div class="empty">No servers are set up in HighPop yet.</div>';
  renderList();
}
function renderList(){
  const box=document.getElementById('srvList');
  if(!box||!lastServerList)return;
  const q=(document.getElementById('srvFilter').value||'').trim().toLowerCase();
  const rows=sortServers(lastServerList).filter(s=>!q||s.DisplayName.toLowerCase().includes(q)||(s.GameId||'').toLowerCase().includes(q));
  box.innerHTML=rows.length?rows.map(s=>{
    const run=s.Status==='Running';
    return `<div class="srv-row${s.Id===selId?' sel':''}" onclick="selectServer('${s.Id}')" role="button" tabindex="0">
  <div class="dot ${sc(s.Status)}"></div>
  <div class="rn"><b>${esc(s.DisplayName)}</b><span>${esc(s.GameId)} · ${statusLabel(s.Status)}</span></div>
  <div class="rp">${run?s.CurrentPlayers+'/'+s.MaxPlayers:'—'}</div>
</div>`;}).join(''):'<div class="side-empty">No servers match.</div>';
}
function selectServer(id){
  selId=id;localStorage.setItem('highpopSel',id);
  document.querySelectorAll('#srvGrid .srv').forEach(el=>el.classList.toggle('sel',el.dataset.id===id));
  renderList();
  setTab(id,tabOf[id]||'overview');
}

const TABS=[['overview','Overview'],['players','Players'],['console','Console','mod'],['lists','Bans &amp; mutes','mod'],['performance','Performance'],['settings','Settings','adm'],['info','Startup &amp; info'],['backups','Backups','adm'],['notes','Notes']];
function setTab(id,t){
  const prev=tabOf[id];
  tabOf[id]=t;
  document.querySelectorAll('.srv[data-id="'+id+'"] .tab').forEach(b=>b.classList.toggle('on',b.dataset.tab===t));
  TABS.forEach(([k])=>{document.getElementById('pane_'+k+'_'+id)?.classList.toggle('on',k===t);});
  if(prev==='console'&&t!=='console'){logOpen[id]=false;document.getElementById('log_'+id)?.classList.remove('open');}
  if(t==='console')openLog(id);
  if(t==='backups')loadBackups(id);
  if(t==='players'){fetchDetail(id);ensureItems();}
  if(t==='info')loadInfo(id);
  if(t==='overview')fetchHealth(id);
  if(t==='performance')pollPerf(id);
  if(t==='players'&&ROLE!=='Viewer')loadRecords(id);
  if(t==='settings')loadSettings(id);
  if(t==='lists')loadLists(id);
}

function upsertCard(s){
  const grid=document.getElementById('srvGrid');
  let card=grid.querySelector('.srv[data-id="'+s.Id+'"]');
  const isNew=!card;
  const isRun=s.Status==='Running',isStop=!isRun&&s.Status!=='Starting'&&s.Status!=='Stopping';
  const isBusy=s.Status==='Starting'||s.Status==='Stopping'||s.Status==='Installing'||s.Status==='Updating';

  if(isNew){
    card=document.createElement('div');card.className='srv';card.dataset.id=s.Id;
    const id=s.Id;
    card.innerHTML=`
<div class="d-head">
  <div class="dot" id="dot_${id}" style="margin-top:0"></div>
  <div class="d-title"><div class="srv-name">${esc(s.DisplayName)}</div><div class="srv-meta" id="meta_${id}"></div></div>
  <div class="d-actions adm">
    <button class="btn bg" id="btn_start_${id}" onclick="act('${id}','start')">Start</button>
    <button class="btn br" id="btn_stop_${id}" onclick="act('${id}','stop')">Stop</button>
    <button class="btn bb" id="btn_restart_${id}" onclick="act('${id}','restart')">Restart</button>
    <button class="btn bo" onclick="act('${id}','update')">Update</button>
    <button class="btn bo" onclick="act('${id}','backup')">Back up now</button>
    <button class="btn br adm" onclick="wipeServer('${id}')">Wipe</button>
  </div>
</div>
<div class="countdown" id="cd_${id}" style="display:none"><span id="cdtxt_${id}" role="status"></span><button class="btn bo sm adm" onclick="act('${id}','cancel-countdown')">Cancel countdown</button></div>
<div class="tabs" role="tablist">${TABS.map(([k,l,need])=>`<button class="tab ${need||''}${k==='overview'?' on':''}" data-tab="${k}" role="tab" onclick="setTab('${id}','${k}')">${l}</button>`).join('')}</div>

<div class="pane on" id="pane_overview_${id}">
  <div class="ov-grid">
    <div class="stat"><span id="ov_status_${id}">—</span>Status</div>
    <div class="stat"><span id="pl_${id}">${s.CurrentPlayers}/${s.MaxPlayers}</span>Players</div>
    <div class="stat"><span>${s.ServerPort}</span>Port</div>
    <div class="stat"><span id="up_${id}">—</span>Uptime</div>
    <div class="stat"><span id="ov_cpu_${id}">—</span>Rust CPU<small id="ov_cpusub_${id}"></small></div>
    <div class="stat"><span id="ov_mem_${id}">—</span>Rust memory<small id="ov_memsub_${id}"></small></div>
    <div class="stat"><span id="ov_fps_${id}">—</span>Server FPS</div>
    <div class="stat"><span id="ov_ent_${id}">—</span>Entities</div>
  </div>
  <div class="stat" style="font-size:11px;color:#8e8e96;margin-bottom:4px" id="spark_lbl_${id}">CPU, last 5 minutes</div>
  <svg class="spark" id="spark_${id}" viewBox="0 0 100 28" preserveAspectRatio="none"></svg>
  <div class="empty" id="spark_none_${id}" style="display:none">Chart appears while the server is running.</div>
</div>

<div class="pane" id="pane_players_${id}">
  <div class="ptool-bar">
    <input class="grow" id="pf_${id}" placeholder="Filter by name or SteamID…" oninput="renderPlayers('${id}')">
    <button class="btn bo" onclick="fetchDetail('${id}',true)">Refresh</button>
    <span class="hint" id="plcount_${id}"></span>
  </div>
  <div style="overflow-x:auto"><table class="pl"><thead><tr><th>Player</th><th>SteamID</th><th>Ping</th><th>Connected</th><th>Health</th><th></th></tr></thead><tbody id="plbody_${id}"></tbody></table></div>
  <div class="empty" id="plempty_${id}"></div>
  <details class="pt-box mod"><summary>Noted and banned players</summary><div class="pt-inner" id="recs_${id}"></div></details>

  <div class="profile mod" id="prof_${id}" style="display:none">
    <div class="prof-head"><h4 id="prof_name_${id}"></h4><button class="btn bo sm" onclick="closeProfile('${id}')">Close</button></div>
    <div class="prof-line"><code id="prof_sid_${id}"></code><button class="btn bo sm" onclick="copySid('${id}')">Copy SteamID</button><a id="prof_link_${id}" target="_blank" rel="noopener noreferrer">Steam profile</a></div>
    <dl class="kv" id="prof_info_${id}"></dl>
    <label class="hint" for="prof_note_${id}">Staff notes (also shown in the desktop app)</label>
    <textarea id="prof_note_${id}" rows="3" maxlength="2000"></textarea>
    <div class="pt-row"><button class="btn bb sm" onclick="saveNote('${id}')">Save note</button></div>
  </div>

  <details class="pt-box mod" id="ptbox_${id}" open>
    <summary>Player tools</summary>
    <div class="pt-inner">
      <div class="pt-sec">
        <h4>Target player</h4>
        <div class="pt-grid">
          <div><label>Name or SteamID</label><input id="pt_target_${id}" placeholder="Pick Tools on a player, or type here"></div>
          <div><label>Reason (kick or ban)</label><input id="pt_reason_${id}" placeholder="Optional"></div>
          <div><label>Ban length (blank = permanent)</label><input id="pt_dur_${id}" placeholder="30m, 12h, 7d, 1M7d"></div>
        </div>
        <div class="pt-row">
          <button class="btn bo sm" onclick="ptool('${id}','kick')">Kick</button>
          <button class="btn br sm" onclick="ptool('${id}','ban')">Ban</button>
          <button class="btn bo sm" onclick="ptool('${id}','unban')">Unban (SteamID)</button>
          <button class="btn bo sm" onclick="ptool('${id}','mute')">Mute</button>
          <button class="btn bo sm" onclick="ptool('${id}','unmute')">Unmute</button>
          <button class="btn bo sm" onclick="ptool('${id}','teaminfo')">Team info</button>
          <button class="btn bo sm adm" onclick="ptool('${id}','skipqueue')">Skip queue</button>
          <button class="btn bo sm adm" onclick="ptool('${id}','unlockblueprints')">Unlock blueprints</button>
          <button class="btn br sm adm" onclick="ptool('${id}','kill')">Kill</button>
          <button class="btn br sm adm" onclick="ptool('${id}','clearinventory')">Clear inventory</button>
        </div>
        <div class="pt-row adm">
          <span class="hint">Server roles:</span>
          <button class="btn bo sm" onclick="ptool('${id}','moderator')">Make moderator</button>
          <button class="btn bo sm" onclick="ptool('${id}','removemoderator')">Remove moderator</button>
          <button class="btn bo sm" onclick="ptool('${id}','owner')">Make owner</button>
          <button class="btn bo sm" onclick="ptool('${id}','removeowner')">Remove owner</button>
        </div>
        <div class="pt-row adm">
          <input id="lo_${id}" placeholder="Loadout name" aria-label="Loadout name">
          <button class="btn bo sm" onclick="ptool('${id}','loadout')">Give loadout</button>
          <button class="btn bo sm" onclick="quickCmd('${id}','inventory.listloadouts');toast('Loadouts are listed in the Console tab')">List loadouts</button>
          <button class="btn br sm" onclick="ptool('${id}','resetblueprints')">Reset blueprints</button>
        </div>
        <div class="hint">Commands go to the server over WebRCON and are recorded in the HighPop audit log. Bans need the 17-digit SteamID.</div>
      </div>

      <div class="pt-sec adm">
        <h4>Give items</h4>
        <div class="pt-grid">
          <div><label>Category</label><select id="gv_cat_${id}" onchange="fillItems('${id}')"></select></div>
          <div><label>Search</label><input id="gv_q_${id}" placeholder="Name or short name" oninput="fillItems('${id}')"></div>
          <div><label>Amount</label><input id="gv_amt_${id}" type="number" min="1" max="1000000" value="1"></div>
          <div><label>Skin ID (optional)</label><input id="gv_skin_${id}" inputmode="numeric"></div>
        </div>
        <select class="itemsel" id="gv_list_${id}" size="7" style="margin-top:8px" onchange="pickItem('${id}')"></select>
        <div class="pt-row">
          <button class="btn bb sm" onclick="ptool('${id}','give')">Give to target</button>
          <button class="btn bo sm" onclick="ptool('${id}','giveall')">Give to everyone online</button>
          <span class="hint" id="gv_pick_${id}" style="align-self:center">Pick an item above.</span>
        </div>
      </div>

      <div class="pt-sec">
        <h4><span class="adm">Teleport and </span>Messages</h4>
        <div class="pt-grid">
          <div class="adm"><label>Teleport target to (name or SteamID)</label><input id="tp_dest_${id}"></div>
          <div><label>Server message (say)</label><input id="msg_${id}" placeholder="Shown to everyone in chat"></div>
        </div>
        <div class="pt-row">
          <button class="btn bo sm adm" onclick="ptool('${id}','teleport')">Teleport</button>
          <button class="btn bo sm" onclick="ptool('${id}','message')">Send message</button>
        </div>
      </div>
    </div>
  </details>
</div>

<div class="pane" id="pane_performance_${id}">
  <div class="ptool-bar">
    <label class="hint" for="pr_${id}">Time range</label>
    <select class="sortsel" id="pr_${id}" onchange="drawPerf('${id}')"><option value="1">1 minute</option><option value="5">5 minutes</option><option value="15" selected>15 minutes</option><option value="30">30 minutes</option><option value="60">60 minutes</option></select>
    <span class="hint" id="pstat_${id}" role="status">Waiting for the server.</span>
  </div>
  <div class="hint" id="psum_${id}"></div>
  <div class="perf-grid" id="pgrid_${id}"></div>
  <h4 class="sub-h" id="phead_${id}">Time in plugin hooks</h4>
  <dl class="kv" id="pplug_${id}"></dl>
</div>

<div class="pane con-pane" id="pane_console_${id}">
  <div class="con-filter">
    <input type="search" id="lf_${id}" placeholder="Search the console…" aria-label="Search the console" oninput="filterLog('${id}')">
    ${[['all','All'],['chat','Chat'],['kills','Kills'],['plugins','Plugins'],['errors','Errors']].map(([k,l])=>`<button class="chip${k==='all'?' on':''}" data-kind="${k}" onclick="pickKind('${id}','${k}')">${l}</button>`).join('')}
    <span class="hint" id="lfn_${id}" role="status"></span>
  </div>
  <div class="log-box" id="log_${id}"></div>
  <div class="quick-cmds adm">
    <span>Quick:</span>
    <button class="btn bo sm" onclick="quickCmd('${id}','server.save')" title="Save the world now">Save world</button>
    <button class="btn bo sm" onclick="quickCmd('${id}','status')" title="Connected players">Status</button>
    <button class="btn bo sm" onclick="quickCmd('${id}','serverinfo')">Server info</button>
    <button class="btn bo sm" onclick="quickCmd('${id}','banlistex')" title="List banned players">Ban list</button>
    <button class="btn bo sm" onclick="quickCmd('${id}','mutelist')">Mute list</button>
  </div>
  <div class="con-row">
    <select class="adm" id="cm_${id}" onchange="conMode('${id}')" aria-label="Input mode"><option value="cmd">Command</option><option value="say">Chat</option></select>
    <input class="adm" id="c_${id}" placeholder="Console command…" autocomplete="off" onkeydown="conKey(event,'${id}')">
    <button class="btn bb adm" onclick="sendCmd('${id}')">Send</button>
    <button class="btn bo" onclick="downloadLog('${id}')" title="Download the full console log">Download log</button>
  </div>
  <div class="hint adm" id="chint_${id}">Runs a Rust console command. Replies show in the log above. Use Chat to speak to everyone in game.</div>
</div>

<div class="pane" id="pane_lists_${id}">
  <div class="ptool-bar"><button class="btn bo" onclick="loadLists('${id}')">Refresh</button><button class="btn br adm" onclick="kickAll('${id}')">Kick everyone</button></div>
  <h4 class="sub-h">Banned players</h4><div id="bans_${id}"></div>
  <h4 class="sub-h">Muted players</h4><div id="mutes_${id}"></div>
</div>

<div class="pane" id="pane_settings_${id}"><div class="hint" id="sethint_${id}"></div><div id="settings_${id}"></div></div>

<div class="pane" id="pane_info_${id}"><div id="info_${id}"></div></div>

<div class="pane" id="pane_backups_${id}"><div id="bkrow_${id}"></div></div>

<div class="pane" id="pane_notes_${id}">
  <div class="notes-area open">
    <textarea id="ntxt_${id}" placeholder="Server notes…" rows="6"></textarea>
    <button class="notes-save adm" onclick="saveNotes('${id}')">Save notes</button>
  </div>
</div>
`;
    grid.appendChild(card);
  }

  const dot=document.getElementById('dot_'+s.Id);
  if(dot)dot.className='dot '+sc(s.Status);
  const meta=document.getElementById('meta_'+s.Id);
  if(meta)meta.textContent=s.GameId+' · '+statusLabel(s.Status);
  countdowns[s.Id]=s.Countdown?{action:s.Countdown.Action,ends:Date.now()+s.Countdown.SecondsLeft*1000}:null;
  renderCountdown(s.Id);
  const ovs=document.getElementById('ov_status_'+s.Id);
  if(ovs)ovs.textContent=statusLabel(s.Status);
  const btnStart=document.getElementById('btn_start_'+s.Id);
  if(btnStart)btnStart.disabled=isRun||isBusy;
  const btnStop=document.getElementById('btn_stop_'+s.Id);
  if(btnStop)btnStop.disabled=isStop;
  const btnRestart=document.getElementById('btn_restart_'+s.Id);
  if(btnRestart)btnRestart.disabled=!isRun;

  if(isRun){
    if(s.Id===selId||isNew){fetchDetail(s.Id);fetchPerf(s.Id);}
  }else{
    const sp=document.getElementById('spark_'+s.Id);if(sp)sp.style.display='none';
    const none=document.getElementById('spark_none_'+s.Id);if(none)none.style.display='';
    const upEl=document.getElementById('up_'+s.Id);if(upEl)upEl.textContent='—';
    playersCache[s.Id]=[];renderPlayers(s.Id);
    renderUsage(s.Id,null);
    renderHealth(s.Id,null);
    if(_serverNotes[s.Id]==null&&s.Notes!=null){
      _serverNotes[s.Id]=s.Notes;
      const ntxt=document.getElementById('ntxt_'+s.Id);
      if(ntxt)ntxt.value=s.Notes;
    }
  }
  if(isNew&&s.Id===selId)setTab(s.Id,'overview');
}

// ── Server health (RCON serverinfo) ──────────────────────────────────────
const healthBusy={};
function renderHealth(id,l){
  setText('ov_fps_'+id,l?l.Framerate:'—');
  setText('ov_ent_'+id,l?l.EntityCount.toLocaleString('en'):'—');
}
async function fetchHealth(id){
  if(healthBusy[id]||(tabOf[id]||'overview')!=='overview')return;
  healthBusy[id]=true;
  try{renderHealth(id,(await api('servers/'+id+'/health')).live);}catch(e){renderHealth(id,null);}
  healthBusy[id]=false;
}

// ── Server detail (uptime + players) ─────────────────────────────────────
const _serverNotes={};
async function fetchDetail(id,force){
  try{
    const d=await api('servers/'+id);
    const el=document.getElementById('up_'+id);
    if(el)el.textContent=d.Uptime;
    const plEl=document.getElementById('pl_'+id);
    if(plEl)plEl.textContent=d.Players.length+'/'+d.MaxPlayers;
    renderUsage(id,d.Usage);
    playersCache[id]=d.Players;
    renderPlayers(id);
    const ntxt=document.getElementById('ntxt_'+id);
    if(ntxt&&_serverNotes[id]==null){_serverNotes[id]=d.Notes||'';ntxt.value=_serverNotes[id];}
    if(force)toast('Player list refreshed');
  }catch(e){}
}

function renderPlayers(id){
  const body=document.getElementById('plbody_'+id);
  if(!body)return;
  const all=playersCache[id]||[];
  const q=(document.getElementById('pf_'+id)?.value||'').trim().toLowerCase();
  const rows=all.filter(p=>!q||p.Name.toLowerCase().includes(q)||String(p.SteamId).includes(q));
  const empty=document.getElementById('plempty_'+id);
  const cnt=document.getElementById('plcount_'+id);
  if(cnt)cnt.textContent=all.length+' online';
  if(empty)empty.textContent=all.length===0?'No players online.':(rows.length===0?'No players match the filter.':'');
  const picked=pickedOf[id]||'';
  body.innerHTML=rows.map(p=>{
    const hp=p.Health>=0?Math.round(p.Health):'—';
    const flags=(p.Violation>0?`<span class="flag bad" title="Anti-hack violation level">AH ${p.Violation.toFixed(1)}</span>`:'')+(p.FamilyShare?'<span class="flag" title="Playing on a shared copy">Family share</span>':'');
    return `<tr class="${p.SteamId===picked?'picked':''}">
  <td><span class="nm">${esc(p.Name)}</span>${flags}</td>
  <td class="id">${esc(String(p.SteamId))}</td>
  <td>${p.Ping>0?p.Ping+' ms':'—'}</td>
  <td>${esc(p.ConnectedText||'—')}</td>
  <td>${hp}</td>
  <td class="ac">
    <button class="btn bo sm mod" onclick="pickPlayer('${id}','${esc(String(p.SteamId))}')">Tools</button>
    <button class="btn bo sm mod" onclick="quickKick('${id}','${esc(String(p.SteamId))}')">Kick</button>
    <button class="btn br sm mod" onclick="quickBan('${id}','${esc(String(p.SteamId))}')">Ban</button>
  </td></tr>`;}).join('');
}
// ── Player profile and staff records ─────────────────────────────────────
const records={},profileOf={};
async function loadRecords(id){
  try{records[id]=await api('servers/'+id+'/records');}catch(e){return;}
  const box=document.getElementById('recs_'+id);
  if(!box)return;
  box.innerHTML=records[id].length?records[id].map(r=>`<div class="rec"><div><b>${esc(r.Name||r.SteamId)}</b> <span class="id">${esc(r.SteamId)}</span><div class="hint">${esc([r.Ban,r.BanReason,r.Notes].filter(x=>x).join(' · '))}</div></div><button class="btn bo sm" onclick="pickPlayer('${id}','${esc(r.SteamId)}')">Open</button></div>`).join(''):'<div class="empty">No notes or bans recorded yet.</div>';
}
function showProfile(id,sid){
  const p=findPlayer(id,sid),r=(records[id]||[]).find(x=>x.SteamId===sid),box=document.getElementById('prof_'+id);
  if(!box||!/^\d{17}$/.test(sid))return;
  const changed=profileOf[id]?.sid!==sid;
  profileOf[id]={sid,name:p?p.Name:(r?r.Name:'')};
  box.style.display='';
  setText('prof_name_'+id,profileOf[id].name||'Unknown player');
  setText('prof_sid_'+id,sid);
  document.getElementById('prof_link_'+id).href='https://steamcommunity.com/profiles/'+sid;
  const rows=[['Status',p?'Online for '+p.ConnectedText:'Not online']];
  if(p){
    rows.push(['Ping',p.Ping>0?p.Ping+' ms':'—'],['Health',p.Health>=0?Math.round(p.Health):'—'],['Anti-hack level',p.Violation.toFixed(1)]);
    if(p.Owner)rows.push(['Shared from',p.Owner]);
    if(p.Address)rows.push(['IP address',p.Address]);
  }
  if(r&&r.Ban)rows.push(['Ban',r.Ban+(r.BanReason?': '+r.BanReason:'')]);
  document.getElementById('prof_info_'+id).innerHTML=rows.map(([k,v])=>`<dt>${k}</dt><dd>${esc(String(v))}</dd>`).join('');
  if(changed)document.getElementById('prof_note_'+id).value=r?r.Notes:'';
}
function closeProfile(id){profileOf[id]=null;document.getElementById('prof_'+id).style.display='none';}
function copySid(id){
  // The clipboard needs HTTPS or localhost; on a plain LAN address show the ID to copy by hand.
  const sid=profileOf[id].sid;
  if(navigator.clipboard)navigator.clipboard.writeText(sid).then(()=>toast('SteamID copied'),()=>prompt('SteamID',sid));
  else prompt('SteamID',sid);
}
async function saveNote(id){
  const t=profileOf[id];
  try{
    await api('servers/'+id+'/records','POST',{steamId:t.sid,name:t.name,notes:document.getElementById('prof_note_'+id).value});
    toast('Note saved');loadRecords(id);
  }catch(e){toast('Note not saved: '+e,true);}
}

// ── Performance (RogueRust samples) ──────────────────────────────────────
const perfData={},perfBusy={},perfTimer={};
async function pollPerf(id){
  clearTimeout(perfTimer[id]);
  if(tabOf[id]!=='performance'||selId!==id)return;
  if(!perfBusy[id]&&!document.hidden){
    perfBusy[id]=true;
    try{
      let h=perfData[id]||(perfData[id]={run:null,last:0,samples:[],plugins:[],seconds:0});
      for(let i=0;i<15;i++){
        const d=await api('servers/'+id+'/metrics?after='+h.last);
        if(!d.available){setText('pstat_'+id,'No data. The server must be running with a RogueRust extension that has roguerust.metrics (4.4.96 or later).');break;}
        if((h.run!==null&&d.run!==h.run)||d.latest<h.last){h=perfData[id]={run:d.run,last:0,samples:[],plugins:[],seconds:0};continue;}
        h.run=d.run;h.plugins=d.plugins;h.seconds=d.pluginSeconds;
        setText('pstat_'+id,'Live from the RogueRust extension.');
        if(!d.samples.length){h.last=d.latest;break;}
        h.samples=h.samples.concat(d.samples).slice(-3600);
        h.last=d.samples[d.samples.length-1].n;
        if(h.last>=d.latest)break;
      }
      drawPerf(id);
    }catch(e){setText('pstat_'+id,'Could not reach HighPop.');}
    perfBusy[id]=false;
  }
  perfTimer[id]=setTimeout(()=>pollPerf(id),3000);
}
// Two lines per chart. "shared" charts use one scale; the others scale each line to its own maximum.
const CHARTS=[['Frames',['fps','Server FPS',''],['slow','Slowest frame',' ms'],false],['Memory',['managed','Managed',' MB'],['process','Process',' MB'],true],
  ['World',['entities','Entities',''],['players','Players',''],false],['Network',['netIn','In',' KB/s'],['netOut','Out',' KB/s'],true]];
function drawPerf(id){
  const h=perfData[id],grid=document.getElementById('pgrid_'+id);
  if(!h||!grid)return;
  const since=Date.now()-document.getElementById('pr_'+id).value*60000,s=h.samples.filter(x=>x.t>=since);
  const clock=t=>new Date(t).toLocaleTimeString('en-GB');
  if(s.length<2){grid.innerHTML='<div class="empty">No samples in this range yet.</div>';setText('psum_'+id,'');}
  else{
    const last=s[s.length-1],start=s[0].t,span=Math.max(1,last.t-start);
    setText('psum_'+id,'FPS '+Math.round(last.fps)+' (lowest '+Math.round(Math.min(...s.map(x=>x.fps)))+') · slowest frame '+Math.round(Math.max(...s.map(x=>x.slow)))+' ms · '+last.entities.toLocaleString('en')+' entities · '+last.players+' players');
    grid.innerHTML=CHARTS.map(([title,a,b,shared])=>{
      const top=k=>Math.max(1,...s.map(x=>x[k])),both=Math.max(top(a[0]),top(b[0]));
      const line=(k,colour)=>`<polyline fill="none" stroke="${colour}" stroke-width="1.5" vector-effect="non-scaling-stroke" points="${s.map(x=>((x.t-start)/span*100).toFixed(2)+','+(40-x[k]/(shared?both:top(k))*38).toFixed(2)).join(' ')}"/>`;
      const key=([k,label,unit],colour)=>`<span style="color:${colour}">${label} ${Math.round(last[k]).toLocaleString('en')}${unit} (max ${Math.round(top(k)).toLocaleString('en')})</span>`;
      return `<div class="perf-card"><h5>${title}</h5><div class="perf-key">${key(a,'#3fb950')}${key(b,'#ffb020')}</div><svg viewBox="0 0 100 40" preserveAspectRatio="none" role="img" aria-label="${title} chart">${line(a[0],'#3fb950')}${line(b[0],'#ffb020')}</svg><div class="perf-axis"><span>${clock(start)}</span><span>${clock(last.t)}</span></div></div>`;
    }).join('');
  }
  setText('phead_'+id,'Time in plugin hooks'+(h.seconds?', last '+h.seconds+' seconds':''));
  document.getElementById('pplug_'+id).innerHTML=h.plugins.length?h.plugins.map(p=>`<dt>${esc(p.name)}</dt><dd>${p.ms.toFixed(2)} ms</dd>`).join(''):'<dt>None reported</dt><dd></dd>';
}

function findPlayer(id,sid){return(playersCache[id]||[]).find(p=>String(p.SteamId)===sid);}
function pickPlayer(id,sid){
  pickedOf[id]=sid;
  showProfile(id,sid);
  const t=document.getElementById('pt_target_'+id);
  if(t)t.value=sid;
  renderPlayers(id);
  const box=document.getElementById('ptbox_'+id);
  if(box){box.open=true;box.scrollIntoView({behavior:'smooth',block:'nearest'});}
}

// ── Bans, settings and startup details ───────────────────────────────────
async function loadLists(id){
  const bans=document.getElementById('bans_'+id),mutes=document.getElementById('mutes_'+id);
  if(!bans||!mutes)return;
  bans.innerHTML=mutes.innerHTML='<div class="empty">Loading…</div>';
  try{
    const d=await api('servers/'+id+'/lists');
    const draw=(box,list,action,label,none)=>{
      if(list.error){box.innerHTML=`<div class="empty">${esc(list.error)}</div>`;return;}
      if(!list.rows.length){box.innerHTML=`<div class="empty">${none}</div>`;return;}
      box.innerHTML=list.rows.map(r=>`<div class="lrow"><code>${esc(r.text)}</code>${r.steamId?`<button class="btn bo sm" onclick="listAct('${id}','${action}','${r.steamId}')">${label}</button>`:''}</div>`).join('');
    };
    draw(bans,d.bans,'unban','Unban','Nobody is banned.');
    draw(mutes,d.mutes,'unmute','Unmute','Nobody is muted.');
  }catch(e){bans.innerHTML=mutes.innerHTML='<div class="empty">Could not load the lists.</div>';}
}
async function listAct(id,action,sid){
  if(!confirm((action==='unban'?'Unban ':'Unmute ')+sid+'?'))return;
  await sendPlayer(id,{action,steamId:sid},'Sent');
  setTimeout(()=>loadLists(id),1500);
}
function kickAll(id){
  askModal('Kick everyone',[{label:'Reason',ph:'Server restarting'}],'Kick all',v=>sendPlayer(id,{action:'kickall',reason:v[0]},'Kicked everyone'),true);
}
async function loadSettings(id){
  const box=document.getElementById('settings_'+id);
  if(!box)return;
  box.innerHTML='<div class="empty">Reading settings…</div>';
  try{
    const d=await api('servers/'+id+'/settings');
    setText('sethint_'+id,d.live?'Changes apply to the running server and are saved to server.cfg.':'The server is not reachable over WebRCON. Changes are saved to server.cfg and apply on the next start.');
    let group='';
    box.innerHTML=d.settings.map(s=>{
      const now=s.live??s.saved??'';
      const head=s.Group!==group?`<h4 class="sub-h">${esc(group=s.Group)}</h4>`:'';
      const field=s.Kind==='bool'
        ?`<select id="set_${id}_${s.Name}"><option value="" ${now===''?'selected':''}>Not set</option><option value="true" ${/^true$/i.test(now)?'selected':''}>On</option><option value="false" ${/^false$/i.test(now)?'selected':''}>Off</option></select>`
        :`<input id="set_${id}_${s.Name}" type="number" step="any" min="${s.Min}" max="${s.Max}" value="${esc(now)}" placeholder="Rust default">`;
      return head+`<div class="srow"><label for="set_${id}_${s.Name}">${esc(s.Label)}<small>${esc(s.Name)}</small></label>${field}<button class="btn bo sm" onclick="saveSetting('${id}','${s.Name}')">Save</button></div>`;
    }).join('');
  }catch(e){box.innerHTML='<div class="empty">Could not load settings.</div>';}
}
async function saveSetting(id,name){
  const el=document.getElementById('set_'+id+'_'+name);
  if(!el||el.value===''){toast('Choose a value first',true);return;}
  try{
    const r=await api('servers/'+id+'/settings','POST',{name,value:el.value});
    toast(r.appliedNow?'Saved and applied':'Saved for the next start');
  }catch(e){toast(e===403?'Your account cannot change settings.':'Not saved: check the value.',true);}
}
async function loadInfo(id){
  const box=document.getElementById('info_'+id);
  if(!box)return;
  box.innerHTML='<div class="empty">Loading…</div>';
  try{
    const d=await api('servers/'+id+'/info');
    const r=d.report,l=d.live;
    const table=(title,rows)=>`<h4 class="sub-h">${title}</h4><dl class="kv">${rows.map(([k,v])=>`<dt>${k}</dt><dd>${esc(String(v===''||v==null?'—':v))}</dd>`).join('')}</dl>`;
    let html='';
    if(l)html+=table('Live',[['Server FPS',l.Framerate],['Players',l.Players+' of '+l.MaxPlayers],['Queued / joining',l.Queued+' / '+l.Joining],['Entities',l.EntityCount],['Game memory (Rust reports)',fmtMb(l.Memory)],['In-game time',l.GameTime]]);
    html+=table('Map',[['Level',r.Map.Level],['Seed',r.Map.Seed],['World size',r.Map.WorldSize],['Custom map URL',r.Map.LevelUrl]]);
    html+=table('Startup',[['Identity',r.Runtime.Identity],['Tick rate',r.Runtime.TickRate],['FPS limit',r.Runtime.FpsLimit],['Save every (s)',r.Runtime.SaveIntervalSeconds],['Max players',r.Runtime.MaxPlayers],['Tags',r.Runtime.Tags],['Description',r.Runtime.Description]]);
    html+=table('Ports',[['Game (UDP)',r.Ports.Game],['Query (UDP)',r.Ports.Query],['WebRCON (TCP)',r.Ports.Rcon],['Rust+ (TCP)',r.Ports.App],['RCON password',r.Ports.RconPasswordSet?'Set':'Missing']]);
    html+=table('Mods',[['Oxide',r.Mods.Oxide||'Not installed'],['Carbon',r.Mods.Carbon?'Installed':'Not installed'],['RogueRust',r.Mods.RogueRust||'Not installed']]);
    html+=table('server.cfg variables set by HighPop',r.Variables.length?r.Variables.map(v=>[esc(v.Name),v.Value]):[['None','']]);
    if(r.Launch)html+=table('Folders',[['Install',r.Launch.InstallPath],['Config file',r.Launch.ConfigFile],['Log folder',r.Launch.LogFolder]])+`<h4 class="sub-h">Launch command (password hidden)</h4><pre class="cmdline">${esc(r.Launch.Executable+' '+r.Launch.Arguments)}</pre>`;
    box.innerHTML=html;
  }catch(e){box.innerHTML='<div class="empty">Could not load the server details.</div>';}
}

// ── Player tools ──────────────────────────────────────────────────────────
function askModal(title,fields,okLabel,onOk,danger){
  const bg=document.createElement('div');bg.className='modal-bg';
  bg.innerHTML=`<div class="modal" role="dialog" aria-modal="true"><h3>${esc(title)}</h3>${fields.map((f,i)=>`<label for="mf${i}">${esc(f.label)}</label><input id="mf${i}" placeholder="${esc(f.ph||'')}" value="${esc(f.value||'')}">`).join('')}
<div class="mrow"><button class="btn bo" id="mcancel">Cancel</button><button class="btn ${danger?'br':'bb'}" id="mok">${esc(okLabel)}</button></div></div>`;
  document.body.appendChild(bg);
  const close=()=>bg.remove();
  bg.querySelector('#mcancel').onclick=close;
  bg.addEventListener('mousedown',e=>{if(e.target===bg)close();});
  bg.querySelector('#mok').onclick=()=>{const vals=fields.map((_,i)=>bg.querySelector('#mf'+i).value.trim());close();onOk(vals);};
  const first=bg.querySelector('input');if(first)first.focus();
  bg.addEventListener('keydown',e=>{if(e.key==='Escape')close();if(e.key==='Enter')bg.querySelector('#mok').click();});
}
async function sendPlayer(id,body,okText){
  try{
    await api('servers/'+id+'/player','POST',body);
    toast(okText||'Sent');
    setTimeout(()=>fetchDetail(id),1500);
  }catch(e){
    let msg='Failed ('+e+')';
    if(e===403)msg='Your account cannot moderate players.';
    else if(e===409)msg='The server is not running.';
    else if(e===400)msg='Rejected: check the player, SteamID, amount and item.';
    toast(msg,true);
  }
}
function quickKick(id,sid){
  const p=findPlayer(id,sid);if(!p)return;
  askModal('Kick '+p.Name,[{label:'Reason',ph:'Kicked by admin'}],'Kick',v=>sendPlayer(id,{action:'kick',steamId:sid,name:p.Name,reason:v[0]},'Kicked '+p.Name));
}
function quickBan(id,sid){
  const p=findPlayer(id,sid);if(!p)return;
  askModal('Ban '+p.Name,[{label:'Reason',ph:'Banned by admin'},{label:'Length (blank = permanent)',ph:'30m, 12h, 7d, 1M7d'}],'Ban',
    v=>sendPlayer(id,{action:'ban',steamId:sid,name:p.Name,reason:v[0],duration:v[1]},'Banned '+p.Name),true);
}
function targetOf(id){
  const t=(document.getElementById('pt_target_'+id)?.value||'').trim();
  const sidOk=/^\d{17}$/.test(t);
  const p=sidOk?findPlayer(id,t):(playersCache[id]||[]).find(x=>x.Name.toLowerCase()===t.toLowerCase());
  return{raw:t,steamId:sidOk?t:(p?String(p.SteamId):''),name:p?p.Name:(sidOk?'':t)};
}
function ptool(id,action){
  const tg=targetOf(id);
  const val=k=>(document.getElementById(k+'_'+id)?.value||'').trim();
  const needsPlayer=!['giveall','message'].includes(action);
  if(action==='resetblueprints'&&!confirm('Reset every blueprint for '+(tg.name||tg.raw)+'? This cannot be undone.'))return;
  if(action==='loadout'&&!val('lo')){toast('Enter a loadout name',true);return;}
  if(needsPlayer&&!tg.raw){toast('Choose a player first',true);return;}
  const base={action,steamId:tg.steamId,name:tg.name};
  if(action==='resetblueprints'){sendPlayer(id,base,'Blueprints reset');return;}
  if(action==='loadout'){sendPlayer(id,{...base,loadout:val('lo')},'Loadout sent');return;}
  const nm=tg.name||tg.raw;
  switch(action){
    case 'kick':sendPlayer(id,{...base,reason:val('pt_reason')},'Kicked '+nm);break;
    case 'ban':
      if(!confirm('Ban '+nm+(val('pt_dur')?' for '+val('pt_dur'):' permanently')+'?'))return;
      sendPlayer(id,{...base,reason:val('pt_reason'),duration:val('pt_dur')},'Banned '+nm);break;
    case 'unban':sendPlayer(id,base,'Unbanned '+nm);break;
    case 'moderator':case 'owner':case 'removemoderator':case 'removeowner':{
      if(!tg.steamId){toast('Roles need the 17-digit SteamID',true);return;}
      const role=action.endsWith('owner')?'owner':'moderator';
      const removing=action.startsWith('remove');
      if(!confirm((removing?'Remove '+role+' access from ':'Give '+role+' access to ')+nm+'?'))return;
      sendPlayer(id,base,(removing?'Removed ':'Granted ')+role+': '+nm);break;}
    case 'kill':if(!confirm('Kill '+nm+'? They drop their inventory where they stand.'))return;sendPlayer(id,base,'Killed '+nm);break;
    case 'clearinventory':if(!confirm('Delete everything in '+nm+"'s inventory? This cannot be undone."))return;sendPlayer(id,base,'Cleared '+nm+"'s inventory");break;
    case 'give':case 'giveall':{
      const item=selItem[id];
      if(!item){toast('Pick an item first',true);return;}
      const amount=parseInt(val('gv_amt'),10)||1;
      if(action==='giveall'&&!confirm('Give '+amount+' x '+item.DisplayName+' to everyone online? Rust announces this in chat.'))return;
      sendPlayer(id,{...base,shortName:item.ShortName,amount,skin:parseInt(val('gv_skin'),10)||0},
        'Gave '+amount+' x '+item.DisplayName+(action==='giveall'?' to everyone':' to '+nm));break;}
    case 'teleport':
      if(!val('tp_dest')){toast('Enter who to teleport to',true);return;}
      sendPlayer(id,{...base,destination:val('tp_dest')},'Teleported '+nm);break;
    case 'message':sendPlayer(id,{action:'message',reason:val('msg')},'Message sent');document.getElementById('msg_'+id).value='';break;
    default:sendPlayer(id,base,nm+': '+action);
  }
}

// ── Item catalog for Give ────────────────────────────────────────────────
let ITEMS=null;const selItem={};
async function ensureItems(){
  if(ITEMS)return;
  try{ITEMS=await api('items');}catch(e){return;}
  document.querySelectorAll('select[id^="gv_cat_"]').forEach(sel=>{
    sel.innerHTML=ITEMS.Categories.map(c=>`<option>${esc(c)}</option>`).join('');
    fillItems(sel.id.slice('gv_cat_'.length));
  });
}
function fillItems(id){
  if(!ITEMS)return;
  const cat=document.getElementById('gv_cat_'+id).value;
  const q=(document.getElementById('gv_q_'+id).value||'').trim().toLowerCase();
  const list=ITEMS.Items.filter(i=>(cat==='All'||!cat||i.Category===cat)&&(!q||i.DisplayName.toLowerCase().includes(q)||i.ShortName.toLowerCase().includes(q)));
  document.getElementById('gv_list_'+id).innerHTML=list.map(i=>`<option value="${esc(i.ShortName)}">${esc(i.DisplayName)}  ·  ${esc(i.ShortName)}</option>`).join('');
}
function pickItem(id){
  const sn=document.getElementById('gv_list_'+id).value;
  const it=ITEMS&&ITEMS.Items.find(i=>i.ShortName===sn);
  if(!it)return;
  selItem[id]=it;
  document.getElementById('gv_amt_'+id).value=it.DefaultAmount||1;
  document.getElementById('gv_pick_'+id).textContent='Selected: '+it.DisplayName;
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
    ${!t.IsEnabled?'<span style="color:#ff7a75">Disabled</span>':''}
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
    // Scale to the recent peak: a server using 5% of a big machine would otherwise draw a flat line.
    const peak=Math.max(...samples.map(s=>s.cpu)),top=Math.min(100,Math.max(5,peak*1.25));
    setText('spark_lbl_'+id,'CPU, last 5 minutes · peak '+peak.toFixed(1)+'%');
    const pts=samples.map((s,i)=>{
      const x=n>1?(i/(n-1))*w:0;
      const y=h-(Math.max(0,Math.min(top,s.cpu))/top)*h;
      return x.toFixed(1)+','+y.toFixed(1);
    }).join(' ');
    sp.innerHTML=`<polyline points="${pts}" fill="none" stroke="#ff5a32" stroke-width="1.5" vector-effect="non-scaling-stroke"/>`;
  }catch(e){}
}

// ── Log viewer ────────────────────────────────────────────────────────────
function toggleLog(id){
  const box=document.getElementById('log_'+id);
  if(!box)return;
  if(box.classList.contains('open')){box.classList.remove('open');logOpen[id]=false;}
  else{openLog(id);}
}
const logTimer={},logBusy={};
function openLog(id){
  const box=document.getElementById('log_'+id);
  if(!box)return;
  box.classList.add('open');
  logOpen[id]=true;
  if(!box.children.length){
    const w=document.createElement('div');w.className='log-line log-wait';w.textContent='Waiting for console output…';box.appendChild(w);
  }
  pollLog(id);
}
// Filters work on the lines the page holds (the last 500); Download log has the rest.
const logKind={};
const KINDS={
  chat:t=>/^\[(Global|Team|Local|Clan|Cards|Chat|Team Chat)\]/i.test(t),
  kills:t=>/was killed|killed by| died \(|DeathNotes/i.test(t),
  plugins:t=>/^\[(?!(Global|Team|Local|Clan|Cards|Chat|Team Chat|HighPop|event)\])[^\]]+\]/i.test(t),
  errors:(t,el)=>el.classList.contains('Error')||el.classList.contains('Warning')||/exception|\berror\b|\bfailed\b/i.test(t)
};
function filterLog(id){
  const box=document.getElementById('log_'+id);
  if(!box)return;
  const q=document.getElementById('lf_'+id).value.trim().toLowerCase(),kind=KINDS[logKind[id]];
  let shown=0,total=0;
  box.querySelectorAll('.log-line:not(.log-wait)').forEach(el=>{
    const t=el.textContent,ok=(!q||t.toLowerCase().includes(q))&&(!kind||kind(t,el));
    el.style.display=ok?'':'none';
    total++;if(ok)shown++;
  });
  setText('lfn_'+id,q||kind?shown+' of '+total+' lines':'');
}
function pickKind(id,k){
  logKind[id]=k;
  document.querySelectorAll('#pane_console_'+id+' .chip').forEach(b=>b.classList.toggle('on',b.dataset.kind===k));
  filterLog(id);
  const box=document.getElementById('log_'+id);box.scrollTop=box.scrollHeight;
}
async function pollLog(id){
  if(logBusy[id])return;
  clearTimeout(logTimer[id]);
  const box=document.getElementById('log_'+id);
  if(!box||!box.classList.contains('open')){logTimer[id]=null;return;}
  logBusy[id]=true;
  try{
    const offset=logOffsets[id]||0;
    const r=await api('servers/'+id+'/log?offset='+offset);
    if(r.lines&&r.lines.length>0){
      box.querySelector('.log-wait')?.remove();
      const atEnd=box.scrollTop+box.clientHeight>=box.scrollHeight-40;
      r.lines.forEach((line,i)=>{
        const div=document.createElement('div');
        div.className='log-line '+(r.types[i]||'');
        div.textContent=line;
        box.appendChild(div);
      });
      while(box.children.length>500)box.removeChild(box.firstChild);
      filterLog(id);
      if(atEnd||offset===0)box.scrollTop=box.scrollHeight;
    }
    logOffsets[id]=r.nextOffset;
  }catch(e){}
  finally{logBusy[id]=false;}
  logTimer[id]=setTimeout(()=>pollLog(id),2000);
}

// Browsers slow timers in hidden tabs, so refresh at once when this one is shown again.
document.addEventListener('visibilitychange',()=>{
  if(document.hidden||!ROLE)return;
  loadAll();
  Object.keys(logOpen).forEach(id=>{if(logOpen[id])pollLog(id);});
});

// ── Backup list ───────────────────────────────────────────────────────────
async function loadBackups(id){
  const row=document.getElementById('bkrow_'+id);
  if(!row)return;
  row.innerHTML='<div class="empty">Loading…</div>';
  try{
    const list=await api('servers/'+id+'/backups');
    if(!list||list.length===0){row.innerHTML='<div class="empty">No backups found. Use Back up now to create one.</div>';return;}
    row.innerHTML=list.map(b=>`
<div style="display:flex;align-items:center;gap:8px;padding:6px 0;border-bottom:1px solid #1e1e2126">
  <span style="font-size:12px;color:#b4b4ba;flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap" title="${esc(b.fileName)}">${esc(b.fileName)}</span>
  <span style="font-size:11px;color:#8e8e96;white-space:nowrap">${esc(b.sizeText)}</span>
  <span style="font-size:11px;color:#8e8e96;white-space:nowrap">${esc(b.createdAt)}</span>
  <button class="btn bo sm" onclick="restoreBackup('${id}','${esc(b.fileName)}')">Restore</button>
</div>`).join('');
  }catch(e){row.innerHTML='<div class="empty" style="color:#ff7a75">Error loading backups</div>';}
}
async function restoreBackup(id,fileName){
  if(!confirm('Restore backup "'+fileName+'"? This will overwrite current server files.'))return;
  try{await api('servers/'+id+'/restore','POST',{fileName});toast('Restore started');}
  catch(e){toast('Restore failed: '+e,true);}
}

// ── Actions ───────────────────────────────────────────────────────────────
const countdowns={};
function renderCountdown(id){
  const box=document.getElementById('cd_'+id),c=countdowns[id];
  if(!box)return;
  box.style.display=c?'':'none';
  if(!c)return;
  const left=Math.max(0,Math.round((c.ends-Date.now())/1000));
  setText('cdtxt_'+id,(c.action==='stop'?'Shutting down':c.action==='wipe'?'Wiping':'Restarting')+' in '+Math.floor(left/60)+':'+String(left%60).padStart(2,'0')+'. Players are being warned.');
}
setInterval(()=>Object.keys(countdowns).forEach(renderCountdown),1000);
async function post(id,a,body,done){
  try{await api('servers/'+id+'/'+a,'POST',body);toast(done);setTimeout(loadAll,800);}
  catch(e){toast('Error: '+e,true);}
}
function wipeServer(id){
  askModal('Wipe the server',[
    {label:'Type MAP (keeps blueprints) or FULL. Everything else in the save folder except cfg and logs is deleted.'},
    {label:'New map seed (blank keeps the current one)',value:String(1+Math.floor(Math.random()*2147483646))},
    {label:'World size (blank keeps the current one)'},
    {label:'Warn players for how many minutes? (0 = right now, up to 30)',value:'5'}],'Wipe',([kind,seed,size,warn])=>{
    const k=kind.toUpperCase();
    if(k!=='MAP'&&k!=='FULL'){toast('Type MAP or FULL to wipe.',true);return;}
    post(id,'wipe',{full:k==='FULL',seed,worldSize:size,warnMinutes:Number(warn||0)},'Wipe started. Progress shows in the Console tab.');
  },true);
}
function act(id,a){
  if(a==='stop'||a==='restart'){
    const name=a==='stop'?'Stop':'Restart';
    askModal(name+' the server',[{label:'Warn players for how many minutes? (0 = right now, up to 30)',value:'5'}],name,([v])=>{
      const warn=Number(v||0);
      if(!Number.isInteger(warn)||warn<0){toast('Enter a whole number of minutes.',true);return;}
      post(id,a,{warnMinutes:warn},warn?'Countdown started':a);
    },true);
    return;
  }
  if(a==='update'&&!confirm('Update the server now?'))return;
  post(id,a,undefined,a==='cancel-countdown'?'Countdown cancelled':a);
}
const conHist={},conHistPos={};
function conMode(id){
  const say=document.getElementById('cm_'+id).value==='say';
  document.getElementById('c_'+id).placeholder=say?'Message to everyone in game…':'Console command…';
  document.getElementById('chint_'+id).textContent=say
    ?'Sends a server message to everyone in game (say). Admin only.'
    :'Runs a Rust console command. Replies show in the log above. Use Chat to speak to everyone in game.';
}
function conKey(e,id){
  if(e.key==='Enter'){sendCmd(id);return;}
  const h=conHist[id]||[];
  if(e.key==='ArrowUp'&&h.length){const p=Math.max(0,(conHistPos[id]??h.length)-1);conHistPos[id]=p;e.target.value=h[p];e.preventDefault();}
  if(e.key==='ArrowDown'&&h.length){const p=(conHistPos[id]??h.length)+1;if(p>=h.length){conHistPos[id]=h.length;e.target.value='';}else{conHistPos[id]=p;e.target.value=h[p];}e.preventDefault();}
}
function pollSoon(id){
  clearTimeout(logTimer[id]);logTimer[id]=null;
  setTimeout(()=>{if(!logTimer[id])pollLog(id);},700);
}
async function runCommand(id,command,label){
  try{
    await api('servers/'+id+'/cmd','POST',{command});
    toast(label||'Sent');
    pollSoon(id);
    return true;
  }catch(e){
    toast(e===403?'Your account cannot send commands.':'Could not send ('+e+')',true);
    return false;
  }
}
function quickCmd(id,command){runCommand(id,command,'Sent: '+command);}
async function sendCmd(id){
  const el=document.getElementById('c_'+id);
  if(!el)return;
  let text=el.value.trim();
  if(!text)return;
  const say=document.getElementById('cm_'+id)?.value==='say';
  let command=text;
  if(say){
    // Same clean-up the desktop app applies: no quotes, semicolons or control characters in a say line.
    const clean=text.replace(/[\u0000-\u001f"]/g,'').replace(/;/g,',').slice(0,256).trim();
    if(!clean){toast('Type a message first',true);return;}
    command='say "'+clean+'"';
  }
  if(await runCommand(id,command,say?'Message sent':'Sent')){
    (conHist[id]=conHist[id]||[]).push(text);
    if(conHist[id].length>50)conHist[id].shift();
    conHistPos[id]=conHist[id].length;
    el.value='';
  }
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
