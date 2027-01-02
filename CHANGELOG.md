# Changelog

## 1.5.24

- **Remove Oxide** and **Remove Carbon** on the Mods tab (and `highpop-server remove-mods`), so a server can switch frameworks. Plugins, configs and data are kept unless you ask to move them out.
- Installed plugins are now recognised whatever the capitals of their file names, so Linux shows the right installed versions and updates and no longer installs a second copy.
- Advanced metadata to v1.5.24.

## 1.5.23

- Carbon can now be installed and updated on Linux (`Carbon.Linux.Release.tar.gz`), and a Linux server with Carbon is started with its loader switched on. Before, a hand-installed Carbon did not load. Windows and Linux each download their own Oxide and Carbon builds.
- Advanced metadata to v1.5.23.

## 1.5.22

- Linux: the `.deb` packages now install the 32-bit libraries SteamCMD needs. Without them, installing Rust failed with `SteamCMD exited with code 127`; the message now says how to fix it.
- Advanced metadata to v1.5.22.

## 1.5.21

- A wipe now empties the save folder except `cfg` and `logs` (clans, relationships, states, tokens, `companion.id`, navmesh files, `command_history` and `serveremoji` too). A map wipe still keeps blueprints, and `oxide`/`carbon` folders stay.
- Advanced metadata to v1.5.21.

## 1.5.20

- A **Wipe server** button on the desktop and web dashboard: map or full wipe with a new seed and world size, a player countdown you can cancel, and a backup first.
- Fixed wipes deleting nothing on Linux, and leaving Rust's rotated saves and custom map saves behind. Wipes now also remove sign images (`sv.files`), and a wipe that cannot delete a file no longer starts the server.
- Advanced metadata to v1.5.20.

## 1.5.19

- Monitoring has a Performance page: server FPS, slowest frames, memory, entities, players, network traffic and time in plugin hooks, read over WebRCON from the RogueRust extension (`roguerust.metrics`).
- The web dashboard has the same Performance tab.
- Web Players tab: a player profile (SteamID, Steam link, ping, health, anti-hack level, sharing owner), staff notes shared with the desktop app, a list of noted and banned players, loadouts and blueprint reset. Web bans and unbans are now recorded in the staff records.
- Refreshed every screenshot and added the Performance pages.
- Advanced metadata to v1.5.19.

## 1.5.18

- Web dashboard Stop and Restart can warn players in game first, for up to 30 minutes, with a visible countdown that can be cancelled.
- Web dashboard console has a search box and Chat, Kills, Plugins and Errors filters.

## 1.5.17

- Web dashboard Overview shows server FPS and entity count, and the CPU chart scales to the recent peak.
- Web dashboard tabs wrap instead of scrolling, so none are cut off.
- CPU and memory figures are for RustDedicated (and HighPop itself) only. The whole-machine CPU and RAM readings are gone from the web dashboard and the desktop Dashboard.

## 1.5.16

- Web dashboard console no longer stops updating after 500 lines. A request that never answers is given up after 20 seconds, and the page refreshes as soon as you return to its tab.

## 1.5.15

- **Security:** an address with a doubled slash (`//api/...`) skipped the web dashboard's sign-in, giving full control to anyone who could reach its port. Fixed. Update if the dashboard is reachable by other machines.
- Web dashboard roles: a new Moderator role between Viewer and Administrator. Viewers can no longer read the console or ban lists, where player IP addresses appear.
- Web dashboard: a Log out button; Stop, Restart and Update now ask first.
- Fixed every player showing as Family share, and an empty mute list showing as `[]`.
- Fixed password sign-in taking 30 seconds and not being recorded in the audit log.

- RogueRust is no longer installed on Ferrite servers: only its Unity build is published, and 1.5.14 put that build into Carbon Ferrite. If it did, delete `Oxide.Ext.RogueRust.dll` from `carbon/extensions`.

## 1.5.14

- RustDedicated CPU and memory are now shown on their own (share of the machine, cores used, working set and committed memory), separate from the whole machine and from HighPop itself. On the desktop Dashboard and the web dashboard.
- Web dashboard: new Bans & mutes, Settings and Startup & info tabs; moderator and owner roles and Kick everyone in the player tools. Setting changes are saved to server.cfg and applied to a running server.
- Headless host: the dashboard console, commands, player list, CPU chart and full log download now work; they were not connected before. Network speeds are no longer 1024 times too low.
- New look to match api.roguegaming.com.au and plugins.roguegaming.com.au: near-black surfaces and an orange accent, desktop and web.
- New HighPop logo, app icon and banner.
- RogueRust: **Older versions** in Configure → Mods lists the published releases and installs a chosen one, with a downgrade warning. Each download is checked against the SHA-256 GitHub publishes, with the same staged install and rollback as a channel install.
- Ferrite (Rust's .NET 11 server): a Unity/Ferrite switch in Configure → Mods, Carbon Ferrite installs (Windows and Linux, SHA-256 verified) and Oxide Ferrite pre-release installs (MD5, the only checksum Oxide publishes). Frameworks are detected per engine, the Rust branch list includes the new-engine branches, and plugins on a Ferrite server raise a warning.

## 1.5.13

- Dashboard Console tab: a Command or Chat switch (Chat sends a server message with say and confirms it reached the game), quick buttons for Save world, Status, Server info, Ban list and Mute list, and Up/Down arrows to reuse earlier commands. Command replies show in the log.
- Server messages (say) now wait for Rust to confirm delivery instead of timing out with no response.
- Advanced metadata to v1.5.13.

## 1.5.12

- Fixed the dashboard Console tab staying blank: the log box was hidden by a style rule. It now shows output, waits with a message until the first line arrives, and no longer starts duplicate refresh loops.
- Added dashboard screenshots to the README.
- Advanced metadata to v1.5.12.

## 1.5.11

- The web dashboard now lists servers on the left and opens the selected one with Overview, Players, Console, Backups and Notes tabs.
- Dashboard player tools: kick, ban (timed), unban, mute, kill, clear inventory, unlock blueprints, skip queue, teleport, give items from the item list, and server messages. Viewer accounts stay read-only and every action is audited.
- `highpop-server user add|passwd|list` creates dashboard sign-ins on a headless host.
- Advanced metadata to v1.5.11.

## 1.5.10

- Installing the RogueRust extension from the Testing channel no longer installs an older build: when the Testing manifest is older than Stable, HighPop installs Stable and says so.
- Refreshed the README, admin guide and screenshots for the new Player tools, plugin updates view and dashboard sign-in.
- Advanced metadata to v1.5.10.

## 1.5.9

- Player tools is now a set of readable cards (target, give items, actions, teleport, roles, loadouts) with larger item text and no emoji.
- Configure > Mods: the plugin catalog card shows only plugins needing updates, with Update all, Open site and Check again. Every plugin is listed below with its installed and latest version.
- The web dashboard signs in with a HighPop user name and password (an access token still works), and shows clear errors and lockouts.
- Settings shows the dashboard address with Copy and Open in browser; remote machines have an Open dashboard button. Number boxes (ports) are wide enough to show the full value.
- Extra start parameters, Notes and the template description can be resized by dragging the corner handle.
- Removed leftover emoji and symbols from buttons and messages; added empty-state hints to Statistics and Config files.
- Advanced metadata to v1.5.9.

## 1.5.8

- Fixed the RogueRust plugin catalog loading no plugins: the plugin site changed its page layout, and HighPop now reads the current layout as well as the old one.
- Plugins are listed A to Z by name in the catalog and in the installed plugins list.
- Advanced metadata to v1.5.8.

## 1.5.7

- Console tab: the filter box and toolbar buttons are now one size and evenly spaced.
- Advanced metadata to v1.5.7.

## 1.5.6

- The web dashboard sign-in page no longer scrolls, and shows "Not signed in" until you connect.
- Advanced metadata to v1.5.6.

## 1.5.5

- Cleaner interface text: decorative emoji removed from notifications, the console, Discord messages and dialogs; the file browser uses line icons. Discord status dots are kept.
- The web dashboard now uses the same graphite and blue palette as the desktop app, with plain button labels.
- Fixed two small leaks: performance monitoring now releases process handles, and console views stop following a server once they are off screen.
- Advanced metadata to v1.5.5.

## 1.5.4

- **Automatic Rust updates are on by default for new servers**, checking every 60 minutes and warning players for 15 minutes before the restart (messages at 15, 10, 5, 3 and 1 minutes, then 30 and 10 seconds). Existing servers keep their current setting.
- The Steam console no longer fills with SteamCMD's internal `depotreconstruct.cpp` assertion lines during an update.
- Refreshed the screenshots in the README and docs to the current interface.
- Advanced metadata to v1.5.4.

## 1.5.3

- **Fixes Rust updates that Steam rejects with "Access Denied" / state 0x426.** When SteamCMD cannot update from the manifests recorded in a server's `appmanifest_258550.acf` (Valve no longer serves the old ones), HighPop now moves that record aside, keeping a backup, and re-verifies the files so only what changed is downloaded. If that also fails, the original record is restored. Applies to automatic updates, Install or update, and `highpop-server install`.
- Advanced metadata to v1.5.3.

## 1.5.2

- **A failed Rust download no longer sends the server straight back, or restarts it every check.** If Steam refuses the update (for example "Access Denied" on a brand-new build), HighPop retries the download three times, 90 seconds apart, before starting the previous build again. After a failed update it waits 30 minutes, doubling to a 6 hour ceiling, before warning players again; the Update button still tries immediately.
- Advanced metadata to v1.5.2.

## 1.5.1

- **Fixes automatic Rust updates never detecting a new build.** Steam lists a block named `public` under the depots before the real branch, and HighPop read that one and found no build ID, so the update check always gave up ("Could not read both the installed and the current Rust build"). It now finds the real build ID. The message also says which side could not be read.
- Advanced metadata to v1.5.1.

## 1.5.0

- **Automatic Rust updates now work on the headless host as well as the desktop, and put Oxide or Carbon back.** When a new Rust build is out, HighPop warns players in game for the number of minutes you set (asking them to log out), saves and stops the server, downloads and validates the update, confirms the build, reinstalls Oxide or refreshes Carbon (retrying up to three times), checks the framework is detected, then starts the server. Manual Install or update, and `highpop-server install`, restore the framework the same way, so a modded server is never started vanilla after an update. If the framework cannot be restored the server stays stopped and you are notified, unless you tick **Start anyway**. On Linux HighPop cannot update Carbon; it checks Carbon is still present and says so. New `highpop-server autoupdate <server> on|off` command.
- Advanced metadata to v1.5.0.

## 1.4.2

- The About page lists RogueAssassin as maintainer.
- Advanced metadata to v1.4.2.

## 1.4.1

- **Same clean look across the remaining tabs.** Emoji in buttons are replaced with words or line icons; the Players moderation form now has separate kick and ban rows; headings on the About page are sentence case; "RCON supported" shows Yes or No; the Files tab explains a missing folder.
- Advanced metadata to v1.4.1.

## 1.4.0

- **Refreshed look.** Graphite surfaces with a single blue accent replace the violet-to-cyan gradients; tighter corners and inputs; button labels are plain words; the dashboard is one compact panel of readings instead of large tiles; the new-server dialog is shorter.
- Advanced metadata to v1.4.0.

## 1.3.3

- Fix: the release-signing script was committed without its executable bit, so the signing job failed again in 1.3.2. The workflow now runs it through `bash` and the mode is corrected. Release files are signed from this version; 1.3.1 and 1.3.2 stay unsigned.
- Advanced metadata to v1.3.3.

## 1.3.2

- Fix: the job that signs release files used a folder name that clashed with the repository's own `assets` folder, so 1.3.1 shipped without signatures. Release files are now signed from 1.3.2 (see 1.3.1 for how to check one); 1.3.1 stays unsigned.
- Advanced metadata to v1.3.2.

## 1.3.1

- **New: signed release files.** Every release file now has a detached GPG signature (`<file>.asc`) from the same key that signs the apt repository (fingerprint `1CC16092E3B11AE7AAA718360101AA059EDB0C8C`), plus `highpop-release-key.asc`. See the install guide for how to check one. The in-app updater still checks the SHA-256 only.
- Advanced metadata to v1.3.1.

## 1.3.0

- **Security: the Web API now listens on this computer only by default.** A new **Allow other computers on the network to connect** setting (and `highpop-server setup --allow-remote`) opts in; slave mode always allows the network. Installs that already had the Web API or slave mode switched on keep working as before. New installs no longer open a firewall rule or need administrator rights for the API until you allow network access.
- Advanced metadata to v1.3.0.

## 1.2.9

- **Security: stronger password hashing.** Web dashboard passwords are now hashed with 600,000 PBKDF2-SHA256 iterations (was 100,000), matching current guidance. Existing passwords keep working and are upgraded automatically the next time each user signs in; nothing needs resetting.
- Advanced metadata to v1.2.9.

## 1.2.8

- Updated the Microsoft runtime packages (SQLite, dependency injection, performance counters) to the 10.0.15 patch release.
- Advanced metadata to v1.2.8.

## 1.2.7

- **New: Snap packaging (not yet published).** `snap/` holds a classic-confinement snap of the desktop app, and a CI workflow builds it on Ubuntu, installs it and starts the app under a virtual display. The Snap Store listing needs a publisher account and a classic-confinement approval first; see `docs/snap-publishing.md`. Inside a snap the update banner now says snapd updates it.
- Advanced metadata to v1.2.7.

## 1.2.6

- **New: signed apt repository for Ubuntu and Debian.** `https://rogueassassin.github.io/HighPop-Rust-Manager/apt` serves `highpop-desktop` and `highpop-server`, so Software Updater and `apt upgrade` keep HighPop current (see the install guide). A fresh install of a downloaded `.deb` registers the repository automatically. Each release publishes it from the release workflow; `scripts/test-apt-repo.sh` and a new CI workflow test the signing, install, upgrade and tamper refusal on Ubuntu.
- **Fix: the update banner on `.deb` and AppImage installs now has an "Open releases page" button.** Those installs are read-only and cannot update themselves, but the banner only said to download the new version and gave no way to do it, so the update looked broken. The wording now says why.
- Advanced metadata to v1.2.6.

## 1.2.5

- **CI: Ubuntu now tests the Linux self-update end to end.** A new workflow installs the latest released desktop tarball, updates it to a build from the PR source through the real updater and checks the program files, `CHANGELOG.md`, user data and staging cleanup (`scripts/test-linux-update.sh`). No change to the app.
- Advanced metadata to v1.2.5.

## 1.2.4

- **Maintenance release.** No code changes; it is the first release that a 1.2.3 install updates to, which exercises the updater that now also refreshes `CHANGELOG.md` and `assets/README.txt`.
- Advanced metadata to v1.2.4.

## 1.2.3

- **Fix: updates now refresh `CHANGELOG.md` and `assets/README.txt`.** The in-app updater swapped the program and added new asset files but left the old release notes and assets README beside it, so an updated install kept showing an old changelog. Both files are now replaced during an update on Windows, and `assets/README.txt` on Linux (the Linux updater already replaced `CHANGELOG.md`). Presets, settings and everything else in `assets` are still never overwritten.
- **UI: narrow windows no longer clip controls.** The server action buttons and the console filter bar wrap onto a second row, dashboard disk cards grow to fit large sizes, muted text is lighter so it passes the WCAG AA contrast ratio on raised surfaces, and icon-only buttons now expose their tooltip as an accessible name for screen readers.
- Advanced metadata to v1.2.3.

## 1.2.2

- **Documentation for v1.2.2.** A new [install guide](docs/install.md) covers the Windows, Linux Desktop (AppImage, `.deb`, `install-desktop.sh`, tarball) and Linux Headless (`.deb`, `install-server.sh`, systemd) installs, with data locations, updates, removal and troubleshooting. The README quick start, roadmap, security policy, contributing guide, admin guide, Linux test plan and `assets/README.txt` were brought up to date.
- **Hardening: the Windows updater only downloads from github.com over HTTPS,** the same rule the Linux updater already applied.
- **Fix: "Start with Windows" failed for normal users.** Windows only lets administrators create a logon task, so turning the setting on as a regular user ended with "Access is denied". HighPop now falls back to the per-user Run entry, which needs no elevation and starts HighPop with the same `--background` option; the Task Scheduler task is still used when HighPop runs as administrator.
- Advanced metadata to v1.2.2.

## 1.2.1

- **The WPF project is retired.** HighPop.Desktop (Avalonia) is the only app for Windows and Linux; the `HighPop` WPF project is removed from the source tree and the solution. The bundled assets (brand icon, presets, `assets/README.txt`) now live in the top-level `assets/` folder, the smoke tests no longer depend on WPF, and `scripts/Test-UiSurface.ps1` now audits the Avalonia views. Nothing changes for users of 1.2.0.
- Advanced metadata to v1.2.1.

## 1.2.0

- **The Windows app is now the Avalonia app.** Windows and Linux share one app, so a feature or fix lands on both at once. `HighPop-vX.Y.Z-win-x64.zip` and `.exe` now contain the Avalonia build: still one `HighPop.exe` with the `assets` folder beside it inside `HPRM`, so nothing else is added to the HPRM folder, and the in-app updater moves existing installs across by itself. Servers and settings are unchanged. The separate `win-x64-avalonia-preview` download is gone. The self-updater and the "start with Windows" Task Scheduler entry moved into the shared core so both apps use the same code, and a second copy of HighPop now shows "already running" as before. The WPF project stays in the source tree for one more release but is no longer built into releases.
- Advanced metadata to v1.2.0.

## 1.1.0

- **Linux installers.** The release now carries: a `.deb` for the desktop app (`highpop-desktop`) and one for the headless server (`highpop-server`, with a systemd service and a `highpop` service user); a single-file AppImage; and two scripts, `install-desktop.sh` (per-user install with a menu entry, SHA-256 checked) and `install-server.sh` (system service under `/opt/highpop-server`, data in `/var/lib/highpop`). CI installs and removes every package on a clean Ubuntu runner before they ship.
- **Where installed copies keep their data.** On Linux, when the app folder is read-only (a `.deb` under `/opt`, an AppImage) or `HIGHPOP_HOME` is set, servers, settings, presets and logs live in `~/.local/share/highpop` (or `HIGHPOP_HOME`) instead of beside the program. Windows and the portable tarball are unchanged. The Linux hosts now also restore the bundled presets at startup.
- **Windows preview of the cross-platform app.** Releases add `HighPop-vX.Y.Z-win-x64-avalonia-preview.zip` beside the normal Windows build, so the new app can be tried on Windows before it replaces the WPF app. The in-app updater ignores it.
- **Linux Desktop app (preview, `HighPop.Desktop`).** A native window for Linux and Windows built on Avalonia, sharing the same view-models and services as the Windows app. This first stage has the server list with live status, start, stop, restart and force stop, uptime, CPU and memory, and the live console, plus Players, Mods, Backups, Config (file editor with history and plugin reload), Rust (custom join domain check, browser tags, server.cfg variables, log directory, telemetry), Automation (lifecycle, recovery, updates, Discord), Schedule (scheduled tasks with an add-task window), Files (browser with rename, delete, download and a text editor), Charts (live CPU, RAM, network and player plots through OxyPlot.Avalonia), Info, Reference (search Rust commands and ConVars), Log watcher (keyword rules), Action log and per-server Settings tabs, a Dashboard page (CPU, RAM, network, disks, server counts) and a Remote machines page (add slaves, start, stop and restart their servers), both reached from the sidebar and the app Settings window (storage, health check, Steam login, Discord, email, crash prediction, Discord bot, Web API, slave mode, UPnP). The desktop app now uses the Windows app's palette, button styles (primary, success, danger) and card look from shared theme files (`HighPop, and the same layout: a brand strip on top, a sidebar with server sort, batch mode and game images, and a server page with the six-group section sidebar and sub-tab strips.Desktop/Themes`). Tested on Ubuntu 26.04 (GNOME): it launched Rust itself and showed its console live. Every tab and the Settings window were checked on screen on the Ubuntu VM (set `HIGHPOP_START_TAB` to open a given tab, `HIGHPOP_OPEN_SETTINGS=1` to open the Settings window and `HIGHPOP_START_PAGE=dashboard|machines|support` to open a page, for screenshots). The Settings window now ends with user management (add users, role, enable, token, password, delete, audit log), and a Support page has the version and update check, a health summary and the redacted support bundle export. Closing the window asks whether to keep HighPop running in the tray or exit, the tray icon has Open and Exit (a desktop with no system tray, such as stock GNOME, shows none), and a first-run welcome dialog appears until "Don't show this again" is ticked. Servers on connected remote machines are listed under REMOTE in the sidebar and open a page with status, start, stop, restart and a live console (set `HIGHPOP_DEMO_REMOTE=1` to show a sample one for screenshots). On Linux the app updates itself: a banner in the sidebar offers "Install update" when a newer release has a `HighPop-vX.Y.Z-linux-x64.tar.gz` asset with its `.sha256`; the download is checked against that hash, unpacked beside the app, swapped in by a small script after the app exits (user files under `assets` are never overwritten) and the app restarts. The release workflow now builds and attaches that Linux tarball (plus a headless `HighPop-vX.Y.Z-linux-server-x64.tar.gz`) after the Windows release is published, and CI builds, checks and packages the Linux projects on Ubuntu; a release made before this has no Linux asset, so it offers no update (`HIGHPOP_DEMO_UPDATE=1` shows the banner for screenshots).
- **Linux Desktop now has every server tab in the same layout as Windows:** Console, Players (live list, tools, chat and reports, moderation, history, statistics, activity), Settings, Rust, Config files, Mods, Automation, Schedule, Backups, Log watcher, Info, Charts, Action log and Files, with the shared line-icon set and theme.
- **Three variants by design:** Windows (WPF today, to be replaced by the Avalonia app once it has every page), Linux Headless (`HighPop.Server`) and Linux Desktop (`HighPop.Desktop`). The view-models moved to a new UI-neutral `HighPop.UI` library, and dialogs, pickers, the clipboard and the UI thread now go through small interfaces that each toolkit implements.
- **Headless Linux host (`HighPop.Server`, preview).** A console program that runs HighPop without a window: it reattaches to running servers, resumes crash recovery, auto-starts profiles, serves the Web API and exits cleanly on SIGTERM while Rust keeps running. Commands: `run`, `setup`, `list`, `add`, `install`, `start`, `stop`, `restart`. `scripts/highpop-server.service` is a ready systemd unit. Tested on Ubuntu 26.04: add, auto-start, stop and start through the Web API, host exit with Rust still running, and reattach after a host restart.
- **Linux groundwork (not a Linux release yet).** The portable code now lives in `HighPop.Core`, which builds for plain `net10.0`, and every Windows-only call is guarded so it cannot crash on Linux. On Linux: saved secrets use AES-256-GCM with a private key file (`~/.config/highpop/secret.key`); CPU, memory and network come from `/proc`; SteamCMD installs from Valve's `tar.gz`; Rust starts with its native library path set; Oxide installs from `Oxide.Rust-linux.zip` with the same SHA-256 check; firewall and RAM-cap settings explain what to do by hand instead of failing. Installing Carbon from HighPop is blocked on Linux until its Linux layout is tested. The Windows app behaves as before.

- Advanced metadata to v1.1.0.

## 1.0.18

- **Fix: a server could refuse to start after HighPop reloaded its profile.** Loading, importing or cloning a profile added the saved server.cfg variables on top of the four defaults, so after a reload every variable appeared twice and start validation stopped Rust with "Each server.cfg variable may appear only once". Loading now replaces the defaults, and profiles already saved with doubled variables are repaired the next time HighPop opens them (the last copy, which holds your saved value, is kept).
- Advanced metadata to v1.0.18.

## 1.0.17

- **Update all plugins in one click.** The RogueRust plugin catalog has an "⬆ Update all (N)" button that updates every installed plugin with a newer version, one after another, instead of pressing Update on each. Plugins you have not installed are never added and up-to-date ones are not reinstalled. If one fails, the rest still update and the status line names the failure. Each update keeps the same checks and backups as a single install.
- **No more lag or memory growth when a server floods its console.** When Rust, Oxide, Carbon or a plugin prints faster than the console can show, HighPop now keeps only the newest 2,000 waiting lines (the most the console displays) and adds one line saying how many it skipped. Before, every line waited in memory, so a flood made HighPop use more and more RAM and stop responding. The full output is still in the server's own log files.
- **Runaway logs no longer stall the start.** Before each start, a log larger than 64 MB goes into the start archive as its last 64 MB only (named `….last-64MB.log`), and the start message says which logs were cut. Before, HighPop zipped the whole file, so a 26 GB Carbon log held the start for a long time.
- **Warning when a running server's logs pass 1 GB.** HighPop checks the Rust, Oxide and Carbon log folders about once a minute and, once per run, names the largest file in the console and in your notifications. A log that size almost always means a plugin is printing in a loop.
- Advanced metadata to v1.0.17.

## 1.0.16

- **Verified Oxide and Carbon downloads.** Both frameworks now come from their official GitHub releases (`OxideMod/Oxide.Rust` and `CarbonCommunity/Carbon`) and are checked against the size and SHA-256 that GitHub publishes for the file before anything is extracted. A download from another address, a mismatched file or a release with no published SHA-256 is refused and the server folder is left untouched. uMod's public download pointed to the same Oxide file, so the installed build does not change.
- The Carbon archive is now checked for `Carbon.dll` and its `winhttp.dll` loader before extraction, as the Oxide archive already was.
- Advanced metadata to v1.0.16.

## 1.0.15

- **Discord bot now refuses actions when no admin user IDs are set.** Before, an empty "Admin User IDs" list let anyone in the channel press Start/Stop/Restart/Update or run `!cmd` RCON commands. Add your Discord user ID in Settings → Discord Remote Control Bot to keep using the buttons and commands; Settings and the bot status show a warning until you do.
- **Web API hardening.**
  - The firewall rule HighPop adds for the Web API port now only admits the local network, and is removed when the API stops or changes port. To reach the API from the internet, open the port yourself, ideally behind a VPN or an HTTPS proxy.
  - Repeated wrong tokens are slowed down, and an address is locked out for 10 minutes after 10 failures.
  - Request bodies are limited to 64 KB, and error replies no longer include internal exception text.
  - Restoring a backup through the API is refused while the server is running.
- **No more silent loss of server profiles.** If `servers.json` cannot be read, HighPop keeps a copy (`servers.json.unreadable-<time>`) and does not replace it with an empty list. If saved passwords cannot be decrypted (for example after moving to another Windows account), a copy is kept as `servers.json.undecryptable-<time>`. `machines.json` gets the same protection.
- **Log Watcher:** HighPop's own "[LogWatch] … triggered" lines no longer re-trigger the rule, which could loop forever with a 0-minute cooldown. Player chat can no longer trigger Stop or Restart rules. A rule fires once when two matching lines arrive at the same moment.
- **Health checks:** only one check runs at a time, so a slow recovery restart is not interrupted by the next check. If the recovery restart fails, the console and Discord now say so instead of leaving the server down silently.
- The auto-save, update-check and system-metrics timers can no longer crash the manager on an unexpected error.
- Internal: split the server page's view-model into one view-model per page (Backups, Config, Mods, Players, Rust settings, Monitoring, Automation). Pages that are never opened no longer build their state.
- Advanced metadata to v1.0.15.

## 1.0.14

- Fixed "This PlotModel is already in use by some other PlotView control" errors after logging back in over RDP. When the server page was rebuilt, the old Charts page still held the server's charts, so the new one could not show them. The Charts page now takes the charts only while it is on screen and releases them when hidden.
- Rewrote the README with screenshots of the server workspace and dialogs. Moved the detailed reference (WebRCON, players, configuration, mods, storage layout) to `docs/`, removed the outdated v0.8 audit and refreshed the roadmap and contributing guide.
- Advanced metadata to v1.0.14.

## 1.0.13

- Reworked the server page. The 14 tabs are now six groups in a sidebar: Console, Players, Configure, Automation, Monitoring and Files, each with its pages along the top. The colours are calmer and the active page is easier to see.
- The server page loads faster and switching servers is about five times quicker (about 15 ms instead of 65–100 ms in testing). Each page is now built the first time it is opened instead of all 14 at once. Switching servers only refreshes the page on screen.
- Charts are redrawn only while the Charts page is open.
- Once the console holds 2,000 lines, dropping the oldest line no longer searches the whole filtered list, which cuts UI work on busy servers.
- When HighPop has been minimised or in the tray for 10 seconds it compacts memory and returns idle pages to Windows. In testing its RAM use while minimised dropped from about 205 MB to 55 MB. Opening the window again brings back only what is shown.
- Removed a hidden copy of the automation settings from the Settings page. Everything it held is on the Automation page.
- Fixed servers being duplicated on every launch when `servers.json` contained a server with a missing, invalid or repeated Id (for example after hand editing). The repaired Ids are now saved straight away.
- Updated Microsoft.Data.Sqlite and Microsoft.Extensions.DependencyInjection to 10.0.14, and removed the unused Microsoft.CodeAnalysis.CSharp package. No known vulnerable or deprecated packages remain.
- Advanced metadata to v1.0.13.

## 1.0.12

- Added a **Command / 💬 Chat** switch next to the Console input. In Chat mode, whatever you type goes to every player as in-game chat. In Command mode the box runs Rust console commands as before, so chat needs `say` first, for example `say This is a test`.
- Typing plain text in Command mode used to be sent to Rust as a command named after its first word. Rust ignores unknown commands without replying, so the console only showed "No response from the Rust server within 8s". HighPop now checks the first word against the Rogue Rust Reference before sending and says straight away that it is not a Rust command, and how to message players instead. The line is still sent in case a plugin handles it. Carbon, Oxide and Harmony commands (`c.`, `o.`, `carbon.`, `oxide.`, `umod.`, `harmony.`) are not flagged.
- Advanced metadata to v1.0.12.

## 1.0.11

- Fixed in-game `say` from the Console tab not reaching players. Rust ignores commands written to its standard input, but HighPop used that input whenever the console was not connected to WebRCON, and logged the message as sent. Rust commands now always go over WebRCON. The console connects on demand, and the process console is only a last resort, with a warning that it may not arrive.
- `say` is now confirmed: Rust broadcasts every chat line to WebRCON clients, so the console reports **Delivered in game**, or warns when Rust accepted the message but did not broadcast it (for example, a plugin blocking `OnServerMessage`).
- Fixed WebRCON failing for RCON passwords containing symbols such as `! $ + = @`. HighPop percent-encoded the password, but Rust compares the raw request path without decoding it. Passwords are now sent as typed. Passwords a URL cannot carry at all (spaces, `" # % / ? \` and non-ASCII) are reported with the reason instead of being retried every few seconds. WebRCON connection errors now say why they failed.
- Background commands (scheduled broadcasts, restart warnings, Web API, Discord and stop requests) also use WebRCON first for Rust.
- Removed the `+rcon.enabled 1` launch argument; Rust has no such command (the server log reported it as not found).
- Players tab:
  - A live server strip from `serverinfo`: players, queue, joining, server FPS, entities, memory, uptime and in-game time.
  - Player rows now show health, IP address, Steam Family Sharing (with the owner's account) and the anti-hack violation level, with buttons to open the Steam profile, copy the Steam64 ID and choose a teleport destination.
  - New **Player tools** tab:
    - A give menu: 131 common items in categories with search, or any short name, with an amount, quick amounts and an optional skin ID. Items go to the selected player, or to everyone online after a confirmation.
    - Mute and unmute, team info, unlocking or resetting blueprints, clearing an inventory, kill, and teleporting one player to another.
    - Adding or removing moderators (saved with `server.writecfg`) and queue skip.
    - Saved loadouts, and the mute and Rust ban lists.
    - Rust's reply to each command is shown in the panel. Destructive actions ask for confirmation first.
  - New **Chat & reports** tab: live in-game chat over WebRCON (starting with the last 50 lines), a message-all box with delivery confirmation, and F7 player reports as they arrive (reports are also written to the console).
  - Every tool targets a player's Steam64 ID when it is known, quotes names, and validates item short names, amounts and loadout names, so typed values cannot inject a second console command.
- Smoke coverage: the fake WebRCON server now compares the raw password path the way Rust does, using a password with symbols, and broadcasts `say` as chat. New tests cover `say` delivery and blocked messages, the chat relay, password validation, the player-tool command builders, the item catalog, the `serverinfo`, `playerlist` and F7 report parsers, and numeric broadcast types. Advanced metadata to v1.0.11.

## 1.0.10

- Fixed the Console not following new output after reconnecting over Remote Desktop, unlocking the session or restoring the window: with **⬇ Auto scroll** on, it now re-renders and jumps to the newest line on its own instead of needing a manual scroll.
- Auto scroll now scrolls the console's own scroll viewer to the end after layout, once per batch of lines, instead of calling `ScrollIntoView` for every line. This keeps it at the true end with long wrapped lines, filter changes, the 2,000-line trim and window resizes, and cuts the UI work during heavy log bursts.
- Advanced metadata to v1.0.10.

## 1.0.9

- Added custom join domain support. **Server → Settings → Public join domain** (for example `rust.example.com`) launches Rust with `+server.favoritesEndpoint`, so favourites follow the domain through IP and port changes, as Facepunch documents.
- Added **Server → 🦀 Rust → Custom join domain → Check DNS**. It queries Cloudflare DNS-over-HTTPS for the A and `_rust._udp` SRV records and compares them with this network's public IPv4. It reports names that do not exist, Cloudflare-proxied (orange-cloud) addresses, private or CGNAT addresses, IP mismatches, missing or duplicate SRV records, and SRV ports that are not the game port, and shows the `client.connect` command to share.
- Added [docs/custom-domains.md](docs/custom-domains.md): Cloudflare, GoDaddy, Namecheap, Porkbun, Route 53, Google Cloud DNS and BIND setup, router ports, dynamic-IP updates through the Cloudflare API, hairpin-NAT testing and troubleshooting.
- Invalid public join domains are rejected before Rust starts.
- Fixed the v1.0.8 CI and release packaging check, which still required the retired `rust_vanilla_1000`/`6000` presets.

## 1.0.8

- Retired the eleven `Vanilla map 1000`–`6000` presets. Rust already scales every `*.population` convar (animals, livestock, sea life, birds, vehicles, trains) by map area, so the presets only replaced vanilla defaults with inflated values (for example 12 rowboats and 5 minicopters per km²) and wrote six `npc.vendor_*` convars that do not exist in Rust. **Vanilla community** and **High-population community** remain.
- Existing installs remove the retired presets on startup only while they are byte-identical to the copy HighPop deployed; a preset you edited is kept as a custom preset.
- New servers no longer start with `bear.population` and `wolf.population` rows (`wolf.population` was replaced by `wolf2.population` in Rust). Untouched seed rows are dropped from existing servers unless `server.cfg` sets them.
- Fixed `server.cfg` inline comments leaking into the variable editor: `bear.population "2"   # ~50` now reads as `2`. Trailing `#`/`//` comments are ignored after a quoted value, or after whitespace in an unquoted one, and doubly-quoted values such as `"\"1\""` read as `1`.
- Saving the Rust workspace now writes every active line as `name "value"` with no inline comment; an existing inline comment is moved to its own line directly above.
- CI and release packaging verify the retired presets are no longer shipped. Added smoke coverage for comment/quote parsing against real-world lines, canonical save output, seed-row cleanup and safe preset retirement. Advanced metadata to v1.0.8.

## 1.0.7

- Fixed in-game chat over WebRCON lagging or appearing to hang. Rust sends no correlated reply to `say`, so every message waited out the full 10-second response timeout. Commands that never reply (`say`, `global.say`, `chat.say`, `quit`) now complete as soon as they are sent.
- Removed the server workspace lock that was held across every WebRCON round-trip. Console commands, quick commands, moderation actions and the player-list refresh now run concurrently, with replies matched by identifier, instead of queuing behind a slow or reply-less command.
- The Console **Send** and quick-command actions no longer disable themselves while a reply is pending, so several messages can be sent back to back.
- Background commands (scheduled broadcasts, restart/update warnings, Web API, Discord, log-watch actions and Oxide save/quit) reuse one persistent WebRCON channel per running server instead of opening and authenticating a new WebSocket for each command, and reconnect once automatically if Rust closed it.
- WebRCON replies to background commands on Oxide servers (such as RogueRust diagnostics) now appear in the Console tab instead of being discarded.
- WebRCON connections are verified with a read-only `serverinfo` probe, so a wrong RCON password reports a failed connection instead of looking connected until the first command.
- Hardened the WebRCON client: positive-only request identifiers (Rust reserves 0 and -1), single-frame receive fast path with a reused buffer, an 8 MB message cap, IPv6 host formatting, and idempotent disposal.
- Added the **RogueRust plugin catalog** to Server → Mods, backed by `plugins.roguegaming.com.au`: browse all published plugins by category, see installed vs. current versions, open documentation, and install/update a plugin into the active Oxide/Carbon plugins folder with host-locked HTTPS downloads, `[Info]` validation, atomic replacement, and five rollback copies per plugin.
- Centralised the Rogue Gaming hosts (`api.roguegaming.com.au`, `plugins.roguegaming.com.au`) with exact-host HTTPS checks shared by the Rust Reference and plugin catalog.
- Added smoke coverage for reply-less WebRCON commands, wrong-password rejection, concurrent reply correlation against a loopback WebRCON server, plugin catalog parsing/trust rules, `[Info]` version detection, and endpoint host checks. Advanced application and documentation metadata to v1.0.7.

## 1.0.6

- Fixed Oxide stops appearing frozen by keeping **Force Stop PID** available throughout the `Stopping` phase and allowing it to cancel the active graceful wait.
- Captured the exact Rust PID and process start time at launch/reattach, then used that verified identity for bounded process-tree termination and the Windows `taskkill /T /F` fallback without risking a recycled PID.
- Prevented Start and Install/Update from becoming available after a failed stop while the tracked Rust PID is still alive; Force Stop remains available for recovery.
- Reduced Force Stop's command/exit grace window so an unresponsive Oxide server reaches forced termination quickly while still receiving `server.save` and `quit` first.
- Added an emergency PID termination path when a stuck graceful-stop operation does not release its lifecycle lock, and moved process-tree killing off the UI thread.
- Reworked SteamCMD bootstrap downloads to stream directly to disk instead of buffering the ZIP in memory, with byte progress, extraction status, staged Rust download/verification progress, elapsed-time heartbeats, and completed-process disposal.
- Kept SteamCMD UI updates asynchronous, coalesced network/chart rendering, and reduced active performance-chart refreshes to five-second intervals while retaining two-second metric history samples.
- Improved Settings with clearer storage/runtime guidance, inline save/open status, Explorer shortcuts for server, backup, and shared SteamCMD folders, and validation for Web API/SMTP ports, health thresholds, and CPU/memory percentages.
- Added smoke coverage for SteamCMD progress formats and manager-owned PID identity validation, and advanced testing metadata to v1.0.6.
- Fixed the whole manager freezing ("Not Responding") when Stop or Force Stop was used on an Oxide server. The one-shot WebRCON client used for `server.save`/`quit` was disposed with a blocking wait on the UI thread, whose async close could only finish on that same thread. RCON teardown is now non-blocking, all RCON awaits use `ConfigureAwait(false)`, and Start/Stop/Force Stop run off the UI thread.
- Added a shared `UiDispatcher` helper and replaced blocking `Dispatcher.Invoke` calls in status, lifecycle, player, RCON, mod, remote-machine and settings handlers with non-blocking dispatch, so background events can never stall waiting on the UI.
- Background services (process events, Web API, Discord, scheduler, crash prediction, auto-save) now read an immutable server snapshot instead of marshalling to the UI thread, removing a blocking UI round-trip for every console line.
- Removed blocking waits from manager exit and Settings: the Discord bot (up to 6 s), remote-machine polling (up to 8 s), crash prediction (3 s) and RCON disposal (3 s) no longer hold the window, and Web API/firewall registration plus the Windows startup task now run in the background.
- Restarts (manual, scheduled, daily and wipes) now wait for the old Rust process to exit and its game/query/RCON ports to free (up to 30 s) instead of a fixed 3-second delay, and a manual restart is cancelled if the server is still running after the stop attempt.
- Pre-flight cleanup of leftover `RustDedicated.exe` processes is now asynchronous and disposes every process handle it inspects.
- Added a smoke test that reproduces the Oxide stop deadlock (disposing a connected WebRCON client on a blocked UI-style thread).

## 1.0.5

- Fixed the Reference result template's read-only `DefaultText` binding repeatedly throwing WPF dispatcher exceptions when command/ConVar results became visible, and added a non-modal recovery guard plus CI audit for inline `Run.Text` bindings.
- Fixed Oxide/uMod shutdowns becoming stuck in `Stopping` when redirected standard input is intentionally disabled and WebRCON cannot complete a clean exit.
- Made Force Stop interrupt an active graceful-stop wait immediately instead of queuing behind its full timeout.
- Retained live process identity until Rust is confirmed exited, added bounded process-tree retries plus a Windows `taskkill` fallback, and kept failed terminations attached so administrators can retry without restarting HPRM.
- Added an on-demand Rogue Rust Reference tab backed by `api.roguegaming.com.au`, with searchable command/ConVar metadata, execution scopes, descriptions, defaults, safe console insertion, and an offline cache.
- Advanced application, portable package, documentation, and smoke-test metadata to v1.0.5.

## 1.0.4

- Fixed the repeated WPF/DirectWrite `TextAnalyzer.GetGlyphs` crash loop reported by v1.0.3 when a virtualized console-style list receives text Windows cannot shape safely.
- Added a shared UI text boundary that replaces malformed UTF-16 surrogate data, removes unsafe controls, and caps individual rendered console lines at 16 KiB while leaving authoritative Rust logs on disk untouched.
- Simplified console shaping to the Windows-provided Consolas font with kerning and standard ligatures disabled, reducing font-fallback work under heavy server output.
- Added non-modal, rate-limited recovery for DirectWrite text failures: HPRM quarantines only its in-memory console/audit display entries instead of producing a repeated error-dialog storm or affecting the Rust process.
- Added smoke coverage for malformed UTF-16 and oversized plugin output, and advanced testing metadata to v1.0.4.

## 1.0.3

- Added the Rust Livestock Update's verified `cow.population` and `sheep.population` controls to every vanilla map preset from 1000 through 6000 while retaining every existing preset value.
- Kept livestock population independent of player slots: both controls use Rust's per-square-kilometre density model, so total herds scale naturally with map area.
- Extended bundled preset upgrades to merge newly introduced keys into operator-edited built-in presets without replacing or removing any existing local value.
- Reduced idle monitoring overhead by refreshing fixed-drive capacity every 30 seconds instead of every two seconds and preventing overlapping system/process metric samples.
- Advanced application, package, documentation, and smoke-test metadata to v1.0.3.

## 1.0.2

- Replaced command-local WebRCON reads with a continuous receive loop and request-ID correlation, keeping unsolicited Rust console/chat packets separate from command responses like established Rust RCON clients.
- Switched online-player polling to the fully qualified `global.playerlist` command and retained WebRCON as the authoritative source for player identities, Steam IDs, ping, and connected time.
- Hardened player-list parsing for wrapped, nested, case-insensitive, prefixed, numeric-ID, proxy-alias, and empty-array responses without weakening malformed-payload rejection.
- Made a dropped player-query connection immediately update the visible WebRCON state and enter the existing bounded reconnect workflow instead of remaining falsely connected.
- Kept Steam A2S as a fallback only when WebRCON cannot provide a readable player list, and removed the remaining nullable firewall build warning.

## 1.0.1

- Fixed in-app updates installing only `HighPop.exe` and omitting new external assets such as the eleven map-size presets.
- Embedded the shipped presets in the executable so existing v1.0.0 installations automatically restore missing preset files on their first v1.0.1 start.
- Added managed preset hash tracking: missing and unchanged built-in presets update automatically, while custom and locally edited presets remain untouched.
- Updated the self-updater to validate and stage `HPRM/assets/**` from the release ZIP and merge missing packaged assets without deleting runtime data or operator-created files.
- Made preset application retain exactly one active assignment per managed `server.cfg` key, comment older duplicates for auditability, and synchronize HighPop's variable workspace before the next launch.
- Moved Vanilla console reporting to the same single authoritative `RustDedicated.log` path as Oxide; Carbon retains its richer process-stream console.
- Hardened online-player discovery with case-insensitive/wrapped WebRCON payload parsing, tolerant response identifiers, serialized refreshes, Steam A2S fallback, reconnect handling, and a visible player-query status.

## 1.0.0

- Promoted the completed testing work as the v1 stable HighPop Rust Manager release line.
- Added eleven editable vanilla map presets from 1000 through 6000 in 500-unit increments, with the independent 150-player vanilla default, fixed wildlife densities, area-scaled vehicle targets, vendor defaults, and synchronized profile/launch settings.
- Made preset ordering deterministic, expanded the preset UI guidance and new-map warning, and added build/package checks for the full preset set.
- Hardened Windows Firewall setup with an explicit elevation preflight, friendly Windows service/Group Policy/COM diagnostics, bounded rule names, COM cleanup, per-server opt-out controls, and warning-level reporting when elevation is the only blocker.
- Added per-server `.hprm-server.json` export/import, import-time relinking for moved Rust installations, collision-safe port reassignment, new profile identities, runtime-state reset, schema validation, and explicit exclusion of plaintext credentials.
- Added transactional start/restart log archiving for Rust, Oxide, and Carbon. Completed logs are zipped beneath `assets/logsbackup/<server>/` with date-and-time filenames, source files are removed only after the ZIP succeeds, and only the latest two start archives are retained per server.
- Centralized the shared SteamCMD installation at `assets/SteamCMD` for every managed server, including automatic migration from the previous `assets/data/steamcmd` location.
- Updated the source-build guide with a safe process-scoped PowerShell execution-policy bypass for unsigned local build scripts.
- Confirmed the self-contained .NET 10 Windows x64 build for Windows 10/11 and Windows Server 2012 through 2025 where the selected .NET/Windows lifecycle combination remains supported; Windows 7 and Windows Server 2008 R2 are not supported by the current runtime.

## 0.9.0

- Promoted the tested multi-server, lifecycle, portable-layout, RogueRust channel, performance, and framework-management work to the production release line.
- Added an explicit startup update prompt while retaining four-hour background checks, the title-bar update badge, and the manual About-page check.
- Kept in-place updates SHA-256 verified, with graceful running-server shutdown, executable replacement, automatic restart, failed-swap detection, and a manual-release fallback.
- Fixed Oxide console duplication at its source by launching it with valid hidden Windows console handles and using one fresh `RustDedicated.log` feed; Carbon retains its process-stream console.
- Corrected Oxide version reporting to use the current Rust compatibility extension and pinned framework installation to uMod's public Rust channel.
- Finalized the minimal `HPRM/HighPop.exe`, `HPRM/assets/**`, and `HPRM/CHANGELOG.md` portable release package.

## 0.8.5

- Added a persisted per-server RogueRust release channel: Stable for production servers and Testing for development servers.
- Switched RogueRust installation to the public Stable/Testing update manifests, with channel validation, trusted release URL validation, SHA-256 verification, transactional installation, and rollback.
- Pass the selected RogueRust manifest into each Rust process so extension self-updates remain on the server's chosen channel after restart.
- Added channel-aware status, action logging, guidance, cloning, and smoke coverage.
- Reduced the portable ZIP to `HPRM/HighPop.exe`, `HPRM/assets/**`, and `HPRM/CHANGELOG.md`, with CI rejecting unexpected packaged files.
- Refocused the README on HighPop's current capabilities, installation, layout, security, RogueRust channels, and operator workflow; release history remains in this changelog.
- Reviewed current manager capabilities and added the remaining high-value operational gaps to the roadmap.
- Removed the legacy “optimize system RAM” launch option, which forced a blocking full garbage collection and trimmed every Windows process working set before starting Rust; Windows and .NET now manage memory normally without the launch pause or system-wide churn.
- Fixed Oxide console reporting by de-duplicating lines mirrored across stdout, stderr, and `RustDedicated.log`, while retaining legitimate repeated messages from the same source.
- Added live `RustDedicated.log` tailing as a console fallback so Oxide output remains visible when its redirected process streams are incomplete.
- Pinned Oxide installation to uMod's official latest public Rust channel (`download?tag=public`) and retained archive-content validation before extraction.
- Corrected Oxide detection to report the current `Oxide.Rust.dll` compatibility version instead of the independently versioned Oxide Core assembly.
- Split live console ingestion by framework: Carbon retains its formatted process-stream console, while Oxide switches to the authoritative live `RustDedicated.log` feed as soon as it becomes available.
- Stopped redirecting stdout and stderr for Oxide launches after confirming that Oxide mirrored those redirected streams back into `RustDedicated.log`; each launch now preserves the previous log and consumes one fresh logfile from byte zero.
- Gave Oxide a real hidden Windows console with no redirected standard handles, eliminating its `ERROR_NOT_SUPPORTED` output fallback that registered duplicate logfile reporting; Oxide commands now use WebRCON while Carbon retains redirected console input/output.

## 0.8.2

- Expanded new-server creation so Game, Query, WebRCON, and Rust+ ports are editable, checked against saved profiles and active Windows listeners, and can be reassigned together.
- Added the same conflict validation to existing profiles, blocked persistence of invalid legacy collisions, prevented shared installation directories, and assigned verified free ports to clones.
- Reworked console ingestion with bounded UI batches, source and severity parsing, ANSI cleanup, pause/resume, export, recycling virtualization, and bounded duplicate tracking.
- Restored server reporting after process reattachment by tailing the active Rust log with truncation and rotation handling.
- Made firewall and UPnP port setup transactional, including rollback and visible failure reporting; UPnP now includes WebRCON.
- Avoided unchanged encrypted profile rewrites during periodic autosave and captured UI-owned profile state safely.
- Added a shared portable-package builder and CI validation. The ZIP now extracts to `HPRM/HighPop.exe` and `HPRM/assets/**`, while the standalone executable remains available.
- Moved managed Rust installations to `HPRM/Servers/**`, with conflict-safe migration from the former `HPRM/assets/servers/**` layout and automatic saved-path repair.
- Corrected new-server paths to `HPRM/Servers/<server-name>` without an intermediate `rust` folder, and safely flattened paths created by the earlier v0.8.2 testing build.
- Added server-specific Windows Explorer shortcuts for server files, Rust configuration/logs, and the active framework's root, plugins, configs, and extensions.
- Made mod-folder controls framework-aware: Carbon never exposes or creates Oxide folders, Oxide never exposes or creates Carbon folders, and ambiguous dual-framework installs expose neither.
- Reduced idle UI and serialization work by rebuilding live performance charts only for the selected server and changing unchanged-profile autosave checks from five to fifteen seconds; application shutdown still saves immediately.
- Fixed unobserved WebRCON shutdown faults by replacing the timed-out synchronous close handshake with an awaited, cancellation-bounded close-output operation that observes remote disconnect errors.
- Expanded the multi-server smoke matrix for invalid, conflicting, and independently allocated port sets.

## 0.8.1

- Added a deterministic lifecycle coordinator with separate persisted desired state and observed phase, monotonic generations, operation IDs, initiators, reasons, and transition timestamps.
- Made explicit Stop persist stopped intent before process shutdown and invalidate older queued Start, restart, update, wipe, health, scheduler, Discord, REST, wake-on-demand, and log-rule work.
- Preserved explicit running intent across manager restarts while keeping legacy profiles stopped unless Auto-start is independently enabled.
- Routed Auto-start, Always-on recovery, scheduler, health checks, log rules, wake-on-demand, Discord, REST, update workflows, and UI controls through lifecycle-labelled operations.
- Added visible lifecycle detail and distinct Starting, process-running, Rust-ready, WebRCON-ready, Recovering, Maintenance, Degraded, and Faulted phases.
- Added smoke coverage for legacy migration, verified reattachment, persisted-running recovery, manual-stop precedence, and stale generation rejection.
- Added lifecycle deadlines, runtime cancellation for superseded starts, and a bounded 32-entry durable operation-result journal.
- Separated process, Rust-ready, WebRCON-ready, and player-sample health timestamps and exposed them in a local Support health summary.
- Replaced fixed WebRCON retry polling with bounded exponential reconnect delays and jitter, cancelled when newer lifecycle intent wins.
- Added a redacted ZIP support bundle containing an explicit-safe profile summary, lifecycle history, health signals, environment details, and bounded recent logs.

## 0.8.0

- Fixed duplicate Rust custom-variable rows: reload now takes the latest active `server.cfg` assignment case-insensitively, and save retains only one active assignment while preserving older duplicates as audit comments.
- Reworked close/reopen continuity: close-to-tray retains full management, explicit manager exit detaches without stopping Rust, and reattachment verifies PID, start time, and executable path before restoring monitoring.
- Added WebRCON fallback for commands sent to a reattached Rust process, whose original redirected console cannot be recovered by Windows.
- Replaced the legacy Windows Run entry with a per-user Task Scheduler logon task that launches HighPop directly in background mode.
- Restyled the close/exit dialog with the shared HighPop brand palette and clear background-versus-exit behavior.
- Established `main` as the production branch and `testing` as the integration/release-candidate branch, with CI running on both.
- Reworked Stop into an explicit `server.save` → `quit` sequence with a configurable 15–600 second timeout, and reworked Force Stop to save, request immediate exit, then enforce process termination after five seconds.
- Locked direct Install/Update while Rust is running and expanded safe live-update monitoring with configurable in-game countdown broadcasts before the save/stop/update/restart workflow.
- Applied the graphite, violet, and cyan Rogue ecosystem identity to the shared application palette, headers, cards, navigation, selections, and lifecycle command deck.
- Corrected lifecycle policy so `Always-on` protects only a server HighPop deliberately started or reattached; opening the manager no longer starts a stopped always-on profile unless `Auto-start` is separately enabled.
- Added smoke coverage for the startup-policy boundary to prevent `KeepOnline` and `AutoStart` from becoming coupled again.
- Extended the verified RogueRust installer to support both frameworks: Oxide/uMod installs to `RustDedicated_Data/Managed`, while Carbon installs to `carbon/extensions`.
- Made dual-framework updates transactional with automatic full-operation rollback, exact per-target backup copies, bounded retention, stricter Carbon detection, and failure-path smoke coverage.
- Replaced the legacy HighPop artwork with a cleaner Rogue ecosystem-aligned icon, banner, in-app wordmark, and splash system.
- Carried forward the v0.7 custom-variable workspace and visual refresh as the foundation of the v0.8 automation and portability milestone.

## 0.7.0

- Rebuilt Rust custom variables as an observable workspace so add/remove/edit operations update immediately instead of relying on a full view refresh.
- Added variable filtering, pending-change counts, automatic timestamped `server.cfg` rollback copies, and a Save + apply-live action for running Rust servers.
- Added first-class RogueRust extension installation/update from the latest public GitHub release, including SHA-256 verification and rollback copies of replaced DLLs.
- Added RogueRust installed-version detection and one-click `roguerust.version` / `roguerust.readiness` diagnostics.
- Refined cards, spacing, status pills, hierarchy, and the Mods workspace while retaining HighPop's lightweight native WPF design.
- Updated the roadmap after comparing HighPop with AMP, GameServerApp, LinuxGSM, and Pterodactyl workflows.

## 0.6.0

- Added an always-on production policy, enabled by default, that resumes Rust with HighPop and never shuts it down merely because the player count is zero.
- Kept always-on Rust processes running when the desktop manager closes or updates, then reattached to their persisted process IDs on the next launch.
- Made unexpected-exit recovery persistent across failed starts, with server-level crash history and exponential backoff capped at five minutes to avoid resource-heavy crash loops.
- Kept planned manual and scheduled stops authoritative while handing failed restart, update, and wipe starts back to always-on recovery.
- Hardened scheduled task execution so pre-action lookup/gate failures cannot leave tasks stuck as running or leak per-server locks.
- Added scheduler health timestamps, failure counts, execution duration, corrupt-file quarantine, and repair of missing recurring next-run values.
- Added usable one-time schedules for the next occurrence of a selected time.
- Updated templates, cloned server profiles, smoke coverage, roadmap, and release metadata for HighPop v0.6.0.

## 0.5.0

- Prevented slow Rust startup from being treated as a WebRCON freeze or an empty server by adding readiness detection, configurable startup grace, and fresh-player-sample requirements.
- Extended automatic WebRCON startup handling from a fixed one-minute loop to configurable first-attempt and retry windows (60 seconds and 15 minutes by default).
- Made periodic Rust update checks non-destructive: HighPop now compares installed and current Steam branch build IDs before stopping a live server.
- Added process exit codes, uptime, requested stop reasons, hard RAM-cap warnings, and protection against stale exit callbacks removing a replacement process.
- Extended graceful Rust shutdown from 5 to 30 seconds before HighPop force-closes the process.
- Corrected custom-window maximize sizing to use the Windows monitor work area so the manager and settings window no longer extend behind the taskbar.
- Applied the Files-page orange/brown selection palette to dropdowns throughout the manager.
- Began roadmap Stage 5 with an opt-in, versioned local Rust telemetry stream and per-server age/storage retention controls.

## 0.4.0

- Made the identity's `cfg/server.cfg` authoritative for Rust custom variables and added explicit reload, save, and open-file controls.
- Added safe parsing of existing active `server.cfg` assignments so HighPop displays operator-defined variables instead of only its starter rows.
- Preserved comments and unrelated settings while updating changed rows, disabling removed assignments, and adding new enabled variables in a managed block.
- Added one-time migration of HighPop's v0.3 managed block from `serverauto.cfg`; existing `server.cfg` values win and unrelated `serverauto.cfg` content is retained.
- Added regression coverage for config loading, precedence, migration, preservation, disabling, input validation, and idempotent writes.
- Added a direct self-contained Windows executable, ZIP package, per-file SHA-256 checksums, and a machine-readable release manifest to the release workflow.
- Added optional Authenticode signing through repository secrets while keeping unsigned local/community builds supported.
- Automated version-tag and GitHub Release creation when a previously unreleased project version reaches `main`.
- Split the remaining roadmap into stable, versioned stages for telemetry/maps, remote portability, provider interfaces, and headless/accessibility work.

## 0.3.0

- Fixed custom-titlebar maximize behavior so the main and settings windows fill the work area without a transparent white banner.
- Added optional WebRCON auto-connect, retry, reconnect status, and automatic player activity collection.
- Added a dedicated Rust settings workspace for server profile labels, Facepunch-documented browser tags, managed `serverauto.cfg` variables, and custom/default identity log paths.
- Added Carbon/Oxide detection, installed-plugin inventory, plugin-config discovery, history, and live reload commands.
- Hardened scheduled actions with per-server serialization, guarded event subscribers, manual run support, and visible last results.
- Expanded player session aggregates, persistent CPU/RAM/network/player charts, file selection contrast, and the operational action log.
- Moved lifecycle and Discord controls into a documented Automation workspace and exposed the built-in Discord status/admin bot behavior.
- Added a global default Rust installation folder picker and expanded the Info tab's Rust Operations summary.

## 0.2.0

- Added native Rust timed bans with strict Steam64 ID and duration validation.
- Added confirmation-gated bulk kick and ban actions for selected online players.
- Added persistent per-server player notes and a local moderation record workspace under `assets/data`.
- Added Carbon/Oxide whitelist permission management with clear Whitelist plugin requirements.
- Added group-ban expiry handling so timed bans are not replayed after expiration.
- Expanded smoke coverage for moderation command safety and portable record persistence.

## 0.1.0

- Created the HighPop Rust-focused Windows manager and original brand system.
- Removed inherited non-Rust game profiles and generic mod/workshop paths; HighPop now loads and operates Rust Dedicated Server only.
- Replaced the application mark, executable icon, splash screen, and project banner with Rust-server-specific branding.
- Added portable `assets/**` persistence and self-contained single-file publishing.
- Added explicit Rust public-branch SteamCMD install/update/validate settings and conflict-safe game, query, WebRCON, and Rust+ ports.
- Added Facepunch WebRCON transport, structured player parsing, moderation commands, Carbon and Oxide flows, custom-map URL support, and production presets.
- Added map/full wipe automation with mandatory safety backups.
- Hardened backup restore, preset/config/file paths, remote API tokens, stored secrets, machine tokens, server IDs, wake-on-demand listeners, and release checksum verification.
- Added Windows CI, release packaging, and dependency-free smoke tests.
