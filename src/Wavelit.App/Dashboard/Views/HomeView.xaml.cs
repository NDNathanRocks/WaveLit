using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Wavelit.App.Dashboard.Views;

public partial class HomeView : UserControl
{
    public HomeView() => InitializeComponent();

    /// <summary>The "…" on a preset card opens its menu (rename, update, share, delete) under the button.</summary>
    private void OnPresetMore(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.DataContext = button.DataContext;
        menu.IsOpen = true;
    }
}
