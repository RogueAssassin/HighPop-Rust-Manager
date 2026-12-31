using System.Net;
using System.Text.Json;
using HighPop.Models;

namespace HighPop.Services;

/// <summary>Staff records on players, and the RogueRust performance samples.</summary>
public partial class WebApiService
{
    /// <summary>Staff notes and ban history, shared with the desktop app's Players tab.</summary>
    public RustModerationService? Moderation { get; set; }

    /// <summary>GET lists every record for the server; POST saves the note on one player.</summary>
    private async Task HandleRecordsAsync(HttpListenerRequest req, HttpListenerResponse resp, string serverId, string actor)
    {
        if (Moderation == null) { await Fail(resp, 404, "Player records are not available."); return; }

        if (req.HttpMethod == "GET")
        {
            await SendJson(resp, Moderation.GetRecords(serverId).Select(r => new
            {
                r.SteamId, Name = r.LastKnownName, r.Notes,
                Ban = string.IsNullOrWhiteSpace(r.LastBanReason) && r.BanExpiresAtUtc == null ? "" : r.BanStatusText,
                BanReason = r.LastBanReason,
            }));
            return;
        }

        string steamId, name, notes;
        try
        {
            using var reader = new System.IO.StreamReader(req.InputStream);
            using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
            steamId = doc.RootElement.GetProperty("steamId").GetString()?.Trim() ?? "";
            name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            notes = doc.RootElement.GetProperty("notes").GetString() ?? "";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            await Fail(resp, 400, "Send a SteamID and notes.");
            return;
        }
        if (!RustModerationCommands.IsSteamId(steamId)) { await Fail(resp, 400, "A 17-digit Steam64 ID is required."); return; }

        Moderation.SetNote(serverId, steamId, name, notes);
        Users?.WriteAudit(actor, "player_note", $"server={serverId} target={steamId}");
        await SendJson(resp, new { ok = true });
    }

    /// <summary>Samples newer than <c>after</c> from the RogueRust extension's <c>roguerust.metrics</c>.</summary>
    private async Task HandleMetricsAsync(HttpListenerRequest req, HttpListenerResponse resp, GameServer server)
    {
        _ = long.TryParse(req.QueryString["after"], out var after);
        var reply = Query == null ? (Ok: false, Reply: "") : await Query(server.Id, $"roguerust.metrics {Math.Max(0, after)}");
        if (!reply.Ok || !RogueRustMetrics.TryParse(reply.Reply, out var metrics))
        {
            await SendJson(resp, new { available = false });
            return;
        }

        await SendJson(resp, new
        {
            available = true,
            // Changes on every start and stop, so the page knows its history belongs to an earlier run.
            run = server.LifecycleGeneration,
            latest = metrics.Latest,
            samples = metrics.Samples.Select(s => new
            {
                n = s.Sequence, t = new DateTimeOffset(s.Time).ToUnixTimeMilliseconds(),
                fps = s.Fps, slow = s.MaximumFrameMs, managed = s.ManagedMb, process = s.WorkingSetMb,
                entities = s.Entities, players = s.Players, netIn = s.NetworkInKbps, netOut = s.NetworkOutKbps,
            }),
            pluginSeconds = metrics.PluginSeconds,
            plugins = metrics.Plugins.Select(p => new { name = p.Name, ms = p.Milliseconds }),
        });
    }
}
