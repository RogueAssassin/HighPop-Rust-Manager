using System.Net;
using System.Text.Json;
using HighPop.Models;

namespace HighPop.Services;

/// <summary>The web Wipe button. Administrators only, like every other server action.</summary>
public partial class WebApiService
{
    public WipeService? Wipes { get; set; }
    public Func<Task>? SaveServers { get; set; }

    /// <summary>Starts the wipe in the background; false when the request was already answered with an error.</summary>
    private async Task<bool> StartWipeAsync(HttpListenerRequest req, HttpListenerResponse resp, string id, string actor)
    {
        if (Wipes == null || GetServers?.Invoke().FirstOrDefault(s => s.Id == id) is not { } server)
        {
            await Fail(resp, 404, "Server not found.");
            return false;
        }

        WipeRequest request;
        try
        {
            using var reader = new System.IO.StreamReader(req.InputStream);
            using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
            var body = doc.RootElement;
            string Text(string name) => body.TryGetProperty(name, out var v) ? v.GetString()?.Trim() ?? "" : "";
            // "full" is required so that an empty or mistyped request never wipes anything.
            request = new WipeRequest(body.GetProperty("full").GetBoolean(), Text("seed"), Text("worldSize"),
                body.TryGetProperty("warnMinutes", out var w) ? w.GetInt32() : 5);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            await Fail(resp, 400, "Say whether the wipe is full.");
            return false;
        }
        if (WipeService.Validate(request) is { } invalid) { await Fail(resp, 400, invalid); return false; }
        if (Wipes.IsWiping(id)) { await Fail(resp, 409, "A wipe is already running for this server."); return false; }

        DropCountdown(id);
        Users?.WriteAudit(actor, "server_wipe", $"server={id} full={request.Full} seed={request.Seed} size={request.WorldSize}");
        _ = Task.Run(async () =>
        {
            // The outcome is written to the server console, so there is nothing more to report here.
            try { await Wipes.WipeAsync(server, request, LifecycleInitiator.WebApi, SaveServers); }
            catch (Exception ex) { Console.WriteLine($"[HighPop] Wipe failed: {ex.Message}"); }
        });
        return true;
    }
}
