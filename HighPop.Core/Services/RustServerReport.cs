using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using HighPop.Games;
using HighPop.Models;

namespace HighPop.Services;

/// <summary>A live server setting the dashboard may change. Kind is bool, int or number.</summary>
public sealed record RustSetting(string Name, string Label, string Group, string Kind, double Min = 0, double Max = 0);

/// <summary>
/// Read-only startup details for a server, and the short list of ConVars the dashboard may change.
/// Values that HighPop passes on the command line (name, max players, save interval) are not listed,
/// because a saved ConVar would fight the launch argument on the next start.
/// </summary>
public static class RustServerReport
{
    public static readonly IReadOnlyList<RustSetting> Settings =
    [
        new("server.pve", "PvE (no player damage)", "Rules", "bool"),
        new("server.radiation", "Radiation", "Rules", "bool"),
        new("server.stability", "Building stability", "Rules", "bool"),
        new("server.woundingenabled", "Wounding", "Rules", "bool"),
        new("server.crawlingenabled", "Crawling while wounded", "Rules", "bool"),
        new("chat.enabled", "Global chat", "Moderation", "bool"),
        new("relationshipmanager.maxteamsize", "Maximum team size", "Moderation", "int", 0, 64),
        new("server.idlekick", "Idle kick after (minutes, 0 = off)", "Moderation", "int", 0, 240),
        new("server.idlekickmode", "Idle kick mode (0 nobody, 1 players, 2 everyone)", "Moderation", "int", 0, 2),
        new("decay.scale", "Decay multiplier", "World", "number", 0, 10),
        new("server.itemdespawn", "Dropped item despawn (seconds)", "World", "number", 30, 86400),
        new("bradley.enabled", "Bradley APC", "World", "bool"),
        new("cargoship.event_enabled", "Cargo ship event", "World", "bool"),
        new("craft.instant", "Instant crafting", "World", "bool"),
    ];

    public static RustSetting? Find(string name) =>
        Settings.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Checks a value against its setting and returns it in the form Rust expects.</summary>
    public static bool TryNormalize(RustSetting setting, string? raw, out string value)
    {
        value = (raw ?? string.Empty).Trim();
        if (setting.Kind == "bool")
        {
            if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1") value = "true";
            else if (value.Equals("false", StringComparison.OrdinalIgnoreCase) || value == "0") value = "false";
            else return false;
            return true;
        }
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            || !double.IsFinite(number) || number < setting.Min || number > setting.Max) return false;
        if (setting.Kind == "int" && number != Math.Floor(number)) return false;
        value = number.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>Reads Rust's reply to a bare ConVar name, for example <c>server.pve: "False"</c>.</summary>
    public static string? ParseConVarReply(string name, string? reply)
    {
        var match = Regex.Match(reply ?? string.Empty,
            Regex.Escape(name) + "\\s*:\\s*\"?(?<v>[^\"\\r\\n]*)\"?", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups["v"].Value.Trim() : null;
    }

    /// <summary>Stores the value on the server profile so server.cfg keeps it across restarts.</summary>
    public static void StoreVariable(GameServer server, string name, string value)
    {
        var row = server.RustServerVariables.FirstOrDefault(v =>
            string.Equals(v.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase));
        if (row == null)
        {
            row = new RustServerVariable { Name = name, Description = Find(name)?.Label ?? name };
            server.RustServerVariables.Add(row);
        }
        row.Value = value;
        row.Enabled = true;
    }

    public static string MaskSecrets(string arguments) =>
        Regex.Replace(arguments, "(\\+rcon\\.password\\s+)(\"[^\"]*\"|\\S+)", "$1\"********\"",
            RegexOptions.IgnoreCase);

    /// <summary>
    /// What HighPop will start the server with. <paramref name="includeSensitive"/> adds the launch
    /// command and folders; leave it off for view-only accounts.
    /// </summary>
    public static object Build(GameServer server, bool includeSensitive)
    {
        var plugin = new RustPlugin();
        var settings = server.GameSpecificSettings;
        string Get(string key, string fallback) =>
            settings.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

        var arguments = plugin.BuildStartArguments(server);
        if (!string.IsNullOrWhiteSpace(server.CustomArgs))
            arguments += " " + server.CustomArgs.Replace(Environment.NewLine, " ");

        var installed = Directory.Exists(server.InstallPath);
        return new
        {
            Map = new
            {
                Level = Get("level", "Procedural Map"),
                Seed = Get("seed", "12345"),
                WorldSize = Get("worldSize", "4500"),
                LevelUrl = Get("levelUrl", ""),
            },
            Runtime = new
            {
                Identity = RustPlugin.GetIdentity(server),
                TickRate = Get("tickRate", "30"),
                FpsLimit = Get("fpsLimit", "60"),
                SaveIntervalSeconds = Get("saveInterval", "300"),
                server.MaxPlayers,
                Tags = Get("tags", "monthly,vanilla"),
                Description = Get("description", ""),
            },
            Ports = new
            {
                Game = server.ServerPort,
                Query = server.QueryPort,
                Rcon = server.RconPort,
                App = Get("appPort", (server.RconPort > 0 ? server.RconPort + 67 : server.ServerPort + 68).ToString()),
                RconPasswordSet = !string.IsNullOrWhiteSpace(server.RconPassword),
            },
            Mods = new
            {
                Oxide = installed ? ModManagerService.GetInstalledOxideVersion(server.InstallPath) : null,
                Carbon = installed && ModManagerService.IsCarbonInstalled(server.InstallPath),
                RogueRust = installed ? ModManagerService.GetInstalledRogueRustVersion(server.InstallPath) : null,
            },
            Variables = server.RustServerVariables.Where(v => v.Enabled)
                .Select(v => new { v.Name, v.Value }).ToList(),
            Launch = includeSensitive ? new
            {
                Executable = plugin.Executable,
                Arguments = MaskSecrets(arguments),
                server.InstallPath,
                ConfigFile = RustPlugin.GetServerConfigPath(server),
                LogFolder = RustPlugin.GetEffectiveLogDirectory(server),
            } : null,
        };
    }
}
