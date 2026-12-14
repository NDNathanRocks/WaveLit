using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Wavelit.App.Dashboard.ViewModels;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Wavelit.App.Dashboard.Views;

/// <summary>The Library page: card menus, dragging cards onto folders, folder menus.</summary>
public partial class LibraryView : UserControl
{
    private const string DragFormat = "Wavelit.LibraryItems";
    private Point? _dragStart;

    public LibraryView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is LibraryViewModel old) old.MenuRequested -= OnMenuRequested;
            if (e.NewValue is LibraryViewModel now) now.MenuRequested += OnMenuRequested;
        };
    }

    private LibraryViewModel? Vm => DataContext as LibraryViewModel;

    // ---------------------------------------------------------------- the card's "…" menu

    private void OnMenuRequested(object? sender, (CardViewModel Card, FrameworkElement Anchor) e)
    {
        if (Vm is not { } vm) return;
        var card = e.Card;
        var item = card.Item;
        string[] ids = [item.Id];
        var menu = new ContextMenu { PlacementTarget = e.Anchor, Placement = PlacementMode.Bottom };

        menu.Items.Add(Item("Set as wallpaper", SymbolRegular.Desktop20, () => _ = vm.SetAsync(card)));
        if (LibraryViewModel.CanOpenInStudio(item))
            menu.Items.Add(Item(item.IsBuiltIn ? "Open a copy in Studio" : "Open in Studio", SymbolRegular.Sparkle20, () => vm.OpenInStudio(card)));
        if (vm.Context.Actions.PictureFile(item) is { } picture)
            menu.Items.Add(Item("Bring to life", SymbolRegular.Wand20, () => vm.Context.OpenInStudio(new StudioRequest(Remix: true, PicturePath: picture))));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(card.IsFavourite ? "Remove from favourites" : "Favourite", SymbolRegular.Heart20, () => vm.SetFavourite(ids, !card.IsFavourite)));

        var folders = new MenuItem { Header = "Add to folder", Icon = Icon(SymbolRegular.FolderArrowRight20) };
        foreach (var f in vm.Folders)
        {
            bool inIt = f.ItemIds.Contains(item.Id);
            var entry = Item(f.Name, SymbolRegular.Folder20, () => vm.AddToFolder(f.Id, ids));
            entry.IsEnabled = !inIt;
            if (inIt) entry.Header = f.Name + " (already in it)";
            folders.Items.Add(entry);
        }
        if (vm.Folders.Count > 0) folders.Items.Add(new Separator());
        folders.Items.Add(Item("New folder…", SymbolRegular.FolderAdd20, () => _ = vm.AddToNewFolderAsync(ids)));
        menu.Items.Add(folders);
        if (vm.SelectedSection is { IsFolder: true } open)
            menu.Items.Add(Item($"Remove from “{open.Name}”", SymbolRegular.FolderArrowRight20, () => vm.RemoveFromCurrentFolder(ids)));

        if (!item.IsBuiltIn)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Rename…", SymbolRegular.Rename20, () => _ = vm.RenameAsync(card)));
            menu.Items.Add(Item("Change picture…", SymbolRegular.ImageEdit20, () => vm.ChangePicture(card)));
            if (LibraryViewModel.CanDuplicate(item)) menu.Items.Add(Item("Duplicate", SymbolRegular.Copy20, () => vm.Duplicate(card)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Remove from Library…", SymbolRegular.Delete20, () => _ = vm.RemoveAsync([card])));
        }
        else
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(card.IsHidden
                ? Item("Show it again", SymbolRegular.Eye20, () => vm.SetHidden(ids, false))
                : Item("Hide from Library", SymbolRegular.EyeOff20, () => vm.SetHidden(ids, true)));
        }
        menu.IsOpen = true;
    }

    private static MenuItem Item(string header, SymbolRegular icon, Action run)
    {
        var item = new MenuItem { Header = header, Icon = Icon(icon) };
        item.Click += (_, _) => run();
        return item;
    }

    private static SymbolIcon Icon(SymbolRegular symbol) => new() { Symbol = symbol, FontSize = 16 };

    // ---------------------------------------------------------------- folders: right-click, "Add to folder" for a selection

    private void OnSectionRightClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm is not { } vm || FindItem(e.OriginalSource) is not { DataContext: LibrarySection { IsFolder: true } section } container) return;
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = container, Placement = PlacementMode.Bottom };
        menu.Items.Add(Item("Rename…", SymbolRegular.Rename20, () => vm.RenameFolderCommand.Execute(section)));
        menu.Items.Add(Item("Delete folder…", SymbolRegular.Delete20, () => vm.DeleteFolderCommand.Execute(section)));
        menu.IsOpen = true;
    }

    private void OnSelectionToFolder(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var ids = vm.Selected.Select(c => c.Item.Id).ToList();
        if (ids.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        foreach (var f in vm.Folders) menu.Items.Add(Item(f.Name, SymbolRegular.Folder20, () => vm.AddToFolder(f.Id, ids)));
        if (vm.Folders.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item("New folder…", SymbolRegular.FolderAdd20, () => _ = vm.AddToNewFolderAsync(ids)));
        menu.IsOpen = true;
    }

    // ---------------------------------------------------------------- drag cards onto a folder

    private void OnCardsMouseDown(object sender, MouseButtonEventArgs e)
        => _dragStart = FindCard(e.OriginalSource) is not null && !IsInButton(e.OriginalSource) ? e.GetPosition(this) : null;

    private void OnCardsMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || Vm is not { } vm) return;
        var now = e.GetPosition(this);
        if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance * 2
            && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        _dragStart = null;
        if (FindCard(e.OriginalSource) is not { } card) return;
        // Dragging a selected card carries the whole selection.
        var ids = card.IsSelected ? vm.Selected.Select(c => c.Item.Id).ToArray() : [card.Item.Id];
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(DragFormat, ids), DragDropEffects.Copy);
    }

    private void OnSectionDragOver(object sender, DragEventArgs e)
    {
        ClearDropHighlight();
        bool ok = e.Data.GetDataPresent(DragFormat) && FindItem(e.OriginalSource) is { DataContext: LibrarySection { IsFolder: true } };
        if (ok) FindItem(e.OriginalSource)!.Tag = "drop";
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnSectionDragLeave(object sender, DragEventArgs e) => ClearDropHighlight();

    private void OnSectionDrop(object sender, DragEventArgs e)
    {
        ClearDropHighlight();
        if (Vm is not { } vm || e.Data.GetData(DragFormat) is not string[] ids) return;
        if (FindItem(e.OriginalSource) is { DataContext: LibrarySection { IsFolder: true } folder }) vm.AddToFolder(folder.Id, ids);
        e.Handled = true;
    }

    private void ClearDropHighlight()
    {
        foreach (var s in SectionList.Items)
            if (SectionList.ItemContainerGenerator.ContainerFromItem(s) is ListBoxItem c) c.Tag = null;
    }

    private static ListBoxItem? FindItem(object source) => Ancestor<ListBoxItem>(source as DependencyObject);

    private static CardViewModel? FindCard(object source)
        => Ancestor<ListBoxItem>(source as DependencyObject)?.DataContext as CardViewModel;

    private static bool IsInButton(object source) => Ancestor<ButtonBase>(source as DependencyObject) is not null;

    private static T? Ancestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null and not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }
}
