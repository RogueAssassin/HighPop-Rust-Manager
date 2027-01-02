# HighPop admin guide

Detailed reference for server operators. For an overview and screenshots, see the [README](../README.md).

- [Console and WebRCON](#webrcon)
- [Rust command reference](#rust-command-reference)
- [Players](#players)
- [server.cfg and map size](#servercfg-and-map-size)
- [Oxide and Carbon downloads](#oxide-and-carbon-downloads)
- [RogueRust release channels](#roguerust-release-channels)
- [RogueRust plugin catalog](#roguerust-plugin-catalog)
- [Rogue Gaming endpoints](#rogue-gaming-endpoints)
- [Log Watcher](#log-watcher)
- [Discord bot](#discord-bot)
- [Web API and remote machines](#web-api-and-remote-machines)
- [Portable layout](#portable-layout)
- [Recommended production setup](#recommended-production-setup)
- [Custom join domains](custom-domains.md)

## WebRCON

HighPop keeps one interactive WebRCON connection per server workspace and one shared background channel
for scheduler, broadcast, Web API, Discord, and Oxide stop commands. Commands run concurrently and replies
are matched by identifier, so a slow command never blocks the next one. Rust sends no reply to `say`, so
in-game messages complete as soon as they are sent instead of waiting out a timeout. Connecting sends a
read-only `serverinfo` probe so a wrong RCON password shows as a failed connection instead of a socket
that closes silently. WebRCON output that Oxide's live log does not show (for example RogueRust
diagnostics) is written to the Console page.

Rust does not read commands from its standard input: a redirected pipe accepts the line and Rust drops
it. HighPop therefore sends every Rust command over WebRCON, connecting on demand when the console is not
connected yet, and uses the process console only as a last resort, with a warning. Rust gives `say` no
reply, but it broadcasts the chat line to every WebRCON client, so HighPop confirms each message:
**Delivered in game**, or a warning when a plugin blocked it.

The RCON password is sent exactly as typed, because Rust compares the raw request path and never
URL-decodes it. Spaces, double quotes, backticks, `# % / < > ? [ \ ] ^ { | }` and non-ASCII characters cannot be carried in that
path, so HighPop reports such passwords as unusable instead of retrying them. Passwords that HighPop
generates are hexadecimal and always work.

## Performance page

**Monitoring → Performance** graphs a Rust server's FPS, slowest frame, memory, entities, players, network
traffic and the ten plugins spending the most time in hooks. It reads them over WebRCON with
`roguerust.metrics`, so it needs a RogueRust extension of version 4.4.96 or later. The server is only asked
while the page is open, and the extension keeps the last hour. The web dashboard has the same tab.

## Rust command reference

The per-server **Reference** page (Console group) loads the current command and ConVar metadata from
[Rogue Rust Reference](https://api.roguegaming.com.au). Search results show execution scope,
descriptions, types, and defaults. **Insert** copies only the selected name into the Console input
for operator review; reference entries are never executed automatically. The compact commands and
ConVars dataset is fetched on demand, shared across server workspaces, and cached for offline use.

## Players

The **Players** page shows live server numbers from `serverinfo` (players, queue, joining, server FPS,
entities, memory, uptime and in-game time). Each player row shows ping, play time, health, IP address,
Steam Family Sharing (the game owner's account, which shares its bans) and Rust's anti-hack violation
level, with buttons for the Steam profile, copying the Steam64 ID, kick, ban and teleport.

- **Player tools**: a give menu (common items by category with search, or any short name, an amount
  and an optional skin ID; to one player or everyone), mute and unmute, team info, unlock or reset
  blueprints, clear inventory, kill, teleport one player to another, moderator add/remove (saved with
  `server.writecfg`), queue skip, saved loadouts, and the mute and ban lists. Rust's reply is shown under
  the target.
- **Chat & reports**: live in-game chat from WebRCON (starting with the last 50 lines from `chat.tail`),
  a message box for all players with delivery confirmation, and F7 player reports as they arrive.

Every player tool targets the Steam64 ID when it is known, quotes names, and validates item names,
amounts and loadout names, so a value cannot inject a second console command. Destructive actions ask
for confirmation first.

## Wiping a server

**Wipe server** (desktop, next to Install or update) and **Wipe** (web dashboard, administrators) do the whole wipe:

1. Warn players in game for the minutes you choose. Cancel during this countdown and nothing changes.
2. Stop the server and take a backup. If the backup fails, nothing is deleted.
3. Delete everything in `server/<identity>/` except `cfg` and `logs`: maps, saves, every database, `companion.id`, `command_history` and `serveremoji`. A **map** wipe also keeps the blueprints (`player.blueprints.*`). `oxide` and `carbon` folders are kept if your server puts them there.
4. Set the new seed and world size, if you gave them, and start the server.

Plugin data (`oxide/data`, `carbon/data`) is not touched; reset it yourself if your plugins need it. Because `companion.id` and the player tokens go, players pair Rust+ again after a wipe. A custom map is chosen by its URL, so change **Custom map URL** before wiping to switch maps. Scheduled wipes do the same work with a two minute warning and keep the current seed.

## server.cfg and map size

Set the map size with **World size** in Server Settings; HighPop passes it to Rust as
`+server.worldsize`. Leave animal, livestock, sea-life, bird, vehicle, and train `*.population`
convars at their defaults: Rust treats them as densities and multiplies them by the map area and
suitable terrain itself, so the vanilla values already fit every map size. HighPop does not add
population lines to `server.cfg`; any you set yourself are still loaded and editable.

When reading `server.cfg`, a trailing `# comment` or `// comment` is never part of a value, and values
an older tool quoted twice (`"\"1\""`) read as `1`. On save, active lines are written as `name "value"`
and an inline comment is moved to its own line just above.

## Oxide and Carbon downloads

**Install / Update Oxide** and **Install / Update Carbon** in **Server → Configure → Mods** always take
the latest public build:

| Framework | Source | File |
|---|---|---|
| Oxide/uMod | [OxideMod/Oxide.Rust](https://github.com/OxideMod/Oxide.Rust/releases) latest release (uMod's public download redirects to the same file) | `Oxide.Rust.zip` on Windows, `Oxide.Rust-linux.zip` on Linux |
| Carbon | [CarbonCommunity/Carbon](https://github.com/CarbonCommunity/Carbon/releases) latest production build | `Carbon.Windows.Release.zip` on Windows, `Carbon.Linux.Release.tar.gz` on Linux |

Before anything is extracted, HighPop checks that:

- the file comes from that project's own release downloads on `github.com` over HTTPS,
- its size and SHA-256 match the values GitHub publishes for the release asset, and
- the archive contains the framework's required files (`Oxide.Core.dll` and `Oxide.Rust.dll`, or
  `carbon/managed/Carbon.dll` and its loader: `winhttp.dll` on Windows, `libdoorstop.so` on Linux).

If any check fails, or GitHub publishes no SHA-256 for the file, the server folder is not touched and
the Mods page shows why. The hash protects against a corrupted or swapped download on the way to you;
it cannot tell whether a release the project itself published is safe, so keep backups before updating.
GitHub allows 60 release lookups per hour from one network address, so very frequent installs can
briefly hit that limit.

### Removing a framework

To switch between Oxide and Carbon, stop the server and use **Remove Oxide** or **Remove Carbon** on the Mods tab (headless: `highpop-server remove-mods <name> oxide|carbon`), then install the other one.

- **Removing Oxide** deletes Oxide and downloads Rust's original files again with SteamCMD. If that fails, Oxide is left as it was.
- **Removing Carbon** deletes Carbon's files and loader; nothing needs downloading.
- Plugins, configs and data stay in `oxide/` or `carbon/`. Tick the box (headless: `--remove-content`) to move them into `highpop-removed/` instead.

Carbon reads plugins from `carbon/plugins` and Oxide from `oxide/plugins`, so copy across the ones you want after switching.

## Ferrite builds

Ferrite is Rust's .NET 11 server. To move a server to it, set the Rust branch to `new-engine`,
`new-engine-release` or `new-engine-staging`, update the server, then choose **Ferrite builds** under
**Server engine** in **Configure → Mods** and install a framework. HighPop tells the engine from the game
files, so the install buttons stay off until the update has finished. The server still starts with
`RustDedicated`; both frameworks load from its `preload/` folder.

| Framework | Source | Check | Branch used |
|---|---|---|---|
| Carbon | `staging_ferrite_build` or `release_ferrite_build` on [Carbon's releases](https://github.com/CarbonCommunity/Carbon/releases) | SHA-256 from GitHub | staging, otherwise release |
| Oxide | `downloads.oxidemod.com/artifacts/Oxide.Rust/ferrite`, `ferrite-release` or `ferrite-staging` | MD5 published beside the file | `new-engine`, `new-engine-release`, `new-engine-staging` |

Oxide's Ferrite builds are pre-releases, and their MD5 only catches a damaged download: trust rests on
HTTPS to Oxide's own host. Plugins written for Unity may not load on Ferrite, so test each one.
HighPop does not install RogueRust on Ferrite: only its Unity build is published.
Oxide's Ferrite archive replaces some of Rust's own files; validating the server with Steam restores them.

## RogueRust release channels

Each server has its own RogueRust channel in **Server → Configure → Mods**:

- **Stable** is the default and is recommended for production servers.
- **Testing** follows the current RogueRust development build and is intended for development servers. If the Testing build is older than Stable, HighPop installs Stable instead of downgrading you.

**Older versions** lists the published releases. Pick one and **Install / Update RogueRust** installs that
release; **Use channel** goes back to following the channel. A release is only listed when GitHub
publishes a SHA-256 for its DLL. Choosing an older version shows a downgrade warning, and the replaced
DLL is kept as a rollback copy.

HighPop reads the selected public channel manifest, validates that it identifies the expected channel, accepts downloads only from the RogueRust public release repository, verifies the DLL's SHA-256, and installs it transactionally. Oxide/uMod uses `RustDedicated_Data/Managed`; Carbon uses `carbon/extensions`. Existing DLLs receive bounded rollback copies.

The selected manifest is also passed to the Rust process, keeping RogueRust self-update checks on that server's chosen channel. Stop Rust before changing the channel or installing the extension.

## RogueRust plugin catalog

**Server → Configure → Mods** has two catalog cards. **RogueRust plugin updates** shows only the plugins that
need attention, each with its installed and latest version, a **Docs** link and an **Update** button, plus
**Update all (N)**, **Open site** and **Check again** at the top. **All plugins** at the bottom lists every
plugin from [plugins.roguegaming.com.au](https://plugins.roguegaming.com.au) and every other plugin file in the
folder, sorted A to Z, with its installed and latest version (read from the plugin's `[Info]` header).
**Install**, **Update**, and **Reinstall** download the single `.cs` file into the active framework's plugins folder
(`oxide/plugins` or `carbon/plugins`). Oxide/Carbon hot-load it, so a running server needs no restart.
**Update all (N)** updates every installed plugin that has a newer version, one
after another. It never installs plugins you do not have, and one failure does not stop the others.

Downloads are accepted only from `https://plugins.roguegaming.com.au/plugins/<Name>.cs`, are size-capped,
must be an Oxide/Carbon plugin whose `[Info]` name matches the file, and are swapped in atomically. The
previous file is kept in `highpop-plugin-backups` (newest 5 per plugin). The catalog's plugins require the
RogueRust extension, which is installed from the same page.

## Rogue Gaming endpoints

HighPop only reads from these public Rogue Gaming hosts, over HTTPS, when you use the matching feature:

| Host | Used for |
|---|---|
| `api.roguegaming.com.au` | Rogue Rust Reference command/ConVar metadata (`data/current/*.json`, `data/metadata.json`) |
| `plugins.roguegaming.com.au` | RogueRust plugin catalog, documentation pages, and `.cs` plugin downloads |

## Log Watcher

**Automation → Log watcher** runs an action when a keyword appears in the server's console: **Notify**
(Discord/webhook alert), **SendRcon** (a console command you enter), **Stop** or **Restart**. Matching
ignores case. Each rule has a cooldown in minutes, and a rule fires once even when several matching
lines arrive together.

- Player chat lines (`[CHAT]`, `[TEAM CHAT]`) never trigger **Stop** or **Restart** rules, so players
  cannot take the server down by typing a keyword. Notify and SendRcon rules still see chat.
- HighPop's own `[LogWatch] …` lines are ignored, so a rule cannot trigger itself.
- Pick keywords that only Rust or your plugins print, and keep a cooldown on Restart rules.

## Discord bot

**Settings → Discord Remote Control Bot** connects a bot to one channel. It posts live status boards and admin
buttons (Start, Stop, Restart, Backup, Update) and accepts text commands with the configured prefix,
including `!cmd <console command>`.

Only the Discord user IDs listed under **Admin User IDs** can press the buttons or run commands. With
an empty list, the bot refuses everything and Settings shows a warning (before v1.0.15 an empty list
let anyone in the channel use it). To find your ID, enable Discord's Developer Mode, right-click your
name and choose **Copy User ID**. Keep the bot's channel staff-only as well.

## Web API and remote machines

**Settings → Web Remote Control (HTTP API)** starts an HTTP API used by **Remote Machines** (one HighPop
controlling servers on other PCs) and, if you enable it, a browser dashboard. Every `/api` request needs
the API token or a dashboard user's token.

To manage a machine from your gaming PC, either add it under **Remote Machines** (name, URL such as
`http://192.168.1.20:8765`, and token), or open that URL in a browser and sign in to the dashboard with a
HighPop user name and password (**Settings → Users**, or `highpop-server user add <name> --role admin` on a headless host) or the access token. **Settings** shows the exact
dashboard address with **Copy** and **Open in browser**, and each remote machine has an **Open dashboard** button.

The dashboard lists your servers on the left; select one to open its **Overview**, **Players**, **Console**,
**Backups** and **Notes** tabs. **Players** shows who is online (ping, time connected, health, anti-hack and
family-share flags) with **Kick**, **Ban** and **Tools** buttons, and a **Player tools** panel to unban by SteamID,
mute, kill, clear an inventory, unlock blueprints, skip the queue, teleport, give items from the item list
(to one player or everyone online) and send a server message. Each account has one of three roles:

| Role | Can |
|---|---|
| Viewer | See servers, performance, who is online, and startup details |
| Moderator | Also read the console and ban lists (player IP addresses hidden), and kick, ban, unban, mute, unmute, message and check the team of players |
| Administrator | Everything, including start and stop, console commands, settings, items and backups |
Every player action is recorded in the audit log with the account that made it.

The **Console** tab shows the live log and runs any Rust console command. Switch the input to **Chat** to send a server message to everyone in game; HighPop reports whether Rust delivered it. Search the log or filter it to chat, kills, plugin messages or errors; this covers the last 500 lines. **Stop** and **Restart** ask how many minutes to warn players (0 acts at once); the countdown shows on the server page, where it can be cancelled. It is forgotten if HighPop itself closes. Quick buttons run Save world, Status, Server info, Ban list and Mute list, and the Up and Down keys recall earlier commands. Replies appear in the log.

The top tiles show RustDedicated's CPU and memory (all running servers together) and HighPop's own use. **Cores used** is the useful CPU figure for Rust: a server whose main thread is saturated reads about 1.0. A server's **Overview** tab also shows its FPS and entity count, as Rust reports them.

On the **Players** tab, **Tools** opens a profile with the player's details and staff notes, and **Noted and banned players** reaches people who are offline. Notes need a moderator or administrator; loadouts and blueprint reset need an administrator.

**Bans & mutes** lists both and can lift them. **Settings** changes a short list of live ConVars (PvE, radiation, stability, chat, team size, idle kick, decay and others), saves them to server.cfg and applies them to a running server. **Startup & info** shows the map, ports, mods, server.cfg variables and, for admins, the launch command with the RCON password hidden.

- A new install only answers on this computer. Tick **Allow other computers on the network to connect** (or run `highpop-server setup --allow-remote`) to reach it from elsewhere; slave mode always allows it.
- The API is plain HTTP. HighPop adds a Windows Firewall rule for its port that admits only the local
  subnet, and removes the rule when the API stops or the port changes. To use it across the internet,
  put it behind a VPN or an HTTPS reverse proxy and open the port yourself.
- After 10 wrong tokens in 10 minutes, an address is refused for the rest of that window, and each
  wrong token is answered slowly.
- Request bodies are limited to 64 KB, and error replies never include internal details.
- Restoring a backup through the API is refused while that server is running.
- Remote machine tokens are stored encrypted. Prefer `https://` URLs for machines outside your LAN,
  because the token is sent with every request.

## Portable layout

This is the Windows layout. On Linux, where each install keeps its data is in the [install guide](install.md).

The release ZIP contains only the application, its assets, and release history:

```text
HPRM/
├─ HighPop.exe
├─ CHANGELOG.md
└─ assets/
   ├─ README.txt
   └─ presets/
```

On first use, HighPop creates runtime data below `assets/` and managed servers below `HPRM/Servers/`:

```text
HPRM/
├─ Servers/          # one independent Rust installation per profile
└─ assets/
   ├─ SteamCMD/      # one shared SteamCMD installation for every server location
   ├─ data/          # settings, profiles, schedules, databases, telemetry
   ├─ backups/       # full and incremental backups
   ├─ logsbackup/    # latest two dated Rust/Oxide/Carbon start archives per server
   └─ logs/          # HighPop diagnostics
```

Before each start or restart, HighPop writes the completed Rust, Oxide, and Carbon logs to a
dated ZIP under `assets/logsbackup/<server>/`. It removes the source logs only after the ZIP is
successfully closed and retains exactly the latest two archives for troubleshooting. A log
larger than 64 MB is stored as its last 64 MB only (`<name>.last-64MB.log`). While a server
runs, HighPop warns once in the console and in notifications if its log folders pass 1 GB, and
names the largest file; that almost always means a plugin is printing in a loop.

Official presets are embedded in `HighPop.exe` as well as included in the portable ZIP. HighPop
restores missing preset files at startup, updates unchanged built-in presets when their bundled
revision changes, and merges newly introduced keys into edited built-in presets without replacing
operator values. Custom preset files are never changed. Built-in presets a release retires are removed
only while they are still byte-identical to the deployed copy; an edited copy stays as a custom preset.

Keep `HighPop.exe`, `assets`, and `Servers` together when moving or backing up an installation. Secrets are protected with Windows DPAPI for the current Windows user (on Linux, with an AES-256-GCM key in `~/.config/highpop/secret.key`) and machine; do not publish `assets/data`.

If `servers.json` or `machines.json` cannot be read at startup, HighPop keeps a copy named
`<file>.unreadable-<date-time>` and does not overwrite the original with an empty list. If saved
passwords cannot be decrypted (for example after copying HPRM to another Windows account), a copy is
kept as `servers.json.undecryptable-<date-time>`; re-enter the RCON and server passwords on the new
account.

## Recommended production setup

- Give every profile a unique installation folder and unique Game, Query, WebRCON, and Rust+ ports.
- Leave **Always-on** enabled for production and enable **Auto-start** only when the server should launch with HighPop.
- Use Stable RogueRust on production and Testing only on a separate development profile.
- Configure automatic backups before enabling unattended updates or wipes.
- Use tray/background mode when HighPop must retain live console and process handles.
- Keep the remote API disabled unless it is protected by a trusted LAN, VPN, firewall allow-list, or HTTPS reverse proxy.
- If you use the Discord bot, add every admin's Discord user ID; the bot refuses all actions until you do.


## Automatic Rust updates

New servers have **Update Rust automatically when a new build is out** switched on (Automation tab). Servers created before 1.5.4 keep their old setting; turn it on there. HighPop checks Steam every N minutes (default 60) without touching the running server. When the build changes it:

1. warns players in game for the minutes you set (default 15) and asks them to log out safely,
2. saves and stops the server,
3. downloads and validates the update with SteamCMD (taking a backup first if backups are on),
4. confirms the installed build matches the new one,
5. reinstalls Oxide, or refreshes Carbon, retrying up to three times, and checks it is detected (Install or update and `highpop-server install` do this too),
6. starts the server.

If the new build cannot be confirmed, the previous installation is started again. If Oxide or Carbon cannot be restored the server stays stopped and you are notified, so a modded server never comes back as vanilla; tick **Start anyway** to change that.

The headless host runs the same watcher. Set it up with `highpop-server autoupdate "My Rust" on --every 30 --warn 10` while the host is stopped, then start the host.
