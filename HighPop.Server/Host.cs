using System.Runtime.InteropServices;
using HighPop.Games;
using HighPop.Models;
using HighPop.Services;
using Microsoft.Extensions.DependencyInjection;

namespace HighPop.Server;

/// <summary>
/// Headless supervisor: reattaches to running servers, resumes crash recovery, auto-starts,
/// serves the Web API and waits for SIGTERM/Ctrl+C. Rust keeps running when the host exits,
/// exactly like closing the desktop app.
/// </summary>
internal sealed class Host
{
    private readonly ServiceProvider _sp;
    private readonly ConfigService _config;
    private readonly ServerManagerService _manager;
    private readonly List<GameServer> _servers = [];
    private Timer? _perfSync;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<OnlinePlayer>> _players = new();

    public Host(ServiceProvider sp)
    {
        _sp = sp;
        _config = sp.GetRequiredService<ConfigService>();
        _manager = sp.GetRequiredService<ServerManagerService>();
    }

    public async Task<int> RunAsync()
    {
        Log($"HighPop {AppInfo.Version} headless host starting ({RuntimeInformation.OSDescription})");
        Log($"Data folder: {_config.AppDataPath}");

        _manager.StatusChanged += (id, status) => Log($"{Name(id)}: {status}");
        _manager.LifecycleChanged += t => Log($"{Name(t.ServerId)}: lifecycle {t.Phase} ({t.Reason})");
        _manager.CrashLimitReached += id => Log($"{Name(id)}: crash limit reached, automatic restarts paused");

        _servers.AddRange(_config.LoadServers()
            .Where(s => s.GameId.Equals("rust", StringComparison.OrdinalIgnoreCase)));
        Log($"{_servers.Count} server profile(s) loaded");

        StartWebApi();
        await ResumeServersAsync();
        _sp.GetRequiredService<ServerHealthService>().StartMonitoring();
        using var updates = new RustUpdateWatcher(_sp.GetRequiredService<RustUpdateService>(), () => _servers, Log);
        updates.Start();
        using var polling = new CancellationTokenSource();
        var players = PollPlayersAsync(polling.Token);

        using var quit = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.Cancel(); };
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; quit.Cancel(); });
        try { await Task.Delay(Timeout.Infinite, quit.Token); }
        catch (OperationCanceledException) { }

        polling.Cancel();
        try { await players; } catch (Exception ex) { Log($"Player polling stopped: {ex.Message}"); }
        Log("Shutting down. Running servers keep running and are reattached next start.");
        try { _manager.DetachAllForManagerExit(); } catch (Exception ex) { Log($"Detach failed: {ex.Message}"); }
        try { _config.SaveServers(_servers); } catch (Exception ex) { Log($"Saving profiles failed: {ex.Message}"); }
        _perfSync?.Dispose();
        _sp.GetRequiredService<WebApiService>().Stop();
        return 0;
    }

    private void StartWebApi()
    {
        var api = _sp.GetRequiredService<WebApiService>();
        var metrics = _sp.GetRequiredService<SystemMetricsService>();
        var net = _sp.GetRequiredService<NetworkMonitorService>();
        api.Users = _sp.GetRequiredService<UserService>();
        api.Moderation = _sp.GetRequiredService<RustModerationService>();
        var perf = _sp.GetRequiredService<PerformanceMonitorService>();
        api.Perf = perf;
        var history = _sp.GetRequiredService<PerfHistoryService>();
        api.GetPerfSamples = (id, minutes) =>
        {
            var cutoff = DateTime.Now.AddMinutes(-minutes);
            return history.Get(id).Where(s => s.Time >= cutoff).Select(s => (s.Time, s.Cpu, s.MemMb));
        };
        _perfSync = new Timer(_ =>
        {
            perf.Sync(_manager.GetRunningProcessIds());
            foreach (var (id, _) in _manager.GetRunningProcessIds())
                if (perf.Get(id) is { Alive: true } m) history.Record(id, m.CurrentCpu, m.CurrentMemMb);
        }, null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        api.SendCmd = (id, cmd) => _manager.SendCommandAsync(id, cmd);
        api.Wipes = _sp.GetRequiredService<WipeService>();
        api.SaveServers = () => { _config.SaveServers(_servers); return Task.CompletedTask; };
        api.GetLog = (id, offset) =>
        {
            if (_manager.GetInstance(id) is not { } inst) return ([], [], offset);
            var (slice, next) = inst.GetLogSince(offset);
            return (slice.Select(m => m.Text).ToList(), slice.Select(m => m.Type.ToString()).ToList(), next);
        };
        api.GetFullLog = id => _manager.GetInstance(id)?.GetLogSnapshot().Select(m => $"[{m.FormattedTime}] {m.Text}") ?? [];
        api.Query = (id, cmd) => _manager.QueryAsync(id, cmd);
        api.SaveVariable = (id, name, value) =>
        {
            if (Find(id) is not { } s) return Task.FromResult<string?>("Server not found");
            try
            {
                RustServerReport.StoreVariable(s, name, value);
                _config.SaveServers(_servers);
                RustPlugin.WriteManagedServerConfig(s);
                return Task.FromResult<string?>(null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return Task.FromResult<string?>(ex.Message);
            }
        };
        api.GetOnlinePlayers = id => _players.GetValueOrDefault(id) ?? [];
        api.GetServers = () => _servers.ToList();
        api.GetMetrics = () => metrics.Current;
        api.GetNetwork = () => (net.CurrentBytesInPerSec, net.CurrentBytesOutPerSec);
        api.StartServer = id => Find(id) is { } s
            ? _manager.StartAsync(s, LifecycleInitiator.WebApi, "Web API start request") : Task.CompletedTask;
        api.StopServer = id => Find(id) is { } s
            ? _manager.StopAsync(s, "Web API stop request", LifecycleInitiator.WebApi) : Task.CompletedTask;
        api.RestartServer = async id =>
        {
            if (Find(id) is not { } s) return;
            await _manager.StopAsync(s, "Web API restart request", LifecycleInitiator.WebApi);
            await _manager.StartAsync(s, LifecycleInitiator.WebApi, "Web API restart request");
        };
        api.GetUptime = id => _manager.GetInstance(id)?.StartTime is { } t ? (DateTime.Now - t).ToString(@"d\.hh\:mm\:ss") : null;

        api.DashboardEnabled = _config.WebApiEnabled;
        if (!_config.WebApiRequired || _config.WebApiPort <= 0)
        {
            Log("Web API is off. Run 'highpop-server setup' to enable it.");
            return;
        }
        try
        {
            api.Start(_config.WebApiPort, _config.WebApiToken, _config.WebApiBindAll);
            Log($"Web API listening on port {_config.WebApiPort} ({(_config.WebApiBindAll ? "network" : "this machine only")})");
        }
        catch (Exception ex) { Log($"Web API could not start: {ex.Message}"); }
    }

    private async Task ResumeServersAsync()
    {
        foreach (var srv in _servers)
        {
            srv.Status = ServerStatus.Stopped;
            bool reattached = _manager.TryReattach(srv);
            if (reattached) { Log($"{srv.DisplayName}: reattached to the running server"); continue; }

            if (ServerLifecycleRules.CanRecover(srv))
            {
                Log($"{srv.DisplayName}: resuming after an unexpected stop");
                _manager.QueueAlwaysOnRecovery(srv, "host launch found persisted running intent");
            }
            else if (ServerStartupPolicy.ShouldStartOnManagerLaunch(srv, reattached))
            {
                try
                {
                    await Installer.EnsureInstalledAsync(_sp, srv, Log);
                    await _manager.StartAsync(srv, LifecycleInitiator.AutoStart, "Auto-start on host launch");
                }
                catch (Exception ex) { Log($"{srv.DisplayName}: auto-start failed: {ex.Message}"); }
            }
        }
    }

    /// <summary>Keeps the dashboard's player lists current; the desktop app does this in its own view models.</summary>
    private async Task PollPlayersAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            foreach (var srv in _servers.ToList())
            {
                if (!_manager.IsServerReady(srv.Id))
                {
                    _players.TryRemove(srv.Id, out _);
                    srv.CurrentPlayers = 0;
                    continue;
                }
                var (ok, reply) = await _manager.QueryAsync(srv.Id, "playerlist", cancellationToken);
                if (!ok || !PlayerParserService.TryParseRustPlayerList(reply, out var list)) continue;
                _players[srv.Id] = list.ToList();
                srv.CurrentPlayers = list.Count();
                _manager.ReportPlayerSample(srv.Id);
            }
            try { await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private GameServer? Find(string id) => _servers.FirstOrDefault(s => s.Id == id);
    private string Name(string id) => Find(id)?.DisplayName ?? id;
    private static void Log(string text) => Console.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}");
}
