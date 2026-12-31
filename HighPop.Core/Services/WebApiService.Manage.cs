using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HighPop.Models;

namespace HighPop.Services;

/// <summary>Server details, ban and mute lists, and live settings.</summary>
public partial class WebApiService
{
    /// <summary>Saves one ConVar to a server's profile and server.cfg; returns an error or null.</summary>
    public Func<string, string, string, Task<string?>>? SaveVariable { get; set; }

    private async Task<RustServerInfo?> ReadServerInfo(string id)
    {
        if (Query == null) return null;
        var (ok, reply) = await Query(id, "serverinfo");
        return ok && RustServerInfo.TryParse(reply, out var info) ? info : null;
    }

    private async Task<bool> HandleManagementAsync(
        HttpListenerRequest req, HttpListenerResponse resp, string path, string actor, bool isAdmin)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || parts[0] != "api" || parts[1] != "servers"
            || parts[3] is not ("info" or "health" or "lists" or "settings" or "records" or "metrics")) return false;

        var id = parts[2];
        var server = GetServers?.Invoke().FirstOrDefault(s => s.Id == id);
        if (server == null) { await Fail(resp, 404, "Not found"); return true; }

        if (parts[3] == "records" && req.HttpMethod is "GET" or "POST")
        {
            await HandleRecordsAsync(req, resp, id, actor);
            return true;
        }

        if (req.HttpMethod == "GET" && parts[3] == "metrics")
        {
            await HandleMetricsAsync(req, resp, server);
            return true;
        }

        // Server FPS and entity count for the Overview tab, without building the full report.
        if (req.HttpMethod == "GET" && parts[3] == "health")
        {
            await SendJson(resp, new { live = await ReadServerInfo(id) });
            return true;
        }

        if (req.HttpMethod == "GET" && parts[3] == "info")
        {
            await SendJson(resp, new { report = RustServerReport.Build(server, isAdmin), live = await ReadServerInfo(id) });
            return true;
        }

        if (req.HttpMethod == "GET" && parts[3] == "lists")
        {
            await SendJson(resp, new
            {
                bans = await ReadList(id, "banlistex"),
                mutes = await ReadList(id, "mutelist"),
            });
            return true;
        }

        if (req.HttpMethod == "GET" && parts[3] == "settings")
        {
            var rows = new List<object>();
            var reachable = true;
            foreach (var setting in RustServerReport.Settings)
            {
                string? live = null;
                if (Query != null && reachable)
                {
                    var (ok, reply) = await Query(id, setting.Name);
                    if (ok) live = RustServerReport.ParseConVarReply(setting.Name, reply);
                    else reachable = false; // one timeout is enough; do not wait fourteen times
                }
                var saved = server.RustServerVariables.FirstOrDefault(v =>
                    v.Enabled && string.Equals(v.Name, setting.Name, StringComparison.OrdinalIgnoreCase))?.Value;
                rows.Add(new { setting.Name, setting.Label, setting.Group, setting.Kind, setting.Min, setting.Max, live, saved });
            }
            await SendJson(resp, new { live = reachable && Query != null, settings = rows });
            return true;
        }

        if (req.HttpMethod == "POST" && parts[3] == "settings")
        {
            string name, raw;
            try
            {
                using var reader = new System.IO.StreamReader(req.InputStream);
                using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
                name = doc.RootElement.GetProperty("name").GetString() ?? "";
                raw = doc.RootElement.GetProperty("value").ToString();
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                await Fail(resp, 400, "name and value are required");
                return true;
            }

            var setting = RustServerReport.Find(name);
            if (setting == null) { await Fail(resp, 400, "That setting cannot be changed here."); return true; }
            if (!RustServerReport.TryNormalize(setting, raw, out var value))
            {
                await Fail(resp, 400, setting.Kind == "bool"
                    ? "Use true or false."
                    : $"Use a number from {setting.Min} to {setting.Max}.");
                return true;
            }
            var error = SaveVariable != null ? await SaveVariable(id, setting.Name, value) : "Not available";
            if (error != null) { await Fail(resp, 400, error); return true; }

            var running = server.Status == ServerStatus.Running;
            if (running) await (SendCmd?.Invoke(id, $"{setting.Name} {value}") ?? Task.CompletedTask);
            Users?.WriteAudit(actor, "setting", $"server={id} {setting.Name}={value}");
            await SendJson(resp, new { ok = true, appliedNow = running, value });
            return true;
        }

        await Fail(resp, 405, "Method not allowed");
        return true;
    }

    /// <summary>Returns Rust's list reply line by line, with any SteamID on the line picked out.</summary>
    private async Task<object> ReadList(string serverId, string command)
    {
        if (Query == null) return new { error = "Not available", rows = Array.Empty<object>() };
        var (ok, reply) = await Query(serverId, command);
        if (!ok) return new { error = reply, rows = Array.Empty<object>() };
        if (reply.Trim() == "[]") return new { error = (string?)null, rows = Array.Empty<object>() };
        var rows = reply.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(500)
            .Select(line => new { text = line, steamId = Regex.Match(line, "7656119\\d{10}").Value })
            .ToList();
        return new { error = (string?)null, rows };
    }

    private static async Task Fail(HttpListenerResponse resp, int status, string message)
    {
        resp.StatusCode = status;
        await SendJson(resp, new { error = message });
    }
}
