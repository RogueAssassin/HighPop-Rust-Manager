using System.Collections.Concurrent;
using System.Globalization;
using HighPop.Games;
using HighPop.Models;

namespace HighPop.Services;

/// <summary>What to wipe. A blank seed or world size keeps the current one.</summary>
public sealed record WipeRequest(bool Full, string Seed = "", string WorldSize = "", int WarnMinutes = 2, bool StartAfter = true);

/// <summary>
/// Warns players, stops the server, backs it up, deletes the map (and for a full wipe the player
/// databases), applies the new map settings and starts it again. Used by the wipe buttons and the scheduler.
/// </summary>
public sealed class WipeService(ServerManagerService manager, BackupService backup, NotificationService notifications)
{
    private sealed class Running
    {
        public DateTime? EndsUtc;
        public readonly CancellationTokenSource Cancel = new();
    }

    private readonly ConcurrentDictionary<string, Running> _wipes = new();

    /// <summary>Length of one countdown second; the smoke tests shorten it.</summary>
    internal TimeSpan CountdownSecond { get; set; } = TimeSpan.FromSeconds(1);

    public bool IsWiping(string serverId) => _wipes.ContainsKey(serverId);

    /// <summary>Seconds left while players are being warned, otherwise null.</summary>
    public int? SecondsLeft(string serverId)
        => _wipes.TryGetValue(serverId, out var w) && w.EndsUtc is { } ends
            ? Math.Max(0, (int)((ends - DateTime.UtcNow) / CountdownSecond))
            : null;

    /// <summary>Cancels a wipe that is still warning players. Once the server is stopping it runs to the end.</summary>
    public bool Cancel(string serverId)
    {
        if (!_wipes.TryGetValue(serverId, out var w) || w.EndsUtc == null) return false;
        w.Cancel.Cancel();
        return true;
    }

    public static string? Validate(WipeRequest r)
    {
        if (r.Seed.Length > 0 && !(int.TryParse(r.Seed, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            return "The seed must be a whole number from 0 to 2147483647.";
        if (r.WorldSize.Length > 0 && !(int.TryParse(r.WorldSize, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size is >= 1000 and <= 6000))
            return "The world size must be from 1000 to 6000.";
        if (r.WarnMinutes is < 0 or > 30)
            return "Warn players for 0 to 30 minutes.";
        return null;
    }

    public static int RandomSeed() => Random.Shared.Next(1, int.MaxValue);

    /// <summary>Returns what happened; throws <see cref="InvalidOperationException"/> when the wipe could not finish.</summary>
    public async Task<string> WipeAsync(GameServer server, WipeRequest request, LifecycleInitiator initiator, Func<Task>? save = null)
    {
        if (Validate(request) is { } invalid) throw new InvalidOperationException(invalid);
        if (GameRegistry.Get(server.GameId) is not IWipePlugin plugin)
            throw new InvalidOperationException("This game does not support wipes.");
        if (server.Status is ServerStatus.Installing or ServerStatus.Updating or ServerStatus.Stopping)
            throw new InvalidOperationException($"The server is {server.Status.ToString().ToLowerInvariant()}. Try again when it has finished.");

        var wipe = new Running();
        if (!_wipes.TryAdd(server.Id, wipe)) throw new InvalidOperationException("A wipe is already running for this server.");
        var label = request.Full ? "Full wipe" : "Map wipe";
        try
        {
            if (manager.IsRunning(server.Id))
            {
                if (!await WarnAsync(server, wipe, request.WarnMinutes))
                    return Log(server, $"{label} cancelled. Nothing was deleted.");
                wipe.EndsUtc = null;
                await manager.StopAsync(server, label, initiator);
                await manager.WaitForServerReleasedAsync(server, TimeSpan.FromSeconds(30));
                if (manager.IsRunning(server.Id))
                    throw new InvalidOperationException("The server did not stop, so nothing was deleted.");
            }
            var generation = server.LifecycleGeneration;

            // A restorable backup is a hard precondition, even when normal backups are off.
            await backup.CreateBackupAsync(server);
            Log(server, "Safety backup completed.");
            if (manager.IsRunning(server.Id) || !ServerLifecycleRules.IsCurrent(server, generation))
                throw new InvalidOperationException("The server was started during the wipe, so nothing was deleted.");

            var deleted = Delete(server, request.Full ? plugin.GetFullWipePaths(server) : plugin.GetMapWipePaths(server));
            if (request.Seed.Length > 0) Apply(server, "seed", "server.seed", request.Seed);
            if (request.WorldSize.Length > 0) Apply(server, "worldSize", "server.worldsize", request.WorldSize);
            if (save != null) await save();

            var done = $"{label} complete: {deleted} file(s) removed.";
            Log(server, done);
            await notifications.NotifyAsync($"{label}: {server.DisplayName}", done, "#D29922");

            if (request.StartAfter && ServerLifecycleRules.IsCurrent(server, generation))
                await manager.StartAsync(server, initiator, $"Restart after {label.ToLowerInvariant()}");
            return done;
        }
        catch (Exception ex)
        {
            Log(server, $"{label} failed: {ex.Message}");
            throw;
        }
        finally { _wipes.TryRemove(server.Id, out _); }
    }

    /// <summary>False when the wipe was cancelled, or the server was stopped or restarted by someone else.</summary>
    private async Task<bool> WarnAsync(GameServer server, Running wipe, int minutes)
    {
        if (minutes == 0 || server.Status != ServerStatus.Running) return true;
        var generation = server.LifecycleGeneration;
        var end = DateTime.UtcNow + CountdownSecond * (minutes * 60);
        wipe.EndsUtc = end;
        var checkpoints = ServerMaintenancePolicy.GetUpdateCountdownSeconds(minutes);
        try
        {
            for (var i = 0; i < checkpoints.Count; i++)
            {
                await manager.WarnPlayersAsync(server, $"Server wiping in {ServerMaintenancePolicy.FormatCountdown(checkpoints[i])}");
                var next = i + 1 < checkpoints.Count ? checkpoints[i + 1] : 0;
                while (DateTime.UtcNow < end - CountdownSecond * next)
                {
                    await Task.Delay(CountdownSecond, wipe.Cancel.Token);
                    if (!ServerLifecycleRules.IsCurrent(server, generation)) return false;
                }
            }
            wipe.Cancel.Token.ThrowIfCancellationRequested();
            return ServerLifecycleRules.IsCurrent(server, generation);
        }
        catch (OperationCanceledException)
        {
            await manager.WarnPlayersAsync(server, "The server wipe was cancelled.");
            return false;
        }
    }

    private static int Delete(GameServer server, IEnumerable<string> patterns)
    {
        var root = Path.GetFullPath(server.InstallPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                   + Path.DirectorySeparatorChar;
        var files = new List<string>();
        foreach (var pattern in patterns)
        {
            var full = Path.GetFullPath(Path.Combine(root, pattern));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Rejected unsafe wipe path: {pattern}");
            var dir = Path.GetDirectoryName(full)!;
            if (Directory.Exists(dir)) files.AddRange(Directory.GetFiles(dir, Path.GetFileName(full)));
        }

        var targets = files.Distinct().ToList();
        var errors = new List<string>();
        foreach (var file in targets)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex.Message); }
        }
        // A half-wiped server must not be started as if the wipe had worked.
        if (errors.Count > 0)
            throw new InvalidOperationException($"{errors.Count} file(s) could not be deleted: {errors[0]}");
        return targets.Count;
    }

    private static void Apply(GameServer server, string key, string convar, string value)
    {
        server.GameSpecificSettings[key] = value;
        // A server.cfg variable would otherwise override the new value at start-up.
        foreach (var variable in server.RustServerVariables.Where(v => v.Name.Trim().Equals(convar, StringComparison.OrdinalIgnoreCase)))
            variable.Value = value;
    }

    private string Log(GameServer server, string message)
    {
        manager.InjectLogLine(server.Id, "[Wipe] " + message, ConsoleMessageType.Warning);
        return message;
    }
}
