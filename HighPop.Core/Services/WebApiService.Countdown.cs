using System.Collections.Concurrent;
using HighPop.Models;

namespace HighPop.Services;

/// <summary>Stop or restart after warning the players in game. A countdown lives only as long as the API does.</summary>
public partial class WebApiService
{
    private sealed record Countdown(string Action, DateTime EndsUtc, CancellationTokenSource Cancel);

    private readonly ConcurrentDictionary<string, Countdown> _countdowns = new();

    /// <summary>Length of one countdown second; the smoke tests shorten it.</summary>
    internal TimeSpan CountdownSecond { get; set; } = TimeSpan.FromSeconds(1);

    private void StartCountdown(GameServer server, string action, int minutes)
    {
        minutes = ServerMaintenancePolicy.ClampUpdateWarningMinutes(minutes);
        DropCountdown(server.Id);
        var countdown = new Countdown(action, DateTime.UtcNow + CountdownSecond * (minutes * 60), new CancellationTokenSource());
        _countdowns[server.Id] = countdown;
        _ = RunCountdownAsync(server, countdown, minutes);
    }

    /// <summary>Forgets a countdown without telling anyone; true when there was one.</summary>
    private bool DropCountdown(string serverId)
    {
        if (!_countdowns.TryRemove(serverId, out var countdown)) return false;
        countdown.Cancel.Cancel();
        return true;
    }

    private async Task CancelCountdownAsync(string serverId)
    {
        if (!_countdowns.TryGetValue(serverId, out var countdown) || !DropCountdown(serverId)) return;
        await SayAsync(serverId, $"The server {countdown.Action} was cancelled.");
    }

    private object? CountdownFor(string serverId)
        => _countdowns.TryGetValue(serverId, out var c)
            ? new { c.Action, SecondsLeft = Math.Max(0, (int)((c.EndsUtc - DateTime.UtcNow) / CountdownSecond)) }
            : Wipes?.SecondsLeft(serverId) is { } left ? new { Action = "wipe", SecondsLeft = left } : null;

    private async Task RunCountdownAsync(GameServer server, Countdown countdown, int minutes)
    {
        var id = server.Id;
        var token = countdown.Cancel.Token;
        var generation = server.LifecycleGeneration;
        // A stop, crash or restart from anywhere else ends the countdown.
        bool StillWanted() => server.Status == ServerStatus.Running && ServerLifecycleRules.IsCurrent(server, generation);
        try
        {
            var checkpoints = ServerMaintenancePolicy.GetUpdateCountdownSeconds(minutes);
            var verb = countdown.Action == "stop" ? "shuts down" : "restarts";
            for (var i = 0; i < checkpoints.Count; i++)
            {
                if (!StillWanted()) return;
                await SayAsync(id, $"The server {verb} in {ServerMaintenancePolicy.FormatCountdown(checkpoints[i])}.");
                var next = i + 1 < checkpoints.Count ? checkpoints[i + 1] : 0;
                while (DateTime.UtcNow < countdown.EndsUtc - CountdownSecond * next)
                {
                    await Task.Delay(CountdownSecond, token);
                    if (!StillWanted()) return;
                }
            }
            token.ThrowIfCancellationRequested();
            _countdowns.TryRemove(new KeyValuePair<string, Countdown>(id, countdown));
            var act = countdown.Action == "stop" ? StopServer : RestartServer;
            await (act?.Invoke(id) ?? Task.CompletedTask);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Console.WriteLine($"[HighPop] Countdown {countdown.Action} failed: {ex.Message}"); }
        finally { _countdowns.TryRemove(new KeyValuePair<string, Countdown>(id, countdown)); }
    }

    private async Task SayAsync(string serverId, string message)
    {
        // A warning that cannot be delivered must not leave the server running forever.
        try { await (SendCmd?.Invoke(serverId, $"say \"{message}\"") ?? Task.CompletedTask); }
        catch (Exception ex) { Console.WriteLine($"[HighPop] Countdown warning not sent: {ex.Message}"); }
    }
}
