using HighPop.Games;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using HighPop.Models;
using HighPop.Services;
using Microsoft.Extensions.DependencyInjection;

namespace HighPop.Server;

internal static class Cli
{
    private const string Usage = """
        HighPop headless host

        highpop-server run                       run the supervisor (use this from systemd)
        highpop-server setup [--port N]          enable the Web API and create a token
        highpop-server list                      show server profiles
        highpop-server user list|add|passwd      manage dashboard sign-ins (add <name> --role admin|moderator|viewer)
        highpop-server add <name> [--path DIR] [--autostart]
                                                 create a Rust server profile
        highpop-server install <name|id>         install or update Rust with SteamCMD
        highpop-server remove-mods <name|id> oxide|carbon [--remove-content]
                                                 remove a mod framework so you can switch to the other
        highpop-server autoupdate <name|id> on|off [--every MIN] [--warn MIN] [--start-without-framework]
                                                 watch for Rust updates and apply them with a player warning
        highpop-server start|stop|restart <name|id>
                                                 control a server through the running host
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        var cmd = args.FirstOrDefault()?.ToLowerInvariant() ?? "help";
        try
        {
            return cmd switch
            {
                "run" => await new Host(HostServices.Build()).RunAsync(),
                "setup" => Setup(args),
                "list" => List(),
                "user" => User(args),
                "add" => Add(args),
                "install" => await InstallAsync(args),
                "remove-mods" => await RemoveModsAsync(args),
                "autoupdate" => AutoUpdate(args),
                "start" or "stop" or "restart" => await ControlAsync(cmd, args),
                _ => Help()
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int Help() { Console.WriteLine(Usage); return 0; }

    private static string? Option(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static List<GameServer> Load(ConfigService config) => config.LoadServers()
        .Where(s => s.GameId.Equals("rust", StringComparison.OrdinalIgnoreCase)).ToList();

    private static ServerPortSet PortSetFor(GameServer server)
    {
        var rustPlus = server.GameSpecificSettings.TryGetValue("appPort", out var text)
            && int.TryParse(text, out var parsed) ? parsed : 0;
        return new ServerPortSet(server.ServerPort, server.QueryPort, server.RconPort, rustPlus);
    }

    private static GameServer Resolve(IEnumerable<GameServer> servers, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Give a server name or id.");
        var match = servers.FirstOrDefault(s => s.Id == key)
            ?? servers.FirstOrDefault(s => s.DisplayName.Equals(key, StringComparison.OrdinalIgnoreCase));
        return match ?? throw new InvalidOperationException($"No server called '{key}'. Try 'highpop-server list'.");
    }

    private static int Setup(string[] args)
    {
        var config = new ConfigService();
        config.WebApiEnabled = true;
        if (args.Contains("--allow-remote")) config.WebApiAllowRemote = true;
        if (int.TryParse(Option(args, "--port"), out var port) && port is > 0 and < 65536) config.WebApiPort = port;
        if (string.IsNullOrWhiteSpace(config.WebApiToken))
            config.WebApiToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        config.Save();
        Console.WriteLine($"Web API enabled on port {config.WebApiPort} ({(config.WebApiBindAll ? "network access allowed" : "this machine only; add --allow-remote to reach it from other computers")}).");
        Console.WriteLine($"The access token is stored in {config.SettingsFile} (kept private; not printed here).");
        Console.WriteLine("Restart the host for the change to take effect.");
        return 0;
    }

    private static int User(string[] args)
    {
        var sub = args.Skip(1).FirstOrDefault()?.ToLowerInvariant() ?? "list";
        var users = new UserService(new ConfigService());
        var all = users.GetAll();
        switch (sub)
        {
            case "list":
                foreach (var u in all)
                    Console.WriteLine($"{u.Username,-20} {u.RoleLabel,-13} {u.StatusLabel,-9} last sign-in: {u.LastLoginText}");
                return 0;
            case "add":
            {
                var name = args.Skip(2).FirstOrDefault(a => !a.StartsWith("--"))?.Trim();
                if (string.IsNullOrEmpty(name)) { Console.Error.WriteLine("Usage: highpop-server user add <name> [--role admin|moderator|viewer] [--password TEXT]"); return 2; }
                if (all.Any(u => u.Username.Equals(name, StringComparison.OrdinalIgnoreCase))) { Console.Error.WriteLine($"User '{name}' already exists. Use: highpop-server user passwd {name}"); return 1; }
                var wanted = Option(args, "--role") ?? "viewer";
                if (!Enum.TryParse<UserRole>(wanted, true, out var role) || !Enum.IsDefined(role)) { Console.Error.WriteLine("Role must be admin, moderator or viewer."); return 2; }
                var password = Option(args, "--password") ?? ReadPassword();
                if (!PasswordOk(password)) return 2;
                users.CreateUser(name, password, role);
                Console.WriteLine($"Created {role} user '{name}'. Sign in at the dashboard with this name and password.");
                return 0;
            }
            case "passwd":
            {
                var name = args.Skip(2).FirstOrDefault(a => !a.StartsWith("--"))?.Trim();
                var user = all.FirstOrDefault(u => u.Username.Equals(name ?? "", StringComparison.OrdinalIgnoreCase));
                if (user == null) { Console.Error.WriteLine("No such user. List them with: highpop-server user list"); return 1; }
                var password = Option(args, "--password") ?? ReadPassword();
                if (!PasswordOk(password)) return 2;
                users.ChangePassword(user.Id, password, "cli");
                Console.WriteLine($"Password changed for '{user.Username}'.");
                return 0;
            }
            default:
                Console.Error.WriteLine("Usage: highpop-server user list | add <name> [--role admin|moderator|viewer] | passwd <name>");
                return 2;
        }
    }

    private static bool PasswordOk(string password)
    {
        if (password.Length >= 8) return true;
        Console.Error.WriteLine("Use a password of at least 8 characters.");
        return false;
    }

    /// <summary>Reads a password from the terminal without echoing it.</summary>
    private static string ReadPassword()
    {
        Console.Write("Password: ");
        var sb = new System.Text.StringBuilder();
        if (Console.IsInputRedirected) { var line = Console.ReadLine() ?? ""; return line; }
        ConsoleKeyInfo key;
        while ((key = Console.ReadKey(intercept: true)).Key != ConsoleKey.Enter)
        {
            if (key.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
        }
        Console.WriteLine();
        return sb.ToString();
    }

    private static int List()
    {
        var config = new ConfigService();
        var servers = Load(config);
        if (servers.Count == 0) { Console.WriteLine("No server profiles yet. Add one with 'highpop-server add <name>'."); return 0; }
        foreach (var s in servers)
        {
            var installed = File.Exists(Path.Combine(s.InstallPath, HostPlatform.RustExecutableName)) ? "installed" : "not installed";
            Console.WriteLine($"{s.DisplayName,-24} {s.Id}  port {s.ServerPort}  rcon {s.RconPort}  {installed}  {(s.AutoStart ? "autostart" : "manual")}");
        }
        return 0;
    }

    private static int Add(string[] args)
    {
        var name = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--"));
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Give the server a name.");
        var config = new ConfigService();
        var servers = Load(config);
        if (servers.Any(s => s.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"A server called '{name}' already exists.");

        var existing = servers.Select(PortSetFor).ToList();
        var ports = ServerPortAllocator.FindAvailable(
                new ServerPortSet(28015, 28017, 28016, 28082), existing, PortCheckerService.IsAvailable)
            ?? throw new InvalidOperationException("Could not find a free set of ports.");

        var path = Option(args, "--path") ?? Path.Combine(config.DefaultInstallRoot, name);
        var server = new GameServer
        {
            GameId = "rust",
            DisplayName = name,
            ServerName = name,
            InstallPath = Path.GetFullPath(path),
            ServerPort = ports.Game,
            QueryPort = ports.Query,
            RconPort = ports.Rcon,
            RconPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
            MaxPlayers = 100,
            AutoStart = args.Contains("--autostart"),
        };
        server.GameSpecificSettings["appPort"] = ports.RustPlus.ToString();
        servers.Add(server);
        config.SaveServers(servers);
        Console.WriteLine($"Added '{name}' ({server.Id}) in {server.InstallPath}, game port {ports.Game}, RCON port {ports.Rcon}.");
        Console.WriteLine($"Next: highpop-server install \"{name}\"");
        return 0;
    }


    private static int AutoUpdate(string[] args)
    {
        var config = new ConfigService();
        var servers = config.LoadServers();
        var rust = servers.Where(s => s.GameId.Equals("rust", StringComparison.OrdinalIgnoreCase)).ToList();
        var server = Resolve(rust, args.Skip(1).FirstOrDefault());
        var mode = args.Skip(2).FirstOrDefault()?.ToLowerInvariant();
        if (mode is not ("on" or "off")) throw new InvalidOperationException("Say 'on' or 'off', for example: highpop-server autoupdate \"My Rust\" on --warn 10");

        server.AutoUpdate = mode == "on";
        if (int.TryParse(Option(args, "--every"), out var every) && every is >= 5 and <= 1440) server.AutoUpdateIntervalMin = every;
        if (int.TryParse(Option(args, "--warn"), out var warn)) server.AutoUpdateWarningMinutes = ServerMaintenancePolicy.ClampUpdateWarningMinutes(warn);
        if (args.Contains("--start-without-framework")) server.AutoUpdateStartWithoutFramework = true;
        config.SaveServers(servers);

        Console.WriteLine(server.AutoUpdate
            ? $"'{server.DisplayName}': checks for a Rust update every {server.AutoUpdateIntervalMin} min, warns players {server.AutoUpdateWarningMinutes} min before it restarts, " +
              (server.AutoUpdateStartWithoutFramework ? "and starts even if Oxide or Carbon cannot be restored." : "and stays stopped if Oxide or Carbon cannot be restored.")
            : $"'{server.DisplayName}': automatic Rust updates are off.");
        Console.WriteLine("Stop the host before running this, then start it again, so the host does not overwrite the change.");
        return 0;
    }
    private static async Task<int> InstallAsync(string[] args)
    {
        using var sp = HostServices.Build();
        var config = sp.GetRequiredService<ConfigService>();
        var server = Resolve(Load(config), args.Skip(1).FirstOrDefault());
        await Installer.InstallAsync(sp, server, Console.WriteLine);
        return 0;
    }

    private static async Task<int> RemoveModsAsync(string[] args)
    {
        using var sp = HostServices.Build();
        var server = Resolve(Load(sp.GetRequiredService<ConfigService>()), args.Skip(1).FirstOrDefault());
        var framework = args.Skip(2).FirstOrDefault()?.ToLowerInvariant() switch
        {
            "oxide" => ModFramework.Oxide,
            "carbon" => ModFramework.Carbon,
            _ => throw new InvalidOperationException("Say which to remove: oxide or carbon."),
        };
        Console.WriteLine(await sp.GetRequiredService<RustUpdateService>().RemoveFrameworkAsync(
            server, GameRegistry.Get("rust")!, framework, args.Contains("--remove-content"),
            (text, _) => Console.WriteLine(text)));
        return 0;
    }

    private static async Task<int> ControlAsync(string action, string[] args)
    {
        var config = new ConfigService();
        if (!config.WebApiRequired || string.IsNullOrWhiteSpace(config.WebApiToken))
            throw new InvalidOperationException("The Web API is off. Run 'highpop-server setup' and restart the host.");
        var server = Resolve(Load(config), args.Skip(1).FirstOrDefault());

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.WebApiToken);
        var url = $"http://127.0.0.1:{config.WebApiPort}/api/servers/{server.Id}/{action}";
        using var response = await http.PostAsync(url, new StringContent("{}"));
        Console.WriteLine(response.IsSuccessStatusCode
            ? $"{action} sent to '{server.DisplayName}'."
            : $"The host answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return response.IsSuccessStatusCode ? 0 : 1;
    }
}
