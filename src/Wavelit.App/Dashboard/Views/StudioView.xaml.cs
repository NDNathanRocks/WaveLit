using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Wavelit.App.Dashboard.ViewModels;

namespace Wavelit.App.Dashboard.Views;

public partial class StudioView : UserControl
{
    public StudioView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Preview.PreviewFailed += (_, message) => { if (DataContext is StudioViewModel vm) vm.ShowPreviewProblem(message); };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is StudioViewModel old) old.RenameRequested -= OnRenameRequested;
            if (e.NewValue is StudioViewModel now) now.RenameRequested += OnRenameRequested;
        };
    }

    private void OnRenameRequested(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        ProjectNameBox.Focus();
        ProjectNameBox.SelectAll();
    }, System.Windows.Threading.DispatcherPriority.Input);

    // Leaving the name box saves the name (Enter does too).
    private void OnProjectNameLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (DataContext is StudioViewModel vm && vm.InProject) vm.RenameProjectCommand.Execute(null);
    }

    /// <summary>The "…" on a project card: Open, Rename, Delete.</summary>
    private void OnProjectMore(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StudioProjectCard card, Tag: StudioViewModel vm } button) return;
        e.Handled = true;   // don't also open the project via the card
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Open", Command = vm.OpenProjectCommand, CommandParameter = card });
        menu.Items.Add(new MenuItem { Header = "Rename", Command = vm.RenameProjectCardCommand, CommandParameter = card });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Delete project…", Command = vm.DeleteProjectCommand, CommandParameter = card });
        menu.IsOpen = true;
    }

    private Window? _window;

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (DataContext is StudioViewModel vm) vm.OnWindowActivated();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not StudioViewModel vm) return;
        if (_window is null && Window.GetWindow(this) is { } w)
        {
            _window = w;
            w.Activated += OnWindowActivated;
        }
        Preview.Paths = vm.Paths;
        vm.Attach(Preview);
        vm.Activate();
        _ = StartPreviewAsync(vm);
    }

    private async Task StartPreviewAsync(StudioViewModel vm)
    {
        try
        {
            await Preview.EnsureReadyAsync();
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or OperationCanceledException
                                       or System.Runtime.InteropServices.COMException or Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
        {
            Serilog.Log.Warning(ex, "Studio preview failed to start");
            vm.ShowPreviewProblem("The Studio preview couldn't start, so shaders can't be checked. Restart Wavelit and try again.");
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null) _window.Activated -= OnWindowActivated;
        _window = null;
        if (DataContext is StudioViewModel vm) vm.Attach(null);
    }
}
