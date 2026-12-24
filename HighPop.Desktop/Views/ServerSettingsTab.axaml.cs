using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

namespace HighPop.Desktop.Views;

public partial class ServerSettingsTab : UserControl
{
    public ServerSettingsTab() => InitializeComponent();

    /// <summary>Drag handle in the corner of a multi-line box: resizes the TextBox that shares its grid.</summary>
    private void ResizeGrip_DragDelta(object? sender, VectorEventArgs e)
    {
        if (sender is not Thumb { Parent: Panel panel }) return;
        var box = panel.Children.OfType<TextBox>().FirstOrDefault();
        if (box == null) return;
        var current = double.IsNaN(box.Height) ? box.Bounds.Height : box.Height;
        box.Height = Math.Clamp(current + e.Vector.Y, 60, 900);
    }
}
