using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HighPop.Models;
using HighPop.Services;

namespace HighPop.ViewModels;

public partial class MachineViewModel : ObservableObject
{
    private readonly RemoteMachineService _remoteMachineService;

    public MachineDefinition Definition { get; }
    public ObservableCollection<RemoteServerInfo> Servers { get; } = new();

    [ObservableProperty] private bool _isOnline;

    public string StatusText    => IsOnline ? "Online" : "Offline";
    public string AccentColor   => Definition.Color;
    public string MachineName   => Definition.Name;
    public string MachineUrl    => Definition.Url;

    public MachineViewModel(MachineDefinition definition, RemoteMachineService remoteMachineService)
    {
        Definition            = definition;
        _remoteMachineService = remoteMachineService;
    }

    partial void OnIsOnlineChanged(bool value) => OnPropertyChanged(nameof(StatusText));

    /// <summary>Opens the slave's web dashboard (the same address and port) in the default browser.</summary>
    [RelayCommand]
    private void OpenDashboard()
    {
        if (!Uri.TryCreate(Definition.Url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void UpdateServers(List<RemoteServerInfo> servers)
    {
        UiDispatcher.Post(() =>
        {
            Servers.Clear();
            foreach (var s in servers) Servers.Add(s);
        });
    }

    [RelayCommand]
    private async Task StartServerAsync(RemoteServerInfo? server)
    {
        if (server == null) return;
        await _remoteMachineService.StartServer(Definition.Id, server.Id);
    }

    [RelayCommand]
    private async Task StopServerAsync(RemoteServerInfo? server)
    {
        if (server == null) return;
        await _remoteMachineService.StopServer(Definition.Id, server.Id);
    }

    [RelayCommand]
    private async Task RestartServerAsync(RemoteServerInfo? server)
    {
        if (server == null) return;
        await _remoteMachineService.RestartServer(Definition.Id, server.Id);
    }
}
