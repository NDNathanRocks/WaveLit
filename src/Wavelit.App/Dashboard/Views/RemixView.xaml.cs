using System.Windows;
using System.Windows.Controls;
using Wavelit.App.Dashboard.ViewModels;

namespace Wavelit.App.Dashboard.Views;

public partial class RemixView : UserControl
{
    public RemixView() => InitializeComponent();

    private static string? DroppedPicture(DragEventArgs e)
        => e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files ? files.FirstOrDefault(RemixViewModel.IsPicture) : null;

    private void OnStageDragOver(object sender, DragEventArgs e)
    {
        bool ok = DroppedPicture(e) is not null;
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnStageDragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private void OnStageDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        // Handled here so the window doesn't also add the file to the Library.
        e.Handled = true;
        if (DroppedPicture(e) is { } path && DataContext is RemixViewModel vm) _ = vm.LoadAsync(path);
    }
}
