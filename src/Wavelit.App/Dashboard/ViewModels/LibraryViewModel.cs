using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Wavelit.App.Services;
using Wavelit.App.Wallpaper;
using Wavelit.Core.Library;
using Wavelit.Core.Library.BuiltIn;
using Wavelit.Core.Storage;

namespace Wavelit.App.Dashboard.ViewModels;

/// <summary>A section or folder in the Library's left column.</summary>
public sealed partial class LibrarySection(string id, string name, Wpf.Ui.Controls.SymbolRegular icon, bool isFolder) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public Wpf.Ui.Controls.SymbolRegular Icon { get; } = icon;
    /// <summary>One of the user's folders (can be renamed, deleted and dropped onto).</summary>
    public bool IsFolder { get; } = isFolder;
    [ObservableProperty] private int _count;
    public override string ToString() => Name;
}

/// <summary>
/// The Library (round 14: organised): sections (All, Favourites, Made by you, Included, Downloaded, Your files) and the
/// user's own folders, search, sort, favourites, rename, pictures, hiding included shaders, selecting several, and
/// opening shaders in the Studio.
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject, IDisposable
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly WallpaperService _wallpapers;
    private readonly AppPaths _paths;
    private CancellationTokenSource _thumbCts = new();
    private bool _disposed;
    private bool _syncingSections;

    [ObservableProperty] private string _urlText = "";
    [ObservableProperty] private bool _isAddingUrl;
    [ObservableProperty] private bool _isPastingShader;
    [ObservableProperty] private string _shaderTitle = "";
    [ObservableProperty] private string _shaderCode = "";
    [ObservableProperty] private Choice<string> _filter = Filters[0];
    [ObservableProperty] private LibrarySection? _selectedSection;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _showHidden;
    [ObservableProperty] private bool _selectMode;
    [ObservableProperty] private int _selectedCount;

    /// <summary>All / AI-made / Not AI (plan §21.6; Wallpaper Engine users have asked for this for years).</summary>
    public static IReadOnlyList<Choice<string>> Filters { get; } = [new("Everything", "all"), new("Made with AI", "ai"), new("Not AI", "human")];
    public static IReadOnlyList<Choice<LibrarySort>> Sorts { get; } = [new("Recently added", LibrarySort.Recent), new("Name", LibrarySort.Name), new("Kind", LibrarySort.Kind)];

    public LibraryViewModel(DashboardContext context, WallpaperService wallpapers, AppPaths paths)
    {
        Context = context;
        _wallpapers = wallpapers;
        _paths = paths;
        context.Library.Changed += OnLibraryChanged;
        context.Settings.Changed += OnSettingsChanged;
        context.PropertyChanged += OnContextChanged;
        wallpapers.ThumbnailCaptured += OnThumbnailCaptured;
        SyncSections();
        Reload();
    }

    public DashboardContext Context { get; }
    public ObservableCollection<CardViewModel> Items { get; } = [];
    public ObservableCollection<LibrarySection> Sections { get; } = [];

    /// <summary>The page builds the card's "…" menu (it needs the anchor element).</summary>
    public event EventHandler<(CardViewModel Card, System.Windows.FrameworkElement Anchor)>? MenuRequested;

    public Choice<LibrarySort> SelectedSort
    {
        get => Sorts.FirstOrDefault(s => s.Value == Context.Settings.Current.LibrarySort) ?? Sorts[0];
        set { if (value is not null && value.Value != Context.Settings.Current.LibrarySort) Context.Settings.Update(s => s with { LibrarySort = value.Value }); }
    }

    public int HiddenCount => Context.Settings.Current.HiddenBuiltIns.Count(id => BuiltInShaders.Find(id) is not null);
    public bool HasHidden => HiddenCount > 0;
    public string HiddenLabel => ShowHidden ? "Hide them again" : $"Show hidden ({HiddenCount})";
    public bool IsEmpty => Items.Count == 0;
    public string EmptyText => Search.Trim().Length > 0 ? $"Nothing matches “{Search.Trim()}”."
        : SelectedSection?.IsFolder == true ? "This folder is empty. Drag wallpapers onto it, or use “…” → Add to folder on any card."
        : SelectedSection?.Id == LibraryOrganizer.Favourites ? "No favourites yet. Use “…” → Favourite on any card."
        : SelectedSection?.Id == LibraryOrganizer.Mine ? "Things you make in the Studio, paste or create as pictures show up here."
        : "Nothing here yet.";
    public bool CanAddFolder => Context.Settings.Current.LibraryFolders.Count < LibraryFolder.Max;
    public string SelectionText => SelectedCount == 1 ? "1 selected" : $"{SelectedCount} selected";
    public IReadOnlyList<LibraryFolder> Folders => Context.Settings.Current.LibraryFolders;

    partial void OnFilterChanged(Choice<string> value) => Reload();
    partial void OnSearchChanged(string value) => Reload();
    partial void OnShowHiddenChanged(bool value) { OnPropertyChanged(nameof(HiddenLabel)); Reload(); }
    partial void OnSelectedSectionChanged(LibrarySection? value) { if (!_syncingSections) Reload(); }
    partial void OnSelectModeChanged(bool value)
    {
        foreach (var c in Items) { c.SelectMode = value; if (!value) c.IsSelected = false; }
        UpdateSelection();
    }
    partial void OnSelectedCountChanged(int value) => OnPropertyChanged(nameof(SelectionText));

    // ---------------------------------------------------------------- adding

    [RelayCommand]
    private void AddFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add wallpapers",
            Multiselect = true,
            Filter = "Wallpapers|*.mp4;*.m4v;*.webm;*.mov;*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif;*.avif;*.html;*.htm"
                + "|Videos|*.mp4;*.m4v;*.webm;*.mov|Images|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif;*.avif|Web pages|*.html;*.htm",
        };
        if (dialog.ShowDialog() == true) AddPaths(dialog.FileNames);
    }

    [RelayCommand]
    private void AddFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Add a folder of wallpapers" };
        if (dialog.ShowDialog() == true) AddPaths([dialog.FolderName]);
    }

    /// <summary>Files go into the library (or the open folder); a dropped or chosen folder becomes a Library folder.</summary>
    public void AddPaths(IEnumerable<string> paths)
    {
        var all = paths.ToList();
        foreach (var dir in all.Where(Directory.Exists))
        {
            try
            {
                var (fromFolder, folderId) = Context.Actions.AddFolder(dir);
                if (fromFolder.Count == 0) { Context.Notify("Nothing to add", $"“{Path.GetFileName(Path.TrimEndingDirectorySeparator(dir))}” has no videos or pictures Wavelit can use.", NoticeLevel.Warning); continue; }
                Context.Notify("Folder added", $"{fromFolder.Count} wallpaper{(fromFolder.Count == 1 ? "" : "s")} " + (folderId is null ? "added. You have the most folders Wavelit keeps, so they're under All." : "in a new Library folder."), NoticeLevel.Success);
                SyncSections();
                if (Sections.FirstOrDefault(sec => sec.Id == folderId) is { } section) SelectedSection = section;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Context.Notify("Couldn't read that folder", "Check that it still exists and you can open it.", NoticeLevel.Error);
            }
        }
        var list = all.Where(p => !Directory.Exists(p)).ToList();
        if (list.Count == 0) return;
        var added = Context.Actions.AddLocalFiles(list);
        // Added while a folder is open: they go into it.
        if (added.Count > 0 && SelectedSection is { IsFolder: true } folder)
            Context.Settings.Update(s => LibraryOrganizer.AddToFolder(s, folder.Id, added.Select(a => a.Id)));
        if (added.Count > 0)
            Context.Notify("Added to library", added.Count == 1 ? $"“{added[0].Title}” is ready to use." : $"{added.Count} wallpapers added.", NoticeLevel.Success);
        int skipped = list.Count - added.Count;
        if (skipped > 0)
            Context.Notify("Some files were skipped", "Wavelit supports MP4, M4V, WebM and MOV videos, JPG, PNG, WebP, GIF and AVIF images, and HTML pages.", NoticeLevel.Warning);
    }

    [RelayCommand]
    private void ToggleAddUrl() => IsAddingUrl = !IsAddingUrl;

    [RelayCommand]
    private void AddUrl()
    {
        if (string.IsNullOrWhiteSpace(UrlText)) return;
        var item = Context.Actions.AddUrl(UrlText);
        if (item is null)
        {
            Context.Notify("That address doesn't look right", "Enter a web address such as https://example.com.", NoticeLevel.Warning);
            return;
        }
        UrlText = "";
        IsAddingUrl = false;
        Context.Notify("Web page added", $"{item.Title} is in your library.", NoticeLevel.Success);
    }

    [RelayCommand]
    private void TogglePasteShader() => IsPastingShader = !IsPastingShader;

    /// <summary>
    /// "Paste a shader": the Studio checks it on this PC's graphics card (compile, speed, a picture) before it's added
    /// and set, so broken code never becomes the wallpaper and every pasted shader has a picture.
    /// </summary>
    [RelayCommand]
    private void AddShader()
    {
        if (PastedShader.Validate(ShaderCode) is { } problem)
        {
            Context.Notify("That shader can't be used", problem, NoticeLevel.Warning);
            return;
        }
        Context.OpenInStudio(new StudioRequest(ShaderTitle, ShaderCode));
        ShaderTitle = "";
        ShaderCode = "";
        IsPastingShader = false;
    }

    [RelayCommand]
    private void NewInStudio() => Context.RequestNavigation("Studio");

    // ---------------------------------------------------------------- folders

    [RelayCommand]
    private async Task NewFolderAsync()
    {
        if (!CanAddFolder)
        {
            Context.Notify("That's a lot of folders", $"You have {LibraryFolder.Max}. Delete one to make another.", NoticeLevel.Warning);
            return;
        }
        if (await Dialogs.AskNameAsync("New folder", null, "", "Create", LibraryFolder.MaxName) is not { } name) return;
        LibraryFolder? made = null;
        Context.Settings.Update(s => LibraryOrganizer.AddFolder(s, name, out made));
        if (made is not null) SelectSection(made.Id);
    }

    [RelayCommand]
    private async Task RenameFolderAsync(LibrarySection? section)
    {
        if (section is not { IsFolder: true }) return;
        if (await Dialogs.AskNameAsync("Rename folder", null, section.Name, "Rename", LibraryFolder.MaxName) is not { } name) return;
        Context.Settings.Update(s => LibraryOrganizer.RenameFolder(s, section.Id, name));
    }

    [RelayCommand]
    private async Task DeleteFolderAsync(LibrarySection? section)
    {
        if (section is not { IsFolder: true }) return;
        if (!await Dialogs.ConfirmAsync($"Delete the folder “{section.Name}”?", "The wallpapers in it stay in your Library.", "Delete")) return;
        if (SelectedSection == section) SelectSection(LibraryOrganizer.All);
        Context.Settings.Update(s => LibraryOrganizer.DeleteFolder(s, section.Id));
    }

    /// <summary>Wallpapers dropped on a folder (or picked in a menu) go into it.</summary>
    public void AddToFolder(string folderId, IReadOnlyList<string> itemIds)
    {
        if (itemIds.Count == 0 || !Folders.Any(f => f.Id == folderId)) return;
        Context.Settings.Update(s => LibraryOrganizer.AddToFolder(s, folderId, itemIds));
        string name = Folders.First(f => f.Id == folderId).Name;
        Context.Notify("Added to folder", itemIds.Count == 1 ? $"In “{name}” now." : $"{itemIds.Count} wallpapers are in “{name}” now.", NoticeLevel.Success);
    }

    public async Task AddToNewFolderAsync(IReadOnlyList<string> itemIds)
    {
        if (!CanAddFolder || await Dialogs.AskNameAsync("New folder", null, "", "Create", LibraryFolder.MaxName) is not { } name) return;
        LibraryFolder? made = null;
        Context.Settings.Update(s => LibraryOrganizer.AddFolder(s, name, out made));
        if (made is not null) AddToFolder(made.Id, itemIds);
    }

    public void RemoveFromCurrentFolder(IReadOnlyList<string> itemIds)
    {
        if (SelectedSection is not { IsFolder: true } folder) return;
        Context.Settings.Update(s => LibraryOrganizer.RemoveFromFolder(s, folder.Id, itemIds));
    }

    // ---------------------------------------------------------------- one card

    public void SetFavourite(IReadOnlyList<string> itemIds, bool on) => Context.Settings.Update(s => LibraryOrganizer.SetFavourite(s, itemIds, on));

    public void SetHidden(IReadOnlyList<string> itemIds, bool hidden)
    {
        Context.Settings.Update(s => LibraryOrganizer.SetHidden(s, itemIds.Where(id => BuiltInShaders.Find(id) is not null), hidden));
        if (hidden) Context.Notify("Hidden", "Bring it back with “Show hidden” at the top of the Library.", NoticeLevel.Info);
    }

    public async Task RenameAsync(CardViewModel card)
    {
        if (card.Item.IsBuiltIn) return;
        if (await Dialogs.AskNameAsync("Rename", null, card.Item.Title, "Rename", 80) is not { } name || name == card.Item.Title) return;
        if (Context.Library.Find(card.Item.Id) is { } item) Context.Library.Upsert(item with { Title = name });
    }

    /// <summary>A picture the user chose for the card (copied into Wavelit's folder and resized).</summary>
    public void ChangePicture(CardViewModel card)
    {
        if (card.Item.IsBuiltIn) return;
        var dialog = new OpenFileDialog { Title = $"Choose a picture for “{card.Item.Title}”", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif" };
        if (dialog.ShowDialog() != true) return;
        byte[]? jpg = null;
        try
        {
            var info = new FileInfo(dialog.FileName);
            if (info.Length <= 50 * 1024 * 1024) jpg = ItemPictures.Reencode(File.ReadAllBytes(dialog.FileName), 960);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Serilog.Log.Debug(ex, "Picture not read"); }
        if (jpg is null)
        {
            Context.Notify("Couldn't use that picture", "Pick a JPEG, PNG, WebP, BMP or GIF under 50 MB.", NoticeLevel.Warning);
            return;
        }
        string folder = ItemPictures.Folder(_paths);
        Directory.CreateDirectory(folder);
        // A new name each time, so nothing shows a cached old picture.
        string path = Path.Combine(folder, MediaCache.FileNameFor(card.Item.Id + DateTime.UtcNow.Ticks, ".jpg"));
        try
        {
            File.WriteAllBytes(path, jpg);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Context.Notify("Couldn't save that picture", ex.Message, NoticeLevel.Warning);
            return;
        }
        if (Context.Library.Find(card.Item.Id) is not { } item) return;
        string? old = item.ThumbnailPath;
        Context.Library.Upsert(item with { ThumbnailPath = path });
        if (old is not null && old.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(old); } catch (IOException) { }
        }
    }

    public static bool CanOpenInStudio(WallpaperItem item)
        => item.Kind == WallpaperKind.Shader && (item.ShaderCode is { Length: > 0 } || item.IsBuiltIn && BuiltInShaders.Source(item.ShaderId ?? "") is not null);

    /// <summary>Opens a shader in the Studio: its project, or a new one (an included shader opens as a copy).</summary>
    public void OpenInStudio(CardViewModel card)
    {
        var item = card.Item;
        if (item.IsBuiltIn && BuiltInShaders.Source(item.ShaderId ?? "") is { } code)
            Context.OpenInStudio(new StudioRequest(Item: item with { Id = "copy-" + item.Id, Title = item.Title + " (copy)", ShaderCode = code, Source = WallpaperSources.Pasted }));
        else if (item.ShaderCode is { Length: > 0 })
            Context.OpenInStudio(new StudioRequest(Item: item));
    }

    public static bool CanDuplicate(WallpaperItem item) => !item.IsBuiltIn && item.Kind == WallpaperKind.Shader && item.ShaderCode is { Length: > 0 };

    public void Duplicate(CardViewModel card)
    {
        if (!CanDuplicate(card.Item)) return;
        var item = card.Item;
        string id = "copy-" + Guid.NewGuid().ToString("N")[..16];
        string? picture = null;
        if (ItemPictures.FileFor(_paths, item) is { } source)
        {
            string folder = ItemPictures.Folder(_paths);
            try
            {
                Directory.CreateDirectory(folder);
                picture = Path.Combine(folder, id + Path.GetExtension(source));
                File.Copy(source, picture, overwrite: true);
            }
            catch (IOException) { picture = null; }
        }
        var copy = Context.Library.Upsert(item with { Id = id, Title = item.Title + " (copy)", ThumbnailPath = picture, AddedAt = DateTimeOffset.UtcNow });
        if (Context.Settings.Current.ParamsFor.TryGetValue(item.Id, out var values))
            Context.Settings.Update(s => s with { ParamsFor = new Dictionary<string, double[]>(s.ParamsFor) { [copy.Id] = values } });
        if (SelectedSection is { IsFolder: true } folderSection) Context.Settings.Update(s => LibraryOrganizer.AddToFolder(s, folderSection.Id, [copy.Id]));
        Context.Notify("Duplicated", $"“{copy.Title}” is in your Library.", NoticeLevel.Success);
    }

    public Task SetAsync(CardViewModel card) => Context.ApplyAsync(card);

    /// <summary>Removes items, asking first when any is on the desktop or in a preset.</summary>
    public async Task RemoveAsync(IReadOnlyList<CardViewModel> cards)
    {
        var removable = cards.Where(c => !c.Item.IsBuiltIn).ToList();
        if (removable.Count == 0) return;
        var s = Context.Settings.Current;
        var used = removable.Select(c => (c.Item.Title, Uses: LibraryOrganizer.UsesOf(s, c.Item.Id))).Where(u => u.Uses.Count > 0).ToList();
        string what = removable.Count == 1 ? $"“{removable[0].Item.Title}”" : $"{removable.Count} wallpapers";
        string body = used.Count == 0
            ? "You can add it back later from where it came from."
            : string.Join("\n", used.Select(u => $"“{u.Title}” is used {string.Join(", ", u.Uses)}.")) + "\nThe desktop switches to an included wallpaper, and presets with it keep their other settings.";
        if (removable.Count > 1 || used.Count > 0)
            if (!await Dialogs.ConfirmAsync($"Remove {what} from your Library?", body, "Remove")) return;
        foreach (var c in removable) Context.Actions.Remove(c.Item);
        Context.Notify("Removed", removable.Count == 1 ? $"“{removable[0].Item.Title}” was removed from your library." : $"{removable.Count} wallpapers were removed.", NoticeLevel.Info);
    }

    private void Remove(CardViewModel card) => _ = RemoveAsync([card]);

    // ---------------------------------------------------------------- selecting several

    public IReadOnlyList<CardViewModel> Selected => Items.Where(c => c.IsSelected).ToList();

    [RelayCommand]
    private void ToggleSelectMode() => SelectMode = !SelectMode;

    [RelayCommand]
    private void SelectAll() { foreach (var c in Items) c.IsSelected = true; }

    [RelayCommand]
    private Task RemoveSelectedAsync() => RemoveAsync(Selected);

    [RelayCommand]
    private void FavouriteSelected()
    {
        var ids = Selected.Select(c => c.Item.Id).ToList();
        bool allFavourite = ids.All(Context.Settings.Current.Favourites.Contains);
        SetFavourite(ids, !allFavourite);
    }

    private void UpdateSelection() => SelectedCount = Items.Count(c => c.IsSelected);

    [RelayCommand]
    private void ToggleShowHidden() => ShowHidden = !ShowHidden;

    // ---------------------------------------------------------------- listing

    public void SelectSection(string id)
    {
        SyncSections();
        SelectedSection = Sections.FirstOrDefault(s => s.Id == id) ?? Sections[0];
    }

    private void SyncSections()
    {
        var s = Context.Settings.Current;
        var all = Context.Library.All;
        var wanted = LibraryOrganizer.Sections.Select(x => (x.Id, x.Name, Icon: SectionIcon(x.Id), Folder: false))
            .Concat(s.LibraryFolders.Select(f => (f.Id, f.Name, Icon: Wpf.Ui.Controls.SymbolRegular.Folder20, Folder: true)))
            .ToList();
        string? selected = SelectedSection?.Id;
        _syncingSections = true;
        try
        {
            if (Sections.Count != wanted.Count || !Sections.Select(x => (x.Id, x.Name)).SequenceEqual(wanted.Select(w => (w.Id, w.Name))))
            {
                Sections.Clear();
                foreach (var w in wanted) Sections.Add(new LibrarySection(w.Id, w.Name, w.Icon, w.Folder));
                SelectedSection = Sections.FirstOrDefault(x => x.Id == selected) ?? Sections[0];
            }
            foreach (var section in Sections) section.Count = all.Count(i => LibraryOrganizer.InSection(section.Id, i, s));
        }
        finally
        {
            _syncingSections = false;
        }
        if (selected is not null && SelectedSection?.Id != selected) Reload();   // the open folder was deleted
        foreach (var name in new[] { nameof(HiddenCount), nameof(HasHidden), nameof(HiddenLabel), nameof(CanAddFolder), nameof(Folders), nameof(SelectedSort) })
            OnPropertyChanged(name);
    }

    private static Wpf.Ui.Controls.SymbolRegular SectionIcon(string id) => id switch
    {
        LibraryOrganizer.Favourites => Wpf.Ui.Controls.SymbolRegular.Heart20,
        LibraryOrganizer.Mine => Wpf.Ui.Controls.SymbolRegular.Sparkle20,
        LibraryOrganizer.Included => Wpf.Ui.Controls.SymbolRegular.Star20,
        LibraryOrganizer.Downloaded => Wpf.Ui.Controls.SymbolRegular.ArrowDownload20,
        LibraryOrganizer.Files => Wpf.Ui.Controls.SymbolRegular.Document20,
        _ => Wpf.Ui.Controls.SymbolRegular.Grid20,
    };

    private void Reload()
    {
        if (_disposed) return;
        _thumbCts.Cancel();
        _thumbCts.Dispose();
        _thumbCts = new CancellationTokenSource();
        var token = _thumbCts.Token;

        var s = Context.Settings.Current;
        var keepSelected = Items.Where(c => c.IsSelected).Select(c => c.Item.Id).ToHashSet();
        foreach (var c in Items) c.PropertyChanged -= OnCardChanged;
        Items.Clear();
        string section = SelectedSection?.Id ?? LibraryOrganizer.All;
        foreach (var item in LibraryOrganizer.Filter(Context.Library.All, s, section, Search, s.LibrarySort, ShowHidden))
        {
            if (Filter.Value == "ai" && !item.IsAiMade || Filter.Value == "human" && item.IsAiMade) continue;
            var card = new CardViewModel(new SearchResult(item), Context.ApplyAsync, Remove)
            {
                IsActive = Context.IsShownAnywhere(item.Id),
                OnMore = (c, anchor) => MenuRequested?.Invoke(this, (c, anchor)),
                IsFavourite = s.Favourites.Contains(item.Id),
                IsHidden = item.IsBuiltIn && s.HiddenBuiltIns.Contains(item.Id),
                SelectMode = SelectMode,
                IsSelected = SelectMode && keepSelected.Contains(item.Id),
            };
            card.PropertyChanged += OnCardChanged;
            Items.Add(card);
            _ = LoadThumbnailAsync(card, token);
        }
        UpdateSelection();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void OnCardChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CardViewModel.IsSelected)) UpdateSelection();
    }

    private async Task LoadThumbnailAsync(CardViewModel card, CancellationToken ct)
    {
        try
        {
            card.Thumbnail = await Context.Thumbnails.LoadAsync(card.Item, ct);
        }
        catch (OperationCanceledException) { }
    }

    private void OnLibraryChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(() => { SyncSections(); Reload(); });

    // Folders, favourites, hidden and sort live in settings; other setting changes don't touch the Library.
    private (IReadOnlyList<LibraryFolder>, IReadOnlyList<string>, IReadOnlyList<string>, LibrarySort)? _organised;

    private void OnSettingsChanged(object? sender, AppSettings s) => _dispatcher.BeginInvoke(() =>
    {
        var now = (s.LibraryFolders, s.Favourites, s.HiddenBuiltIns, s.LibrarySort);
        if (_organised is { } was && ReferenceEquals(was.Item1, now.LibraryFolders) && ReferenceEquals(was.Item2, now.Favourites)
            && ReferenceEquals(was.Item3, now.HiddenBuiltIns) && was.Item4 == now.LibrarySort) return;
        _organised = now;
        SyncSections();
        Reload();
    });

    private void OnThumbnailCaptured(object? sender, string itemId) => _dispatcher.BeginInvoke(() =>
    {
        foreach (var card in Items.Where(c => c.Item.Id == itemId))
            _ = LoadThumbnailAsync(card, _thumbCts.Token);
    });

    private void OnContextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DashboardContext.Snapshot)) return;
        foreach (var card in Items) card.IsActive = Context.IsShownAnywhere(card.Item.Id);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _thumbCts.Cancel();
        _thumbCts.Dispose();
        Context.Library.Changed -= OnLibraryChanged;
        Context.Settings.Changed -= OnSettingsChanged;
        Context.PropertyChanged -= OnContextChanged;
        _wallpapers.ThumbnailCaptured -= OnThumbnailCaptured;
    }
}
