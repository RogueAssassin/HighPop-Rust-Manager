using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;
using HighPop.ViewModels;

namespace HighPop.Desktop.Views;

public partial class RemoteServerView : UserControl
{
    private RemoteServerViewModel? _server;

    public RemoteServerView()
    {
        InitializeComponent();
        // Follow the log only while on screen: the view model outlives this control.
        DataContextChanged += (_, _) => Attach(DataContext);
        AttachedToVisualTree += (_, _) => Attach(DataContext);
        DetachedFromVisualTree += (_, _) => Attach(null);
    }

    /// <summary>Follows the newest console line of the selected remote server.</summary>
    private void Attach(object? context)
    {
        if (_server != null) _server.Log.CollectionChanged -= OnLogChanged;
        _server = context as RemoteServerViewModel;
        if (_server != null)
        {
            _server.Log.CollectionChanged += OnLogChanged;
            ScrollToEnd();
        }
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add) ScrollToEnd();
    }

    private void ScrollToEnd() => Dispatcher.UIThread.Post(() =>
    {
        var list = this.FindControl<ListBox>("LogList");
        if (list?.ItemCount > 0)
            list.ScrollIntoView(list.ItemCount - 1);
    }, DispatcherPriority.Background);
}
