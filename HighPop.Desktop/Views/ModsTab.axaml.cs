using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using HighPop.ViewModels;

namespace HighPop.Desktop.Views;

public partial class ModsTab : UserControl
{
    public ModsTab() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // Load the plugin catalog the first time this page is shown so updates are listed without a click.
        if (DataContext is ServerViewModel server) server.Mods.EnsureCatalogLoaded();
    }
}
