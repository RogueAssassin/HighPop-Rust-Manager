using System.Collections.Concurrent;
using HighPop.Games;
using HighPop.Models;

namespace HighPop.Services;

public enum ModFramework { None, Oxide, Carbon, Conflict }

public enum UpdateOutcome
{
    /// <summary>The server is not running, so there is nothing to update live.</summary>
    NotRunning,
    /// <summary>The installed build already matches Steam.</summary>
    Current,
    /// <summary>The check could not finish (Steam unreachable, another cycle running). The server was left alone.</summary>
    Deferred,
    /// <summary>The operator, a stop request or a newer lifecycle request cancelled the cycle.</summary>
    Cancelled,
    UpdatedAndRestarted,
    /// <summary>Updated, but the mod framework could not be restored, so the server was deliberately not started.</summary>
    UpdatedLeftStopped,
    /// <summary>The new build was not confirmed; the previous installation was started again.</summary>
    FailedRestoredPrevious,
    FailedLeftStopped,
}

public sealed record UpdateCycleResult(UpdateOutcome Outcome, string Summary);

public sealed class UpdateCycleOptions
{
    /// <summary>True for a button press: the countdown runs even when automatic monitoring is off.</summary>
    public bool OperatorRequested { get; init; }
    public Action<string, ConsoleMessageType>? Log { get; init; }
    /// <summary>
    /// Lets a front end run the file update itself (for progress bars and its own notices). It must return true
    /// when it finished without error. When null the service backs up, runs SteamCMD and checks the files itself.
    /// </summary>
    public Func<Task<bool>>? InstallFilesAsync { get; init; }
}

/// <summary>
/// One live Rust update, shared by the desktop app and the headless host:
/// detect a new build, warn players for the configured minutes, stop safely, download and validate the update,
/// confirm the build, restore Oxide or Carbon, start the server and confirm it is running.
/// </summary>
public sealed class RustUpdateService
{
    private readonly ServerManagerService _manager;
    private readonly SteamCmdService _steam;
    private readonly BackupService _backup;
    private readonly NotificationService _notifications;
    private readonly ModManagerService _mods;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();
    private readonly ConcurrentDictionary<string, (DateTime RetryAfter, int Failures)> _cooldowns = new();
    private const int InstallAttempts = 3;
    internal static TimeSpan InstallRetryDelay { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>
    /// After a failed update, wait before warning players and restarting again: 30 minutes, doubling to a
    /// 6 hour ceiling. Otherwise a Steam outage would restart the server every check interval.
    /// </summary>
    internal static TimeSpan CooldownAfterFailures(int failures) =>
        TimeSpan.FromMinutes(Math.Min(360, 30 * Math.Pow(2, Math.Max(0, failures - 1))));

    public RustUpdateService(ServerManagerService manager, SteamCmdService steam, BackupService backup,
        NotificationService notifications, ModManagerService mods)
    {
        _manager = manager;
        _steam = steam;
        _backup = backup;
        _notifications = notifications;
        _mods = mods;
    }

    public static string ResolveBranch(GameServer server, IGamePlugin plugin) =>
        server.GameSpecificSettings.TryGetValue("steamBranch", out var configured) && !string.IsNullOrWhiteSpace(configured)
            ? configured
            : plugin.SteamBranch;

    public static ModFramework DetectFramework(string installPath)
    {
        var oxide = ModManagerService.GetInstalledOxideVersion(installPath) != null;
        var carbon = ModManagerService.IsCarbonInstalled(installPath);
        return (oxide, carbon) switch
        {
            (true, true) => ModFramework.Conflict,
            (true, false) => ModFramework.Oxide,
            (false, true) => ModFramework.Carbon,
            _ => ModFramework.None,
        };
    }

    /// <summary>The wording players see when the countdown starts and at each checkpoint.</summary>
    public static string BuildWarning(string countdownLabel) =>
        $"A Rust update is ready. The server restarts in {countdownLabel} to apply it. " +
        "Please finish what you are doing and log out safely; the world is saved first.";

    /// <summary>
    /// Removes Oxide or Carbon from a stopped server. <paramref name="removeContent"/> also moves its
    /// plugins, configs and data out of the way. Oxide needs Rust's files revalidated with SteamCMD.
    /// </summary>
    public async Task<string> RemoveFrameworkAsync(
        GameServer server, IGamePlugin plugin, ModFramework framework, bool removeContent,
        Action<string, ConsoleMessageType> log)
    {
        var gate = _gates.GetOrAdd(server.Id, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0))
            throw new InvalidOperationException("An update is running for this server. Try again when it finishes.");
        try
        {
            if (framework == ModFramework.Carbon)
                ModManagerService.RemoveCarbon(server.InstallPath, removeContent);
            else if (framework == ModFramework.Oxide)
            {
                log("[Mods] Removing Oxide and restoring Rust's original files with SteamCMD...", ConsoleMessageType.System);
                await ModManagerService.RemoveOxideAsync(server.InstallPath, removeContent, async () =>
                {
                    await _steam.DownloadSteamCmdAsync(server.Id);
                    await _steam.InstallOrUpdateAsync(server.Id, plugin.SteamAppId, server.InstallPath, null, null,
                        ResolveBranch(server, plugin));
                });
            }
            else throw new ArgumentOutOfRangeException(nameof(framework));

            var content = removeContent
                ? $"Its plugins, configs and data were moved to {ModManagerService.RemovedContentFolder}."
                : "Its plugins, configs and data were left in place.";
            return $"{framework} removed. {content}";
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// After the server files change, Oxide has to be put back (the update replaces the game files it patches)
    /// and Carbon is refreshed where HighPop can install it. Returns whether the framework is usable.
    /// </summary>
    public async Task<(bool Usable, string Message)> RestoreFrameworkAsync(
        GameServer server, IGamePlugin plugin, ModFramework before, Action<string, ConsoleMessageType> log,
        int attempts = 3, Func<int, Task>? wait = null)
    {
        // A network blip or GitHub rate limit must not send a modded server back up as vanilla, so a failed
        // install is retried with a growing pause before the caller decides what to do.
        wait ??= attempt => Task.Delay(TimeSpan.FromSeconds(10 * attempt));
        (bool Usable, string Message) result = (false, "No attempt was made.");
        for (var attempt = 1; attempt <= Math.Max(1, attempts); attempt++)
        {
            result = await RestoreFrameworkOnceAsync(server, plugin, before, log);
            if (result.Usable || before is ModFramework.Conflict) return result;
            if (attempt < attempts)
            {
                log($"[AutoUpdate] Framework install attempt {attempt} of {attempts} failed: {result.Message} Retrying...",
                    ConsoleMessageType.Warning);
                await wait(attempt);
            }
        }
        return result;
    }

    private async Task<(bool Usable, string Message)> RestoreFrameworkOnceAsync(
        GameServer server, IGamePlugin plugin, ModFramework before, Action<string, ConsoleMessageType> log)
    {
        switch (before)
        {
            case ModFramework.None:
                return (true, "No mod framework installed (vanilla), nothing to restore.");
            case ModFramework.Conflict:
                return (false, "Oxide and Carbon were both found. HighPop will not choose between them; remove one.");
            case ModFramework.Oxide:
                try
                {
                    log("[AutoUpdate] Reinstalling Oxide for the new Rust build...", ConsoleMessageType.System);
                    await _mods.InstallOxideAsync(plugin, server.InstallPath);
                }
                catch (Exception ex)
                {
                    return (false, $"Oxide could not be reinstalled: {ex.Message}");
                }
                return ModManagerService.GetInstalledOxideVersion(server.InstallPath) != null
                    ? (true, "Oxide reinstalled and detected.")
                    : (false, "Oxide was reinstalled but is not detected in the server folder.");
            default: // Carbon
                try
                {
                    log("[AutoUpdate] Updating Carbon for the new Rust build...", ConsoleMessageType.System);
                    await _mods.InstallCarbonAsync(server.InstallPath);
                }
                catch (Exception ex)
                {
                    // Carbon's files survive a Steam update, so a failed refresh is a warning, not a stop.
                    return ModManagerService.IsCarbonInstalled(server.InstallPath)
                        ? (true, $"Carbon is still installed but could not be updated: {ex.Message}")
                        : (false, $"Carbon could not be restored: {ex.Message}");
                }
                return ModManagerService.IsCarbonInstalled(server.InstallPath)
                    ? (true, "Carbon updated and detected.")
                    : (false, "Carbon was installed but is not detected in the server folder.");
        }
    }

    public async Task<UpdateCycleResult> RunAsync(GameServer server, IGamePlugin plugin, UpdateCycleOptions? options = null)
    {
        options ??= new UpdateCycleOptions();
        void Log(string text, ConsoleMessageType type = ConsoleMessageType.System) => options.Log?.Invoke(text, type);

        var gate = _gates.GetOrAdd(server.Id, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0))
            return new(UpdateOutcome.Deferred, "Another update cycle is already running for this server.");
        var wasAutoRestart = server.AutoRestart;
        try
        {
            if (server.Status != ServerStatus.Running)
                return new(UpdateOutcome.NotRunning, "The server is not running.");

            Log("[AutoUpdate] Checking for a new Rust build...");
            var installed = plugin.GetSteamInstalledBuildId(server);
            string? latest;
            try { latest = await _steam.GetLatestBuildIdAsync(server.Id, plugin.SteamAppId, ResolveBranch(server, plugin)); }
            catch (Exception ex)
            {
                Log($"[AutoUpdate] Steam could not be reached ({ex.Message}). The running server was left untouched.", ConsoleMessageType.Warning);
                return new(UpdateOutcome.Deferred, "Steam could not be reached.");
            }
            if (string.IsNullOrWhiteSpace(installed) || string.IsNullOrWhiteSpace(latest))
            {
                var missing = string.IsNullOrWhiteSpace(installed)
                    ? "the installed build (steamapps/appmanifest_258550.acf)"
                    : "the current build from Steam";
                Log($"[AutoUpdate] Could not read {missing}. The running server was left untouched.",
                    ConsoleMessageType.Warning);
                return new(UpdateOutcome.Deferred, "Build IDs could not be compared.");
            }
            if (string.Equals(installed, latest, StringComparison.Ordinal))
            {
                Log($"[AutoUpdate] Rust build {installed} is current; no restart needed.");
                return new(UpdateOutcome.Current, $"Build {installed} is current.");
            }

            if (!options.OperatorRequested && _cooldowns.TryGetValue(server.Id, out var cooldown) && DateTime.UtcNow < cooldown.RetryAfter)
            {
                Log($"[AutoUpdate] Build {latest} is out, but the last update attempt failed. Next automatic attempt at " +
                    $"{cooldown.RetryAfter.ToLocalTime():HH:mm}. Use Update to try now.");
                return new(UpdateOutcome.Deferred, "Waiting after a failed update.");
            }

            Log($"[AutoUpdate] Rust update found: build {installed} to {latest}.", ConsoleMessageType.Warning);
            var framework = DetectFramework(server.InstallPath);

            var generation = server.LifecycleGeneration;
            if (!await RunCountdownAsync(server, options))
            {
                Log("[AutoUpdate] Update cancelled.");
                return new(UpdateOutcome.Cancelled, "Cancelled during the player countdown.");
            }
            if (!ServerLifecycleRules.IsCurrent(server, generation) || server.DesiredState != ServerDesiredState.Running)
            {
                Log("[AutoUpdate] Update cancelled because a newer lifecycle request replaced the countdown.", ConsoleMessageType.Warning);
                return new(UpdateOutcome.Cancelled, "A newer lifecycle request replaced the countdown.");
            }

            // Crash recovery must not fight the planned stop, but is restored before the start below.
            server.AutoRestart = false;
            Log("[AutoUpdate] Step 1/5: saving and stopping the server.");
            await _manager.StopAsync(server, "Automatic SteamCMD update cycle", LifecycleInitiator.UpdateWorkflow);
            var stoppedGeneration = server.LifecycleGeneration;

            // Steam sometimes refuses a fresh build for a few minutes ("Access Denied" on the manifest while the
            // CDN catches up), so retry before giving up and bringing the old build back.
            bool confirmed = false;
            string? after = null;
            for (var attempt = 1; attempt <= InstallAttempts; attempt++)
            {
                Log(attempt == 1
                    ? "[AutoUpdate] Step 2/5: downloading and validating the update."
                    : $"[AutoUpdate] Step 2/5: download attempt {attempt} of {InstallAttempts}.");
                var filesOk = await InstallFilesAsync(server, plugin, options);
                after = plugin.GetSteamInstalledBuildId(server);
                confirmed = filesOk
                    && string.Equals(after, latest, StringComparison.Ordinal)
                    && File.Exists(Path.Combine(server.InstallPath, plugin.Executable));
                if (confirmed || attempt == InstallAttempts) break;
                Log($"[AutoUpdate] The download did not complete. Trying again in {InstallRetryDelay.TotalSeconds:0} seconds.",
                    ConsoleMessageType.Warning);
                await Task.Delay(InstallRetryDelay);
            }
            Log(confirmed
                ? $"[AutoUpdate] Step 3/5: verified. Build {after} is installed."
                : $"[AutoUpdate] Step 3/5: the new build was not confirmed (installed: {after ?? "unknown"}, expected {latest}).",
                confirmed ? ConsoleMessageType.System : ConsoleMessageType.Warning);

            if (confirmed)
                _cooldowns.TryRemove(server.Id, out _);
            else
            {
                var failures = (_cooldowns.TryGetValue(server.Id, out var previous) ? previous.Failures : 0) + 1;
                var wait = CooldownAfterFailures(failures);
                _cooldowns[server.Id] = (DateTime.UtcNow + wait, failures);
                Log($"[AutoUpdate] Not trying again automatically for {wait.TotalMinutes:0} minutes.", ConsoleMessageType.Warning);
            }

            var frameworkUsable = true;
            if (confirmed)
            {
                Log($"[AutoUpdate] Step 4/5: checking the mod framework ({framework}).");
                var restored = await RestoreFrameworkAsync(server, plugin, framework, Log);
                frameworkUsable = restored.Usable;
                Log($"[AutoUpdate] {restored.Message}", restored.Usable ? ConsoleMessageType.System : ConsoleMessageType.Error);
            }

            server.AutoRestart = wasAutoRestart;
            if (!ServerLifecycleRules.IsCurrent(server, stoppedGeneration) || server.DesiredState != ServerDesiredState.Stopped)
            {
                Log("[AutoUpdate] Start skipped because a newer lifecycle request replaced the update cycle.", ConsoleMessageType.Warning);
                return new(UpdateOutcome.Cancelled, "A newer lifecycle request replaced the update cycle.");
            }

            if (confirmed && !frameworkUsable && !server.AutoUpdateStartWithoutFramework)
            {
                const string held = "The Rust update was applied but the mod framework could not be restored, so the server was left stopped. " +
                                    "Fix Oxide or Carbon, then start it.";
                Log($"[AutoUpdate] {held}", ConsoleMessageType.Error);
                await _notifications.NotifyAsync($"{server.DisplayName} needs attention", held, "#E5716B");
                return new(UpdateOutcome.UpdatedLeftStopped, held);
            }

            Log("[AutoUpdate] Step 5/5: starting the server.");
            try
            {
                await _manager.StartAsync(server, LifecycleInitiator.UpdateWorkflow, "Restart after SteamCMD update cycle");
            }
            catch (Exception ex)
            {
                var text = $"The server could not be started after the update: {ex.Message}";
                Log($"[AutoUpdate] {text}", ConsoleMessageType.Error);
                await _notifications.NotifyAsync($"{server.DisplayName} did not restart", text, "#E5716B");
                return new(UpdateOutcome.FailedLeftStopped, text);
            }

            if (!confirmed)
            {
                Log("[AutoUpdate] The previous Rust installation was started again.", ConsoleMessageType.Warning);
                await _notifications.NotifyAsync($"{server.DisplayName} update failed",
                    "The new build was not confirmed. The previous installation was started again.", "#E0A93A");
                return new(UpdateOutcome.FailedRestoredPrevious, "The new build was not confirmed; the previous installation is running.");
            }

            var running = server.Status is ServerStatus.Running or ServerStatus.Starting;
            Log(running ? "[AutoUpdate] Updated and restarted." : "[AutoUpdate] Updated, but the server is not reported as running yet.",
                running ? ConsoleMessageType.System : ConsoleMessageType.Warning);
            await _notifications.NotifyAsync($"{server.DisplayName} updated and restarted", $"Rust build {latest}", "#4CB782");
            return new(UpdateOutcome.UpdatedAndRestarted, $"Updated to build {latest}.");
        }
        catch (Exception ex)
        {
            server.AutoRestart = wasAutoRestart;
            Log($"[AutoUpdate] {ex.Message}", ConsoleMessageType.Error);
            return new(UpdateOutcome.FailedLeftStopped, ex.Message);
        }
        finally
        {
            server.AutoRestart = wasAutoRestart;
            gate.Release();
        }
    }

    private async Task<bool> InstallFilesAsync(GameServer server, IGamePlugin plugin, UpdateCycleOptions options)
    {
        if (options.InstallFilesAsync != null) return await options.InstallFilesAsync();
        try
        {
            if (server.BackupEnabled && File.Exists(Path.Combine(server.InstallPath, plugin.Executable)))
            {
                try { await _backup.CreateBackupAsync(server); options.Log?.Invoke("[Backup] Backup taken before the update.", ConsoleMessageType.System); }
                catch (Exception ex) { options.Log?.Invoke($"[Backup] Pre-update backup failed: {ex.Message}", ConsoleMessageType.Warning); }
            }
            await _steam.InstallOrUpdateAsync(server.Id, plugin.SteamAppId, server.InstallPath, null, null, ResolveBranch(server, plugin));
            return true;
        }
        catch (Exception ex)
        {
            options.Log?.Invoke($"[AutoUpdate] SteamCMD failed: {ex.Message}", ConsoleMessageType.Error);
            return false;
        }
    }

    private async Task<bool> RunCountdownAsync(GameServer server, UpdateCycleOptions options)
    {
        var checkpoints = ServerMaintenancePolicy.GetUpdateCountdownSeconds(server.AutoUpdateWarningMinutes);
        bool Wanted() => server.Status == ServerStatus.Running && (options.OperatorRequested || server.AutoUpdate);
        for (var i = 0; i < checkpoints.Count; i++)
        {
            if (!Wanted()) return false;
            var remaining = checkpoints[i];
            await _manager.WarnPlayersAsync(server, BuildWarning(ServerMaintenancePolicy.FormatCountdown(remaining)));
            var next = i + 1 < checkpoints.Count ? checkpoints[i + 1] : 0;
            for (var left = remaining - next; left > 0;)
            {
                var slice = Math.Min(30, left);
                await Task.Delay(TimeSpan.FromSeconds(slice));
                left -= slice;
                if (!Wanted()) return false;
            }
        }
        return Wanted();
    }
}

/// <summary>
/// Checks every server that has automatic updates on, at its own interval. Used by the headless host;
/// the desktop app keeps its own per-server timers and calls the same <see cref="RustUpdateService"/>.
/// </summary>
public sealed class RustUpdateWatcher : IDisposable
{
    private readonly RustUpdateService _service;
    private readonly Func<IEnumerable<GameServer>> _servers;
    private readonly Action<string> _log;
    private readonly Dictionary<string, DateTime> _lastCheck = new();
    private Timer? _timer;

    public RustUpdateWatcher(RustUpdateService service, Func<IEnumerable<GameServer>> servers, Action<string> log)
    {
        _service = service;
        _servers = servers;
        _log = log;
    }

    public void Start() => _timer ??= new Timer(_ => Tick(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

    internal static bool IsDue(GameServer server, DateTime? lastCheck, DateTime now)
    {
        if (!server.AutoUpdate || server.Status != ServerStatus.Running) return false;
        var interval = TimeSpan.FromMinutes(server.AutoUpdateIntervalMin > 0 ? server.AutoUpdateIntervalMin : 60);
        return lastCheck is null || now - lastCheck.Value >= interval;
    }

    private void Tick()
    {
        foreach (var server in _servers().ToList())
        {
            var now = DateTime.UtcNow;
            _lastCheck.TryGetValue(server.Id, out var last);
            if (!IsDue(server, last == default ? null : last, now)) continue;
            if (GameRegistry.Get(server.GameId) is not { SteamAppId: not 0 } plugin) continue;
            _lastCheck[server.Id] = now;
            _ = RunOne(server, plugin);
        }
    }

    private async Task RunOne(GameServer server, IGamePlugin plugin)
    {
        try
        {
            var result = await _service.RunAsync(server, plugin, new UpdateCycleOptions
            {
                Log = (text, _) => _log($"{server.DisplayName}: {text}"),
            });
            if (result.Outcome is not (UpdateOutcome.Current or UpdateOutcome.NotRunning))
                _log($"{server.DisplayName}: update check finished: {result.Outcome} ({result.Summary})");
        }
        catch (Exception ex) { _log($"{server.DisplayName}: update check failed: {ex.Message}"); }
    }

    public void Dispose() => _timer?.Dispose();
}
