using System.Text.Json;

namespace HighPop.Services;

/// <summary>One second of server performance, as recorded by the RogueRust extension.</summary>
public sealed record RogueRustSample(
    long Sequence, DateTime Time, double Fps, double AverageFrameMs, double MaximumFrameMs,
    double ManagedMb, double WorkingSetMb, int Collections, int Entities, int Players, int Sleepers,
    int Queued, int Joining, double NetworkInKbps, double NetworkOutKbps);

/// <summary>The time one plugin spent in its hooks over the last interval.</summary>
public sealed record RogueRustPluginTime(string Name, double Milliseconds);

/// <summary>The reply to the extension's <c>roguerust.metrics &lt;after&gt;</c> command.</summary>
public sealed record RogueRustMetrics(
    long Latest, IReadOnlyList<RogueRustSample> Samples, int PluginSeconds, IReadOnlyList<RogueRustPluginTime> Plugins)
{
    public static bool TryParse(string? reply, out RogueRustMetrics metrics)
    {
        metrics = new RogueRustMetrics(0, [], 0, []);
        var start = reply?.IndexOf("{\"RogueRustMetrics\"", StringComparison.Ordinal) ?? -1;
        if (start < 0) return false;
        try
        {
            using var document = JsonDocument.Parse(reply![start..].Trim());
            var root = document.RootElement;
            var samples = new List<RogueRustSample>();
            foreach (var row in root.GetProperty("Samples").EnumerateArray())
            {
                if (row.GetArrayLength() < 15) return false;
                samples.Add(new RogueRustSample(
                    row[0].GetInt64(), DateTimeOffset.FromUnixTimeSeconds(row[1].GetInt64()).LocalDateTime,
                    row[2].GetDouble(), row[3].GetDouble(), row[4].GetDouble(), row[5].GetDouble(), row[6].GetDouble(),
                    row[7].GetInt32(), row[8].GetInt32(), row[9].GetInt32(), row[10].GetInt32(), row[11].GetInt32(),
                    row[12].GetInt32(), row[13].GetDouble(), row[14].GetDouble()));
            }

            var plugins = new List<RogueRustPluginTime>();
            foreach (var row in root.GetProperty("Plugins").EnumerateArray())
                plugins.Add(new RogueRustPluginTime(row[0].GetString() ?? string.Empty, row[1].GetDouble()));

            metrics = new RogueRustMetrics(
                root.GetProperty("Latest").GetInt64(), samples, root.GetProperty("PluginSeconds").GetInt32(), plugins);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
