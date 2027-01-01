using Avalonia.Controls;
using Avalonia.Interactivity;
using HighPop.Services;

namespace HighPop.Desktop.Views;

public partial class WipeWindow : Window
{
    public WipeWindow() => InitializeComponent();

    public static WipeWindow Create(Window? owner, string serverName, string seed, string worldSize)
    {
        var window = new WipeWindow
        {
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        window.Heading.Text = "Wipe " + serverName;
        window.TbSeed.Text = seed;
        window.TbSize.Text = worldSize;
        return window;
    }

    private void Random_Click(object? sender, RoutedEventArgs e) => TbSeed.Text = WipeService.RandomSeed().ToString();

    private void Wipe_Click(object? sender, RoutedEventArgs e)
    {
        var request = int.TryParse((TbWarn.Text ?? "").Trim(), out var warn)
            ? new WipeRequest(RbFull.IsChecked == true, (TbSeed.Text ?? "").Trim(), (TbSize.Text ?? "").Trim(), warn, CbStart.IsChecked == true)
            : null;
        var error = request == null ? "Enter the warning time in whole minutes." : WipeService.Validate(request);
        if (error != null)
        {
            ErrorText.Text = error;
            ErrorText.IsVisible = true;
            return;
        }
        Close(request);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
