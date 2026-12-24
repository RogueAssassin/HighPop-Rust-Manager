using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HighPop.Services;

namespace HighPop.ViewModels;

public partial class SettingsViewModel : BaseViewModel
{
    private readonly NotificationService _notifications;
    private readonly ConfigService       _config;
    private readonly SteamCmdService     _steamCmd;
    private readonly DiscordBotService   _bot;
    private readonly WebApiService       _webApi;
    private readonly UPnPService         _upnp;

    // ── Webhook notifications ─────────────────────────────────────────────────
    [ObservableProperty] private bool   _discordEnabled;
    [ObservableProperty] private string _discordWebhookUrl = string.Empty;
    [ObservableProperty] private bool   _notifyOnStart     = true;
    [ObservableProperty] private bool   _notifyOnStop      = true;
    [ObservableProperty] private bool   _notifyOnCrash     = true;
    [ObservableProperty] private bool   _notifyOnUpdate    = true;
    [ObservableProperty] private bool   _notifyOnPlayerJoin  = false;
    [ObservableProperty] private bool   _notifyOnPlayerLeave = false;

    // ── Discord remote-control bot ────────────────────────────────────────────
    [ObservableProperty] private bool   _botEnabled;
    [ObservableProperty] private string _botToken        = string.Empty;
    [ObservableProperty] private string _botChannelId    = string.Empty;
    [ObservableProperty] private string _botPrefix       = "!";
    [ObservableProperty] private string _botAllowedUsers = string.Empty;
    [ObservableProperty] private bool   _botStatusEnabled;
    [ObservableProperty] private string _botStatusChannelId = string.Empty;
    [ObservableProperty] private string _botStatus       = string.Empty;
    [ObservableProperty] private string _newBotAdminId   = string.Empty;
    [ObservableProperty] private string? _selectedBotAdmin;
    public ObservableCollection<string> BotAdminList { get; } = [];
    public bool BotIsRunning => BotEnabled && _bot.IsRunning;

    // ── Email (SMTP) ──────────────────────────────────────────────────────────
    [ObservableProperty] private bool   _emailEnabled;
    [ObservableProperty] private string _smtpHost     = string.Empty;
    [ObservableProperty] private int    _smtpPort     = 587;
    [ObservableProperty] private bool   _smtpSsl      = true;
    [ObservableProperty] private string _smtpUser     = string.Empty;
    [ObservableProperty] private string _smtpPassword = string.Empty;
    [ObservableProperty] private string _emailFrom    = string.Empty;
    [ObservableProperty] private string _emailTo      = string.Empty;

    // ── Web API ───────────────────────────────────────────────────────────────
    [ObservableProperty] private bool   _webApiEnabled;
    [ObservableProperty] private bool   _webApiAllowRemote;
    [ObservableProperty] private int    _webApiPort    = 8765;
    [ObservableProperty] private string _webApiToken   = string.Empty;
    [ObservableProperty] private string _webApiStatus  = string.Empty;
    public bool WebApiStatusIsWarning => WebApiStatus.StartsWith("Failed");
    public bool WebApiIsRunning       => WebApiEnabled && _webApi.IsRunning;

    // ── Slave / Remote Control ────────────────────────────────────────────────
    [ObservableProperty] private bool   _slaveMode;
    [ObservableProperty] private string _slaveName = "This Machine";

    public string SlaveConnectionUrl => BuildSlaveUrl();

    // ── Crash Prediction ──────────────────────────────────────────────────────
    [ObservableProperty] private bool   _crashPredictionDiscord;
    [ObservableProperty] private bool   _crashPredictionLowMemOnly;
    [ObservableProperty] private double _crashPredictionLowMemPercent = 5.0;
    [ObservableProperty] private bool   _crashPredictionHighCpuOnly;
    [ObservableProperty] private double _crashPredictionHighCpuPercent = 98.0;

    // ── UPnP ─────────────────────────────────────────────────────────────────
    [ObservableProperty] private bool   _enableUPnP;
    [ObservableProperty] private string _upnpStatus = string.Empty;
    public bool UpnpIsFound => UpnpStatus.StartsWith("Router found");

    // ── General / paths ───────────────────────────────────────────────────────
    [ObservableProperty] private string _defaultInstallRoot  = string.Empty;
    [ObservableProperty] private string _backupPath          = string.Empty;
    [ObservableProperty] private string _steamCmdPath        = string.Empty;
    [ObservableProperty] private string _settingsStatus      = "Changes are stored locally under assets/data.";
    [ObservableProperty] private string _steamLogin          = string.Empty;
    [ObservableProperty] private string _steamPassword       = string.Empty;
    [ObservableProperty] private bool   _startWithWindows;
    [ObservableProperty] private bool   _healthCheckEnabled;
    [ObservableProperty] private int    _healthCheckFailThreshold;
    [ObservableProperty] private Services.HealthCheckAction _healthCheckAction;
    public Services.HealthCheckAction[] HealthCheckActions { get; } = Enum.GetValues<Services.HealthCheckAction>();

    public SettingsViewModel(NotificationService notifications, ConfigService config,
                             SteamCmdService steamCmd, DiscordBotService bot, WebApiService webApi,
                             UPnPService upnp)
    {
        _notifications = notifications;
        _config        = config;
        _steamCmd      = steamCmd;
        _bot           = bot;
        _webApi        = webApi;
        _upnp          = upnp;
        _bot.StatusChanged += msg => UiDispatcher.Post(() => {
            BotStatus = msg;
            OnPropertyChanged(nameof(BotIsRunning));
        });
        Load();
    }

    private void Load()
    {
        var s = _notifications.Settings;
        DiscordEnabled     = s.DiscordEnabled;
        DiscordWebhookUrl  = s.DiscordWebhookUrl;
        NotifyOnStart      = s.NotifyOnStart;
        NotifyOnStop       = s.NotifyOnStop;
        NotifyOnCrash      = s.NotifyOnCrash;
        NotifyOnUpdate     = s.NotifyOnUpdate;
        NotifyOnPlayerJoin  = s.NotifyOnPlayerJoin;
        NotifyOnPlayerLeave = s.NotifyOnPlayerLeave;
        BotEnabled         = s.BotEnabled;
        BotToken           = s.BotToken        ?? string.Empty;
        BotChannelId       = s.BotChannelId    ?? string.Empty;
        BotPrefix          = string.IsNullOrEmpty(s.BotPrefix) ? "!" : s.BotPrefix;
        BotAllowedUsers    = s.BotAllowedUsers ?? string.Empty;
        BotStatusEnabled   = s.BotStatusEnabled;
        BotStatusChannelId = s.BotStatusChannelId ?? string.Empty;
        BotAdminList.Clear();
        foreach (var id in (s.BotAllowedUsers ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            BotAdminList.Add(id);
        EmailEnabled       = s.EmailEnabled;
        SmtpHost           = s.SmtpHost     ?? string.Empty;
        SmtpPort           = s.SmtpPort == 0 ? 587 : s.SmtpPort;
        SmtpSsl            = s.SmtpSsl;
        SmtpUser           = s.SmtpUser     ?? string.Empty;
        SmtpPassword       = s.SmtpPassword ?? string.Empty;
        EmailFrom          = s.EmailFrom    ?? string.Empty;
        EmailTo            = s.EmailTo      ?? string.Empty;
        DefaultInstallRoot = _config.DefaultInstallRoot;
        BackupPath         = _config.BackupPath;
        SteamCmdPath       = _config.SteamCmdPath;
        SteamLogin         = _config.SteamLogin;
        SteamPassword      = _config.SteamPassword;
        BotStatus          = _bot.IsRunning ? "Running" : "Stopped";
        WebApiEnabled            = _config.WebApiEnabled;
        WebApiAllowRemote        = _config.WebApiAllowRemote;
        WebApiPort               = _config.WebApiPort;
        WebApiToken              = _config.WebApiToken;
        WebApiStatus             = BuildWebApiStatus();
        SlaveMode                = _config.SlaveMode;
        SlaveName                = _config.SlaveName;
        CrashPredictionDiscord   = _config.CrashPredictionDiscord;
        CrashPredictionLowMemOnly = _config.CrashPredictionLowMemOnly;
        CrashPredictionLowMemPercent = _config.CrashPredictionLowMemPercent;
        CrashPredictionHighCpuOnly = _config.CrashPredictionHighCpuOnly;
        CrashPredictionHighCpuPercent = _config.CrashPredictionHighCpuPercent;
        EnableUPnP               = _config.EnableUPnP;
        HealthCheckEnabled        = _config.HealthCheckEnabled;
        HealthCheckFailThreshold  = _config.HealthCheckFailThreshold;
        HealthCheckAction         = _config.HealthCheckAction;
        StartWithWindows         = Dialogs.IsStartWithSystemEnabled();
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        if (string.IsNullOrWhiteSpace(DefaultInstallRoot)
            || !System.IO.Path.IsPathRooted(DefaultInstallRoot))
        {
            Dialogs.Show("Choose an absolute default server install directory.",
                "HighPop", DialogButtons.OK, DialogImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(BackupPath)
            || !System.IO.Path.IsPathRooted(BackupPath))
        {
            Dialogs.Show("Choose an absolute backup directory.",
                "HighPop", DialogButtons.OK, DialogImage.Warning);
            return;
        }
        if (WebApiPort is < 1 or > 65535)
        {
            SettingsStatus = "Web API port must be between 1 and 65535.";
            Dialogs.Show(SettingsStatus, "HighPop", DialogButtons.OK, DialogImage.Warning);
            return;
        }
        if (SmtpPort is < 1 or > 65535)
        {
            SettingsStatus = "SMTP port must be between 1 and 65535.";
            Dialogs.Show(SettingsStatus, "HighPop", DialogButtons.OK, DialogImage.Warning);
            return;
        }
        if (HealthCheckFailThreshold is < 1 or > 60)
        {
            SettingsStatus = "Health Check failures must be between 1 and 60.";
            Dialogs.Show(SettingsStatus, "HighPop", DialogButtons.OK, DialogImage.Warning);
            return;
        }
        if (CrashPredictionLowMemPercent is <= 0 or > 100
            || CrashPredictionHighCpuPercent is <= 0 or > 100)
        {
            SettingsStatus = "CPU and memory warning thresholds must be greater than 0 and no more than 100 percent.";
            Dialogs.Show(SettingsStatus, "HighPop", DialogButtons.OK, DialogImage.Warning);
            return;
        }
        try
        {
            System.IO.Directory.CreateDirectory(DefaultInstallRoot);
            System.IO.Directory.CreateDirectory(BackupPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or ArgumentException or NotSupportedException)
        {
            Dialogs.Show($"HighPop cannot create one of the selected folders:\n\n{ex.Message}",
                "HighPop", DialogButtons.OK, DialogImage.Warning);
            return;
        }

        var s = _notifications.Settings;
        s.DiscordEnabled    = DiscordEnabled;
        s.DiscordWebhookUrl = DiscordWebhookUrl;
        s.NotifyOnStart     = NotifyOnStart;
        s.NotifyOnStop      = NotifyOnStop;
        s.NotifyOnCrash     = NotifyOnCrash;
        s.NotifyOnUpdate    = NotifyOnUpdate;
        s.NotifyOnPlayerJoin  = NotifyOnPlayerJoin;
        s.NotifyOnPlayerLeave = NotifyOnPlayerLeave;
        s.BotEnabled        = BotEnabled;
        s.BotToken          = BotToken;
        s.BotChannelId      = BotChannelId;
        s.BotPrefix         = BotPrefix;
        s.BotAllowedUsers   = string.Join(",", BotAdminList);
        s.BotStatusEnabled   = BotStatusEnabled;
        s.BotStatusChannelId = BotStatusChannelId;
        s.EmailEnabled      = EmailEnabled;
        s.SmtpHost          = SmtpHost;
        s.SmtpPort          = SmtpPort;
        s.SmtpSsl           = SmtpSsl;
        s.SmtpUser          = SmtpUser;
        s.SmtpPassword      = SmtpPassword;
        s.EmailFrom         = EmailFrom;
        s.EmailTo           = EmailTo;
        _notifications.Save();

        _config.DefaultInstallRoot     = DefaultInstallRoot;
        _config.BackupPath             = BackupPath;
        _config.SteamLogin             = SteamLogin;
        _config.SteamPassword          = SteamPassword;
        _config.WebApiEnabled          = WebApiEnabled;
        _config.WebApiAllowRemote      = WebApiAllowRemote;
        _config.WebApiPort             = WebApiPort;
        _config.WebApiToken            = string.IsNullOrWhiteSpace(WebApiToken)
            ? Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            : WebApiToken;
        WebApiToken                    = _config.WebApiToken; // reflect generated token back to UI
        _config.SlaveMode              = SlaveMode;
        _config.SlaveName              = SlaveName;
        _config.CrashPredictionDiscord = CrashPredictionDiscord;
        _config.CrashPredictionLowMemOnly = CrashPredictionLowMemOnly;
        _config.CrashPredictionLowMemPercent = CrashPredictionLowMemPercent > 0 ? CrashPredictionLowMemPercent : 5.0;
        _config.CrashPredictionHighCpuOnly = CrashPredictionHighCpuOnly;
        _config.CrashPredictionHighCpuPercent = CrashPredictionHighCpuPercent > 0 ? CrashPredictionHighCpuPercent : 98.0;
        _config.EnableUPnP             = EnableUPnP;
        _config.HealthCheckEnabled       = HealthCheckEnabled;
        _config.HealthCheckFailThreshold = HealthCheckFailThreshold;
        _config.HealthCheckAction        = HealthCheckAction;
        if (!EnableUPnP) { UpnpStatus = "Stopped"; OnPropertyChanged(nameof(UpnpIsFound)); }
        _config.Save(); // single save — all settings written atomically

        // Apply bot settings immediately
        _bot.ApplySettings(s);
        BotStatus = _bot.IsRunning ? "Running" : "Stopped";
        OnPropertyChanged(nameof(BotIsRunning));

        _webApi.DashboardEnabled = WebApiEnabled;
        if (WebApiEnabled || SlaveMode)
        {
            // Start() runs netsh (firewall rule + URL ACL) and can take several seconds;
            // keep it off the UI thread so the Settings window stays responsive.
            var port = WebApiPort;
            var token = WebApiToken;
            var bindAll = WebApiAllowRemote || SlaveMode;
            try
            {
                SettingsStatus = "Starting remote access...";
                await Task.Run(() => _webApi.Start(port, token, bindAll));
                WebApiStatus = BuildWebApiStatus();
            }
            catch (Exception ex)
            {
                WebApiStatus = $"Failed: {ex.Message}";
                Dialogs.Show($"Settings were saved, but remote access could not start:\n\n{ex.Message}",
                    "HighPop — Remote access", DialogButtons.OK, DialogImage.Warning);
            }
            OnPropertyChanged(nameof(WebApiIsRunning));
            OnPropertyChanged(nameof(WebApiStatusIsWarning));
        }
        else
        {
            _webApi.Stop();
            WebApiStatus = "Stopped";
            OnPropertyChanged(nameof(WebApiIsRunning));
            OnPropertyChanged(nameof(WebApiStatusIsWarning));
        }

        var startWithWindows = StartWithWindows;
        var (startupTaskOk, startupTaskError) = await Task.Run(() =>
        {
            var ok = Dialogs.SetStartWithSystem(startWithWindows, out var error);
            return (ok, error);
        });
        if (!startupTaskOk)
        {
            Dialogs.Show(
                $"Settings were saved, but the Windows startup task could not be updated:\n\n{startupTaskError}",
                "HighPop startup task", DialogButtons.OK, DialogImage.Warning);
            return;
        }

        SettingsStatus = $"Settings saved at {DateTime.Now:t}.";
        Dialogs.Show("Settings saved.", "HighPop", DialogButtons.OK, DialogImage.Information);
    }

    [RelayCommand]
    private void AddBotAdmin()
    {
        var id = NewBotAdminId.Trim();
        if (string.IsNullOrEmpty(id) || BotAdminList.Contains(id)) return;
        BotAdminList.Add(id);
        NewBotAdminId = string.Empty;
    }

    [RelayCommand]
    private void RemoveBotAdmin()
    {
        if (SelectedBotAdmin != null)
            BotAdminList.Remove(SelectedBotAdmin);
    }

    [RelayCommand]
    private void BrowseBackupPath()
    {
        var folder = Dialogs.Folder("Select backup folder", BackupPath);
        if (folder != null) BackupPath = folder;
    }

    [RelayCommand]
    private void BrowseDefaultInstallRoot()
    {
        var folder = Dialogs.Folder("Select the default folder for new Rust server installations", DefaultInstallRoot);
        if (folder != null) DefaultInstallRoot = folder;
    }

    [RelayCommand]
    private void OpenDefaultInstallRoot() => OpenSettingsFolder(DefaultInstallRoot, "default server folder");

    [RelayCommand]
    private void OpenBackupPath() => OpenSettingsFolder(BackupPath, "backup folder");

    [RelayCommand]
    private void OpenSteamCmdPath() => OpenSettingsFolder(SteamCmdPath, "SteamCMD folder");

    private void OpenSettingsFolder(string path, string label)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new InvalidOperationException($"Choose a valid {label} first.");
            Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
            SettingsStatus = $"Opened {label}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or InvalidOperationException or ArgumentException
                                   or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            SettingsStatus = $"Could not open {label}: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task TestDiscordAsync()
    {
        var ok = await _notifications.TestDiscordAsync();
        Dialogs.Show(ok ? "Discord webhook test succeeded!" : "Test failed. Check the webhook URL.",
            "HighPop Discord", DialogButtons.OK,
            ok ? DialogImage.Information : DialogImage.Warning);
    }

    [RelayCommand]
    private async Task TestEmailAsync()
    {
        await SaveSettingsAsync();
        var ok = await _notifications.TestEmailAsync();
        Dialogs.Show(ok ? "Test email sent successfully!" : "Failed to send. Check SMTP settings.",
            "HighPop Email", DialogButtons.OK,
            ok ? DialogImage.Information : DialogImage.Warning);
    }

    public string WebApiAddress => (WebApiAllowRemote || SlaveMode) ? $"{BuildSlaveUrl()}/" : $"http://localhost:{WebApiPort}/";
    public string WebApiAddressHint =>
        !WebApiEnabled ? "Turn on Enable Web API and press Save all to use the dashboard."
        : (WebApiAllowRemote || SlaveMode)
            ? "Open this address from your gaming PC or any computer on your network, then sign in with a HighPop user name and password (see User management) or the access token."
            : "Only this computer can open the dashboard. Tick \"Allow other computers\" to reach it from your gaming PC.";

    private void RaiseWebApiAddressChanged()
    {
        OnPropertyChanged(nameof(WebApiAddress));
        OnPropertyChanged(nameof(WebApiAddressHint));
        OnPropertyChanged(nameof(SlaveConnectionUrl));
    }

    partial void OnWebApiEnabledChanged(bool value) => RaiseWebApiAddressChanged();
    partial void OnWebApiAllowRemoteChanged(bool value) => RaiseWebApiAddressChanged();
    partial void OnWebApiPortChanged(int value) => RaiseWebApiAddressChanged();
    partial void OnSlaveModeChanged(bool value) => RaiseWebApiAddressChanged();

    [RelayCommand]
    private void CopyWebApiAddress()
    {
        try { Dialogs.CopyText(WebApiAddress); }
        catch { }
    }

    [RelayCommand]
    private void OpenWebApiAddress()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(WebApiAddress) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private string BuildSlaveUrl()
    {
        // Try to get a useful local IP rather than 0.0.0.0
        string ip;
        try
        {
            using var s = new System.Net.Sockets.Socket(
                System.Net.Sockets.AddressFamily.InterNetwork,
                System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
            s.Connect("8.8.8.8", 80);
            ip = (s.LocalEndPoint as System.Net.IPEndPoint)?.Address.ToString() ?? "YOUR-IP";
        }
        catch { ip = "YOUR-IP"; }
        return $"http://{ip}:{WebApiPort}";
    }

    [RelayCommand]
    private void CopySlaveInfo()
    {
        var text = $"URL:   {SlaveConnectionUrl}\nToken: {WebApiToken}";
        try { Dialogs.CopyText(text); }
        catch { }
    }

    private string BuildWebApiStatus()
    {
        OnPropertyChanged(nameof(WebApiIsRunning));
        OnPropertyChanged(nameof(WebApiStatusIsWarning));
        if (!_webApi.IsRunning) return "Stopped";
        if (!_webApi.BoundToAllInterfaces && (_config.WebApiBindAll))
            return $"localhost:{_webApi.Port} only — run HighPop as Administrator or: " +
                   $"netsh http add urlacl url=http://+:{_webApi.Port}/ user=Everyone";
        if (!_webApi.BoundToAllInterfaces) return $"Running on port {_webApi.Port} (this machine only)";
        return $"Running on port {_webApi.Port}  (network reachable)";
    }

    [RelayCommand]
    private async Task TestBotAsync()
    {
        if (string.IsNullOrWhiteSpace(BotToken) || string.IsNullOrWhiteSpace(BotChannelId))
        {
            Dialogs.Show("Enter Bot Token and Channel ID first.", "HighPop", DialogButtons.OK, DialogImage.Warning);
            return;
        }
        _bot.BotToken   = BotToken;
        _bot.ChannelId  = BotChannelId;
        var ok = await _bot.TestConnectionAsync();
        Dialogs.Show(ok ? "Bot test message sent! Check your Discord channel." : "Test failed. Check Token and Channel ID.",
            "Discord Bot", DialogButtons.OK,
            ok ? DialogImage.Information : DialogImage.Warning);
    }

    [RelayCommand]
    private async Task TestUPnPAsync()
    {
        UpnpStatus = "Discovering router...";
        OnPropertyChanged(nameof(UpnpIsFound));
        var ok = await _upnp.DiscoverAsync();
        UpnpStatus = ok ? "Router found — UPnP is available" : "Router not found or UPnP is disabled";
        OnPropertyChanged(nameof(UpnpIsFound));
    }
}
