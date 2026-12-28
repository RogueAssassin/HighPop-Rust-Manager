using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using HighPop.Models;
using HighPop.Services;

namespace HighPop.ViewModels;

public partial class DashboardViewModel : BaseViewModel, IDisposable // #2: IDisposable
{
    private readonly SystemMetricsService  _metrics;
    private readonly NetworkMonitorService _network;
    private readonly ObservableCollection<ServerViewModel> _servers;

    [ObservableProperty] private float  _cpuPercent;
    [ObservableProperty] private long   _ramUsedMb;
    [ObservableProperty] private long   _ramTotalMb;
    [ObservableProperty] private double _ramPercent;
    [ObservableProperty] private IReadOnlyList<DriveStats> _drives = [];
    [ObservableProperty] private int    _serverCount;
    [ObservableProperty] private int    _onlineCount;
    [ObservableProperty] private int    _stoppedCount;
    [ObservableProperty] private string _networkIn  = "—";
    [ObservableProperty] private string _networkOut = "—";
    [ObservableProperty] private string _rustCpu    = "No server running";
    [ObservableProperty] private string _rustMemory = "—";
    [ObservableProperty] private string _highPopUsage = "—";
    private readonly PerformanceMonitorService? _processes;

    public double RamUsedGb  => Math.Round(RamUsedMb  / 1024.0, 1);
    public double RamTotalGb => Math.Round(RamTotalMb / 1024.0, 1);

    public DashboardViewModel(SystemMetricsService metrics, NetworkMonitorService network,
        ObservableCollection<ServerViewModel> servers,
        PerformanceMonitorService? processes = null)
    {
        _metrics = metrics;
        _processes = processes;
        _network = network;
        _servers = servers;

        _metrics.MetricsUpdated    += OnMetricsUpdated;
        _network.Updated           += OnNetworkUpdated;
        _servers.CollectionChanged += OnServersChanged; // named so it can be unsubscribed

        OnMetricsUpdated();
        UpdateServerCounts();
    }

    // Unsubscribe every event handler
    public void Dispose()
    {
        _metrics.MetricsUpdated    -= OnMetricsUpdated;
        _network.Updated           -= OnNetworkUpdated;
        _servers.CollectionChanged -= OnServersChanged;
    }

    private void OnServersChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => UpdateServerCounts();

    private void OnMetricsUpdated()
    {
        UiDispatcher.Post(() =>
        {
            CpuPercent = _metrics.CpuPercent;
            RamUsedMb  = _metrics.RamUsedMb;
            RamTotalMb = _metrics.RamTotalMb;
            RamPercent = RamTotalMb > 0 ? Math.Round((double)RamUsedMb / RamTotalMb * 100.0, 1) : 0;
            Drives     = _metrics.Drives;
            UpdateProcessUsage();

            OnPropertyChanged(nameof(RamUsedGb));
            OnPropertyChanged(nameof(RamTotalGb));

            UpdateServerCounts();
        });
    }

    private void UpdateProcessUsage()
    {
        if (_processes == null) return;
        var rust = _processes.GetServerTotals();
        var self = _processes.GetSelfTotals();
        RustCpu = rust.Processes == 0
            ? "No server running"
            : $"{rust.CpuPercent:F1}% of this machine · {rust.CpuCores / 100:F2} cores";
        RustMemory = rust.Processes == 0 ? "—" : $"{FormatMb(rust.MemoryMb)} in use · {FormatMb(rust.PrivateMb)} committed";
        HighPopUsage = self.Processes == 0 ? "—" : $"{FormatMb(self.MemoryMb)} · {self.CpuPercent:F1}% CPU";
    }

    private static string FormatMb(long mb) => mb >= 1024 ? $"{mb / 1024.0:F2} GB" : $"{mb} MB";

    private void OnNetworkUpdated()
    {
        UiDispatcher.Post(() =>
        {
            NetworkIn  = NetworkMonitorService.FormatSpeed(_network.CurrentBytesInPerSec);
            NetworkOut = NetworkMonitorService.FormatSpeed(_network.CurrentBytesOutPerSec);
        });
    }

    private void UpdateServerCounts()
    {
        ServerCount  = _servers.Count;
        OnlineCount  = _servers.Count(s => s.Server.Status == ServerStatus.Running);
        StoppedCount = _servers.Count(s => s.Server.Status != ServerStatus.Running);
    }
}
