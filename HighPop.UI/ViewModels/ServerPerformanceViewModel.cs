using CommunityToolkit.Mvvm.ComponentModel;
using HighPop.Services;

namespace HighPop.ViewModels;

/// <summary>
/// The Performance page of one server: reads the RogueRust extension's samples over WebRCON while the page is
/// on screen. The extension keeps the last hour, so opening the page fills in what happened before.
/// </summary>
public partial class ServerPerformanceViewModel : BaseViewModel
{
    private const int KeptSamples = 3600;
    private const int RequestsPerRefresh = 15;

    private readonly ServerViewModel _owner;
    private readonly List<RogueRustSample> _samples = [];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _last;
    private RconService? _source;

    private readonly OxyPlot.Series.LineSeries _fps = Line("Server FPS", "#3FB950");
    private readonly OxyPlot.Series.LineSeries _slowest = Line("Slowest frame ms", "#FFB020", "right");
    private readonly OxyPlot.Series.LineSeries _managed = Line("Managed MB", "#A855F7");
    private readonly OxyPlot.Series.LineSeries _workingSet = Line("Process MB", "#38BDF8");
    private readonly OxyPlot.Series.LineSeries _entities = Line("Entities", "#38BDF8");
    private readonly OxyPlot.Series.LineSeries _players = Line("Players", "#FFB020", "right");
    private readonly OxyPlot.Series.LineSeries _netIn = Line("In KB/s", "#3FB950");
    private readonly OxyPlot.Series.LineSeries _netOut = Line("Out KB/s", "#A855F7");

    internal ServerPerformanceViewModel(ServerViewModel owner)
    {
        _owner = owner;
        FramePlot = Plot("Frames per second", "Milliseconds", _fps, _slowest);
        MemoryPlot = Plot("Memory MB", null, _managed, _workingSet);
        WorldPlot = Plot("Entities", "Players", _entities, _players);
        NetworkPlot = Plot("Network KB/s", null, _netIn, _netOut);
    }

    public OxyPlot.PlotModel FramePlot { get; }
    public OxyPlot.PlotModel MemoryPlot { get; }
    public OxyPlot.PlotModel WorldPlot { get; }
    public OxyPlot.PlotModel NetworkPlot { get; }

    [ObservableProperty] private string _status = "Waiting for the server.";
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private string _pluginHeading = "Time in plugin hooks";
    [ObservableProperty] private IReadOnlyList<RogueRustPluginTime> _plugins = [];
    [ObservableProperty] private int _rangeMinutes = 15;
    public IReadOnlyList<int> RangeOptions { get; } = [1, 5, 15, 30, 60];

    partial void OnRangeMinutesChanged(int value) => Draw();

    /// <summary>Called by the page every few seconds; must be called on the UI thread.</summary>
    public async Task RefreshAsync()
    {
        var rcon = _owner.Rcon;
        if (rcon is not { IsConnected: true })
        {
            Status = "Start the server and connect WebRCON to see its performance.";
            return;
        }

        if (!await _gate.WaitAsync(0)) return;
        try
        {
            // A restarted server gets a new connection and counts from 1 again, possibly past our last number
            // by now. Start over on any new connection; the extension still holds its hour of history.
            var added = false;
            if (!ReferenceEquals(rcon, _source))
            {
                added = _samples.Count > 0;
                _source = rcon;
                _samples.Clear();
                _last = 0;
            }

            for (var request = 0; request < RequestsPerRefresh; request++)
            {
                var reply = await rcon.SendCommandAsync($"roguerust.metrics {_last}", TimeSpan.FromSeconds(5));
                if (!RogueRustMetrics.TryParse(reply, out var metrics))
                {
                    Status = "This server did not answer. It needs a RogueRust extension with the roguerust.metrics command.";
                    break;
                }

                // A smaller number than last time means the server restarted.
                if (metrics.Latest < _last) _samples.Clear();
                Plugins = metrics.Plugins;
                PluginHeading = $"Time in plugin hooks, last {metrics.PluginSeconds} seconds";
                if (metrics.Samples.Count == 0) { _last = metrics.Latest; break; }
                _samples.AddRange(metrics.Samples);
                _last = metrics.Samples[^1].Sequence;
                added = true;
                Status = "Live from the RogueRust extension.";
                if (_last >= metrics.Latest) break;
            }

            if (_samples.Count > KeptSamples) _samples.RemoveRange(0, _samples.Count - KeptSamples);
            if (added) Draw();
        }
        finally { _gate.Release(); }
    }

    private void Draw()
    {
        var cutoff = DateTime.Now.AddMinutes(-RangeMinutes);
        var samples = _samples.Where(sample => sample.Time >= cutoff).ToList();
        Fill(_fps, samples, sample => sample.Fps);
        Fill(_slowest, samples, sample => sample.MaximumFrameMs);
        Fill(_managed, samples, sample => sample.ManagedMb);
        Fill(_workingSet, samples, sample => sample.WorkingSetMb);
        Fill(_entities, samples, sample => sample.Entities);
        Fill(_players, samples, sample => sample.Players);
        Fill(_netIn, samples, sample => sample.NetworkInKbps);
        Fill(_netOut, samples, sample => sample.NetworkOutKbps);
        foreach (var plot in new[] { FramePlot, MemoryPlot, WorldPlot, NetworkPlot })
        {
            LeaveRoomForLegend(plot);
            plot.InvalidatePlot(true);
        }

        if (samples.Count == 0) { Summary = "No samples in this range."; return; }
        var latest = samples[^1];
        Summary = $"FPS {latest.Fps:F0} (lowest {samples.Min(s => s.Fps):F0})  •  Slowest frame {samples.Max(s => s.MaximumFrameMs):F0} ms  •  " +
                  $"{latest.Entities:N0} entities  •  {latest.Players} players, {latest.Sleepers} sleepers, {latest.Queued} queued  •  " +
                  $"{latest.Collections - samples[0].Collections} garbage collections";
    }

    // Every value axis starts at zero and ends well above its highest point, so the legend does not cover a line.
    private static void LeaveRoomForLegend(OxyPlot.PlotModel plot)
    {
        foreach (var axis in plot.Axes.Where(axis => axis.Position != OxyPlot.Axes.AxisPosition.Bottom))
        {
            var highest = plot.Series.OfType<OxyPlot.Series.LineSeries>().Where(series => series.YAxisKey == axis.Key)
                .SelectMany(series => series.Points).Select(point => point.Y).DefaultIfEmpty(0).Max();
            axis.Maximum = Math.Max(5, highest * 1.35);
        }
    }

    private static void Fill(OxyPlot.Series.LineSeries series, List<RogueRustSample> samples, Func<RogueRustSample, double> value)
    {
        series.Points.Clear();
        foreach (var sample in samples)
            series.Points.Add(new OxyPlot.DataPoint(OxyPlot.Axes.DateTimeAxis.ToDouble(sample.Time), value(sample)));
    }

    private static OxyPlot.Series.LineSeries Line(string title, string colour, string axis = "left") => new()
    {
        Title = title, Color = OxyPlot.OxyColor.Parse(colour), StrokeThickness = 1.5,
        MarkerType = OxyPlot.MarkerType.None, YAxisKey = axis,
    };

    private static OxyPlot.PlotModel Plot(string left, string? right, params OxyPlot.Series.LineSeries[] series)
    {
        var grid = OxyPlot.OxyColor.Parse("#21262d");
        var model = new OxyPlot.PlotModel
        {
            Background = OxyPlot.OxyColor.FromArgb(0, 0, 0, 0),
            PlotAreaBorderColor = OxyPlot.OxyColor.Parse("#30363d"),
            TextColor = OxyPlot.OxyColor.Parse("#8b949e"),
        };
        model.Legends.Add(new OxyPlot.Legends.Legend { LegendPosition = OxyPlot.Legends.LegendPosition.TopLeft });
        model.Axes.Add(new OxyPlot.Axes.DateTimeAxis
        {
            Position = OxyPlot.Axes.AxisPosition.Bottom, StringFormat = "HH:mm:ss",
            MajorGridlineColor = grid, MajorGridlineStyle = OxyPlot.LineStyle.Solid,
        });
        model.Axes.Add(new OxyPlot.Axes.LinearAxis
        {
            Key = "left", Position = OxyPlot.Axes.AxisPosition.Left, Title = left, Minimum = 0,
            MajorGridlineColor = grid, MajorGridlineStyle = OxyPlot.LineStyle.Solid,
        });
        if (right != null)
            model.Axes.Add(new OxyPlot.Axes.LinearAxis
            {
                Key = "right", Position = OxyPlot.Axes.AxisPosition.Right, Title = right, Minimum = 0, MinimumMajorStep = 1,
            });
        foreach (var line in series)
        {
            if (right == null) line.YAxisKey = "left";
            model.Series.Add(line);
        }
        return model;
    }
}
