using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Threading;
using HighPop.ViewModels;
using OxyPlot.Avalonia;

namespace HighPop.Desktop.Views;

public partial class PerformanceTab : UserControl
{
    // The server is only asked while the page is on screen; the extension holds the history meanwhile.
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };

    public PerformanceTab()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Refresh();
        DataContextChanged += (_, _) => { if (VisualRoot != null) Refresh(); };
    }

    private async void Refresh()
    {
        if (DataContext is not ServerViewModel vm) return;
        try { await vm.Performance.RefreshAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { vm.Performance.Status = ex.Message; }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        FrameView.Bind(PlotView.ModelProperty, new ReflectionBinding("Performance.FramePlot"));
        MemoryView.Bind(PlotView.ModelProperty, new ReflectionBinding("Performance.MemoryPlot"));
        WorldView.Bind(PlotView.ModelProperty, new ReflectionBinding("Performance.WorldPlot"));
        NetworkView.Bind(PlotView.ModelProperty, new ReflectionBinding("Performance.NetworkPlot"));
        _timer.Start();
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        FrameView.ClearValue(PlotView.ModelProperty);
        MemoryView.ClearValue(PlotView.ModelProperty);
        WorldView.ClearValue(PlotView.ModelProperty);
        NetworkView.ClearValue(PlotView.ModelProperty);
        base.OnDetachedFromVisualTree(e);
    }
}
