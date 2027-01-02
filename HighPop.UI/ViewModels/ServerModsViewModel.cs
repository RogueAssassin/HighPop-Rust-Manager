using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HighPop.Games;
using HighPop.Models;
using HighPop.Services;

namespace HighPop.ViewModels;

/// <summary>
/// The Mods page of one server: Oxide/Carbon and RogueRust installs, framework folder
/// shortcuts and the RogueRust plugin catalog. Owned by <see cref="ServerViewModel"/>, which
/// creates it the first time the page needs it. Framework detection (installed frameworks
/// and plugins) stays on the owner because the Info page and server start-up use it too.
/// </summary>
public partial class ServerModsViewModel : BaseViewModel
{
    private readonly ServerViewModel               _owner;
    private readonly ModManagerService             _mods;
    private readonly RogueRustPluginCatalogService _pluginCatalog;
    private readonly ServerManagerService          _manager;

    internal ServerModsViewModel(ServerViewModel owner, ModManagerService mods,
        RogueRustPluginCatalogService pluginCatalog, ServerManagerService manager)
    {
        _owner         = owner;
        _mods          = mods;
        _pluginCatalog = pluginCatalog;
        _manager       = manager;
        Refresh();
    }

    private GameServer   Server            => _owner.Server;
    private IGamePlugin? Plugin            => _owner.Plugin;
    private bool         IsRunning         => _owner.IsRunning;
    private bool         IsStopped         => _owner.IsStopped;
    private bool         IsOxideInstalled  => _owner.IsOxideInstalled;
    private bool         IsCarbonInstalled => _owner.IsCarbonInstalled;
    private void AppendLog(string text, ConsoleMessageType type = ConsoleMessageType.Info) => _owner.AppendLog(text, type);
    private void AddActionLog(string action) => _owner.AddActionLog(action);
    private void RefreshInstalledPlugins() => _owner.RefreshInstalledPlugins();
    private static void OpenTrustedUrl(string? url, string host) => ServerViewModel.OpenTrustedUrl(url, host);

    [ObservableProperty] private string _modStatusText   = string.Empty;
    [ObservableProperty] private bool   _modBusy;
    [ObservableProperty] private string _rogueRustStatus = "Not installed";

    public IReadOnlyList<string> RogueRustChannelOptions { get; } = ["Stable", "Testing"];

    public bool CanInstallOxide => IsStopped && !ModBusy && !IsCarbonInstalled && EngineMatches;
    public bool CanInstallCarbon => IsStopped && !ModBusy && !IsOxideInstalled && EngineMatches;

    // ── Remove a framework ───────────────────────────────────────────────────

    /// <summary>Also move the framework's plugins, configs and data out of the server.</summary>
    [ObservableProperty] private bool _removeModContent;

    public bool CanRemoveOxide => IsStopped && !ModBusy && IsOxideInstalled;
    public bool CanRemoveCarbon => IsStopped && !ModBusy && IsCarbonInstalled;

    [RelayCommand]
    private Task RemoveOxideAsync() => RemoveFrameworkAsync(ModFramework.Oxide,
        "Rust's original files are downloaded again with SteamCMD, which can take a few minutes.");

    [RelayCommand]
    private Task RemoveCarbonAsync() => RemoveFrameworkAsync(ModFramework.Carbon, string.Empty);

    private async Task RemoveFrameworkAsync(ModFramework framework, string note)
    {
        if (ModBusy) return;
        var content = RemoveModContent
            ? $"Its plugins, configs and data are moved to the {ModManagerService.RemovedContentFolder} folder."
            : "Its plugins, configs and data stay where they are.";
        if (Dialogs.Show($"Remove {framework} from {Server.DisplayName}?\n\n{content}\n{note}".TrimEnd(),
                $"Remove {framework}", DialogButtons.YesNo, DialogImage.Warning) != DialogResult.Yes)
            return;

        ModBusy = true;
        try
        {
            ModStatusText = $"Removing {framework}…";
            ModStatusText = await _owner.RemoveFrameworkAsync(framework, RemoveModContent);
            AppendLog("[Mods] " + ModStatusText, ConsoleMessageType.System);
            AddActionLog($"{framework} removed");
        }
        catch (Exception ex)
        {
            ModStatusText = $"{framework} was not removed: {ex.Message}";
            AppendLog("[Mods] " + ModStatusText, ConsoleMessageType.Error);
        }
        finally
        {
            ModBusy = false;
            RefreshInstalledPlugins();
        }
    }

    // ── Server engine (Unity or Ferrite) ─────────────────────────────────────

    public IReadOnlyList<string> EngineOptions { get; } = ["Unity builds", "Ferrite builds (.NET 11)"];

    private RustEngine? _chosenEngine;
    private RustEngine InstalledEngine => ModManagerService.DetectEngine(Server.InstallPath);
    private RustEngine ShownEngine => _chosenEngine ?? InstalledEngine;
    private bool EngineMatches => ShownEngine == InstalledEngine;

    public int EngineIndex
    {
        get => (int)ShownEngine;
        set
        {
            if (value < 0 || value == (int)ShownEngine) return;
            _chosenEngine = (RustEngine)value;
            RaiseEngineChanged();
        }
    }

    public bool ShowFerrite => ShownEngine == RustEngine.Ferrite;

    public string EngineNote => (ShownEngine, InstalledEngine) switch
    {
        (RustEngine.Ferrite, RustEngine.Unity) =>
            "This server's files are the Unity build. To use Ferrite, choose a new-engine Rust branch, update the server, then install here.",
        (RustEngine.Unity, RustEngine.Ferrite) =>
            "This server's files are the Ferrite build. Unity frameworks do not run on it.",
        (RustEngine.Ferrite, _) =>
            "Ferrite is new: Oxide's builds are pre-releases, and plugins written for Unity may not load." +
            ModManagerService.FerritePluginWarning(Server.InstallPath),
        _ => "Frameworks for Rust's regular (Unity) server.",
    };

    public string OxideNote => ShowFerrite
        ? "Installs Oxide's latest Ferrite pre-release from downloads.oxidemod.com, matched to the server's new-engine branch. Oxide publishes only an MD5 checksum for these builds. Do not combine with Carbon."
        : "Downloads and installs the latest Oxide framework into the server folder. Stop Rust first and do not combine Oxide with Carbon. Plugins go in oxide/plugins/.";

    public string CarbonNote => ShowFerrite
        ? "Installs the latest official Carbon Ferrite release for the server's new-engine branch, SHA-256 verified. Stop Rust first and do not combine Carbon with Oxide."
        : "Installs the latest stable official Carbon release. Stop Rust first and do not combine Carbon with Oxide. Plugins and configuration are preserved on update.";

    [ObservableProperty] private string _ferriteLatestText = string.Empty;

    [RelayCommand]
    private async Task CheckFerriteBuildsAsync()
    {
        FerriteLatestText = "Checking the Ferrite release feeds…";
        FerriteLatestText = await _mods.DescribeLatestFerriteBuildsAsync(Server.InstallPath);
    }

    private void RaiseEngineChanged()
    {
        OnPropertyChanged(nameof(EngineIndex));
        OnPropertyChanged(nameof(ShowFerrite));
        OnPropertyChanged(nameof(EngineNote));
        OnPropertyChanged(nameof(OxideNote));
        OnPropertyChanged(nameof(CarbonNote));
        RaiseCanInstallChanged();
    }

    // ── RogueRust version picker ─────────────────────────────────────────────

    /// <summary>Releases offered for a pinned install; empty until the user asks for them.</summary>
    [ObservableProperty] private IReadOnlyList<RogueRustRelease> _rogueRustReleases = [];
    [ObservableProperty] private RogueRustRelease? _selectedRogueRustRelease;

    public bool HasRogueRustReleases => RogueRustReleases.Count > 0;

    public bool IsRogueRustBlocked => InstalledEngine == RustEngine.Ferrite;
    public bool CanInstallRogueRust => !ModBusy && !IsRogueRustBlocked;
    public string RogueRustBlockedNote => ModManagerService.RogueRustFerriteBlockedMessage;

    public string RogueRustVersionWarning
    {
        get
        {
            if (SelectedRogueRustRelease is not { } release) return string.Empty;
            var installed = ModManagerService.GetInstalledRogueRustVersion(Server.InstallPath);
            return ModManagerService.IsRogueRustDowngrade(release.Version, installed)
                ? $"Downgrade: {release.Version} is older than the installed {installed}. Newer plugins may need the newer " +
                  "extension, settings or data written by it may not load, and fixed bugs return. The current DLL is kept as a rollback copy."
                : string.Empty;
        }
    }

    partial void OnRogueRustReleasesChanged(IReadOnlyList<RogueRustRelease> value) =>
        OnPropertyChanged(nameof(HasRogueRustReleases));

    partial void OnSelectedRogueRustReleaseChanged(RogueRustRelease? value) =>
        OnPropertyChanged(nameof(RogueRustVersionWarning));

    [RelayCommand]
    private async Task LoadRogueRustReleasesAsync()
    {
        try
        {
            ModStatusText = "Reading the published RogueRust releases…";
            RogueRustReleases = await _mods.ListRogueRustReleasesAsync();
            ModStatusText = RogueRustReleases.Count == 0 ? "No verifiable RogueRust releases were found." : string.Empty;
        }
        catch (Exception ex) { ModStatusText = ex.Message; }
    }

    [RelayCommand]
    private void ClearRogueRustRelease() => SelectedRogueRustRelease = null;

    partial void OnModBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanInstallOxide));
        OnPropertyChanged(nameof(CanInstallCarbon));
        OnPropertyChanged(nameof(CanInstallRogueRust));
        OnPropertyChanged(nameof(CanRemoveOxide));
        OnPropertyChanged(nameof(CanRemoveCarbon));
        RaiseCatalogUpdateChanged();
    }

    public string RogueRustChannel
    {
        get => ModManagerService.NormalizeRogueRustChannel(Server.RogueRustChannel);
        set
        {
            var channel = ModManagerService.NormalizeRogueRustChannel(value);
            if (RogueRustChannel == channel) return;
            Server.RogueRustChannel = channel;
            OnPropertyChanged();
            RogueRustStatus = ModManagerService.GetInstalledRogueRustVersion(Server.InstallPath) is { Length: > 0 } version
                ? $"Installed {version} · {channel} channel"
                : $"Not installed · {channel} channel";
            AddActionLog($"RogueRust channel changed to {channel}");
        }
    }

    // ── Mod manager ──────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task InstallOxideAsync()
    {
        if (Plugin == null || !Plugin.SupportsOxide) return;
        if (IsRunning)
        {
            ModStatusText = "Stop the server before installing or updating Oxide.";
            return;
        }
        if (Plugin.GameId == "rust" && ModManagerService.IsCarbonInstalled(Server.InstallPath))
        {
            ModStatusText = "Carbon is already installed. Use one Rust mod framework at a time.";
            return;
        }
        ModBusy = true;
        try
        {
            var progress = new Progress<(int pct, string msg)>(x =>
                UiDispatcher.Post(() => ModStatusText = $"[{x.pct}%] {x.msg}"));

            await _mods.InstallOxideAsync(Plugin, Server.InstallPath, progress);
            AppendLog("[Mods] Oxide installed successfully.", ConsoleMessageType.System);
            AddActionLog("Oxide / uMod installed or updated");
            RefreshInstalledPlugins();
        }
        catch (Exception ex)
        {
            AppendLog($"[Mods] {ex.Message}", ConsoleMessageType.Error);
            UiDispatcher.Post(() => ModStatusText = ex.Message);
        }
        finally { ModBusy = false; }
    }

    [RelayCommand]
    private async Task InstallCarbonAsync()
    {
        if (Plugin?.GameId != "rust") return;
        if (IsRunning)
        {
            ModStatusText = "Stop the Rust server before installing or updating Carbon.";
            return;
        }
        if (ModManagerService.GetInstalledOxideVersion(Server.InstallPath) != null)
        {
            ModStatusText = "Oxide is already installed. Use one Rust mod framework at a time.";
            return;
        }

        ModBusy = true;
        try
        {
            var progress = new Progress<(int pct, string msg)>(x =>
                UiDispatcher.Post(() => ModStatusText = $"[{x.pct}%] {x.msg}"));
            await _mods.InstallCarbonAsync(Server.InstallPath, progress);
            AppendLog("[Mods] Carbon installed successfully.", ConsoleMessageType.System);
            AddActionLog("Carbon installed or updated");
            RefreshInstalledPlugins();
        }
        catch (Exception ex)
        {
            AppendLog($"[Mods] {ex.Message}", ConsoleMessageType.Error);
            UiDispatcher.Post(() => ModStatusText = ex.Message);
        }
        finally { ModBusy = false; }
    }

    [RelayCommand]
    private async Task InstallRogueRustAsync()
    {
        if (Plugin?.GameId != "rust") return;
        if (IsRunning)
        {
            ModStatusText = "Stop the Rust server before installing or updating RogueRust.";
            return;
        }
        if (ModManagerService.GetRogueRustInstallTargets(Server.InstallPath).Count == 0)
        {
            ModStatusText = ModManagerService.RogueRustNoTargetMessage(Server.InstallPath);
            return;
        }

        ModBusy = true;
        try
        {
            var progress = new Progress<(int pct, string msg)>(x =>
                UiDispatcher.Post(() => ModStatusText = $"[{x.pct}%] {x.msg}"));
            var pinned = SelectedRogueRustRelease;
            var source = pinned == null ? RogueRustChannel : "chosen release";
            var version = pinned == null
                ? await _mods.InstallRogueRustAsync(Server.InstallPath, RogueRustChannel, progress)
                : await _mods.InstallRogueRustReleaseAsync(Server.InstallPath, pinned, progress);
            var frameworks = string.Join(" + ", ModManagerService.GetRogueRustInstallTargets(Server.InstallPath)
                .Select(target => target.Framework));
            RogueRustStatus = $"Installed {version} · {source} · {frameworks}";
            AppendLog($"[Mods] RogueRust {version} ({source}) installed for {frameworks} and SHA-256 verified.", ConsoleMessageType.System);
            AddActionLog($"RogueRust {version} ({source}) installed or updated");
            RefreshInstalledPlugins();
        }
        catch (Exception ex)
        {
            AppendLog($"[Mods] RogueRust: {ex.Message}", ConsoleMessageType.Error);
            ModStatusText = ex.Message;
        }
        finally { ModBusy = false; }
    }

    [RelayCommand]
    private async Task CheckRogueRustHealthAsync()
    {
        if (!IsRunning)
        {
            ModStatusText = "Start Rust before sending RogueRust diagnostics.";
            return;
        }
        await _manager.SendCommandAsync(Server.Id, "roguerust.version");
        await _manager.SendCommandAsync(Server.Id, "roguerust.readiness");
        ModStatusText = "RogueRust version and readiness commands sent. Review their responses in the Console tab.";
        AddActionLog("Requested RogueRust readiness diagnostics");
    }

    [RelayCommand]
    private void OpenCarbonPluginFolder()
    {
        var paths = ModManagerService.GetActiveFrameworkPaths(Server.InstallPath);
        if (paths?.Framework != "Carbon"
            || !ModManagerService.OpenExistingFolder(paths.PluginDirectory))
            ModStatusText = "Carbon is not active for this server, or its plugins folder does not exist yet.";
    }

    [RelayCommand]
    private void OpenPluginFolder()
    {
        var paths = ModManagerService.GetActiveFrameworkPaths(Server.InstallPath);
        if (paths?.Framework != "Oxide / uMod"
            || !ModManagerService.OpenExistingFolder(paths.PluginDirectory))
            ModStatusText = "Oxide/uMod is not active for this server, or its plugins folder does not exist yet.";
    }

    [RelayCommand]
    private void OpenActiveFrameworkFolder()
    {
        var paths = ModManagerService.GetActiveFrameworkPaths(Server.InstallPath);
        if (paths == null || !ModManagerService.OpenExistingFolder(paths.RootDirectory))
            ModStatusText = "Install exactly one supported mod framework before opening its folder.";
    }

    [RelayCommand]
    private void OpenActivePluginFolder()
    {
        var paths = ModManagerService.GetActiveFrameworkPaths(Server.InstallPath);
        if (paths == null || !ModManagerService.OpenExistingFolder(paths.PluginDirectory))
            ModStatusText = "The active framework plugins folder does not exist yet.";
    }

    [RelayCommand]
    private void OpenActiveModConfigFolder()
    {
        var paths = ModManagerService.GetActiveFrameworkPaths(Server.InstallPath);
        if (paths == null || !ModManagerService.OpenExistingFolder(paths.ConfigDirectory))
            ModStatusText = "The active framework configuration folder does not exist yet.";
    }

    // ── RogueRust plugin catalog (plugins.roguegaming.com.au) ───────────────

    private IReadOnlyList<RogueRustCatalogPlugin> _catalogSource = [];
    [ObservableProperty] private List<RogueRustCatalogPlugin> _catalogPlugins = [];
    [ObservableProperty] private bool _pluginCatalogLoading;
    [ObservableProperty] private string _pluginCatalogStatus =
        $"Checking {RogueGamingEndpoints.PluginsHost} for plugin updates…";

    /// <summary>Installed catalog plugins with a newer published version; the only plugins the catalog card lists.</summary>
    [ObservableProperty] private List<RogueRustCatalogPlugin> _updatablePlugins = [];
    /// <summary>Every plugin, A to Z: catalog plugins (installed or not) plus installed files the catalog does not list.</summary>
    [ObservableProperty] private List<PluginListEntry> _pluginEntries = [];

    public bool HasPluginUpdates => UpdatablePlugins.Count > 0;
    /// <summary>True once the catalog has loaded and nothing needs updating.</summary>
    public bool ShowAllUpToDate => _catalogSource.Count > 0 && UpdatablePlugins.Count == 0;
    public string AllPluginsHeader => PluginEntries.Count == 0
        ? "All plugins"
        : $"All plugins ({PluginEntries.Count})";

    /// <summary>Loads the catalog the first time the Mods page is shown, so updates appear without a click.</summary>
    internal void EnsureCatalogLoaded()
    {
        if (_catalogSource.Count > 0 || PluginCatalogLoading || Plugin?.GameId != "rust") return;
        _ = RefreshPluginCatalogAsync();
    }

    private void RebuildPluginLists()
    {
        UpdatablePlugins = CatalogPlugins.Where(plugin => plugin.UpdateAvailable).ToList();
        PluginEntries = PluginListEntry.Build(CatalogPlugins, ModManagerService.GetInstalledPlugins(Server.InstallPath));
        OnPropertyChanged(nameof(HasPluginUpdates));
        OnPropertyChanged(nameof(ShowAllUpToDate));
        OnPropertyChanged(nameof(AllPluginsHeader));
    }

    [RelayCommand]
    private async Task RefreshPluginCatalogAsync()
    {
        if (PluginCatalogLoading) return;
        PluginCatalogLoading = true;
        PluginCatalogStatus = $"Downloading the plugin catalog from {RogueGamingEndpoints.PluginsHost}…";
        try
        {
            _catalogSource = await _pluginCatalog.LoadAsync(refresh: _catalogSource.Count > 0);
            CatalogPlugins = RogueRustPluginCatalogService.WithInstalledVersions(_catalogSource, Server.InstallPath);
            var updates = CatalogPlugins.Count(plugin => plugin.UpdateAvailable);
            var installed = CatalogPlugins.Count(plugin => plugin.IsInstalled);
            PluginCatalogStatus = $"{CatalogPlugins.Count} plugins in the catalog · {installed} installed · " +
                                  (updates == 0 ? "all up to date" : $"{updates} update(s) available");
        }
        catch (Exception ex)
        {
            PluginCatalogStatus = ex.Message;
        }
        finally { PluginCatalogLoading = false; }
    }

    [RelayCommand]
    private async Task InstallCatalogPluginAsync(RogueRustCatalogPlugin? plugin)
    {
        if (plugin == null || Plugin?.GameId != "rust" || ModBusy) return;
        var paths = ModManagerService.GetActiveFrameworkPaths(Server.InstallPath);
        if (paths == null)
        {
            ModStatusText = "Install exactly one mod framework (Oxide/uMod or Carbon) before adding RogueRust plugins.";
            return;
        }

        ModBusy = true;
        try
        {
            ModStatusText = $"Downloading {plugin.FileName} from {RogueGamingEndpoints.PluginsHost}…";
            var version = await _pluginCatalog.InstallAsync(plugin, Server.InstallPath);
            var requiresExtension = ModManagerService.GetInstalledRogueRustVersion(Server.InstallPath) == null;
            ModStatusText = $"{plugin.Name} v{version} installed to {paths.Framework} plugins." +
                            (IsRunning ? " The framework hot-loads it; no restart is needed." : string.Empty) +
                            (requiresExtension ? " Note: RogueRust plugins need the RogueRust extension installed." : string.Empty);
            AppendLog($"[Mods] {plugin.FileName} v{version} installed from {RogueGamingEndpoints.PluginsHost}.",
                ConsoleMessageType.System);
            AddActionLog($"RogueRust plugin {plugin.Name} v{version} installed or updated");
            RefreshInstalledPlugins();
        }
        catch (Exception ex)
        {
            AppendLog($"[Mods] {plugin.FileName}: {ex.Message}", ConsoleMessageType.Error);
            ModStatusText = ex.Message;
        }
        finally { ModBusy = false; }
    }

    /// <summary>Catalog plugins that are installed and have a newer published version.</summary>
    public int CatalogUpdateCount => CatalogPlugins.Count(plugin => plugin.UpdateAvailable);
    public bool CanUpdateAllCatalogPlugins => CatalogUpdateCount > 0 && !ModBusy;
    public string UpdateAllCatalogText => CatalogUpdateCount > 0
        ? $"Update all ({CatalogUpdateCount})"
        : "All up to date";

    partial void OnCatalogPluginsChanged(List<RogueRustCatalogPlugin> value)
    {
        RaiseCatalogUpdateChanged();
        RebuildPluginLists();
    }
    private void RaiseCatalogUpdateChanged()
    {
        OnPropertyChanged(nameof(CatalogUpdateCount));
        OnPropertyChanged(nameof(CanUpdateAllCatalogPlugins));
        OnPropertyChanged(nameof(UpdateAllCatalogText));
    }

    /// <summary>
    /// Updates every installed catalog plugin that has a newer version, one after another.
    /// A plugin that fails does not stop the rest; the summary names what failed. Plugins that
    /// are not installed are never added, and up-to-date ones are not reinstalled.
    /// </summary>
    [RelayCommand]
    private async Task UpdateAllCatalogPluginsAsync()
    {
        if (Plugin?.GameId != "rust" || ModBusy) return;
        var pending = CatalogPlugins.Where(plugin => plugin.UpdateAvailable).ToList();
        if (pending.Count == 0)
        {
            ModStatusText = "All installed RogueRust plugins are already up to date.";
            return;
        }
        var paths = ModManagerService.GetActiveFrameworkPaths(Server.InstallPath);
        if (paths == null)
        {
            ModStatusText = "Install exactly one mod framework (Oxide/uMod or Carbon) before updating RogueRust plugins.";
            return;
        }

        ModBusy = true;
        var updated = new List<string>();
        var failed = new List<string>();
        try
        {
            for (var i = 0; i < pending.Count; i++)
            {
                var plugin = pending[i];
                ModStatusText = $"Updating {plugin.Name} ({i + 1} of {pending.Count})…";
                try
                {
                    var version = await _pluginCatalog.InstallAsync(plugin, Server.InstallPath);
                    updated.Add($"{plugin.Name} v{version}");
                    AppendLog($"[Mods] {plugin.FileName} updated to v{version}.", ConsoleMessageType.System);
                }
                catch (Exception ex)
                {
                    failed.Add(plugin.Name);
                    AppendLog($"[Mods] {plugin.FileName}: {ex.Message}", ConsoleMessageType.Error);
                }
            }

            if (updated.Count > 0)
                AddActionLog($"RogueRust plugins updated: {string.Join(", ", updated)}");
            ModStatusText = $"Updated {updated.Count} of {pending.Count} plugin(s)." +
                            (failed.Count > 0 ? $" Failed: {string.Join(", ", failed)} (see the console)." : string.Empty) +
                            (updated.Count > 0 && IsRunning ? " The framework hot-loads them; no restart is needed." : string.Empty);
        }
        finally
        {
            ModBusy = false;
            RefreshInstalledPlugins();
        }
    }

    [RelayCommand]
    private void OpenCatalogPluginDocs(RogueRustCatalogPlugin? plugin)
        => OpenTrustedUrl(plugin?.DocumentationUrl, RogueGamingEndpoints.PluginsHost);

    [RelayCommand]
    private void OpenPluginCatalogSite()
        => OpenTrustedUrl(RogueGamingEndpoints.PluginsUrl, RogueGamingEndpoints.PluginsHost);

    [RelayCommand]
    private void OpenActiveExtensionFolder()
    {
        var paths = ModManagerService.GetActiveFrameworkPaths(Server.InstallPath);
        if (paths == null || !ModManagerService.OpenExistingFolder(paths.ExtensionDirectory))
            ModStatusText = "The active framework extension folder does not exist yet.";
    }

    /// <summary>Updates the RogueRust status, catalog install states and install buttons after a rescan.</summary>
    internal void Refresh()
    {
    RogueRustStatus = ModManagerService.GetInstalledRogueRustVersion(Server.InstallPath) is { Length: > 0 } version
        ? $"Installed {version} · {RogueRustChannel} · {string.Join(" + ", ModManagerService.GetRogueRustInstallTargets(Server.InstallPath).Select(target => target.Framework))}"
        : $"Not installed · {RogueRustChannel} channel";
        if (_catalogSource.Count > 0)
            CatalogPlugins = RogueRustPluginCatalogService.WithInstalledVersions(_catalogSource, Server.InstallPath);
        else
            RebuildPluginLists(); // catalog not loaded yet: still list what is installed
        OnPropertyChanged(nameof(RogueRustVersionWarning));
        RaiseEngineChanged();
    }

    internal void RaiseCanInstallChanged()
    {
        OnPropertyChanged(nameof(CanInstallOxide));
        OnPropertyChanged(nameof(CanInstallCarbon));
        OnPropertyChanged(nameof(CanInstallRogueRust));
        OnPropertyChanged(nameof(IsRogueRustBlocked));
        OnPropertyChanged(nameof(CanRemoveOxide));
        OnPropertyChanged(nameof(CanRemoveCarbon));
    }
}
