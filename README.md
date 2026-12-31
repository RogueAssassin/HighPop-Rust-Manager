<p align="center">
  <img src="highpop-banner.png" alt="HighPop Rust Manager" width="760">
</p>

<p align="center">
  <b>A portable control panel for Rust dedicated servers, on Windows and Linux.</b><br>
  Install, run, update, back up and moderate every server from one window, with no account or subscription.
</p>

<p align="center">
  <a href="../../releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/RogueAssassin/HighPop-Rust-Manager?color=38BDF8&label=release"></a>
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20x64-0078D4?logo=windows">
  <img alt="License" src="https://img.shields.io/badge/license-MIT-34C77B">
</p>

<p align="center">
  <a href="#quick-start">Quick start</a> ·
  <a href="docs/install.md">Install guide</a> ·
  <a href="#a-look-around">Screenshots</a> ·
  <a href="#features">Features</a> ·
  <a href="docs/admin-guide.md">Admin guide</a> ·
  <a href="CHANGELOG.md">Changelog</a>
</p>

<p align="center">
  <img src="docs/screenshots/console-reference.png" alt="HighPop server workspace with the Rust command reference" width="900">
</p>

## Quick start

HighPop v1.5.19 has three installs; the full steps, options and troubleshooting are in the **[install guide](docs/install.md)**.

| Variant | Download from [Releases](../../releases/latest) | Run |
|---|---|---|
| **Windows** | `HighPop-vX.Y.Z-win-x64.zip` | Extract the `HPRM` folder somewhere writable (for example `C:\HPRM`) and run `HighPop.exe` |
| **Linux Desktop** | `HighPop-vX.Y.Z-x86_64.AppImage`, `highpop-desktop_X.Y.Z_amd64.deb` or `install-desktop.sh` | `chmod +x` the AppImage and run it, or `sudo apt install ./highpop-desktop_X.Y.Z_amd64.deb` |
| **Linux Headless** | `highpop-server_X.Y.Z_amd64.deb` or `install-server.sh` | `sudo apt install ./highpop-server_X.Y.Z_amd64.deb`, then `highpop-server add "My Rust"` |

Then select **+ Add Server** (HighPop suggests four free ports: game, query, WebRCON, Rust+), **Install / Update** to download SteamCMD and Rust, and **Start**. On a headless host, use `highpop-server install` and `sudo systemctl start highpop-server` instead. Check any download against the `.sha256` file beside it.

Windows and Linux Desktop are the same Avalonia app, so a feature or fix lands on both. HighPop is self-contained and needs no .NET install. It runs on Windows 10/11 and Windows Server 2012–2025, and on 64-bit Linux (Ubuntu 22.04 / Debian 12 or newer). Windows SmartScreen may warn about an unsigned community build. Administrator rights are only needed for Windows Firewall and URL reservation changes.

## A look around

### Server workspace

Each server has a sidebar with six groups. Pages are built the first time you open them, so switching servers is instant.

| Group | Pages |
|---|---|
| **Console** | Live console, Rust command reference |
| **Players** | Playing now, player tools, chat & reports, moderation, history, statistics, activity |
| **Configure** | Server settings, Rust settings, config files, mods |
| **Automation** | Lifecycle rules, schedule, backups, log watcher |
| **Monitoring** | Server info, charts, performance, action log |
| **Files** | File browser for the server folder |

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/players.png" alt="Players page"><br><sub><b>Players</b>: kick, timed bans, staff notes, whitelist and bulk moderation, plus live chat and F7 reports.</sub></td>
    <td width="50%"><img src="docs/screenshots/configure-settings.png" alt="Server settings"><br><sub><b>Configure → Settings</b>: name, ports with live validation, passwords and launch options, with notes and start parameters you can drag larger.</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/configure-rust.png" alt="Rust settings"><br><sub><b>Configure → Rust</b>: custom join domain with DNS check, Steam branch and server browser tags.</sub></td>
    <td><img src="docs/screenshots/configure-mods.png" alt="Mod manager"><br><sub><b>Configure → Mods</b>: one-click Oxide or Carbon, the RogueRust extension, plugins needing updates with <b>Update all</b>, and every plugin with its version below.</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/automation.png" alt="Automation page"><br><sub><b>Automation</b>: auto-start, always-on recovery, wake on demand, crash restarts and safe live updates.</sub></td>
    <td><img src="docs/screenshots/monitoring-info.png" alt="Monitoring info"><br><sub><b>Monitoring → Info</b>: installed build, mod framework, WebRCON state and shortcuts to logs and config.</sub></td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/screenshots/monitoring-performance.png" alt="Performance page"><br><sub><b>Monitoring → Performance</b>: server FPS, slowest frames, memory, entities, players, network traffic and time in plugin hooks. Needs RogueRust 4.4.96 or later.</sub></td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/screenshots/player-tools.png" alt="Player tools"><br><sub><b>Players → Player tools</b>: target a player, give items from a searchable list, run player actions, teleport, manage roles and apply loadouts.</sub></td>
  </tr>
</table>

### Dialogs and overlays

Actions that need input open over the workspace, so you never lose your place.

<table>
  <tr>
    <td width="62%"><img src="docs/screenshots/overlay-add-server.png" alt="New game server overlay"><br><sub><b>New game server</b>: name, install folder and four ports, checked for clashes as you type, with <b>Find free ports</b>.</sub></td>
    <td width="38%" valign="top">
      <img src="docs/screenshots/overlay-schedule-task.png" alt="Add scheduled task dialog"><br><sub><b>Add scheduled task</b>: restarts, updates, backups, wipes, broadcasts or console commands, once, daily, weekly or repeating.</sub><br><br>
      <img src="docs/screenshots/settings-window.png" alt="Settings window"><br><sub><b>Settings</b>: storage, health checks, Steam, notifications and remote control.</sub>
    </td>
  </tr>
</table>

<p align="center">
  <img src="docs/screenshots/machines.png" alt="Remote machines" width="640"><br>
  <sub><b>Remote Machines</b>: control servers on other PCs running HighPop through its token-protected API.</sub>
</p>

### Web dashboard

Turn on the Web API in **Settings** and open its address from any browser, including your gaming PC. Sign in with a HighPop user name and password or an access token. Servers are listed on the left; each one has Overview, Players, Console, Bans & mutes, Performance, Settings, Startup & info, Backups and Notes tabs, plus player moderation (kick, timed bans, mute, teleport, give items) for admins. The screenshots below use sample data.

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/dashboard-login.png" alt="Dashboard sign-in"><br><sub><b>Sign in</b> with a user name and password, or use an access token.</sub></td>
    <td width="50%"><img src="docs/screenshots/dashboard-overview.png" alt="Dashboard server overview"><br><sub><b>Overview</b>: every server at a glance, with status, players, uptime and a CPU chart.</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/dashboard-console.png" alt="Dashboard console"><br><sub><b>Console</b>: the live server log with a command box and log download.</sub></td>
    <td><img src="docs/screenshots/dashboard-players.png" alt="Dashboard players and player tools"><br><sub><b>Players</b>: who is online, player profiles with staff notes, noted and banned players, and the player tools panel.</sub></td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/screenshots/dashboard-performance.png" alt="Dashboard performance"><br><sub><b>Performance</b>: the same live charts and plugin times as the desktop page.</sub></td>
  </tr>
</table>

## Features

| | |
|---|---|
| **Setup** | SteamCMD and Rust install with live progress, independent server folders, templates, port clash checks and profile import/export |
| **Lifecycle** | Start, safe stop (save then quit), force stop, restart, auto-start, always-on recovery, crash-loop protection and reattach after a HighPop restart |
| **Console** | Live filtered console that stays on the newest line (including after RDP reconnects), Command / Chat switch, delivery-confirmed `say`, export and quick commands |
| **Players** | Live server strip (players, queue, FPS, entities), health, IP, family share and anti-hack flags, give menu, teleport, mute, kill, blueprints, loadouts, bans and notes |
| **Configuration** | `server.cfg` editor that keeps your comments, world size, tags, Steam branch, custom maps, CPU affinity, priority and RAM limits |
| **Mods** | Oxide/uMod and Carbon install and detection, live plugin reload, RogueRust Stable/Testing channels and older versions, Unity and Ferrite (.NET 11) builds, and a plugin catalog that lists updates first with Update all |
| **Backups and wipes** | Full and incremental ZIP backups, retention, pre-wipe safety backups, safe restore, map wipe and full wipe |
| **Automation** | Scheduled restarts, updates, backups, wipes, broadcasts and commands, with in-game countdowns |
| **Monitoring** | CPU, RAM, network and player charts, health checks with recovery restarts, log watchers, crash warnings and support bundles with secrets removed |
| **Remote** | Optional REST API and browser dashboard (sign in with a user name and password or a token, address shown in Settings) (local-subnet firewall rule, token lockout), Discord status boards and admin-only controls, webhooks, email alerts and multi-machine control |
| **Windows** | Portable folder, system tray, start with Windows (no administrator needed), firewall rules, optional UPnP and verified in-place updates |
| **Linux** | Desktop app (AppImage, `.deb`, script install) and a headless systemd service with a command-line tool; the `.deb` and AppImage keep data in `~/.local/share/highpop` or `/var/lib/highpop` |
| **Light on resources** | Releases idle memory when minimised to the tray (about 55 MB in testing) and only redraws charts while they are on screen |

## Documentation

| Guide | What it covers |
|---|---|
| [Install guide](docs/install.md) | Windows, Linux Desktop and Linux Headless installs: AppImage, `.deb`, install scripts, systemd service, updates, data locations and removal |
| [Admin guide](docs/admin-guide.md) | WebRCON, player tools, `server.cfg`, RogueRust channels, plugin catalog, Log Watcher, Discord bot, Web API security, folder layout and production tips |
| [Custom join domains](docs/custom-domains.md) | `client.connect rust.example.com` with DNS steps for Cloudflare, GoDaddy, Namecheap, Route 53 and more |
| [Changelog](CHANGELOG.md) | What changed in every release |
| [Roadmap](ROADMAP.md) | What is planned next |
| [Security](SECURITY.md) | Reporting vulnerabilities and safe deployment |
| [Contributing](CONTRIBUTING.md) | Building from source and sending changes |

### Supported server software

| Component | Support |
|---|---|
| Rust Dedicated Server | Steam `public` and `staging` branches through SteamCMD |
| Carbon | Latest Carbon production build from its GitHub releases, checked against the SHA-256 GitHub publishes |
| Oxide/uMod | Latest public Oxide.Rust build from its GitHub releases (the same file uMod serves), checked against the SHA-256 GitHub publishes |
| RogueRust | Stable or Testing channel, chosen per server, or a chosen older release |
| Ferrite | Carbon Ferrite releases (SHA-256) and Oxide Ferrite pre-releases from downloads.oxidemod.com (MD5) |

HighPop follows each release channel instead of pinning a build number, so it keeps working as Rust, Carbon and Oxide update.

## Privacy

HighPop runs on your machine and needs no account. It goes online only for the features you use: Steam (SteamCMD), GitHub (HighPop, Oxide, Carbon and RogueRust downloads), downloads.oxidemod.com (Oxide Ferrite builds), Discord, Cloudflare DNS and ipify (join-domain check), and the Rogue Gaming hosts `api.roguegaming.com.au` (command reference) and `plugins.roguegaming.com.au` (plugin catalog). Passwords and tokens are encrypted (Windows DPAPI on Windows, AES-256-GCM with an owner-only key file on Linux); keep the data folder private all the same.

---

HighPop is an independent community project and is not affiliated with or endorsed by Facepunch Studios or Valve. Released under the [MIT license](LICENSE); see [NOTICE.md](NOTICE.md) for attributions.
