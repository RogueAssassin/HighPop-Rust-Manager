using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Diagnostics;
using HighPop;
using HighPop.Games;
using HighPop.Models;
using HighPop.Services;

var failures = new List<string>();

void Check(bool condition, string name)
{
    if (!condition) failures.Add(name);
}

Check(AppInfo.Version == "1.5.24", "application and release metadata report v1.5.24");
{
    var legacySalt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
    var legacy = Convert.ToBase64String(legacySalt) + ":" + Convert.ToBase64String(System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
        System.Text.Encoding.UTF8.GetBytes("pw"), legacySalt, 100_000, System.Security.Cryptography.HashAlgorithmName.SHA256, 32));
    var fresh = UserService.HashPassword("pw");
    Check(UserService.VerifyPassword("pw", legacy, out var legacyUpgrade) && legacyUpgrade
          && !UserService.VerifyPassword("bad", legacy, out _),
        "pre-1.4.2 password hashes still verify and are flagged for upgrade");
    Check(fresh.StartsWith("pbkdf2-sha256:600000:") && UserService.VerifyPassword("pw", fresh, out var freshUpgrade) && !freshUpgrade
          && !UserService.VerifyPassword("bad", fresh, out _),
        "new password hashes use 600000 iterations and verify");
}
Check(HighPop.Services.RogueRustMetrics.TryParse("{\"RogueRustMetrics\":1,\"Latest\":7,\"Samples\":[[7,1798761600,60,16.6,42,900,6000,3,120000,5,9,0,1,12.5,80]],\"PluginSeconds\":10,\"Plugins\":[[\"Kits\",1.5]]}", out var perf)
      && perf.Latest == 7 && perf.Samples[0].Entities == 120000 && perf.Samples[0].NetworkOutKbps == 80 && perf.Plugins[0].Name == "Kits"
      && !HighPop.Services.RogueRustMetrics.TryParse("Command 'roguerust.metrics' not found", out _), "RogueRust performance replies are read");
Check(UpdateCheckerService.IsNewerVersion("v1.0.18", "1.0.17")
      && UpdateCheckerService.IsNewerVersion("1.1.0", "1.0.18")
      && !UpdateCheckerService.IsNewerVersion("v1.0.18", "1.0.18")
      && !UpdateCheckerService.IsNewerVersion("invalid", "1.0.18"),
    "application update version comparison handles tags, equality, and invalid releases");

using (var disconnectedRcon = new RconService())
{
    await disconnectedRcon.DisconnectAsync();
    Check(!disconnectedRcon.IsConnected,
        "WebRCON disconnect is safe and awaitable when no socket is active");
}
// Regression: stopping an Oxide server froze the UI. The stop path disposed a connected
// RconService on the WPF UI thread, and Dispose() blocked on an async close whose
// continuation was queued back to that same (blocked) thread. Reproduce it with a
// single-threaded SynchronizationContext that is never pumped, exactly like a busy UI thread.
Check(await RconDisposeOnBlockedContextCompletesAsync(),
    "WebRCON Dispose on a blocked UI-style thread completes instead of deadlocking");

// Regression: in-game chat via WebRCON lagged badly. Rust never sends a correlated reply to
// `say`, so each message waited out the full response timeout while blocking later commands.
Check(!RconService.ExpectsResponse("say \"hello\"")
      && !RconService.ExpectsResponse("  SAY hi")
      && !RconService.ExpectsResponse("global.say hi")
      && !RconService.ExpectsResponse("quit")
      && RconService.ExpectsResponse("sayx")
      && RconService.ExpectsResponse("serverinfo")
      && RconService.ExpectsResponse("global.playerlist"),
    "WebRCON knows which Rust commands never send a correlated response");
var fakeRcon = await FakeRustRconScenarioAsync();
Check(fakeRcon.Skipped || fakeRcon.WrongPasswordRejected,
    "WebRCON connect reports a rejected password as not connected");
Check(fakeRcon.Skipped || fakeRcon.SayReturnedQuickly,
    "WebRCON in-game say returns as soon as it is sent instead of waiting for a reply");
Check(fakeRcon.Skipped || fakeRcon.ConcurrentRepliesCorrelated,
    "WebRCON concurrent commands are not serialised behind a slow reply and keep their own responses");
Check(fakeRcon.Skipped || fakeRcon.SymbolPasswordAccepted,
    "WebRCON sends the password unencoded, as Rust compares the raw request path");
Check(fakeRcon.Skipped || (fakeRcon.SayConfirmed && fakeRcon.BlockedSayReported && fakeRcon.ChatRelayed),
    "WebRCON say is confirmed by Rust's chat broadcast, a blocked say is reported, and chat is relayed");

Check(RconService.CanSendPassword("A1b2C3d4E5f6", out _)
      && RconService.CanSendPassword("pa$$w0rd!+=*@:~", out _)
      && !RconService.CanSendPassword("has space here", out _)
      && !RconService.CanSendPassword("hash#tag12345", out _)
      && !RconService.CanSendPassword("question?mark", out _)
      && !RconService.CanSendPassword("percent%41abc", out _)
      && !RconService.CanSendPassword("quote\"inside", out _)
      && !RconService.CanSendPassword("slash/inside1", out _)
      && !RconService.CanSendPassword("ünïcødé-pass", out _)
      && !RconService.CanSendPassword("", out _),
    "RCON passwords that a URL path cannot carry unencoded are rejected with a reason");
Check(RconService.SayText("say \"Restart in 5\"") == "\"Restart in 5\""
      && RconService.NormalizeChat("\"Restart   in 5\"") == "restart in 5"
      && RconService.SayText("say") == string.Empty,
    "say text is extracted and normalised for delivery confirmation");
Check(RconChatMessage.TryParse("{\"Channel\":1,\"Message\":\"hi team\",\"UserId\":\"76561198000000001\",\"Username\":\"Bob\",\"Color\":\"#5af\",\"Time\":1794168497}", out var teamChat)
      && teamChat.ChannelText == "Team" && teamChat.Username == "Bob" && !teamChat.IsServer
      && RconChatMessage.ParseTail("[{\"Channel\":0,\"Message\":\"a\",\"UserId\":\"0\",\"Username\":\"SERVER\",\"Time\":1}]").Single().IsServer
      && RconChatMessage.ParseTail("not json").Count == 0,
    "Rust chat broadcasts and chat.tail output are parsed");
Check(RconService.TryReadResponse("{\"Identifier\":-1,\"Message\":\"{}\",\"Type\":\"Chat\"}", out var chatId, out _, out var chatType)
      && chatId == -1 && chatType == "Chat"
      && RconService.TryReadResponse("{\"Identifier\":0,\"Message\":\"{}\",\"Type\":4}", out _, out _, out var reportType)
      && reportType == "Report",
    "WebRCON broadcast types are read as text or Rust's numeric LogType");

Check(RustPlayerCommands.TryGive("76561198000000001", "Rifle.AK", 1, 0, out var giveCommand, out _)
      && giveCommand == "inventory.giveto 76561198000000001 \"rifle.ak\" 1"
      && RustPlayerCommands.TryGive("Bob \"the\" Builder", "wood", 1000, 123456, out var giveByName, out _)
      && giveByName == "inventory.giveto \"Bob 'the' Builder\" \"wood\" 1000 123456"
      && !RustPlayerCommands.TryGive("76561198000000001", "wood; quit", 1, 0, out _, out _)
      && !RustPlayerCommands.TryGive("76561198000000001", "wood", 0, 0, out _, out _)
      && !RustPlayerCommands.TryGive("76561198000000001", "wood", RustPlayerCommands.MaxGiveAmount + 1, 0, out _, out _)
      && !RustPlayerCommands.TryGive("", "wood", 1, 0, out _, out _)
      && RustPlayerCommands.TryGiveAll("scrap", 50, out var giveAll, out _) && giveAll == "inventory.giveall \"scrap\" 50",
    "Give commands target Steam64 IDs, quote names, and reject unsafe items and amounts");
Check(RustPlayerCommands.TryPlayerAction(RustPlayerAction.Mute, "76561198000000001", out var mute, out _) && mute == "mute 76561198000000001"
      && RustPlayerCommands.TryPlayerAction(RustPlayerAction.Kill, "76561198000000001", out var kill, out _) && kill == "killplayer 76561198000000001"
      && RustPlayerCommands.TryPlayerAction(RustPlayerAction.ClearInventory, "76561198000000001", out var clear, out _)
      && clear == "inventory.clearinventory 76561198000000001"
      && RustPlayerCommands.TryTeleport("76561198000000001", "76561198000000002", out var teleport, out _)
      && teleport == "teleport 76561198000000001 76561198000000002"
      && !RustPlayerCommands.TryTeleport("76561198000000001", "76561198000000001", out _, out _)
      && RustPlayerCommands.TryDeployLoadout("pvp_kit", "76561198000000001", out var loadout, out _)
      && loadout == "inventory.deployloadout pvp_kit 76561198000000001"
      && !RustPlayerCommands.TryDeployLoadout("kit; quit", "76561198000000001", out _, out _)
      && RustPlayerCommands.TrySetModerator("76561198000000001", "Mod", true, out var modCommands, out _)
      && modCommands.Length == 2 && modCommands[1] == "server.writecfg"
      && !RustPlayerCommands.TrySetModerator("Mod", "Mod", true, out _, out _),
    "Player tool commands are built from validated targets");
Check(RustItemCatalog.Items.All(i => RustPlayerCommands.IsItemShortName(i.ShortName))
      && RustItemCatalog.Items.Select(i => i.ShortName).Distinct().Count() == RustItemCatalog.Items.Count
      && RustItemCatalog.Filter("Weapons", "ak").Any(i => i.ShortName == "rifle.ak")
      && RustItemCatalog.Filter(RustItemCatalog.AllCategories, "").Count == RustItemCatalog.Items.Count,
    "The give-menu catalog has unique, valid short names and filters by category and search");
Check(RustServerInfo.TryParse("{\"Hostname\":\"x\",\"MaxPlayers\":100,\"Players\":42,\"Queued\":3,\"Joining\":1,\"EntityCount\":119196,\"GameTime\":\"11/09/2026 14:32:05\",\"Uptime\":90061,\"Map\":\"Procedural Map\",\"Framerate\":29.7,\"Memory\":10240}", out var info)
      && info.PlayersText == "42/100 (+3 queued, 1 joining)" && info.Framerate == 29
      && info.UptimeText == "1d 1h" && info.GameTimeText == "14:32"
      && !RustServerInfo.TryParse("[]", out _),
    "Rust serverinfo is parsed for the Players tab status strip");
Check(PlayerReport.Parse("{\"PlayerId\":\"1\",\"PlayerName\":\"Alice\",\"TargetId\":\"2\",\"TargetName\":\"Bob\",\"Subject\":\"aimbot\",\"Message\":\"look\",\"Type\":\"cheat\"}").Summary
          == "Alice reported Bob (cheat): aimbot"
      && PlayerReport.Parse("plain text").Message == "plain text",
    "F7 reports are summarised");
var richPlayers = PlayerParserService.ParseRustPlayerList(
    "[{\"SteamID\":\"76561198000000001\",\"OwnerSteamID\":\"76561198000000009\",\"DisplayName\":\"Alice\",\"Ping\":45,\"Address\":\"203.0.113.5:61234\",\"ConnectedSeconds\":120,\"VoiationLevel\":2.5,\"Health\":87.4}," +
    "{\"SteamID\":\"76561198000000002\",\"OwnerSteamID\":\"0\",\"DisplayName\":\"Bob\",\"Ping\":0,\"Address\":\"[2001:db8::1]:5000\",\"ConnectedSeconds\":5}]");
Check(richPlayers.Count == 2
      && richPlayers[0].Address == "203.0.113.5" && richPlayers[0].IsFamilyShared && richPlayers[0].HasViolations
      && richPlayers[0].HealthText == "87 HP"
      && richPlayers[0].SteamProfileUrl == "https://steamcommunity.com/profiles/76561198000000001"
      && richPlayers[1].Address == "2001:db8::1" && !richPlayers[1].IsFamilyShared && richPlayers[1].HealthText == "—"
      && richPlayers[1].FlagsText.Length == 0,
    "Rust playerlist address, health, family share and violation fields are read");

Check(RustReferenceService.ReferenceUrl == "https://api.roguegaming.com.au"
      && RogueGamingEndpoints.ApiUrl == "https://api.roguegaming.com.au"
      && RogueGamingEndpoints.PluginsUrl == "https://plugins.roguegaming.com.au",
    "Rogue Gaming API and plugin catalog endpoints use the public HTTPS hosts");
Check(RogueGamingEndpoints.IsHttpsOnHost(new Uri("https://plugins.roguegaming.com.au/x"), RogueGamingEndpoints.PluginsHost)
      && !RogueGamingEndpoints.IsHttpsOnHost(new Uri("http://plugins.roguegaming.com.au/x"), RogueGamingEndpoints.PluginsHost)
      && !RogueGamingEndpoints.IsHttpsOnHost(new Uri("https://plugins.roguegaming.com.au.evil.example/x"), RogueGamingEndpoints.PluginsHost)
      && !RogueGamingEndpoints.IsHttpsOnHost(new Uri("https://plugins.roguegaming.com.au:8443/x"), RogueGamingEndpoints.PluginsHost),
    "Rogue Gaming host checks require HTTPS on the exact host and default port");

// Custom join domains (Facepunch: A record + single _rust._udp SRV on the game port).
Check(CustomDomainService.NormalizeHostname(" https://Rust.RogueGaming.com.au:28015/ ") == "rust.roguegaming.com.au"
      && CustomDomainService.IsValidHostname("rust.roguegaming.com.au")
      && !CustomDomainService.IsValidHostname("203.0.113.10")
      && !CustomDomainService.IsValidHostname("localhost")
      && !CustomDomainService.IsValidHostname("bad_name.example.com")
      && !CustomDomainService.IsValidHostname("-bad.example.com"),
    "custom join domain input is normalised and validated as a hostname");
Check(CustomDomainService.IsCloudflareProxyAddress(System.Net.IPAddress.Parse("104.21.87.126"))
      && CustomDomainService.IsCloudflareProxyAddress(System.Net.IPAddress.Parse("172.67.143.79"))
      && !CustomDomainService.IsCloudflareProxyAddress(System.Net.IPAddress.Parse("159.196.198.239"))
      && CustomDomainService.IsPrivateAddress(System.Net.IPAddress.Parse("192.168.1.250"))
      && CustomDomainService.IsPrivateAddress(System.Net.IPAddress.Parse("100.72.1.1"))
      && !CustomDomainService.IsPrivateAddress(System.Net.IPAddress.Parse("159.196.198.239")),
    "custom join domain check detects Cloudflare-proxied and private addresses");
Check(CustomDomainService.ParseSrv("0 0 28015 rust.roguegaming.com.au.") is { Port: 28015, Target: "rust.roguegaming.com.au" }
      && CustomDomainService.ParseSrv("garbage") == null
      && CustomDomainService.BuildConnectCommand("rust.example.com", 28015, hasSrv: true) == "client.connect rust.example.com"
      && CustomDomainService.BuildConnectCommand("rust.example.com", 28015, hasSrv: false) == "client.connect rust.example.com:28015"
      && CustomDomainService.BuildConnectCommand("rust.example.com", 28215, hasSrv: false) == "client.connect rust.example.com:28215",
    "custom join domain SRV parsing and connect commands follow the Facepunch DNS setup");

const string catalogHtml = """
    <section id="plugins">
      <section class="category">
        <h2>Administration</h2>
        <div class="grid">
        <article class="card" data-search="x">
          <div class="card-head"><h3>ServerInfo</h3><span class="version">v1.1.3</span></div>
          <p>In-game server information &amp; command reference.</p>
          <div class="card-actions"><a class="button" href="RogueRustServerInfo.html">Documentation</a><a class="button ghost" href="plugins/RogueRustServerInfo.cs" download>Download .cs</a></div>
        </article>
        <article class="card"><div class="card-head"><h3>Evil</h3><span class="version">v9.9.9</span></div>
          <div class="card-actions"><a class="button ghost" href="https://evil.example/plugins/Evil.cs">Download .cs</a></div>
        </article>
        <article class="card"><div class="card-head"><h3>Traversal</h3><span class="version">v1.0.0</span></div>
          <div class="card-actions"><a class="button ghost" href="plugins/../Traversal.cs">Download .cs</a></div>
        </article>
        </div>
      </section>
      <section class="category">
        <h2>World events</h2>
        <div class="grid">
        <article class="card">
          <div class="card-head"><h3>HeliCrash</h3><span class="version">v2.0.1</span></div>
          <p>Crash events.</p>
          <div class="card-actions"><a class="button" href="RogueRustHeliCrash.html">Documentation</a><a class="button ghost" href="plugins/RogueRustHeliCrash.cs" download>Download .cs</a></div>
        </article>
        </div>
      </section>
    </section>
    """;
var catalog = RogueRustPluginCatalogService.ParseCatalog(catalogHtml);
Check(catalog.Count == 2
      && catalog[1] is { Name: "ServerInfo", Version: "1.1.3", Category: "Administration", FileName: "RogueRustServerInfo.cs" }
      && catalog[1].Description == "In-game server information & command reference."
      && catalog[1].DownloadUrl == "https://plugins.roguegaming.com.au/plugins/RogueRustServerInfo.cs"
      && catalog[1].DocumentationUrl == "https://plugins.roguegaming.com.au/RogueRustServerInfo.html"
      && catalog[0] is { Name: "HeliCrash", Category: "World events" },
    "RogueRust plugin catalog parses categories, versions and trusted download links only, sorted A-Z");

var entryCatalog = new[]
{
    new RogueRustCatalogPlugin { Name = "ServerInfo", Version = "1.1.3", FileName = "RogueRustServerInfo.cs", InstalledVersion = "1.1.0" },
    new RogueRustCatalogPlugin { Name = "HeliCrash", Version = "1.0.9", FileName = "RogueRustHeliCrash.cs" },
};
var entryInstalled = new[]
{
    new InstalledModPlugin { Name = "RogueRustServerInfo", Framework = "Carbon", FileName = "RogueRustServerInfo.cs", IsEnabled = true, Version = "1.1.0" },
    new InstalledModPlugin { Name = "Zeta", Framework = "Carbon", FileName = "Zeta.cs", IsEnabled = true },
};
var entries = PluginListEntry.Build(entryCatalog, entryInstalled);
Check(entries.Count == 3
      && entries[0].Name == "HeliCrash" && !entries[0].IsInstalled && entries[0].ActionText == "Install"
      && entries[1].Name == "ServerInfo" && entries[1].IsInstalled && entries[1].UpdateAvailable && entries[1].ActionText == "Update"
      && entries[2].Name == "Zeta" && !entries[2].HasAction,
    "Plugin list merges catalog and installed plugins, sorted A-Z, with update flags");
var liveCatalog = RogueRustPluginCatalogService.ParseCatalog("""
    <section id="plugins" class="catalogue">
      <section class="category" id="world">
        <header class="category-head"><h2>World</h2><p>Map and terrain.</p></header>
        <div class="grid">
          <article class="card" data-search="x">
            <div class="card-head"><h3><a href="RogueRustSkins.html">Skins</a></h3><span class="version">v3.0.1</span></div>
            <p class="meta">Needs RogueRust 4.4.69+ &middot; Oxide and Carbon</p>
            <p class="blurb">Skin box for players.</p>
            <div class="card-actions"><a class="button" href="RogueRustSkins.html">Documentation</a><a class="button ghost" href="plugins/RogueRustSkins.cs" download>Download .cs</a></div>
          </article>
          <article class="card" data-search="y">
            <div class="card-head"><h3><a href="RogueRustAdminMenu.html">Admin Menu</a></h3><span class="version">v2.5.16</span></div>
            <p class="meta">Needs RogueRust 4.4.69+ &middot; Oxide and Carbon</p>
            <p class="blurb">Admin workspace.</p>
            <div class="card-actions"><a class="button ghost" href="plugins/RogueRustAdminMenu.cs" download>Download .cs</a></div>
          </article>
        </div>
      </section>
    </section>
    """);
Check(liveCatalog.Count == 2
      && liveCatalog[0] is { Name: "Admin Menu", Description: "Admin workspace.", Category: "World" }
      && liveCatalog[1] is { Name: "Skins", Version: "3.0.1", Description: "Skin box for players." },
    "RogueRust plugin catalog reads the current site layout and lists plugins A-Z");
Check(RogueRustPluginCatalogService.ReadInfoAttribute(
          "namespace Oxide.Plugins { [Info(\"RogueRustServerInfo\", \"RogueAssassin\", \"1.1.3\")] class X {} }")
      is { Name: "RogueRustServerInfo", Version: "1.1.3" }
      && RogueRustPluginCatalogService.ReadInfoAttribute("class NotAPlugin {}") == null,
    "RogueRust plugin version detection reads the Oxide [Info] attribute");
Check(RogueRustPluginCatalogService.CompareVersions("2.5.10", "2.5.9") > 0
      && RogueRustPluginCatalogService.CompareVersions("v1.0", "1.0.0") == 0
      && RogueRustPluginCatalogService.CompareVersions("1.0.0", "1.0.1") < 0,
    "RogueRust plugin versions compare numerically");
Check(catalog[1].WithInstalledVersion(null).StatusText == "Not installed"
      && catalog[1].WithInstalledVersion("1.0.0").UpdateAvailable
      && !catalog[1].WithInstalledVersion("1.1.3").UpdateAvailable
      && !catalog[1].WithInstalledVersion(string.Empty).UpdateAvailable,
    "RogueRust plugin catalog reports install and update state");
Check(!RogueRustPluginCatalogService.IsValidPluginFileName("../Evil.cs")
      && !RogueRustPluginCatalogService.IsValidPluginFileName("Evil.dll")
      && RogueRustPluginCatalogService.IsValidPluginFileName("RogueRustSkins.cs"),
    "RogueRust plugin installs only accept plain .cs file names");
var referenceEntry = new RustReferenceEntry
{
    Name = "server.maxplayers",
    Kind = "ConVar",
    Serverside = true,
    ServerAdmin = true,
    DefaultValue = System.Text.Json.JsonSerializer.SerializeToElement(500),
};
Check(referenceEntry.Scope.Contains("Server", StringComparison.Ordinal)
      && referenceEntry.Scope.Contains("Admin", StringComparison.Ordinal)
      && referenceEntry.DefaultText == "500",
    "Rust reference entries expose scope and default metadata without executing commands");

var rust = new RustPlugin();
Check(rust.SteamAppId == 258550, "Rust dedicated server AppID");
Check(rust.DefaultPort == 28015, "Rust game port default");
Check(rust.DefaultQueryPort == 28017, "Rust query port default");
Check(rust.DefaultMaxPlayers == 500, "High-pop player default");

var server = new GameServer
{
    GameId = "rust",
    DisplayName = "HighPop Test",
    ServerName = "HighPop Test",
    ServerIp = "0.0.0.0",
    ServerPort = 28015,
    RconPort = 28016,
    QueryPort = 28017,
    RconPassword = "highpop-test-only-rcon-password",
    MaxPlayers = 500,
    GameSpecificSettings = rust.GetDefaultSettings(),
};
var variableNotifications = 0;
server.RustServerVariables[0].PropertyChanged += (_, _) => variableNotifications++;
server.RustServerVariables[0].Enabled = true;
Check(variableNotifications == 1 && server.RustServerVariables[0].HasUnsavedChanges,
    "Rust variable rows notify the workspace immediately when edited");
server.RustServerVariables[0].Enabled = false;
Check(server.GameSpecificSettings["steamBranch"] == "public",
    "normal Rust profiles default to the public SteamCMD branch");
Check(server.RconAutoConnectDelaySeconds == 60
      && server.RconAutoConnectTimeoutMinutes == 15
      && server.StartupGraceMinutes == 15,
    "slow Rust startup and WebRCON timing defaults");
Check(server.KeepOnline && server.AutoRestart && !server.ShutDownWhenEmpty,
    "production profiles default to always-on recovery without empty-player shutdown");

Check(ModManagerService.OxideReleaseRepo == "OxideMod/Oxide.Rust"
      && ModManagerService.OxideWindowsAsset == "Oxide.Rust.zip"
      && ModManagerService.CarbonReleaseRepo == "CarbonCommunity/Carbon"
      && ModManagerService.CarbonWindowsAsset == "Carbon.Windows.Release.zip"
      && ModManagerService.OxideLinuxAsset == "Oxide.Rust-linux.zip"
      && ModManagerService.CarbonLinuxAsset == "Carbon.Linux.Release.tar.gz"
      && ModManagerService.CarbonAsset == (OperatingSystem.IsWindows() ? ModManagerService.CarbonWindowsAsset : ModManagerService.CarbonLinuxAsset),
    "Oxide and Carbon install from their official GitHub releases");

// Removing a framework takes its files and leaves the operator's content; plugin files match whatever their capitals.
{
    var root = Directory.CreateTempSubdirectory("highpop-remove-").FullName;
    string At(string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    void Put(params string[] files)
    {
        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(file))!);
            File.WriteAllText(At(file), file);
        }
    }

    Put("carbon/managed/Carbon.dll", "carbon/plugins/Kits.cs", "carbon/configs/Kits.json", "winhttp.dll", "libdoorstop.so");
    ModManagerService.RemoveCarbon(root, removeContent: false);
    Check(!ModManagerService.IsCarbonInstalled(root) && !File.Exists(At("winhttp.dll")) && !File.Exists(At("libdoorstop.so"))
          && File.Exists(At("carbon/plugins/Kits.cs")) && File.Exists(At("carbon/configs/Kits.json")),
        "removing Carbon keeps its plugins and configs");
    ModManagerService.RemoveCarbon(root, removeContent: true);
    Check(!Directory.Exists(At("carbon"))
          && Directory.GetFiles(At(ModManagerService.RemovedContentFolder), "Kits.cs", SearchOption.AllDirectories).Length == 1,
        "removing Carbon's content moves it aside instead of destroying it");

    Put("RustDedicated_Data/Managed/Assembly-CSharp.dll", "RustDedicated_Data/Managed/Oxide.Rust.dll",
        "Oxide.Compiler", "oxide/plugins/kits.cs");
    var restoreFailed = false;
    try { await ModManagerService.RemoveOxideAsync(root, false, () => throw new IOException("Steam is down")); }
    catch (IOException) { restoreFailed = true; }
    Check(restoreFailed && File.Exists(At("RustDedicated_Data/Managed/Oxide.Rust.dll")) && File.Exists(At("Oxide.Compiler")),
        "Oxide stays in place when Rust's files cannot be restored");
    await ModManagerService.RemoveOxideAsync(root, false, () =>
    {
        Put("RustDedicated_Data/Managed/Assembly-CSharp.dll");
        return Task.CompletedTask;
    });
    Check(!File.Exists(At("RustDedicated_Data/Managed/Oxide.Rust.dll")) && !File.Exists(At("Oxide.Compiler"))
          && Directory.GetDirectories(At("RustDedicated_Data")).Length == 1 && File.Exists(At("oxide/plugins/kits.cs")),
        "removing Oxide restores Rust's files and keeps the plugins");

    Check(Path.GetFileName(RogueRustPluginCatalogService.FindPluginFile(At("oxide/plugins"), "Kits.cs"))
          .Equals("kits.cs", StringComparison.OrdinalIgnoreCase)
          && RogueRustPluginCatalogService.ReadInstalledVersion(
              RogueRustPluginCatalogService.FindPluginFile(At("oxide/plugins"), "KITS.cs")) != null,
        "an installed plugin is found whatever the capitals of its file name");
    Directory.Delete(root, recursive: true);
}

// Framework downloads must match the SHA-256 digest GitHub publishes for the release asset.
{
    var frameworkBytes = System.Text.Encoding.UTF8.GetBytes("framework archive bytes");
    var frameworkSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(frameworkBytes)).ToLowerInvariant();
    string Release(string url, string? digest, long size) =>
        $$"""{"name":"2.0.7900","assets":[{"name":"Oxide.Rust-linux.zip","browser_download_url":"https://github.com/OxideMod/Oxide.Rust/releases/download/2.0.7900/Oxide.Rust-linux.zip","digest":"sha256:{{new string('0', 64)}}","size":1},{"name":"Oxide.Rust.zip","browser_download_url":"{{url}}",{{(digest == null ? "" : $"\"digest\":\"{digest}\",")}}"size":{{size}}}]}""";
    const string goodUrl = "https://github.com/OxideMod/Oxide.Rust/releases/download/2.0.7900/Oxide.Rust.zip";

    var parsed = ModManagerService.ParseLatestReleaseAsset(
        Release(goodUrl, "sha256:" + frameworkSha, frameworkBytes.Length), "OxideMod/Oxide.Rust", "Oxide.Rust.zip");
    ModManagerService.VerifyReleaseAsset(frameworkBytes, parsed);
    Check(parsed.Sha256 == frameworkSha && parsed.DownloadUrl == goodUrl && parsed.Release == "2.0.7900",
        "framework release asset is resolved with its published SHA-256");

    bool Rejects(Action action) { try { action(); return false; } catch (InvalidDataException) { return true; } }
    var tampered = (byte[])frameworkBytes.Clone(); tampered[0] ^= 0xFF;
    Check(Rejects(() => ModManagerService.VerifyReleaseAsset(tampered, parsed))
          && Rejects(() => ModManagerService.VerifyReleaseAsset(frameworkBytes[..^1], parsed)),
        "framework download with wrong bytes or size is refused");
    Check(Rejects(() => ModManagerService.ParseLatestReleaseAsset(
              Release(goodUrl, null, frameworkBytes.Length), "OxideMod/Oxide.Rust", "Oxide.Rust.zip"))
          && Rejects(() => ModManagerService.ParseLatestReleaseAsset(
              Release(goodUrl, "md5:abc", frameworkBytes.Length), "OxideMod/Oxide.Rust", "Oxide.Rust.zip")),
        "framework release without a SHA-256 digest is refused");
    Check(Rejects(() => ModManagerService.ParseLatestReleaseAsset(
              Release("https://evil.example/OxideMod/Oxide.Rust/releases/download/1/Oxide.Rust.zip", "sha256:" + frameworkSha, frameworkBytes.Length),
              "OxideMod/Oxide.Rust", "Oxide.Rust.zip"))
          && Rejects(() => ModManagerService.ParseLatestReleaseAsset(
              Release("https://github.com/Someone/Fork/releases/download/1/Oxide.Rust.zip", "sha256:" + frameworkSha, frameworkBytes.Length),
              "OxideMod/Oxide.Rust", "Oxide.Rust.zip"))
          && Rejects(() => ModManagerService.ParseLatestReleaseAsset(
              Release(goodUrl.Replace("https:", "http:"), "sha256:" + frameworkSha, frameworkBytes.Length),
              "OxideMod/Oxide.Rust", "Oxide.Rust.zip")),
        "framework downloads from another host, repository or plain HTTP are refused");
}

// Opt-in (HIGHPOP_NETWORK_TESTS=1): install the real latest Oxide and Carbon releases into a
// throwaway folder, so the GitHub digest verification is exercised end to end. CI stays offline.
if (Environment.GetEnvironmentVariable("HIGHPOP_NETWORK_TESTS") == "1")
{
    var netRoot = Path.Combine(Path.GetTempPath(), "highpop-net-" + Guid.NewGuid().ToString("N"));
    try
    {
        var oxideDir  = Path.Combine(netRoot, "oxide");
        var carbonDir = Path.Combine(netRoot, "carbon");
        foreach (var dir in new[] { oxideDir, carbonDir })
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "RustDedicated.exe"), string.Empty);
        }
        var mods = new ModManagerService();
        var messages = new List<string>();
        var log = new Progress<(int pct, string msg)>(p => { lock (messages) messages.Add(p.msg); });
        await mods.InstallOxideAsync(rust, oxideDir, log);
        await mods.InstallCarbonAsync(carbonDir, log);
        Check(File.Exists(Path.Combine(oxideDir, "RustDedicated_Data", "Managed", "Oxide.Rust.dll"))
              && File.Exists(Path.Combine(carbonDir, "carbon", "managed", "Carbon.dll")),
            "network: latest Oxide and Carbon releases install after SHA-256 verification");
        foreach (var framework in new[] { "oxide", "carbon" })
        {
            var ferrite = Path.Combine(netRoot, "ferrite-" + framework);
            Directory.CreateDirectory(Path.Combine(ferrite, "bin"));
            File.WriteAllText(Path.Combine(ferrite, HostPlatform.RustExecutableName), string.Empty);
            File.WriteAllText(Path.Combine(ferrite, "bin", "Assembly-CSharp.dll"), string.Empty);
            if (framework == "oxide") await mods.InstallOxideAsync(rust, ferrite, log);
            else await mods.InstallCarbonAsync(ferrite, log);
            Check(framework == "oxide"
                    ? ModManagerService.GetInstalledOxideVersion(ferrite) != null
                    : ModManagerService.IsCarbonInstalled(ferrite),
                $"network: latest Ferrite {framework} build installs and is detected");
            Console.WriteLine($"  {ModManagerService.GetDetectedFramework(ferrite)}");
        }
        Console.WriteLine("  " + await mods.DescribeLatestFerriteBuildsAsync(Path.Combine(netRoot, "ferrite-oxide")));

        var published = await mods.ListRogueRustReleasesAsync();
        Check(published.Count > 1, "network: published RogueRust releases are listed with their digests");
        await mods.InstallRogueRustReleaseAsync(oxideDir, published[1], log);
        Check(ModManagerService.GetInstalledRogueRustVersion(oxideDir) is { } pinned
              && !ModManagerService.IsRogueRustDowngrade(published[1].Version, pinned),
            "network: an older RogueRust release installs after verification");
        Console.WriteLine($"  RogueRust {published[1].Version} -> {ModManagerService.GetInstalledRogueRustVersion(oxideDir)}");
        await Task.Delay(200);
        lock (messages) foreach (var m in messages.Where(m => m.Contains("verified", StringComparison.OrdinalIgnoreCase)))
            Console.WriteLine("  " + m);
    }
    finally
    {
        try { Directory.Delete(netRoot, recursive: true); } catch { }
    }
}

using (var carbonArchiveBytes = new MemoryStream())
{
    using (var carbonArchive = new ZipArchive(carbonArchiveBytes, ZipArchiveMode.Create, leaveOpen: true))
    {
        carbonArchive.CreateEntry("winhttp.dll");
        carbonArchive.CreateEntry("carbon/managed/Carbon.dll");
    }
    ModManagerService.ValidateCarbonArchive(carbonArchiveBytes.ToArray());
    var carbonMissingRejected = false;
    using (var incomplete = new MemoryStream())
    {
        using (var zip = new ZipArchive(incomplete, ZipArchiveMode.Create, leaveOpen: true)) zip.CreateEntry("winhttp.dll");
        try { ModManagerService.ValidateCarbonArchive(incomplete.ToArray()); }
        catch (InvalidDataException) { carbonMissingRejected = true; }
    }
    Check(carbonMissingRejected, "Carbon updater validates Carbon.dll and its loader before extraction");

    // The Linux archive is a tar.gz with its own loader; on Linux that loader is switched on at launch.
    var carbonRoot = Directory.CreateTempSubdirectory("highpop-carbon-").FullName;
    var tree = Path.Combine(carbonRoot, "tree");
    Directory.CreateDirectory(Path.Combine(tree, "carbon", "managed"));
    foreach (var file in new[] { "carbon/managed/Carbon.dll", "carbon/managed/Carbon.Preloader.dll", "libdoorstop.so" })
        File.WriteAllText(Path.Combine(tree, file), "x");
    byte[] Pack()
    {
        using var packed = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionMode.Compress, leaveOpen: true))
            System.Formats.Tar.TarFile.CreateFromDirectory(tree, gzip, includeBaseDirectory: false);
        return packed.ToArray();
    }
    ModManagerService.ValidateCarbonLinuxArchive(Pack());
    var carbonLaunch = new System.Diagnostics.ProcessStartInfo("RustDedicated");
    ServerManagerService.ConfigureLinuxLaunch(carbonLaunch, tree);
    Check(carbonLaunch.Environment["DOORSTOP_ENABLED"] == "1"
          && carbonLaunch.Environment["DOORSTOP_TARGET_ASSEMBLY"] == Path.Combine(tree, "carbon", "managed", "Carbon.Preloader.dll")
          && carbonLaunch.Environment["LD_PRELOAD"]!.StartsWith(Path.Combine(tree, "libdoorstop.so"), StringComparison.Ordinal),
        "a Linux server with Carbon starts with its loader switched on");
    File.Delete(Path.Combine(tree, "libdoorstop.so"));
    var noLoaderRejected = false;
    try { ModManagerService.ValidateCarbonLinuxArchive(Pack()); }
    catch (InvalidDataException) { noLoaderRejected = true; }
    var plainLaunch = new System.Diagnostics.ProcessStartInfo("RustDedicated");
    ServerManagerService.ConfigureLinuxLaunch(plainLaunch, tree);
    Check(noLoaderRejected && !plainLaunch.Environment.ContainsKey("DOORSTOP_ENABLED"),
        "a Carbon archive without its Linux loader is refused, and nothing is preloaded without one");
    Directory.Delete(carbonRoot, recursive: true);
}

using (var oxideArchiveBytes = new MemoryStream())
{
    using (var oxideArchive = new ZipArchive(oxideArchiveBytes, ZipArchiveMode.Create, leaveOpen: true))
    {
        oxideArchive.CreateEntry("RustDedicated_Data/Managed/Oxide.Core.dll");
        oxideArchive.CreateEntry("RustDedicated_Data/Managed/Oxide.Rust.dll");
    }
    ModManagerService.ValidateOxideArchive(oxideArchiveBytes.ToArray());
    Check(true, "Oxide updater validates required framework assemblies before extraction");
}

// RogueRust version picker: only releases with a trusted URL and a GitHub SHA-256 digest are offered.
{
    string Rel(string tag, string url, string digest, string date, bool draft = false) =>
        $$"""{"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":false,"published_at":"{{date}}","assets":[{"name":"Oxide.Ext.RogueRust.dll","browser_download_url":"{{url}}","digest":"{{digest}}"}]}""";
    const string rrBase = "https://github.com/RogueAssassin/Oxide.Ext.RogueRust/releases/download/";
    var good = "sha256:" + new string('a', 64);
    var releases = ModManagerService.ParseRogueRustReleases("[" + string.Join(",",
        Rel("v4.4.90", rrBase + "v4.4.90/Oxide.Ext.RogueRust.dll", good, "2026-12-26T03:25:16Z"),
        Rel("v4.4.95", rrBase + "v4.4.95/Oxide.Ext.RogueRust.dll", good, "2026-12-27T02:58:29Z"),
        Rel("v4.4.80", rrBase + "v4.4.80/Oxide.Ext.RogueRust.dll", "", "2026-12-01T00:00:00Z"),
        Rel("v4.4.81", "https://evil.example/Oxide.Ext.RogueRust.dll", good, "2026-12-02T00:00:00Z"),
        Rel("v4.4.99", rrBase + "v4.4.99/Oxide.Ext.RogueRust.dll", good, "2026-12-28T00:00:00Z", draft: true)) + "]");
    Check(releases.Select(r => r.Version).SequenceEqual(["4.4.95", "4.4.90"]),
        "RogueRust releases are newest first and unverifiable, untrusted or draft ones are not offered");
    Check(ModManagerService.IsRogueRustDowngrade("4.4.90", "4.4.95+abc123")
          && !ModManagerService.IsRogueRustDowngrade("4.4.95", "4.4.95.0")
          && !ModManagerService.IsRogueRustDowngrade("4.4.90", null),
        "installing an older RogueRust version is recognised as a downgrade");
}

// Ferrite: detected from the game files, installed layouts told apart from Unity ones.
{
    var root = Path.Combine(Path.GetTempPath(), "highpop-ferrite-" + Guid.NewGuid().ToString("N"));
    void Touch(string relative, string text = "")
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
    try
    {
        Touch("RustDedicated_Data/Managed/Oxide.Rust.dll");
        Check(ModManagerService.DetectEngine(root) == RustEngine.Unity, "a server without Ferrite files is Unity");
        Touch("bin/Assembly-CSharp.dll");
        Check(ModManagerService.DetectEngine(root) == RustEngine.Ferrite
              && ModManagerService.GetInstalledOxideVersion(root) == null,
            "Unity Oxide left on a Ferrite server does not count as installed");
        Touch("carbon/managed/Carbon.dll");
        Check(!ModManagerService.IsCarbonInstalled(root), "Unity Carbon does not count on Ferrite");
        Touch("preload/Carbon.Ferrite.dll");
        Check(ModManagerService.IsCarbonInstalled(root)
              && ModManagerService.GetDetectedFramework(root).EndsWith("Ferrite", StringComparison.Ordinal)
              && ModManagerService.GetRogueRustInstallTargets(root).Count == 0
              && ModManagerService.RogueRustNoTargetMessage(root) == ModManagerService.RogueRustFerriteBlockedMessage,
            "Carbon Ferrite is detected from its preloader, and RogueRust is not offered to it");
        Check(ModManagerService.FerritePluginWarning(root).Length == 0, "no plugin warning on an empty Ferrite server");
        Touch("carbon/plugins/Old.cs");
        Check(ModManagerService.FerritePluginWarning(root).Length > 0, "plugins on a Ferrite server raise a warning");
        Touch("steamapps/appmanifest_258550.acf", "\"UserConfig\" { \"BetaKey\" \"new-engine-staging\" }");
        Check(ModManagerService.ReadInstalledBranch(root) == "new-engine-staging"
              && ModManagerService.CarbonFerriteTag("new-engine-staging") == "staging_ferrite_build"
              && ModManagerService.CarbonFerriteTag("new-engine") == "release_ferrite_build"
              && ModManagerService.OxideFerriteUrl("new-engine-staging").StartsWith(
                  "https://downloads.oxidemod.com/artifacts/Oxide.Rust/ferrite-staging/", StringComparison.Ordinal)
              && ModManagerService.OxideFerriteUrl("new-engine").Contains("/ferrite/", StringComparison.Ordinal),
            "Ferrite builds follow the installed Rust branch");
        Touch("UnityPlayer.dll");
        Check(ModManagerService.DetectEngine(root) == RustEngine.Unity, "Unity player files win over leftover Ferrite files");
    }
    finally { try { Directory.Delete(root, recursive: true); } catch { } }

    var payload = System.Text.Encoding.UTF8.GetBytes("oxide ferrite");
    var md5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(payload));
    ModManagerService.VerifyOxideFerrite(payload, md5);
    bool Refused(Action action) { try { action(); return false; } catch (InvalidDataException) { return true; } }
    Check(Refused(() => ModManagerService.VerifyOxideFerrite(payload, new string('0', 32)))
          && Refused(() => ModManagerService.VerifyOxideFerrite(payload, "")),
        "an Oxide Ferrite build without a matching checksum is refused");
    using var empty = new MemoryStream();
    using (var zip = new ZipArchive(empty, ZipArchiveMode.Create, leaveOpen: true)) zip.CreateEntry("preload/Carbon.Ferrite.dll");
    Check(Refused(() => ModManagerService.ValidateOxideFerriteArchive(empty.ToArray())),
        "an incomplete Ferrite archive is refused");
}

var firstPortSet = new ServerPortSet(28015, 28017, 28016, 28083);
var secondPortSet = ServerPortAllocator.FindAvailable(
    firstPortSet, [firstPortSet]);
Check(secondPortSet == new ServerPortSet(28018, 28020, 28019, 28086),
    "new servers receive a complete non-conflicting Game/Query/WebRCON/Rust+ port set");
Check(ServerPortAllocator.Validate(
        new ServerPortSet(29015, 29017, 29016, 29083), [firstPortSet]).Count == 0
      && ServerPortAllocator.Validate(
        new ServerPortSet(28015, 29017, 29016, 29083), [firstPortSet]).Count > 0,
    "manual port editing accepts unique sets and rejects ports reserved by another profile");
var profilePortErrors = ServerPortAllocator.ValidateProfiles([
    ("server-a", "Server A", firstPortSet),
    ("server-b", "Server B", new ServerPortSet(28015, 28117, 28116, 28183)),
]);
Check(profilePortErrors.Any(error => error.Contains("Port 28015", StringComparison.Ordinal)),
    "profile-wide validation rejects a port collision before autosave");
var allocatedPortSets = new List<ServerPortSet>();
for (var index = 0; index < 4; index++)
{
    var allocated = ServerPortAllocator.FindAvailable(firstPortSet, allocatedPortSets);
    if (allocated.HasValue) allocatedPortSets.Add(allocated.Value);
}
Check(allocatedPortSets.Count == 4
      && ServerPortAllocator.ValidateProfiles(allocatedPortSets.Select((ports, index) =>
          ($"server-{index}", $"Server {index + 1}", ports))).Count == 0,
    "multi-server allocation matrix produces independent four-port profiles");

var normalStderr = ConsoleOutputParser.Parse("Server startup complete", fromStandardError: true);
var exceptionLine = ConsoleOutputParser.Parse(
    "NullReferenceException: object reference not set", fromStandardError: false);
var stackLine = ConsoleOutputParser.Parse(
    "   at Oxide.Plugins.Test.Run()", fromStandardError: false, ConsoleMessageType.Error);
var rogueLine = ConsoleOutputParser.Parse(
    "\u001b[31m[RogueRust] readiness probe failed\u001b[0m", fromStandardError: false);
Check(normalStderr?.Type == ConsoleMessageType.Info
      && normalStderr.Source == "Rust stderr"
      && exceptionLine?.Type == ConsoleMessageType.Error
      && stackLine?.Type == ConsoleMessageType.Error
      && rogueLine?.Source == "RogueRust"
      && rogueLine.Text == "[RogueRust] readiness probe failed",
    "console parsing preserves stream source, stack severity, and strips ANSI output");
var unsafeUiText = "safe\uD800text\uDC00\0tail";
var sanitizedUiText = UiTextSanitizer.Normalize(unsafeUiText);
Check(!sanitizedUiText.Any(char.IsSurrogate)
      && !sanitizedUiText.Contains('\0')
      && sanitizedUiText.Contains("safe\uFFFDtext\uFFFD", StringComparison.Ordinal),
    "UI text sanitizer replaces unpaired UTF-16 surrogates and control characters");
var oversizedConsole = ConsoleOutputParser.Parse(
    new string('x', UiTextSanitizer.MaxConsoleTextLength * 3), fromStandardError: false);
Check(oversizedConsole != null
      && oversizedConsole.Text.Length <= UiTextSanitizer.MaxConsoleTextLength
      && oversizedConsole.Text.EndsWith("[truncated by HPRM]", StringComparison.Ordinal),
    "console rendering is bounded before oversized plugin output reaches WPF");
foreach (var keepOnline in new[] { false, true })
{
    server.KeepOnline = keepOnline;
    server.AutoStart = false;
    Check(!ServerStartupPolicy.ShouldStartOnManagerLaunch(server, reattached: false),
        $"AutoStart off never launches a stopped profile (Always-on: {keepOnline})");
    server.AutoStart = true;
    Check(ServerStartupPolicy.ShouldStartOnManagerLaunch(server, reattached: false)
          && !ServerStartupPolicy.ShouldStartOnManagerLaunch(server, reattached: true),
        $"AutoStart launches only profiles not already reattached (Always-on: {keepOnline})");
}
server.AutoStart = false;
server.KeepOnline = true;

var lifecycleServer = new GameServer
{
    Id = Guid.NewGuid().ToString(),
    KeepOnline = true,
    AutoRestart = true,
    DesiredState = ServerDesiredState.Unspecified,
    LifecyclePhase = ServerLifecyclePhase.Unknown,
};
ServerLifecycleRules.InitializeAfterLoad(lifecycleServer, reattached: false);
Check(lifecycleServer.DesiredState == ServerDesiredState.Stopped
      && lifecycleServer.LifecyclePhase == ServerLifecyclePhase.StoppedByOperator
      && !ServerLifecycleRules.CanRecover(lifecycleServer),
    "unattached profiles migrate to durable stopped intent and cannot recover implicitly");

lifecycleServer.DesiredState = ServerDesiredState.Running;
lifecycleServer.LifecyclePhase = ServerLifecyclePhase.Online;
lifecycleServer.RunningPid = 0;
ServerLifecycleRules.InitializeAfterLoad(lifecycleServer, reattached: false);
Check(lifecycleServer.DesiredState == ServerDesiredState.Running
      && lifecycleServer.LifecyclePhase == ServerLifecyclePhase.Recovering
      && ServerLifecycleRules.CanRecover(lifecycleServer),
    "persisted running intent survives a stale process identity and resumes recovery");

lifecycleServer.RunningPid = 1234;
ServerLifecycleRules.InitializeAfterLoad(lifecycleServer, reattached: true);
Check(lifecycleServer.DesiredState == ServerDesiredState.Running
      && lifecycleServer.LifecyclePhase == ServerLifecyclePhase.Online
      && ServerLifecycleRules.CanRecover(lifecycleServer),
    "verified process reattachment establishes desired running state");

lifecycleServer.LifecycleGeneration = 7;
Check(ServerLifecycleRules.IsCurrent(lifecycleServer, 7)
      && !ServerLifecycleRules.IsCurrent(lifecycleServer, 6),
    "lifecycle generations reject callbacks from superseded operations");
lifecycleServer.DesiredState = ServerDesiredState.Stopped;
Check(!ServerLifecycleRules.CanRecover(lifecycleServer),
    "manual stopped intent overrides Always-on and Auto-restart");

Check(ServerLifecycleRules.DefaultDeadline(lifecycleServer, ServerLifecyclePhase.Stopping)
          >= TimeSpan.FromSeconds(lifecycleServer.GracefulStopTimeoutSeconds)
      && ServerLifecycleRules.StatusForPhase(ServerLifecyclePhase.Faulted)
          == LifecycleOperationStatus.Failed
      && ServerLifecycleRules.StatusForPhase(ServerLifecyclePhase.RconReady)
          == LifecycleOperationStatus.Succeeded,
    "lifecycle operation deadlines and terminal results are deterministic");
var firstRconDelay = RconReconnectPolicy.GetDelay(1, 1.0);
var lateRconDelay = RconReconnectPolicy.GetDelay(20, 1.2);
Check(firstRconDelay == TimeSpan.FromSeconds(5)
      && lateRconDelay <= TimeSpan.FromSeconds(54),
    "WebRCON reconnect backoff starts promptly and remains bounded with jitter");
var diagnosticText = "password=rust-secret token:api-secret "
    + "https://discord.com/api/webhooks/123/secret "
    + "ws://127.0.0.1:28016/rcon-secret dpapi:YWJjZA==";
var redactedDiagnosticText = SupportBundleService.Redact(diagnosticText);
Check(!redactedDiagnosticText.Contains("rust-secret", StringComparison.Ordinal)
      && !redactedDiagnosticText.Contains("api-secret", StringComparison.Ordinal)
      && !redactedDiagnosticText.Contains("/123/secret", StringComparison.Ordinal)
      && !redactedDiagnosticText.Contains("rcon-secret", StringComparison.Ordinal)
      && !redactedDiagnosticText.Contains("YWJjZA", StringComparison.Ordinal),
    "support bundle redacts passwords, tokens, webhooks, WebRCON credentials, and DPAPI values");

var signalServer = new GameServer { DisplayName = "Signal Test" };
var signalInstance = new ServerInstance(signalServer);
signalInstance.MarkProcessObserved();
signalInstance.TryMarkReady("Rust startup log");
signalInstance.TryMarkReady("WebRCON connected");
signalInstance.MarkPlayerSample();
Check(signalInstance.ProcessObservedUtc.HasValue
      && signalInstance.RustReadyUtc.HasValue
      && signalInstance.RconReadyUtc.HasValue
      && signalInstance.LastPlayerSampleUtc.HasValue,
    "process, Rust, WebRCON, and player freshness signals are tracked independently");
signalInstance.MarkRustLogActive();
Check(signalInstance.IsRustLogActive,
    "Oxide live logfile activation is tracked independently from process readiness");
Check(ServerManagerService.ShouldUseRustLiveLog(carbonInstalled: false)
      && !ServerManagerService.ShouldUseRustLiveLog(carbonInstalled: true),
    "Vanilla and Oxide use live logfile capture while Carbon retains process capture");

Check(signalInstance.TryAcceptConsoleLine("Oxide mirrored output", "stdout")
      && !signalInstance.TryAcceptConsoleLine("Oxide mirrored output", "stderr")
      && signalInstance.TryAcceptConsoleLine("Oxide mirrored output", "stdout")
      && signalInstance.TryAcceptConsoleLine("Legitimate repeated output", "stdout")
      && signalInstance.TryAcceptConsoleLine("Legitimate repeated output", "stdout"),
    "console output suppresses cross-transport mirrors without hiding same-stream repeats");

Check(WindowsStartupTaskService.BuildTaskAction(@"C:\Program Files\HighPop\HighPop.exe")
          == "\"C:\\Program Files\\HighPop\\HighPop.exe\" --background",
    "Windows logon task safely quotes the executable and starts in background mode");

var scheduleReference = new DateTime(2026, 7, 24, 15, 30, 0);
var onceSchedule = new ScheduledTask
{
    Frequency = ScheduleFrequency.Once,
    TimeOfDay = new TimeSpan(16, 0, 0),
};
var dailySchedule = new ScheduledTask
{
    Frequency = ScheduleFrequency.Daily,
    TimeOfDay = new TimeSpan(4, 0, 0),
};
var weeklySchedule = new ScheduledTask
{
    Frequency = ScheduleFrequency.Weekly,
    DayOfWeek = DayOfWeek.Monday,
    TimeOfDay = new TimeSpan(4, 0, 0),
};
var intervalSchedule = new ScheduledTask
{
    Frequency = ScheduleFrequency.Interval,
    IntervalMinutes = 30,
};
Check(ScheduledTaskService.ComputeNextRun(onceSchedule, scheduleReference)
          == new DateTime(2026, 7, 24, 16, 0, 0)
      && ScheduledTaskService.ComputeNextRun(dailySchedule, scheduleReference)
          == new DateTime(2026, 7, 25, 4, 0, 0)
      && ScheduledTaskService.ComputeNextRun(weeklySchedule, scheduleReference)
          == new DateTime(2026, 7, 27, 4, 0, 0)
      && ScheduledTaskService.ComputeNextRun(intervalSchedule, scheduleReference)
          == new DateTime(2026, 7, 24, 16, 0, 0),
    "once, daily, weekly, and interval scheduler next-run calculations");

var argsLine = rust.BuildStartArguments(server);
Check(argsLine.Contains("+server.port 28015"), "start args include game port");
Check(argsLine.Contains("+rcon.port 28016"), "start args include WebRCON port");
Check(argsLine.Contains("+server.queryport 28017"), "start args include query port");
Check(argsLine.Contains("+app.port 28083"), "start args include Rust+ port");
Check(argsLine.Contains("+rcon.web 1"), "WebRCON enabled");
Check(rust.ValidateBeforeStart(server) == null, "valid Rust profile accepted");
Check(!argsLine.Contains("favoritesEndpoint"), "no favourites endpoint without a public join domain");
server.GameSpecificSettings["publicHostname"] = "https://Rust.RogueGaming.com.au/";
Check(rust.BuildStartArguments(server).Contains("+server.favoritesEndpoint \"rust.roguegaming.com.au\"")
      && rust.ValidateBeforeStart(server) == null,
    "public join domain launches Rust with server.favoritesEndpoint set to the A-record name");
server.GameSpecificSettings["publicHostname"] = "rust roguegaming";
Check(rust.ValidateBeforeStart(server) != null, "invalid public join domain is rejected before start");
server.GameSpecificSettings.Remove("publicHostname");

const string steamAppInfo =
    "\"branches\"\n" +
    "{\n" +
    "  \"public\"\n" +
    "  {\n" +
    "    \"buildid\" \"20481122\"\n" +
    "    \"timeupdated\" \"1780000000\"\n" +
    "  }\n" +
    "  \"staging\"\n" +
    "  {\n" +
    "    \"buildid\" \"20490001\"\n" +
    "  }\n" +
    "}\n";
Check(SteamCmdService.TryParseBranchBuildId(steamAppInfo, "public", out var publicBuild)
      && publicBuild == "20481122"
      && SteamCmdService.TryParseBranchBuildId(steamAppInfo, "staging", out var stagingBuild)
      && stagingBuild == "20490001",
    "SteamCMD branch build IDs are parsed before auto-update restart");
// Real Rust app info lists the name "public" under depots (no buildid) before the branches block.
Check(SteamCmdService.TryParseBranchBuildId(
          "\"depots\"\n{\n\t\"258551\"\n\t{\n\t\t\"manifests\"\n\t\t{\n\t\t\t\"public\"\n\t\t\t{\n\t\t\t\t\"gid\"\t\t\"516\"\n\t\t\t\t\"size\"\t\t\"49\"\n\t\t\t}\n\t\t}\n\t}\n" +
          "\t\"branches\"\n\t{\n\t\t\"public\"\n\t\t{\n\t\t\t\"buildid\"\t\t\"27241826\"\n\t\t}\n\t}\n}\n",
          "public", out var depotPublic) && depotPublic == "27241826",
    "the public branch build ID is found even when depots also contain a block named public");
Check(SteamCmdService.TryParseProgress(
          " Update state (0x61) downloading, progress: 42.75 (123 / 456)",
          out var downloadPercent, out var downloadDetail)
      && downloadPercent == 42
      && downloadDetail.Contains("Downloading Rust server files", StringComparison.Ordinal)
      && SteamCmdService.TryParseProgress(
          " Update state (0x81) verifying update, progress: 99.20", out var verifyPercent,
          out var verifyDetail)
      && verifyPercent == 99
      && verifyDetail.Contains("Verifying", StringComparison.Ordinal),
    "SteamCMD progress parser reports download and validation stages");

using (var currentProcess = Process.GetCurrentProcess())
{
    var processStartedUtc = currentProcess.StartTime.ToUniversalTime();
    var instance = new ServerInstance(server);
    instance.CaptureProcessIdentity(currentProcess);
    Check(instance.OwnedProcessId == currentProcess.Id
          && ServerManagerService.IsExpectedOwnedProcess(currentProcess, processStartedUtc)
          && !ServerManagerService.IsExpectedOwnedProcess(
              currentProcess, processStartedUtc.AddMinutes(-1)),
        "shutdown retains and validates the exact manager-started PID identity");
}

Check(ServerMaintenancePolicy.ClampGracefulStopTimeout(1) == 15
      && ServerMaintenancePolicy.ClampGracefulStopTimeout(120) == 120
      && ServerMaintenancePolicy.ClampGracefulStopTimeout(5000) == 600,
    "safe-stop deadlines remain within the supported 15–600 second range");
var fiveMinuteUpdateCountdown = ServerMaintenancePolicy.GetUpdateCountdownSeconds(5);
Check(fiveMinuteUpdateCountdown.SequenceEqual(new[] { 300, 180, 60, 30, 10 })
      && ServerMaintenancePolicy.FormatCountdown(60) == "1 minute"
      && ServerMaintenancePolicy.FormatCountdown(30) == "30 seconds",
    "safe-update countdown emits deterministic in-game warning checkpoints");

server.RconPassword = "short";
Check(rust.ValidateBeforeStart(server)?.Contains("12 characters") == true,
    "weak RCON password rejected");
server.RconPassword = "highpop-test-only-rcon-password";

var players = PlayerParserService.ParseRustPlayerList(
    "[{\"DisplayName\":\"Ferris\",\"SteamID\":76561198000000000,\"Ping\":42,\"ConnectedSeconds\":120}]");
Check(players.Count == 1 && players[0].Name == "Ferris" && players[0].Ping == 42,
    "Rust playerlist parser");
Check(PlayerParserService.TryParseRustPlayerList(
          "{\"message\":[{\"displayname\":\"Wrapped\",\"steamid\":\"76561198000000001\",\"ping\":25}]}",
          out var wrappedPlayers)
      && wrappedPlayers.Count == 1 && wrappedPlayers[0].Name == "Wrapped",
    "Rust playerlist parser accepts wrapped and case-insensitive WebRCON payloads");
Check(PlayerParserService.TryParseRustPlayerList(
          "global.playerlist\\r\\n[{\"Name\":\"Prefixed\",\"Steam64ID\":\"76561198000000002\",\"Latency\":31,\"Duration\":90.5}]",
          out var prefixedPlayers)
      && prefixedPlayers.Count == 1
      && prefixedPlayers[0].SteamId == "76561198000000002"
      && prefixedPlayers[0].ConnectedSeconds == 90,
    "Rust playerlist parser tolerates prefixed proxy payloads and compatible field aliases");
Check(PlayerParserService.TryParseRustPlayerList("[]", out var emptyPlayers)
      && emptyPlayers.Count == 0,
    "an empty Rust playerlist is treated as a successful online-player sample");
Check(rust.GetPlayersCommand() == "global.playerlist",
    "Rust online-player polling uses the fully-qualified playerlist command");

var testRoot = Path.Combine(Path.GetTempPath(), "highpop-smoke-" + Guid.NewGuid().ToString("N"));
try
{
    Directory.CreateDirectory(testRoot);

    var assetRepairRoot = Path.Combine(testRoot, "asset-repair");
    var restoredPresetCount = BundledAssetService.EnsurePresets(assetRepairRoot);
    var repairedPresetsDir = Path.Combine(assetRepairRoot, "assets", "presets");
    Check(restoredPresetCount == 2
          && Directory.GetFiles(repairedPresetsDir, "*.json").Length == 2
          && !Directory.GetFiles(repairedPresetsDir, "rust_vanilla_*.json").Any()
          && File.Exists(Path.Combine(assetRepairRoot, "assets", "data", "bundled-presets.json")),
        "embedded application presets restore into a missing assets folder without map-size population presets");

    var locallyEditedPreset = Path.Combine(repairedPresetsDir, "rust_vanilla.json");
    var locallyEditedJson = System.Text.Json.Nodes.JsonNode.Parse(
        await File.ReadAllTextAsync(locallyEditedPreset))!.AsObject();
    var locallyEditedValues = locallyEditedJson["Values"]!.AsObject();
    locallyEditedValues["server.maxplayers"] = "321";
    locallyEditedValues.Remove("server.pve");
    locallyEditedValues.Remove("server.radiation");
    await File.WriteAllTextAsync(locallyEditedPreset, locallyEditedJson.ToJsonString(
        new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    Check(BundledAssetService.EnsurePresets(assetRepairRoot) == 1,
        "embedded preset upgrade merges newly introduced values into an edited built-in preset");
    var mergedPreset = System.Text.Json.Nodes.JsonNode.Parse(
        await File.ReadAllTextAsync(locallyEditedPreset))!.AsObject()["Values"]!.AsObject();
    Check(mergedPreset["server.maxplayers"]?.GetValue<string>() == "321"
          && mergedPreset["server.pve"]?.GetValue<string>() == "false"
          && mergedPreset["server.radiation"]?.GetValue<string>() == "true",
        "preset upgrade preserves operator values while adding missing bundled values");

    // Retired built-ins (the old map-size population presets): an untouched deployed copy is
    // removed, an operator-edited copy is kept as a custom preset.
    var statePath = Path.Combine(assetRepairRoot, "assets", "data", "bundled-presets.json");
    var retiredUntouched = Path.Combine(repairedPresetsDir, "rust_vanilla_4500.json");
    var retiredEdited = Path.Combine(repairedPresetsDir, "rust_vanilla_5000.json");
    await File.WriteAllTextAsync(retiredUntouched, "{\"GameId\":\"rust\",\"Name\":\"Vanilla map 4500\"}");
    await File.WriteAllTextAsync(retiredEdited, "{\"GameId\":\"rust\",\"Name\":\"Vanilla map 5000\"}");
    var retiredState = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
        await File.ReadAllTextAsync(statePath))!;
    retiredState["rust_vanilla_4500.json"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(retiredUntouched)));
    retiredState["rust_vanilla_5000.json"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(retiredEdited)));
    await File.WriteAllTextAsync(statePath, System.Text.Json.JsonSerializer.Serialize(retiredState));
    await File.AppendAllTextAsync(retiredEdited, "\n");
    BundledAssetService.EnsurePresets(assetRepairRoot);
    Check(!File.Exists(retiredUntouched) && File.Exists(retiredEdited),
        "retired built-in presets are removed only while unmodified");
    File.Delete(retiredEdited);

    await File.AppendAllTextAsync(locallyEditedPreset, "\n// local operator edit");
    Check(BundledAssetService.EnsurePresets(assetRepairRoot) == 0
          && (await File.ReadAllTextAsync(locallyEditedPreset)).Contains("local operator edit"),
        "embedded preset repair preserves locally edited files");

    var missingPreset = Path.Combine(repairedPresetsDir, "rust_highpop.json");
    File.Delete(missingPreset);
    Check(BundledAssetService.EnsurePresets(assetRepairRoot) == 1 && File.Exists(missingPreset),
        "embedded preset repair restores a deleted built-in preset");

    Check(SelfUpdateService.TryGetSafeAssetRelativePath(
              "HPRM/assets/presets/rust_vanilla.json", out var safeAssetPath)
          && safeAssetPath.EndsWith(Path.Combine("presets", "rust_vanilla.json"))
          && !SelfUpdateService.TryGetSafeAssetRelativePath(
              "HPRM/assets/../Servers/escaped.json", out _)
          && !SelfUpdateService.TryGetSafeAssetRelativePath(
              "/HPRM/assets/presets/escaped.json", out _),
        "self-update asset staging accepts packaged assets and rejects traversal");

    Check(SelfUpdateService.IsTrustedUpdateUrl("https://github.com/RogueAssassin/HighPop-Rust-Manager/releases/download/v1.2.2/HighPop-v1.2.2-win-x64.zip")
          && !SelfUpdateService.IsTrustedUpdateUrl("http://github.com/x/y.zip")
          && !SelfUpdateService.IsTrustedUpdateUrl("https://github.com.evil.example/x/y.zip")
          && !SelfUpdateService.IsTrustedUpdateUrl("https://example.com/HighPop-v9.9.9-win-x64.zip")
          && !SelfUpdateService.IsTrustedUpdateUrl("not a url"),
        "the Windows updater only accepts github.com HTTPS release URLs");

    {
        static byte[] MakeTarGz(params (string Name, TarEntryType Type, string Content)[] entries)
        {
            using var raw = new MemoryStream();
            using (var gz = new GZipStream(raw, CompressionMode.Compress, leaveOpen: true))
            using (var tar = new TarWriter(gz, TarEntryFormat.Pax, leaveOpen: false))
            {
                foreach (var (name, type, content) in entries)
                {
                    var entry = new PaxTarEntry(type, name);
                    if (type == TarEntryType.SymbolicLink) entry.LinkName = content;
                    else if (type == TarEntryType.RegularFile) entry.DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content));
                    tar.WriteEntry(entry);
                }
            }
            return raw.ToArray();
        }

        bool Extracts(byte[] archive, string folder, out int count)
        {
            count = 0;
            try { count = LinuxSelfUpdateService.ExtractToStaging(archive, Path.Combine(testRoot, folder)); return true; }
            catch (InvalidDataException) { return false; }
        }

        var good = MakeTarGz(
            ("HPRM/", TarEntryType.Directory, ""),
            ("HPRM/HighPop.Desktop", TarEntryType.RegularFile, "bin"),
            ("HPRM/HighPop.Desktop.dll", TarEntryType.RegularFile, "dll"),
            ("HPRM/assets/presets/a.json", TarEntryType.RegularFile, "{}"),
            ("HPRM/../escaped.txt", TarEntryType.RegularFile, "x"),
            ("other/ignored.txt", TarEntryType.RegularFile, "x"));
        Check(Extracts(good, "linux-update-good", out var goodCount) && goodCount == 3
              && File.Exists(Path.Combine(testRoot, "linux-update-good", "assets", "presets", "a.json"))
              && !File.Exists(Path.Combine(testRoot, "escaped.txt"))
              && !File.Exists(Path.Combine(testRoot, "linux-update-good", "ignored.txt")),
            "linux self-update extracts HPRM files and ignores paths outside it");
        Check(!Extracts(MakeTarGz(("HPRM/HighPop.Desktop", TarEntryType.RegularFile, "bin"),
                  ("HPRM/link", TarEntryType.SymbolicLink, "/etc/passwd")), "linux-update-link", out _),
            "linux self-update refuses symbolic links");
        Check(!Extracts(MakeTarGz(("HPRM/readme.txt", TarEntryType.RegularFile, "x")), "linux-update-missing", out _),
            "linux self-update refuses an archive without the desktop app");
        Check(LinuxSelfUpdateService.TryGetSafeRelativePath("HPRM/a/b.dll", out var rel) && rel == "a/b.dll"
              && !LinuxSelfUpdateService.TryGetSafeRelativePath("HPRM/../x", out _)
              && !LinuxSelfUpdateService.TryGetSafeRelativePath("/HPRM/x", out _),
            "linux self-update path check accepts HPRM paths and rejects traversal");
    }

    var legacyServerRoot = Path.Combine(testRoot, "assets", "servers");
    var portableServerRoot = Path.Combine(testRoot, "Servers");
    var legacyServerPath = Path.Combine(legacyServerRoot, "server-one");
    Directory.CreateDirectory(legacyServerPath);
    File.WriteAllText(Path.Combine(legacyServerPath, "identity.txt"), "server-one");
    var layoutMigration = PortableLayoutService.MigrateServerRoot(
        legacyServerRoot, portableServerRoot);
    Check(layoutMigration.MovedEntries == 1
          && layoutMigration.Conflicts == 0
          && File.Exists(Path.Combine(portableServerRoot, "server-one", "identity.txt"))
          && PortableLayoutService.ResolveInstallPath(
              legacyServerPath, legacyServerRoot, portableServerRoot)
              == Path.Combine(portableServerRoot, "server-one"),
        "portable layout safely migrates assets/servers profiles into top-level Servers");

    var conflictingLegacyPath = Path.Combine(legacyServerRoot, "conflict");
    var conflictingPortablePath = Path.Combine(portableServerRoot, "conflict");
    Directory.CreateDirectory(conflictingLegacyPath);
    Directory.CreateDirectory(conflictingPortablePath);
    var conflictMigration = PortableLayoutService.MigrateServerRoot(
        legacyServerRoot, portableServerRoot);
    Check(conflictMigration.Conflicts == 1
          && Directory.Exists(conflictingLegacyPath)
          && PortableLayoutService.ResolveInstallPath(
              conflictingLegacyPath, legacyServerRoot, portableServerRoot)
              == conflictingLegacyPath,
        "portable layout preserves both installations and the legacy path on a name conflict");

    var legacySteamCmd = Path.Combine(testRoot, "legacy-data", "steamcmd");
    var sharedSteamCmd = Path.Combine(testRoot, "assets", "SteamCMD");
    Directory.CreateDirectory(legacySteamCmd);
    File.WriteAllText(Path.Combine(legacySteamCmd, "steamcmd.exe"), "test");
    var steamCmdMigration = PortableLayoutService.MigrateDirectoryContents(
        legacySteamCmd, sharedSteamCmd);
    Check(steamCmdMigration.MovedEntries == 1
          && File.Exists(Path.Combine(sharedSteamCmd, "steamcmd.exe"))
          && !Directory.Exists(legacySteamCmd),
        "portable layout migrates the shared SteamCMD install into assets/SteamCMD");

    var nestedGeneratedPath = Path.Combine(portableServerRoot, "rust", "OxideTest");
    Directory.CreateDirectory(nestedGeneratedPath);
    File.WriteAllText(Path.Combine(nestedGeneratedPath, "RustDedicated.exe"), "test");
    var flattenedGeneratedPath = PortableLayoutService.FlattenGeneratedGamePath(
        nestedGeneratedPath, portableServerRoot, "rust");
    Check(flattenedGeneratedPath == Path.Combine(portableServerRoot, "OxideTest")
          && File.Exists(Path.Combine(flattenedGeneratedPath, "RustDedicated.exe"))
          && !Directory.Exists(Path.Combine(portableServerRoot, "rust")),
        "generated Servers/rust/name paths flatten to Servers/name without data loss");

    server.InstallPath = Path.Combine(testRoot, "server");
    Directory.CreateDirectory(server.InstallPath);

    var serverLogRoot = RustPlugin.GetEffectiveLogDirectory(server);
    var oxideLogRoot = Path.Combine(server.InstallPath, "oxide", "logs");
    var carbonLogRoot = Path.Combine(server.InstallPath, "carbon", "logs");
    Directory.CreateDirectory(serverLogRoot);
    Directory.CreateDirectory(oxideLogRoot);
    Directory.CreateDirectory(carbonLogRoot);
    File.WriteAllText(Path.Combine(serverLogRoot, "RustDedicated.log"), "server generation one");
    File.WriteAllText(Path.Combine(oxideLogRoot, "oxide_2026-09-28.log"), "oxide generation one");
    File.WriteAllText(Path.Combine(carbonLogRoot, "carbon.log"), "carbon generation one");

    var logArchiveService = new ServerHygieneService(Path.Combine(testRoot, "assets", "logsbackup"));
    var firstLogArchive = logArchiveService.ArchiveLogsForStart(
        server, new DateTimeOffset(2026, 9, 28, 7, 0, 0, TimeSpan.FromHours(10)));
    var firstEntries = new List<string>();
    if (firstLogArchive.ArchivePath != null)
    {
        using var firstArchive = ZipFile.OpenRead(firstLogArchive.ArchivePath);
        firstEntries.AddRange(firstArchive.Entries.Select(entry => entry.FullName));
    }
    Check(firstLogArchive.Succeeded
          && firstLogArchive.ArchivedFiles == 3
          && firstLogArchive.DeleteFailures == 0
          && firstLogArchive.ArchivePath != null
          && firstEntries.Contains("server/RustDedicated.log")
          && firstEntries.Contains("oxide/oxide_2026-09-28.log")
          && firstEntries.Contains("carbon/carbon.log")
          && !File.Exists(Path.Combine(serverLogRoot, "RustDedicated.log"))
          && !File.Exists(Path.Combine(oxideLogRoot, "oxide_2026-09-28.log"))
          && !File.Exists(Path.Combine(carbonLogRoot, "carbon.log")),
        "server, Oxide, and Carbon logs archive transactionally before startup");

    File.WriteAllText(Path.Combine(serverLogRoot, "RustDedicated.log"), "server generation two");
    var secondLogArchive = logArchiveService.ArchiveLogsForStart(
        server, new DateTimeOffset(2026, 9, 28, 8, 0, 0, TimeSpan.FromHours(10)));
    File.WriteAllText(Path.Combine(serverLogRoot, "RustDedicated.log"), "server generation three");
    var thirdLogArchive = logArchiveService.ArchiveLogsForStart(
        server, new DateTimeOffset(2026, 9, 28, 9, 0, 0, TimeSpan.FromHours(10)));
    var retainedArchives = thirdLogArchive.ArchivePath == null
        ? []
        : Directory.GetFiles(Path.GetDirectoryName(thirdLogArchive.ArchivePath)!, "*.zip");
    Check(secondLogArchive.Succeeded
          && thirdLogArchive.Succeeded
          && retainedArchives.Length == ServerHygieneService.RetainedLogArchives
          && firstLogArchive.ArchivePath != null
          && !File.Exists(firstLogArchive.ArchivePath)
          && secondLogArchive.ArchivePath != null
          && File.Exists(secondLogArchive.ArchivePath)
          && File.Exists(thirdLogArchive.ArchivePath!),
        "log archive retention keeps exactly the latest two server starts");

    var lockedLogPath = Path.Combine(serverLogRoot, "RustDedicated.log");
    File.WriteAllText(lockedLogPath, "must survive a failed archive");
    LogArchiveResult failedLogArchive;
    using (var lockedLog = new FileStream(lockedLogPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        failedLogArchive = logArchiveService.ArchiveLogsForStart(
            server, new DateTimeOffset(2026, 9, 28, 10, 0, 0, TimeSpan.FromHours(10)));
    }
    var archiveDirectory = thirdLogArchive.ArchivePath == null
        ? null
        : Path.GetDirectoryName(thirdLogArchive.ArchivePath);
    Check(!failedLogArchive.Succeeded
          && File.Exists(lockedLogPath)
          && archiveDirectory != null
          && Directory.GetFiles(archiveDirectory, "*.zip").Length
              == ServerHygieneService.RetainedLogArchives
          && !Directory.EnumerateFiles(archiveDirectory, "*.tmp").Any(),
        "a failed log archive never deletes the only diagnostic copy");

    // A runaway Carbon log: only its newest MaxArchivedBytesPerLog bytes may go into the archive.
    var runawayLogPath = Path.Combine(carbonLogRoot, "runaway.log");
    var runawayMarker = "newest runaway line"u8.ToArray();
    using (var runaway = new FileStream(runawayLogPath, FileMode.Create))
    {
        runaway.SetLength(ServerHygieneService.MaxArchivedBytesPerLog + 4096);
        runaway.Seek(-runawayMarker.Length, SeekOrigin.End);
        runaway.Write(runawayMarker);
    }
    var measured = ServerHygieneService.MeasureLogs(server);
    var runawayArchive = logArchiveService.ArchiveLogsForStart(
        server, new DateTimeOffset(2026, 9, 28, 11, 0, 0, TimeSpan.FromHours(10)));
    long runawayEntryLength = -1;
    var runawayEndsWithMarker = false;
    if (runawayArchive.ArchivePath != null)
    {
        using var zip = ZipFile.OpenRead(runawayArchive.ArchivePath);
        var entry = zip.GetEntry("carbon/runaway.last-64MB.log");
        if (entry != null)
        {
            runawayEntryLength = entry.Length;
            using var entryStream = entry.Open();
            using var copy = new MemoryStream();
            entryStream.CopyTo(copy);
            runawayEndsWithMarker = copy.ToArray().AsSpan().EndsWith(runawayMarker);
        }
    }
    Check(measured.LargestFile == Path.GetFullPath(runawayLogPath)
          && measured.TotalBytes > ServerHygieneService.MaxArchivedBytesPerLog
          && runawayArchive.Succeeded
          && runawayArchive.TruncatedFiles == 1
          && runawayEntryLength == ServerHygieneService.MaxArchivedBytesPerLog
          && runawayEndsWithMarker
          && !File.Exists(runawayLogPath),
        "a runaway log is archived as its newest 64 MB only and then removed");

    // ── Linux support: each Windows-only seam has a safe, correct Linux path ──
    {
        // Secrets: AES-GCM with a private key file (what EncryptionService uses on Linux).
        var keyDirectory = Path.Combine(testRoot, "linux-key");
        var keyFile = Path.Combine(keyDirectory, "secret.key");
        var linuxKey = EncryptionService.LoadOrCreateKey(keyFile);
        var linuxKeyAgain = EncryptionService.LoadOrCreateKey(keyFile);
        var sealedSecret = EncryptionService.EncryptWithKey("discord-token"u8.ToArray(), linuxKey);
        var flippedSecret = (byte[])sealedSecret.Clone();
        flippedSecret[^1] ^= 0xFF;
        bool ThrowsCrypto(Action action) { try { action(); return false; } catch (CryptographicException) { return true; } }
        var shortKeyFile = Path.Combine(keyDirectory, "short.key");
        File.WriteAllBytes(shortKeyFile, new byte[5]);
        var shortKeyRefused = false;
        try { EncryptionService.LoadOrCreateKey(shortKeyFile); } catch (InvalidDataException) { shortKeyRefused = true; }
        Check(linuxKey.Length == 32 && linuxKey.SequenceEqual(linuxKeyAgain)
              && System.Text.Encoding.UTF8.GetString(EncryptionService.DecryptWithKey(sealedSecret, linuxKey)) == "discord-token"
              && ThrowsCrypto(() => EncryptionService.DecryptWithKey(flippedSecret, linuxKey))
              && ThrowsCrypto(() => EncryptionService.DecryptWithKey(sealedSecret, RandomNumberGenerator.GetBytes(32)))
              && shortKeyRefused
              && File.ReadAllBytes(shortKeyFile).Length == 5,
            "Linux secrets use a random 256-bit key file with authenticated encryption; wrong or short keys are refused");
        Check(EncryptionService.Decrypt(EncryptionService.Encrypt("round-trip")) == "round-trip"
              && EncryptionService.Decrypt("lnx1:" + Convert.ToBase64String(sealedSecret)) == string.Empty
              && EncryptionService.Decrypt("not-base64-or-dpapi") == string.Empty,
            "secrets round-trip on this OS and a value from the other OS reads as empty instead of crashing");

        // CPU, memory and network come from /proc on Linux.
        var cpuParsed = SystemMetricsService.TryParseProcStatCpu("cpu  4705 150 1120 16250 520 0 17 0 0 0", out var cpuIdle, out var cpuTotal);
        var memParsed = SystemMetricsService.TryParseMemInfo(
            "MemTotal:       16318360 kB\nMemFree:         1000000 kB\nMemAvailable:   10318360 kB\n", out var memTotalMb, out var memUsedMb);
        Check(cpuParsed && cpuIdle == 16770 && cpuTotal == 22762
              && Math.Abs(SystemMetricsService.ComputeCpuPercent(16770, 22762, 16870, 22962) - 50f) < 0.01f
              && SystemMetricsService.ComputeCpuPercent(5, 5, 5, 5) == 0f
              && !SystemMetricsService.TryParseProcStatCpu("cpu0 1 2 3 4 5", out _, out _)
              && memParsed && memTotalMb == 15935 && memUsedMb == 5859
              && !SystemMetricsService.TryParseMemInfo("garbage", out _, out _),
            "Linux CPU and memory are read from /proc/stat and /proc/meminfo");
        const string procNetTcp =
            "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode\n" +
            "   0: 00000000:6D60 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 55555 1 0000000000000000 100 0 0 10 0\n" +
            "   1: 0100007F:E3A2 0100007F:6D60 01 00000000:00000000 00:00000000 00000000  1000        0 66666 1 0000000000000000 20 4 30 10 -1\n";
        var tcpRows = ProcessNetworkTracker.ParseProcNetTcp(procNetTcp);
        Check(tcpRows.Count == 2
              && tcpRows[0].State == 0x0A && tcpRows[0].LocalPort == 28000 && tcpRows[0].Inode == 55555
              && tcpRows[1].State == 1 && tcpRows[1].Inode == 66666
              && ProcessNetworkTracker.ParseProcNetTcp("not a table").Count == 0,
            "Linux TCP connections and listening ports are parsed from /proc/net/tcp");

        // SteamCMD ships as a tar.gz on Linux.
        var steamSource = Path.Combine(testRoot, "steamcmd-src");
        var steamTarget = Path.Combine(testRoot, "steamcmd-out");
        Directory.CreateDirectory(Path.Combine(steamSource, "linux32"));
        File.WriteAllText(Path.Combine(steamSource, "steamcmd.sh"), "#!/bin/bash\n");
        File.WriteAllText(Path.Combine(steamSource, "linux32", "steamcmd"), "binary");
        var steamTar = Path.Combine(testRoot, "steamcmd_linux.tar.gz");
        using (var tarFile = File.Create(steamTar))
        using (var tarGzip = new GZipStream(tarFile, CompressionLevel.Fastest))
            System.Formats.Tar.TarFile.CreateFromDirectory(steamSource, tarGzip, includeBaseDirectory: false);
        SteamCmdService.ExtractSteamCmdArchive(steamTar, steamTarget);
        Check(File.Exists(Path.Combine(steamTarget, "steamcmd.sh"))
              && File.Exists(Path.Combine(steamTarget, "linux32", "steamcmd"))
              && HostPlatform.SteamCmdArchiveName == (OperatingSystem.IsWindows() ? "steamcmd.zip" : "steamcmd_linux.tar.gz"),
            "the SteamCMD Linux tar.gz archive extracts");

        // Launch, firewall and framework downloads.
        var launchInfo = new ProcessStartInfo("RustDedicated");
        ServerManagerService.ConfigureLinuxLaunch(launchInfo, Path.Combine("srv", "rust"));
        var firewallAdvice = FirewallService.LinuxFirewallAdvice(server);
        var linuxOxideRelease =
            $$"""{"name":"2.0.7900","assets":[{"name":"Oxide.Rust-linux.zip","browser_download_url":"https://github.com/OxideMod/Oxide.Rust/releases/download/2.0.7900/Oxide.Rust-linux.zip","digest":"sha256:{{new string('a', 64)}}","size":10}]}""";
        var linuxOxide = ModManagerService.ParseLatestReleaseAsset(linuxOxideRelease, "OxideMod/Oxide.Rust", ModManagerService.OxideLinuxAsset);
        Check(launchInfo.Environment["LD_LIBRARY_PATH"]!.StartsWith(Path.Combine("srv", "rust", "RustDedicated_Data", "Plugins", "x86_64"), StringComparison.Ordinal)
              && firewallAdvice.Contains("28015/udp") && firewallAdvice.Contains("28016/tcp") && firewallAdvice.Contains("ufw allow")
              && linuxOxide.Name == "Oxide.Rust-linux.zip" && linuxOxide.Sha256 == new string('a', 64)
              && GameRegistry.Get("rust")!.Executable == HostPlatform.RustExecutableName,
            "Linux start sets the native library path, firewall advice lists the ports, and the Oxide Linux asset is verified");
    }

    var oxideManaged = Path.Combine(server.InstallPath, "RustDedicated_Data", "Managed");
    Directory.CreateDirectory(oxideManaged);
    File.Copy(Environment.ProcessPath!, Path.Combine(oxideManaged, "Oxide.Core.dll"));
    var oxideTargets = ModManagerService.GetRogueRustInstallTargets(server.InstallPath);
    Check(oxideTargets.Count == 1
          && oxideTargets[0].Framework == "Oxide/uMod"
          && oxideTargets[0].Directory == oxideManaged,
        "RogueRust targets Oxide's managed directory");
    var oxidePaths = ModManagerService.GetActiveFrameworkPaths(server.InstallPath);
    var missingCarbonPlugins = Path.Combine(server.InstallPath, "carbon", "plugins");
    Check(oxidePaths?.Framework == "Oxide / uMod"
          && oxidePaths.PluginDirectory == Path.Combine(server.InstallPath, "oxide", "plugins")
          && !ModManagerService.OpenExistingFolder(missingCarbonPlugins)
          && !Directory.Exists(missingCarbonPlugins),
        "framework folder shortcuts select Oxide and never create a missing Carbon folder");
    var carbonManaged = Path.Combine(server.InstallPath, "carbon", "managed");
    Directory.CreateDirectory(carbonManaged);
    File.Copy(Environment.ProcessPath!, Path.Combine(carbonManaged, "Carbon.Common.dll"));
    var dualTargets = ModManagerService.GetRogueRustInstallTargets(server.InstallPath);
    Check(dualTargets.Count == 2
          && dualTargets.Any(target => target.Framework == "Carbon"
              && target.Directory == Path.Combine(server.InstallPath, "carbon", "extensions")),
        "RogueRust targets Carbon extensions and handles dual-framework detection");
    Check(ModManagerService.GetActiveFrameworkPaths(server.InstallPath) == null,
        "framework folder shortcuts refuse an ambiguous dual-framework installation");

    var staleCarbonRoot = Path.Combine(testRoot, "stale-carbon");
    Directory.CreateDirectory(Path.Combine(staleCarbonRoot, "carbon"));
    Check(!ModManagerService.IsCarbonInstalled(staleCarbonRoot),
        "an empty or stale carbon directory is not treated as an active framework");
    Check(ModManagerService.NormalizeRogueRustChannel(null) == "Stable"
          && ModManagerService.NormalizeRogueRustChannel("testing") == "Testing"
          && ModManagerService.GetRogueRustManifestUrl("Stable").EndsWith("update-manifest.json")
          && ModManagerService.GetRogueRustManifestUrl("Testing").EndsWith("update-manifest-testing.json"),
        "RogueRust channel selection is stable by default and resolves separate verified manifests");

    var rogueRustBytes = "verified RogueRust test payload"u8.ToArray();
    var rogueRustHash = Convert.ToHexString(SHA256.HashData(rogueRustBytes));
    var originalDlls = dualTargets.ToDictionary(
        target => target.Framework,
        target => System.Text.Encoding.UTF8.GetBytes("original " + target.Framework));
    foreach (var target in dualTargets)
    {
        Directory.CreateDirectory(target.Directory);
        await File.WriteAllBytesAsync(target.DllPath, originalDlls[target.Framework]);
    }

    await ModManagerService.InstallVerifiedRogueRustFilesAsync(
        dualTargets, rogueRustBytes, rogueRustHash);
    Check(dualTargets.All(target => File.ReadAllBytes(target.DllPath).SequenceEqual(rogueRustBytes)),
        "verified RogueRust payload is installed for every detected framework");
    Check(dualTargets.All(target => Directory.GetFiles(
            target.Directory, "Oxide.Ext.RogueRust.dll.bak-*").Any(path =>
                File.ReadAllBytes(path).SequenceEqual(originalDlls[target.Framework]))),
        "RogueRust replacement retains exact rollback copies for every target");

    var checksumRejected = false;
    try
    {
        await ModManagerService.InstallVerifiedRogueRustFilesAsync(
            dualTargets, "tampered"u8.ToArray(), rogueRustHash);
    }
    catch (InvalidDataException) { checksumRejected = true; }
    Check(checksumRejected
          && dualTargets.All(target => File.ReadAllBytes(target.DllPath).SequenceEqual(rogueRustBytes)),
        "RogueRust checksum failure leaves every installed target unchanged");

    foreach (var target in dualTargets)
        await File.WriteAllBytesAsync(target.DllPath, originalDlls[target.Framework]);
    var rollbackReported = false;
    try
    {
        await ModManagerService.InstallVerifiedRogueRustFilesAsync(
            dualTargets, rogueRustBytes, rogueRustHash,
            beforeReplaceForTest: index =>
            {
                if (index == 1) throw new IOException("Injected second-target failure");
            });
    }
    catch (InvalidOperationException ex)
    {
        rollbackReported = ex.Message.Contains("restored", StringComparison.OrdinalIgnoreCase);
    }
    Check(rollbackReported
          && dualTargets.All(target => File.ReadAllBytes(target.DllPath)
              .SequenceEqual(originalDlls[target.Framework]))
          && !dualTargets.SelectMany(target => Directory.GetFiles(
                  target.Directory, "*.highpop-*.tmp"))
              .Any(),
        "a failed dual-framework install restores every target and removes staged files");

    server.RustServerVariables =
    [
        new RustServerVariable
        {
            Enabled = true,
            Name = "bear.population",
            Value = "2",
            Description = "Smoke test",
        },
        new RustServerVariable
        {
            Enabled = false,
            Name = "wolf.population",
            Value = "4",
            Description = "Disabled smoke test",
        },
    ];
    var serverConfigPath = RustPlugin.GetServerConfigPath(server);
    var serverAutoPath = RustPlugin.GetLegacyServerAutoPath(server);
    Directory.CreateDirectory(Path.GetDirectoryName(serverConfigPath)!);
    const string originalServerConfig =
        "# Owner comment is preserved\n" +
        "server.hostname \"Preserved\"\n" +
        "bear.population \"3\"\n" +
        "boar.population \"7\"\n";
    const string originalServerAuto =
        "server.writecfg \"true\"\n\n" +
        "// HighPop managed variables — begin\n" +
        "bear.population \"9\"\n" +
        "wolf.population \"4\"\n" +
        "// HighPop managed variables — end\n";
    await File.WriteAllTextAsync(serverConfigPath, originalServerConfig);
    await File.WriteAllTextAsync(serverAutoPath, originalServerAuto);

    var loadedVariables = RustPlugin.LoadServerConfigVariables(server);
    var loadedBear = server.RustServerVariables.First(v => v.Name == "bear.population");
    var loadedBoar = server.RustServerVariables.First(v => v.Name == "boar.population");
    Check(loadedVariables == 3
          && loadedBear is { Enabled: true, Value: "3" }
          && loadedBoar is { Enabled: true, Value: "7" },
        "server.cfg variables are loaded into the Rust workspace");

    server.RustServerVariables.Add(new RustServerVariable
    {
        Enabled = true,
        Name = "BEAR.POPULATION",
        Value = "999",
        Description = "Persisted duplicate",
    });
    await File.WriteAllTextAsync(serverConfigPath,
        originalServerConfig +
        "bear.population \"11\"\n" +
        "BEAR.POPULATION \"12\"\n");
    loadedVariables = RustPlugin.LoadServerConfigVariables(server);
    var bearRows = server.RustServerVariables
        .Where(v => v.Name.Equals("bear.population", StringComparison.OrdinalIgnoreCase))
        .ToList();
    Check(loadedVariables == 3
          && bearRows.Count == 1
          && bearRows[0] is { Enabled: true, Value: "12", LoadedConfigValue: "12" },
        "server.cfg reload collapses duplicate rows and uses the latest active assignment");

    bearRows[0].Value = "2";
    RustPlugin.WriteManagedServerConfig(server);
    var deduplicatedConfig = await File.ReadAllLinesAsync(serverConfigPath);
    Check(deduplicatedConfig.Count(line =>
              line.TrimStart().StartsWith("bear.population ", StringComparison.OrdinalIgnoreCase)) == 1
          && deduplicatedConfig.Any(line => line == "BEAR.POPULATION \"2\"")
          && deduplicatedConfig.Count(line => line.Contains("Duplicate removed by HighPop:",
              StringComparison.Ordinal)) == 2,
        "server.cfg save leaves one authoritative active assignment and comments older duplicates");

    // Restore the original fixture so the rollback/idempotence assertions below remain exact.
    await File.WriteAllTextAsync(serverConfigPath, originalServerConfig);
    await File.WriteAllTextAsync(serverAutoPath, originalServerAuto);
    RustPlugin.LoadServerConfigVariables(server);
    loadedBear = server.RustServerVariables.First(v =>
        v.Name.Equals("bear.population", StringComparison.OrdinalIgnoreCase));
    loadedBear.Value = "2";
    await rust.PreStartAsync(server);
    var serverConfig = await File.ReadAllTextAsync(serverConfigPath);
    var serverAuto = await File.ReadAllTextAsync(serverAutoPath);
    Check(serverConfig.Contains("# Owner comment is preserved")
          && serverConfig.Contains("server.hostname \"Preserved\"")
          && serverConfig.Contains("bear.population \"2\"")
          && serverConfig.Contains("boar.population \"7\"")
          && serverConfig.Contains("wolf.population \"4\""),
        "server.cfg preserves owner content, updates changed rows, and migrates legacy variables");
    Check(serverAuto.Contains("server.writecfg \"true\"")
          && !serverAuto.Contains("HighPop managed variables")
          && !serverAuto.Contains("wolf.population"),
        "legacy HighPop block is removed without replacing owner serverauto.cfg content");

    var configBackupDirectory = Path.Combine(Path.GetDirectoryName(serverConfigPath)!, ".highpop-backups");
    var initialBackups = Directory.GetFiles(configBackupDirectory, "server-*.cfg");
    Check(initialBackups.Any(path => File.ReadAllText(path) == originalServerConfig),
        "server.cfg rollback copy exactly matches the pre-change file");

    var firstWrite = serverConfig;
    var backupCountBeforeNoOp = initialBackups.Length;
    RustPlugin.WriteManagedServerConfig(server);
    Check(await File.ReadAllTextAsync(serverConfigPath) == firstWrite
          && Directory.GetFiles(configBackupDirectory, "server-*.cfg").Length
              == backupCountBeforeNoOp,
        "idempotent server.cfg synchronization does not create another rollback copy");

    for (var index = 0; index < 24; index++)
    {
        server.RustServerVariables.First(v => v.Name == "bear.population").Value = (index + 10).ToString();
        RustPlugin.WriteManagedServerConfig(server);
    }
    Check(Directory.GetFiles(configBackupDirectory, "server-*.cfg").Length == 20,
        "server.cfg rollback retention is capped at 20 copies");

    loadedBoar = server.RustServerVariables.First(v => v.Name == "boar.population");
    loadedBoar.Enabled = false;
    RustPlugin.WriteManagedServerConfig(server);
    var disabledLines = await File.ReadAllLinesAsync(serverConfigPath);
    Check(!disabledLines.Any(line =>
            line.TrimStart().StartsWith("boar.population ", StringComparison.OrdinalIgnoreCase)),
        "disabling a server.cfg variable removes its active assignment");

    server.RustServerVariables.Add(new RustServerVariable
    {
        Enabled = true,
        Name = "unsafe;quit",
        Value = "1",
    });
    Check(rust.ValidateBeforeStart(server)?.Contains("variable names") == true,
        "unsafe server.cfg variable names are rejected");
    server.RustServerVariables.RemoveAt(server.RustServerVariables.Count - 1);

    server.RustServerVariables.Add(new RustServerVariable
    {
        Enabled = true,
        Name = "BEAR.POPULATION",
        Value = "10",
    });
    Check(rust.ValidateBeforeStart(server)?.Contains("only once") == true,
        "duplicate server.cfg variable rows are rejected case-insensitively");
    server.RustServerVariables.RemoveAt(server.RustServerVariables.Count - 1);

    var customLogs = Path.Combine(testRoot, "custom-logs");
    server.LogDirectory = customLogs;
    await rust.PreStartAsync(server);
    var customLogArgs = rust.BuildStartArguments(server);
    Check(Directory.Exists(customLogs)
          && customLogArgs.Contains(Path.Combine(customLogs, "RustDedicated.log")),
        "custom Rust log directory is created and passed to RustDedicated");
    server.LogDirectory = string.Empty;

    var telemetryRoot = Path.Combine(testRoot, "telemetry");
    var telemetry = new RustTelemetryService(telemetryRoot);
    server.RustTelemetryEnabled = true;
    server.RustTelemetryRetentionDays = 14;
    server.RustTelemetryMaxMegabytes = 16;
    await telemetry.AppendAsync(
        server,
        "server.ready",
        "smoke",
        new Dictionary<string, string> { ["startupSeconds"] = "90" });
    var telemetryDirectory = telemetry.GetServerDirectory(server);
    var telemetryFile = Directory.GetFiles(telemetryDirectory, "*.jsonl").Single();
    var telemetryLine = await File.ReadAllTextAsync(telemetryFile);
    Check(telemetryLine.Contains("\"SchemaVersion\":\"highpop.rust.event/v1\"")
          && telemetryLine.Contains("\"Name\":\"server.ready\""),
        "versioned local Rust telemetry event schema");

    var expiredTelemetryFile = Path.Combine(telemetryDirectory, "2000-01-01.jsonl");
    await File.WriteAllTextAsync(expiredTelemetryFile, "{}");
    File.SetLastWriteTimeUtc(expiredTelemetryFile, DateTime.UtcNow.AddDays(-30));
    telemetry.Prune(server);
    Check(!File.Exists(expiredTelemetryFile),
        "local Rust telemetry retention removes expired event files");
    server.RustTelemetryEnabled = false;

    var oxidePlugins = Path.Combine(server.InstallPath, "oxide", "plugins");
    var carbonPlugins = Path.Combine(server.InstallPath, "carbon", "plugins");
    Directory.CreateDirectory(oxidePlugins);
    Directory.CreateDirectory(carbonPlugins);
    await File.WriteAllTextAsync(Path.Combine(oxidePlugins, "Kits.cs"), "// smoke");
    await File.WriteAllTextAsync(Path.Combine(oxidePlugins, "Inactive.cs.off"), "// smoke");
    await File.WriteAllTextAsync(Path.Combine(carbonPlugins, "Economics.dll"), "smoke");
    var plugins = ModManagerService.GetInstalledPlugins(server.InstallPath);
    Check(plugins.Count == 3
          && plugins.Any(p => p.Name == "Kits" && p.Framework == "Oxide" && p.IsEnabled)
          && plugins.Any(p => p.Name == "Inactive" && !p.IsEnabled)
          && ModManagerService.GetDetectedFramework(server.InstallPath).Contains("Carbon"),
        "Oxide/Carbon framework and plugin inventory");

    var oxideConfig = Path.Combine(server.InstallPath, "oxide", "config");
    var carbonConfig = Path.Combine(server.InstallPath, "carbon", "configs");
    Directory.CreateDirectory(oxideConfig);
    Directory.CreateDirectory(carbonConfig);
    await File.WriteAllTextAsync(Path.Combine(oxideConfig, "Kits.json"), "{}");
    await File.WriteAllTextAsync(Path.Combine(carbonConfig, "Economics.json"), "{}");
    var configFiles = new ConfigEditorService(new ConfigService()).FindConfigs(server, rust);
    Check(configFiles.Any(c => c.DisplayName == "Oxide plugin • Kits.json"
                               && c.ReloadCommand == "o.reload Kits")
          && configFiles.Any(c => c.DisplayName == "Carbon plugin • Economics.json"
                                  && c.ReloadCommand == "c.reload Economics"),
        "plugin config discovery and framework-specific reload commands");

    var banStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    var banBuilt = RustModerationCommands.TryBuildBan(
        "76561198000000000", "Ferris", "Cheating; quit", "1M7d5m", banStart,
        out var banCommand, out var banDuration, out var banExpiry, out _);
    Check(banBuilt
          && banCommand == "banid 76561198000000000 \"Ferris\" \"Cheating, quit\" 1M7d5m"
          && banDuration == "1M7d5m"
          && banExpiry == new DateTime(2026, 2, 8, 0, 5, 0, DateTimeKind.Utc),
        "validated native Rust timed-ban command");

    var invalidBan = RustModerationCommands.TryBuildBan(
        "not-a-steamid", "Ferris", "reason", "7d", banStart,
        out _, out _, out _, out _);
    Check(!invalidBan, "invalid SteamID rejected for timed ban");
    Check(RustModerationCommands.GrantWhitelist("76561198000000000")
              == "o.grant user 76561198000000000 whitelist.allow",
        "uMod whitelist grant command");

    var moderationDir = Path.Combine(testRoot, "moderation");
    var moderation = new RustModerationService(moderationDir);
    moderation.SetNote(server.Id, "76561198000000000", "Ferris", "Watch for ban evasion");
    moderation.SetWhitelisted(server.Id, "76561198000000000", "Ferris", allowed: true);
    moderation.RecordBan(server.Id, "76561198000000000", "Ferris", "Cheating",
        banDuration, banExpiry);
    var reloadedModeration = new RustModerationService(moderationDir)
        .GetRecord(server.Id, "76561198000000000");
    Check(reloadedModeration is
          {
              Notes: "Watch for ban evasion",
              Whitelisted: true,
              LastBanDuration: "1M7d5m",
          }, "portable moderation records persist");

    var presetService = new ConfigPresetService();
    var rustPresets = presetService.GetPresetsForGame("rust");
    Check(rustPresets.Count == 2
          && rustPresets.All(candidate => candidate.MapSize == null)
          && rustPresets.All(candidate => !candidate.Values.Keys.Any(key =>
              key.Contains("population", StringComparison.OrdinalIgnoreCase)
              || key.StartsWith("npc.vendor_", StringComparison.OrdinalIgnoreCase))),
        "bundled presets leave Rust's map-scaled populations at their defaults");

    var preset = new ConfigPreset
    {
        GameId = "rust",
        Name = "Smoke",
        ConfigFile = @"server\{identity}\cfg\server.cfg",
        Values = new() { ["server.maxplayers"] = "500" },
    };
    var presetIdentity = server.GameSpecificSettings.TryGetValue("identity", out var configuredPresetIdentity)
        ? configuredPresetIdentity
        : "highpop";
    var presetConfigPath = Path.Combine(server.InstallPath, "server", presetIdentity, "cfg", "server.cfg");
    Directory.CreateDirectory(Path.GetDirectoryName(presetConfigPath)!);
    await File.WriteAllLinesAsync(presetConfigPath,
        ["server.maxplayers 25", "server.maxplayers=50", "server.secure true"]);
    var applied = presetService.ApplyPreset(server, preset);
    var activeMaxPlayerLines = File.ReadAllLines(presetConfigPath)
        .Where(line => line.TrimStart().StartsWith("server.maxplayers", StringComparison.OrdinalIgnoreCase))
        .ToList();
    Check(applied != null && File.Exists(applied)
          && activeMaxPlayerLines.Count == 1
          && activeMaxPlayerLines[0].Contains("500", StringComparison.Ordinal),
        "preset applies one authoritative server.cfg assignment and comments duplicates");

    var vanillaPreset = rustPresets.SingleOrDefault(candidate => candidate.Name == "Vanilla community");
    if (vanillaPreset != null)
    {
        server.GameSpecificSettings["worldSize"] = "3500";
        presetService.ApplyPreset(server, vanillaPreset);
        Check(server.MaxPlayers == 150
              && server.GameSpecificSettings["worldSize"] == "3500"
              && server.GameSpecificSettings["saveInterval"] == "300",
            "presets synchronize launch settings and leave the configured world size alone");
        server.GameSpecificSettings["worldSize"] = "4500";
    }
    else Check(false, "Vanilla community preset is bundled");

    // server.cfg parsing: inline comments and doubled quotes never reach the variable fields.
    Check(RustPlugin.TryParseAssignment("bear.population \"2\"          # ~50", out var cfgName, out var cfgValue, out var cfgComment)
          && cfgName == "bear.population" && cfgValue == "2" && cfgComment == "~50"
          && RustPlugin.TryParseAssignment("polarbear.population \"\\\"1\\\"\"", out _, out var nestedValue, out _)
          && nestedValue == "1"
          && RustPlugin.TryParseAssignment("server.description \"Join #1 // best\"   // tail", out _, out var hashValue, out var slashComment)
          && hashValue == "Join #1 // best" && slashComment == "tail"
          && RustPlugin.TryParseAssignment("decay.scale 0.5 # half", out _, out var bareValue, out var bareComment)
          && bareValue == "0.5" && bareComment == "half"
          && RustPlugin.TryParseAssignment("server.tags monthly#vanilla", out _, out var tagValue, out _)
          && tagValue == "monthly#vanilla"
          && !RustPlugin.TryParseAssignment("# bear.population \"2\"", out _, out _, out _),
        "server.cfg parser strips inline comments and unwraps doubled quotes");

    var commentServer = new GameServer
    {
        GameId = "rust",
        InstallPath = Path.Combine(testRoot, "comment-cfg"),
        GameSpecificSettings = new() { ["identity"] = "commented" },
    };
    var commentCfg = RustPlugin.GetServerConfigPath(commentServer);
    Directory.CreateDirectory(Path.GetDirectoryName(commentCfg)!);
    await File.WriteAllTextAsync(commentCfg,
        "# header\nbear.population \"2\"          # ~50\npolarbear.population \"\\\"1\\\"\"\n");
    commentServer.RustServerVariables = RustServerVariable.CreateDefaults();
    commentServer.RustServerVariables.Add(new RustServerVariable
    {
        Name = "wolf.population", Value = "2", Description = "Target wolf population multiplier.",
    });
    RustPlugin.LoadServerConfigVariables(commentServer);
    Check(commentServer.RustServerVariables.First(v => v.Name == "bear.population").Value == "2"
          && commentServer.RustServerVariables.First(v => v.Name == "polarbear.population").Value == "1"
          && !commentServer.RustServerVariables.Any(v => v.Name == "wolf.population")
          && !RustServerVariable.CreateDefaults().Any(v => v.Name.Contains("population", StringComparison.OrdinalIgnoreCase)),
        "server.cfg load reads clean values and drops retired bear/wolf seed rows");
    RustPlugin.WriteManagedServerConfig(commentServer);
    var commentLines = await File.ReadAllLinesAsync(commentCfg);
    Check(commentLines.Contains("bear.population \"2\"")
          && commentLines.Contains("# ~50")
          && commentLines.Contains("polarbear.population \"1\"")
          && commentLines.Contains("# header")
          && !commentLines.Any(line => line.StartsWith("bear.population", StringComparison.Ordinal) && line.Contains('#')),
        "server.cfg save writes active lines without inline comments and keeps the comment above");

    var profileTransfer = new ServerProfileTransferService();
    var profilePath = Path.Combine(testRoot, "portable.hprm-server.json");
    server.RconPassword = "rcon-secret-value";
    server.ServerPassword = "join-secret-value";
    server.DiscordWebhookUrl = "https://discord.invalid/secret-value";
    server.RunningPid = 4242;
    server.DesiredState = ServerDesiredState.Running;
    profileTransfer.Export(server, profilePath);
    var exportedText = File.ReadAllText(profilePath);
    Check(!exportedText.Contains("rcon-secret-value", StringComparison.Ordinal)
          && !exportedText.Contains("join-secret-value", StringComparison.Ordinal)
          && !exportedText.Contains("secret-value", StringComparison.Ordinal),
        "portable server profile excludes credentials");
    var importedDocument = profileTransfer.Read(profilePath);
    var movedInstallPath = Path.Combine(testRoot, "moved-rust-server");
    var importedServer = profileTransfer.PrepareImport(importedDocument, movedInstallPath);
    Check(importedServer.Id != server.Id
          && importedServer.InstallPath == Path.GetFullPath(movedInstallPath)
          && importedServer.RunningPid == 0
          && importedServer.DesiredState == ServerDesiredState.Stopped
          && importedServer.RconPassword.Length == 0
          && importedServer.GameSpecificSettings["worldSize"] == "4500",
        "portable server profile relinks moved installs and resets runtime state");

    var traversalRejected = false;
    try
    {
        preset.ConfigFile = @"..\escaped.cfg";
        presetService.ApplyPreset(server, preset);
    }
    catch (InvalidDataException) { traversalRejected = true; }
    Check(traversalRejected, "preset path traversal rejected");

    // Saved profiles must not merge into the default server.cfg variables: that duplicated every
    // variable after a reload and made start validation refuse the server.
    {
        var varConfig = new ConfigService();
        var savedServersJson = File.Exists(varConfig.ServersFile) ? File.ReadAllText(varConfig.ServersFile) : null;
        try
        {
            var fresh = new GameServer { GameId = "rust", DisplayName = "Variables" };
            var defaultCount = fresh.RustServerVariables.Count;
            varConfig.SaveServers([fresh]);
            var reloaded = new ConfigService().LoadServers().Single();
            Check(reloaded.RustServerVariables.Count == defaultCount
                  && RustPlugin.ValidateServerVariables(reloaded) == null,
                "a saved profile reloads without duplicating its server.cfg variables");
            var doubled = new GameServer { GameId = "rust", DisplayName = "Doubled" };
            foreach (var copy in RustServerVariable.CreateDefaults()) doubled.RustServerVariables.Add(copy);
            File.WriteAllText(varConfig.ServersFile, Newtonsoft.Json.JsonConvert.SerializeObject(new[] { doubled }));
            var repaired = new ConfigService().LoadServers().Single();
            Check(repaired.RustServerVariables.Count == defaultCount
                  && RustPlugin.ValidateServerVariables(repaired) == null,
                "profiles saved with doubled server.cfg variables are repaired on load");
            var cloned = ServerProfileTransferService.CloneForTests(reloaded);
            Check(cloned.RustServerVariables.Count == defaultCount,
                "a cloned profile keeps its own server.cfg variables");
        }
        finally
        {
            if (savedServersJson != null) File.WriteAllText(varConfig.ServersFile, savedServersJson);
            else if (File.Exists(varConfig.ServersFile)) File.Delete(varConfig.ServersFile);
        }
    }

    // Invalid or duplicate server Ids are repaired on load and written back, so loading again
    // (and lifecycle saves that look servers up by Id) never multiplies the server list.
    {
        var idConfig = new ConfigService();
        var savedServersJson = File.Exists(idConfig.ServersFile) ? File.ReadAllText(idConfig.ServersFile) : null;
        try
        {
            var dupId = Guid.NewGuid().ToString();
            File.WriteAllText(idConfig.ServersFile,
                $$"""[{"Id":"not-a-guid","GameId":"rust","DisplayName":"A"},{"Id":"{{dupId}}","GameId":"rust","DisplayName":"B"},{"Id":"{{dupId}}","GameId":"rust","DisplayName":"C"}]""");
            var firstLoad = idConfig.LoadServers();
            foreach (var loaded in firstLoad) idConfig.PersistServerLifecycle(loaded);
            var secondLoad = new ConfigService().LoadServers();
            using var savedDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(idConfig.ServersFile));
            var savedIds = savedDoc.RootElement.EnumerateArray().Select(e => e.GetProperty("Id").GetString()).ToList();
            Check(firstLoad.Count == 3 && secondLoad.Count == 3 && savedIds.Count == 3,
                "repaired server ids do not duplicate servers across loads");
            Check(savedIds.Distinct().Count() == 3 && savedIds.All(id => Guid.TryParse(id, out _))
                    && secondLoad.Select(s => s.Id).OrderBy(id => id).SequenceEqual(firstLoad.Select(s => s.Id).OrderBy(id => id)),
                "repaired server ids are persisted");
        }
        finally
        {
            if (savedServersJson != null) File.WriteAllText(idConfig.ServersFile, savedServersJson);
            else File.Delete(idConfig.ServersFile);
        }
    }

    // An unreadable servers.json is copied aside and not replaced by the empty auto-save.
    {
        var brokenConfig = new ConfigService();
        var savedServersJson = File.Exists(brokenConfig.ServersFile) ? File.ReadAllText(brokenConfig.ServersFile) : null;
        var dataDir = Path.GetDirectoryName(brokenConfig.ServersFile)!;
        var copiesBefore = Directory.GetFiles(dataDir, "servers.json.unreadable-*").ToHashSet();
        try
        {
            const string broken = "[{\"Id\": \"truncated";
            File.WriteAllText(brokenConfig.ServersFile, broken);
            var loaded = brokenConfig.LoadServers();
            brokenConfig.SaveServers([]);
            var newCopies = Directory.GetFiles(dataDir, "servers.json.unreadable-*").Where(f => !copiesBefore.Contains(f)).ToList();
            Check(loaded.Count == 0 && File.ReadAllText(brokenConfig.ServersFile) == broken
                    && newCopies.Count == 1 && File.ReadAllText(newCopies[0]) == broken,
                "unreadable servers.json is preserved instead of overwritten");
            foreach (var copy in newCopies) File.Delete(copy);
        }
        finally
        {
            if (savedServersJson != null) File.WriteAllText(brokenConfig.ServersFile, savedServersJson);
            else File.Delete(brokenConfig.ServersFile);
        }
    }

    // Discord actions fail closed: no configured admin IDs means nobody may run them.
    {
        var bot = new DiscordBotService(new ConfigService());
        bot.AllowedUserIds = string.Empty;
        var emptyDenies = !bot.IsUserAllowed("123456789012345678");
        bot.AllowedUserIds = "111, 222";
        Check(emptyDenies && bot.IsUserAllowed("222") && !bot.IsUserAllowed("333") && !bot.IsUserAllowed(null),
            "Discord bot refuses actions when no admin user IDs are configured");
    }

    var config = new ConfigService { BackupPath = Path.Combine(testRoot, "backups") };
    var backups = new BackupService(config);
    var maliciousZip = Path.Combine(testRoot, "malicious.zip");
    using (var archive = ZipFile.Open(maliciousZip, ZipArchiveMode.Create))
    {
        var entry = archive.CreateEntry("../escaped.txt");
        await using var writer = new StreamWriter(entry.Open());
        await writer.WriteAsync("blocked");
    }

    var restoreRejected = false;
    try { await backups.RestoreBackupAsync(server, maliciousZip); }
    catch (InvalidDataException) { restoreRejected = true; }
    Check(restoreRejected && !File.Exists(Path.Combine(testRoot, "escaped.txt")),
        "backup ZIP traversal rejected");

    // Wipe: real files in a throwaway install folder, server stopped.
    using var wipeNetwork = new NetworkMonitorService();
    var wipeManager = new ServerManagerService(config, wipeNetwork, new RustTelemetryService(config),
        new ServerLifecycleCoordinator(config), new ServerHygieneService(config));
    var wipes = new WipeService(wipeManager, backups, new NotificationService(config));
    var wiped = new GameServer { Id = "wipe-test", DisplayName = "Wipe test", GameId = "rust", InstallPath = Path.Combine(testRoot, "wipe") };
    var saves = Path.Combine(wiped.InstallPath, "server", "highpop");
    foreach (var folder in new[] { "cfg", "logs", "oxide", "command_history", "serveremoji" })
        Directory.CreateDirectory(Path.Combine(saves, folder));
    File.WriteAllText(Path.Combine(saves, "command_history", "a.txt"), "x");
    string[] world = ["proceduralmap.4500.1.250.map", "MyIsland.250.sav", "MyIsland.250.sav.1", "sv.files.250.db",
        "clans.291.db", "clans.291.db-wal", "companion.id", "Log.EAC.txt", "player.deaths.5.db", "player.identities.5.db",
        "player.states.291.db", "player.tokens.db", "relationship.291.db", "sv.ugc_moderation.291.db",
        "proceduralmap.4500.1.291.navmesh", "proceduralmap.4500.1.291_occlusion.dat"];
    string[] playerFiles = ["player.blueprints.5.db", "player.blueprints.5.db-wal"];
    foreach (var name in world.Concat(playerFiles).Append(Path.Combine("cfg", "users.cfg")))
        File.WriteAllText(Path.Combine(saves, name), "x");
    bool Has(string name) => File.Exists(Path.Combine(saves, name));
    bool Kept() => Has(Path.Combine("cfg", "users.cfg")) && Directory.Exists(Path.Combine(saves, "logs"))
        && Directory.Exists(Path.Combine(saves, "oxide"))
        && !Directory.Exists(Path.Combine(saves, "command_history")) && !Directory.Exists(Path.Combine(saves, "serveremoji"));

    await wipes.WipeAsync(wiped, new WipeRequest(false, "777", "3500", 0, false), LifecycleInitiator.Operator);
    Check(!world.Any(Has) && playerFiles.All(Has) && Kept()
          && wiped.GameSpecificSettings["seed"] == "777" && wiped.GameSpecificSettings["worldSize"] == "3500"
          && backups.GetBackupsForServer(wiped).Any(),
        "map wipe backs up, keeps only cfg, logs, mods and blueprints, and sets the new map");
    await wipes.WipeAsync(wiped, new WipeRequest(true, WarnMinutes: 0, StartAfter: false), LifecycleInitiator.Operator);
    Check(!playerFiles.Any(Has) && Kept() && wiped.GameSpecificSettings["seed"] == "777",
        "full wipe also removes blueprints and keeps cfg and logs");
    Check(WipeService.Validate(new WipeRequest(false, "abc")) != null && WipeService.Validate(new WipeRequest(false, "", "99999")) != null,
        "wipe refuses a bad seed or world size");
}
finally
{
    try { Directory.Delete(testRoot, recursive: true); } catch { }
}

static async Task<bool> RconDisposeOnBlockedContextCompletesAsync()
{
    var port = GetFreeTcpPort();
    using var listener = new System.Net.HttpListener();
    listener.Prefixes.Add($"http://localhost:{port}/");
    try { listener.Start(); }
    catch (System.Net.HttpListenerException)
    {
        // Environment without http.sys rights: nothing to test, don't fail the suite.
        return true;
    }

    var serverTask = Task.Run(async () =>
    {
        try
        {
            var context = await listener.GetContextAsync();
            if (!context.Request.IsWebSocketRequest) { context.Response.Close(); return; }
            var ws = (await context.AcceptWebSocketAsync(null)).WebSocket;
            var buffer = new byte[1024];
            // Read until the client goes away; never reply to the close handshake promptly.
            while (ws.State == System.Net.WebSockets.WebSocketState.Open)
                await ws.ReceiveAsync(buffer, CancellationToken.None);
        }
        catch { }
    });

    var rcon = new RconService();
    var connected = await rcon.ConnectAsync("localhost", port, "smoke-test");
    if (!connected) { listener.Stop(); return true; }

    var completed = false;
    var uiThread = new Thread(() =>
    {
        // Install a context whose posted work is never executed (a blocked UI thread).
        SynchronizationContext.SetSynchronizationContext(new NeverPumpedSynchronizationContext());
        rcon.Dispose();
        completed = true;
    }) { IsBackground = true };
    uiThread.Start();
    var finished = uiThread.Join(TimeSpan.FromSeconds(10));
    listener.Stop();
    try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
    return finished && completed;
}

// Minimal Facepunch WebRCON stand-in: compares the raw request path with the password (as Rust
// does, without URL-decoding) and closes the socket when it differs, never answers `say` but
// broadcasts it as a Chat line (except "say blocked"), answers `slow` after 1.5 s and everything
// else immediately.
static async Task<(bool Skipped, bool WrongPasswordRejected, bool SayReturnedQuickly, bool ConcurrentRepliesCorrelated,
    bool SymbolPasswordAccepted, bool SayConfirmed, bool BlockedSayReported, bool ChatRelayed)>
    FakeRustRconScenarioAsync()
{
    const string password = "smoke!pass$+=*";
    var port = GetFreeTcpPort();
    using var listener = new System.Net.HttpListener();
    listener.Prefixes.Add($"http://localhost:{port}/");
    try { listener.Start(); }
    catch (System.Net.HttpListenerException) { return (true, false, false, false, false, false, false, false); }

    using var stop = new CancellationTokenSource();
    var serverTask = Task.Run(async () =>
    {
        while (!stop.IsCancellationRequested)
        {
            System.Net.HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch { return; }
            _ = Task.Run(async () =>
            {
                try
                {
                    if (!context.Request.IsWebSocketRequest) { context.Response.Close(); return; }
                    var ws = (await context.AcceptWebSocketAsync(null)).WebSocket;
                    if (context.Request.RawUrl?.TrimStart('/') != password)
                    {
                        await ws.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.PolicyViolation,
                            "bad password", CancellationToken.None);
                        return;
                    }
                    var sendLock = new SemaphoreSlim(1, 1);
                    var buffer = new byte[4096];
                    while (ws.State == System.Net.WebSockets.WebSocketState.Open)
                    {
                        var result = await ws.ReceiveAsync(buffer, CancellationToken.None);
                        if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) break;
                        using var doc = System.Text.Json.JsonDocument.Parse(buffer.AsMemory(0, result.Count));
                        var id = doc.RootElement.GetProperty("Identifier").GetInt32();
                        var message = doc.RootElement.GetProperty("Message").GetString() ?? string.Empty;
                        if (message.StartsWith("say", StringComparison.OrdinalIgnoreCase))
                        {
                            var said = message[3..].Trim().Trim('"');
                            if (said == "blocked") continue;
                            var chatLine = System.Text.Json.JsonSerializer.Serialize(new
                            {
                                Channel = 0, Message = said, UserId = "0", Username = "SERVER", Color = "#eee", Time = 1794168497,
                            });
                            var broadcast = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                                new { Identifier = -1, Message = chatLine, Type = "Chat" });
                            await sendLock.WaitAsync();
                            try
                            {
                                await ws.SendAsync(broadcast, System.Net.WebSockets.WebSocketMessageType.Text,
                                    true, CancellationToken.None);
                            }
                            finally { sendLock.Release(); }
                            continue;
                        }
                        _ = Task.Run(async () =>
                        {
                            if (message == "slow") await Task.Delay(1500);
                            var reply = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                                new { Identifier = id, Message = "reply:" + message, Type = "Generic" });
                            await sendLock.WaitAsync();
                            try
                            {
                                await ws.SendAsync(reply, System.Net.WebSockets.WebSocketMessageType.Text,
                                    true, CancellationToken.None);
                            }
                            catch { }
                            finally { sendLock.Release(); }
                        });
                    }
                }
                catch { }
            });
        }
    });

    try
    {
        await using var rejected = new RconService();
        var wrongPasswordRejected = !await rejected.ConnectAsync("localhost", port, "wrong-password");

        await using var rcon = new RconService();
        if (!await rcon.ConnectAsync("localhost", port, password))
            return (false, wrongPasswordRejected, false, false, false, false, false, false);

        var sayTimer = Stopwatch.StartNew();
        var sayResponse = await rcon.SendCommandAsync("say \"hello\"");
        var sayReturnedQuickly = sayResponse.Length == 0 && sayTimer.Elapsed < TimeSpan.FromSeconds(1);

        var slow = rcon.SendCommandAsync("slow");
        var fastTimer = Stopwatch.StartNew();
        var fast = await rcon.SendCommandAsync("fast");
        var fastElapsed = fastTimer.Elapsed;
        var slowReply = await slow;
        var correlated = fast == "reply:fast"
                         && slowReply == "reply:slow"
                         && fastElapsed < TimeSpan.FromSeconds(1);
        var chatSeen = new TaskCompletionSource<RconChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        rcon.ChatReceived += chat => chatSeen.TrySetResult(chat);
        var confirmed = await rcon.SayAsync("say Restart in 5 minutes", TimeSpan.FromSeconds(3));
        var blocked = await rcon.SayAsync("say blocked", TimeSpan.FromMilliseconds(500));
        var relayed = await Task.WhenAny(chatSeen.Task, Task.Delay(2000)) == chatSeen.Task
                      && chatSeen.Task.Result.IsServer;
        return (false, wrongPasswordRejected, sayReturnedQuickly, correlated,
            true, confirmed.Sent && confirmed.Delivered, blocked.Sent && !blocked.Delivered, relayed);
    }
    finally
    {
        stop.Cancel();
        listener.Stop();
        try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
    }
}

static int GetFreeTcpPort()
{
    var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    probe.Start();
    var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
    probe.Stop();
    return port;
}

{
    // The web console follows the log with a cursor that keeps moving after the buffer fills.
    var console = new ServerInstance(new GameServer());
    for (var i = 0; i < 700; i++) console.AddToLog(new ConsoleMessage { Text = $"line {i}" });
    var (held, cursor) = console.GetLogSince(0);
    console.AddToLog(new ConsoleMessage { Text = "after full" });
    var (newer, next) = console.GetLogSince(cursor);
    Check(held.Count == 500 && newer is [{ Text: "after full" }] && next > cursor
          && console.GetLogSince(next).Lines.Count == 0,
        "the web console keeps receiving lines after the buffer is full");
    Check(console.GetLogSince(long.MaxValue).Lines.Count == 500, "a cursor from the future starts over");
}
{
    // Web roles: what each may request, which player actions, and what is hidden from the log.
    bool May(UserRole role, string method, string path) => WebAccess.Allows(role, WebAccess.Required(method, path));
    Check(May(UserRole.Viewer, "GET", "/api/servers/a") && May(UserRole.Viewer, "GET", "/api/me")
          && !May(UserRole.Viewer, "GET", "/api/servers/a/log") && !May(UserRole.Viewer, "GET", "/api/servers/a/log/download")
          && !May(UserRole.Viewer, "GET", "/api/servers/a/lists") && !May(UserRole.Viewer, "POST", "/api/servers/a/player")
          && !May(UserRole.Viewer, "GET", "/api/servers/a/records") && !May(UserRole.Viewer, "POST", "/api/servers/a/records")
          && !May(UserRole.Moderator, "POST", "/api/servers/a/wipe")
          && May(UserRole.Moderator, "POST", "/api/servers/a/records") && May(UserRole.Viewer, "GET", "/api/servers/a/metrics"),
        "a viewer can watch but not read the console or manage players");
    Check(May(UserRole.Moderator, "GET", "/api/servers/a/log") && May(UserRole.Moderator, "POST", "/api/servers/a/player")
          && new[] { "stop", "cmd", "settings", "restore", "backup", "update" }.All(a =>
              !May(UserRole.Moderator, "POST", "/api/servers/a/" + a) && May(UserRole.Admin, "POST", "/api/servers/a/" + a))
          && !May(UserRole.Moderator, "PATCH", "/api/servers/a/notes"),
        "a moderator manages players but cannot control the server");
    Check(WebAccess.AllowsPlayerAction(UserRole.Moderator, "ban") && !WebAccess.AllowsPlayerAction(UserRole.Moderator, "give")
          && !WebAccess.AllowsPlayerAction(UserRole.Moderator, "owner") && !WebAccess.AllowsPlayerAction(UserRole.Viewer, "kick")
          && WebAccess.AllowsPlayerAction(UserRole.Admin, "give"),
        "moderator player actions exclude items and server roles");
    Check(WebAccess.HideAddresses("joined from ip 150.228.1.2:39862 with") == "joined from ip [address hidden] with",
        "player addresses are hidden from the console for non-administrators");
}
{
    // The Web API answers on this machine only unless network access is allowed.
    using var local = new WebApiService();
    var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); probe.Start();
    var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
    try
    {
        local.Start(port, "smoke-token");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var viaLocalhost = await http.GetAsync($"http://localhost:{port}/api/servers");
        var viaLoopback  = await http.GetAsync($"http://127.0.0.1:{port}/api/servers");
        Check(!local.BoundToAllInterfaces
              && viaLocalhost.StatusCode == System.Net.HttpStatusCode.Unauthorized
              && viaLoopback.StatusCode == System.Net.HttpStatusCode.Unauthorized,
            "Web API listens on this machine only by default and still enforces the token");
        var doubled = await http.PostAsync($"http://127.0.0.1:{port}//api/servers/smoke/stop", new StringContent(""));
        Console.WriteLine($"  doubled-slash request answered {(int)doubled.StatusCode}");
        Check(!doubled.IsSuccessStatusCode, "a doubled slash cannot skip sign-in");
        local.GetServers = () => [new HighPop.Models.GameServer { Id = "smoke" }];
        local.Query = (_, _) => Task.FromResult((true, "{\"Players\":1,\"MaxPlayers\":100,\"Framerate\":59,\"EntityCount\":128059}"));
        http.DefaultRequestHeaders.Authorization = new("Bearer", "smoke-token");
        var health = await http.GetStringAsync($"http://127.0.0.1:{port}/api/servers/smoke/health");
        Check(health.Contains("59") && health.Contains("128059"), "the Overview tab can read server FPS and entity count: " + health);

        var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var restarts = 0;
        var target = new HighPop.Models.GameServer { Id = "smoke", Status = HighPop.Models.ServerStatus.Running };
        local.GetServers = () => [target];
        local.SendCmd = (_, cmd) => { said.Enqueue(cmd); return Task.CompletedTask; };
        local.RestartServer = _ => { Interlocked.Increment(ref restarts); return Task.CompletedTask; };
        local.CountdownSecond = TimeSpan.FromMilliseconds(5);
        var url = $"http://127.0.0.1:{port}/api/servers/smoke/";
        await http.PostAsync(url + "restart", new StringContent("{\"warnMinutes\":1}"));
        for (var i = 0; i < 100 && restarts == 0; i++) await Task.Delay(50);
        Check(restarts == 1 && said.Count == 3 && said.First().Contains("restarts in 1 minute"),
            "a restart countdown warns players, then restarts once: " + string.Join(" | ", said));

        said.Clear();
        local.CountdownSecond = TimeSpan.FromSeconds(1);
        await http.PostAsync(url + "restart", new StringContent("{\"warnMinutes\":5}"));
        var listed = await http.GetStringAsync($"http://127.0.0.1:{port}/api/servers");
        await http.PostAsync(url + "cancel-countdown", null);
        var after = await http.GetStringAsync($"http://127.0.0.1:{port}/api/servers");
        Check(restarts == 1 && listed.Contains("econdsLeft", StringComparison.Ordinal) && !after.Contains("econdsLeft", StringComparison.Ordinal)
              && said.Last().Contains("cancelled"), "a countdown is listed and can be cancelled");
        await http.PostAsync(url + "restart", null);
        Check(restarts == 2, "restart without a warning still happens at once");

        local.Query = (_, cmd) => Task.FromResult((true, cmd == "roguerust.metrics 0"
            ? "{\"RogueRustMetrics\":1,\"Latest\":7,\"Samples\":[[7,1798761600,60,16.6,42,900,6000,3,120000,5,9,0,1,12.5,80]],\"PluginSeconds\":10,\"Plugins\":[[\"Kits\",1.5]]}"
            : "Command not found"));
        var sampled = await http.GetStringAsync(url + "metrics?after=0");
        var unsupported = await http.GetStringAsync(url + "metrics?after=3");
        Check(sampled.Contains("120000") && sampled.Contains("Kits") && unsupported.Contains("false"),
            "the web Performance tab reads RogueRust samples: " + sampled);

        var notesDir = Path.Combine(Path.GetTempPath(), "highpop-notes-" + Guid.NewGuid().ToString("N"));
        local.Moderation = new RustModerationService(notesDir);
        await http.PostAsync(url + "records", new StringContent("{\"steamId\":\"76561198000000001\",\"name\":\"Bob\",\"notes\":\"watch this one\"}"));
        var badNote = await http.PostAsync(url + "records", new StringContent("{\"steamId\":\"1\",\"notes\":\"x\"}"));
        var recorded = await http.GetStringAsync(url + "records");
        Check(recorded.Contains("watch this one") && (int)badNote.StatusCode == 400, "web staff notes are saved and listed");
        Directory.Delete(notesDir, true);
    }
    catch (Exception ex) { Check(false, "Web API default local binding: " + ex.Message); }
    finally { local.Stop(); }
}
{
    // Automatic Rust updates: framework detection, restore decisions, warning text, schedule and persistence.
    var root = Path.Combine(Path.GetTempPath(), "highpop-update-" + Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(root);
        Check(RustUpdateService.DetectFramework(root) == ModFramework.None, "an empty server folder is vanilla");
        var managed = Path.Combine(root, "RustDedicated_Data", "Managed"); Directory.CreateDirectory(managed);
        File.Copy(typeof(object).Assembly.Location, Path.Combine(managed, "Oxide.Rust.dll"));
        Check(RustUpdateService.DetectFramework(root) == ModFramework.Oxide, "Oxide is detected from Oxide.Rust.dll");
        var carbon = Path.Combine(root, "carbon", "managed"); Directory.CreateDirectory(carbon);
        File.WriteAllText(Path.Combine(carbon, "Carbon.Common.dll"), "x");
        Check(RustUpdateService.DetectFramework(root) == ModFramework.Conflict, "Oxide plus Carbon is reported as a conflict");
        File.Delete(Path.Combine(managed, "Oxide.Rust.dll"));
        Check(RustUpdateService.DetectFramework(root) == ModFramework.Carbon, "Carbon is detected from its managed folder");

        var service = new RustUpdateService(null!, null!, null!, null!, null!);
        var updServer = new GameServer { InstallPath = root };
        var log = new List<string>();
        var vanilla = await service.RestoreFrameworkAsync(updServer, GameRegistry.Get("rust")!, ModFramework.None, (t, _) => log.Add(t));
        var conflict = await service.RestoreFrameworkAsync(updServer, GameRegistry.Get("rust")!, ModFramework.Conflict, (t, _) => log.Add(t));
        Check(vanilla.Usable && !conflict.Usable, "a vanilla server restarts, a framework conflict holds the restart");
        // Retry: with no Rust executable in the folder every Oxide install fails at once, so the retry
        // count and the final "do not start vanilla" answer can be checked without any network.
        var waits = 0;
        var retryService = new RustUpdateService(null!, null!, null!, null!, new ModManagerService());
        var retried = await retryService.RestoreFrameworkAsync(updServer, GameRegistry.Get("rust")!, ModFramework.Oxide,
            (t, _) => log.Add(t), attempts: 3, wait: _ => { waits++; return Task.CompletedTask; });
        Check(!retried.Usable && waits == 2 && log.Count(l => l.Contains("Retrying")) == 2,
            "a failing Oxide reinstall is retried three times and then reported as not usable");
        Check(RustUpdateService.BuildWarning("5 minutes").Contains("5 minutes") && RustUpdateService.BuildWarning("30 seconds").Contains("log out"),
            "the player warning names the countdown and asks players to log out");
        updServer.GameSpecificSettings["steamBranch"] = "staging";
        Check(RustUpdateService.ResolveBranch(updServer, GameRegistry.Get("rust")!) == "staging", "a configured Steam branch is used for update checks");

        var now = DateTime.UtcNow;
        var watched = new GameServer { AutoUpdate = true, AutoUpdateIntervalMin = 30, Status = ServerStatus.Running };
        Check(RustUpdateWatcher.IsDue(watched, null, now)
              && !RustUpdateWatcher.IsDue(watched, now.AddMinutes(-10), now)
              && RustUpdateWatcher.IsDue(watched, now.AddMinutes(-31), now)
              && !RustUpdateWatcher.IsDue(new GameServer { AutoUpdate = false, Status = ServerStatus.Running }, null, now)
              && !RustUpdateWatcher.IsDue(new GameServer { AutoUpdate = true, Status = ServerStatus.Stopped }, null, now),
            "the update watcher checks running servers with automatic updates on, at their own interval");

        var json = Newtonsoft.Json.JsonConvert.SerializeObject(new GameServer { AutoUpdateStartWithoutFramework = true });
        Check(Newtonsoft.Json.JsonConvert.DeserializeObject<GameServer>(json)!.AutoUpdateStartWithoutFramework
              && !new GameServer().AutoUpdateStartWithoutFramework,
            "the start-without-framework choice is saved and defaults to off");
Check(RustUpdateService.CooldownAfterFailures(1) == TimeSpan.FromMinutes(30)              && RustUpdateService.CooldownAfterFailures(2) == TimeSpan.FromMinutes(60)              && RustUpdateService.CooldownAfterFailures(9) == TimeSpan.FromHours(6),            "a failed update backs off from 30 minutes up to 6 hours instead of restarting every check");
Check(new GameServer().AutoUpdate && new GameServer().AutoUpdateIntervalMin == 60 && new GameServer().AutoUpdateWarningMinutes == 15,            "new servers update automatically, check hourly and warn players for 15 minutes");        Check(ServerMaintenancePolicy.GetUpdateCountdownSeconds(15).SequenceEqual(new[] { 900, 600, 300, 180, 60, 30, 10 }),            "a 15 minute warning announces at 15, 10, 5, 3 and 1 minutes and again at 30 and 10 seconds");
        {
            var steamRoot = Path.Combine(root, "steam"); Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
            var record = SteamCmdService.InstallRecordPath(steamRoot, 258550);
            File.WriteAllText(record, "\"buildid\" \"111\"");
            Check(SteamCmdService.TryResetInstallRecord(steamRoot, 258550, out var recordBackup) && !File.Exists(record) && File.Exists(recordBackup),
                "a stale Steam install record is moved aside with a backup copy");
            File.WriteAllText(record, "partial new record");
            SteamCmdService.RestoreInstallRecord(steamRoot, 258550, recordBackup);
            Check(File.ReadAllText(record).Contains("111") && !File.Exists(recordBackup),
                "a failed reset puts the original install record back over any partial one");
            File.Delete(record);
            Check(!SteamCmdService.TryResetInstallRecord(steamRoot, 258550, out _), "nothing is reset when there is no install record");
        }
    }
    finally { try { Directory.Delete(root, true); } catch { } }
}
if (failures.Count > 0)
{
    Console.Error.WriteLine("HighPop smoke tests failed:");
    foreach (var failure in failures) Console.Error.WriteLine(" - " + failure);
    return 1;
}

Console.WriteLine("HighPop smoke tests passed.");
return 0;

sealed class NeverPumpedSynchronizationContext : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) { /* dropped: thread is blocked */ }
    public override void Send(SendOrPostCallback d, object? state) => d(state);
}
