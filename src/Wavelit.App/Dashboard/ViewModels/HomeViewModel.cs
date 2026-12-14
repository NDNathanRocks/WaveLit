using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wavelit.App.Wallpaper;
using Wavelit.Core.Library;

namespace Wavelit.App.Dashboard.ViewModels;

/// <summary>
/// Home (round 11): what's on the desktop now, a few setups to try in one click, and the next steps (overlays,
/// widgets, Studio, sharing). Everything else is one click away, so a new user is never more than two clicks from a
/// finished desktop.
/// </summary>
public sealed partial class HomeViewModel : ObservableObject, IDisposable
{
    private readonly DashboardContext _context;
    private readonly WallpaperService _wallpapers;
    private string? _shownItemId;
    private CancellationTokenSource? _thumbCts;

    public HomeViewModel(DashboardContext context, CommunityViewModel community, WallpaperService wallpapers, PresetsViewModel presets)
    {
        Presets = presets;
        _context = context;
        _wallpapers = wallpapers;
        Community = community;
        context.PropertyChanged += OnContextChanged;
        context.Settings.Changed += OnSettingsChanged;
    }

    public CommunityViewModel Community { get; }
    /// <summary>"Your presets": saved looks to switch between by mood (round 13).</summary>
    public PresetsViewModel Presets { get; }
    public SetupActions Setups => Community.Setups;
    /// <summary>The first few community setups ("Try a setup").</summary>
    public ObservableCollection<SetupCard> Featured { get; } = [];

    [ObservableProperty] private ImageSource? _currentThumbnail;

    public string Greeting => DateTime.Now.Hour switch { < 5 => "Good evening", < 12 => "Good morning", < 18 => "Good afternoon", _ => "Good evening" };
    public WallpaperItem? Current => _context.Library.Find(CurrentItemId);
    public string CurrentTitle => Current?.Title ?? "No wallpaper yet";
    public string CurrentDetail
    {
        get
        {
            var snap = _context.Snapshot;
            if (Current is null) return "Pick one below, or explore thousands in Discover.";
            string kind = Current.Kind switch { WallpaperKind.Shader => "Live shader", WallpaperKind.Video => "Video", WallpaperKind.Image => "Picture", WallpaperKind.Web => "Web page", _ => "Wallpaper" };
            string state = snap.UserPaused ? "Paused" : !snap.DesktopAvailable ? "Waiting for the desktop" : "Playing";
            int screens = snap.Monitors.Count;
            return screens == 0 ? $"{kind} · {state}" : $"{kind} · {state} · {screens} display{(screens == 1 ? "" : "s")}";
        }
    }
    public int OverlayCount
    {
        get
        {
            var s = _context.Settings.Current;
            int main = s.Interactive.Style == Core.Storage.InteractiveSettings.Off ? 0 : 1;
            return main == 0 ? 0 : main + s.OverlayLayers.Count;
        }
    }
    public int WidgetCount => _context.Settings.Current.Desktop is { WidgetsOn: true } d ? d.Widgets?.Count ?? 0 : 0;
    public string OverlaySummary => OverlayCount switch { 0 => "None yet", 1 => "1 overlay", var n => $"{n} overlays stacked" };
    public string WidgetSummary => WidgetCount switch { 0 => "None yet", 1 => "1 widget", var n => $"{n} widgets" };
    public bool IsPaused => _context.Snapshot.UserPaused;

    private string? CurrentItemId
    {
        get
        {
            var s = _context.Settings.Current;
            if (s.Displays.SharedItemId is { } shared && s.Displays.Layout != DisplayLayout.PerDisplay) return shared;
            var primary = _context.Snapshot.Monitors.FirstOrDefault(m => m.IsPrimary);
            return _context.Snapshot.Hosts.FirstOrDefault(h => primary is not null && h.MonitorIds.Contains(primary.Id))?.ItemId
                ?? _context.Snapshot.Hosts.FirstOrDefault()?.ItemId;
        }
    }

    /// <summary>Called when Home is shown.</summary>
    public async void Activate()
    {
        try
        {
            Refresh();
            await Community.EnsureLoadedAsync();
            if (Featured.Count == 0)
                foreach (var card in Community.All.Take(4)) Featured.Add(card);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Home still works without the "Try a setup" row.
            Serilog.Log.Warning(ex, "Home couldn't load the community setups");
        }
    }

    [RelayCommand] private void Go(string page) => _context.RequestNavigation(page);

    // ---------------------------------------------------------------- Create (round 15)

    /// <summary>The idea typed into Home's "Create with AI" box.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateWithAiCommand))]
    private string _idea = "";

    public static IReadOnlyList<string> IdeaSamples { get; } =
        ["Aurora over a frozen lake", "Rain on a neon city at night", "Slow ink clouds in deep blue", "Fireflies in a summer forest"];

    private bool CanCreateWithAi() => Idea.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanCreateWithAi))]
    private void CreateWithAi()
    {
        _context.OpenInStudio(new StudioRequest(Describe: Idea));
        Idea = "";
    }

    [RelayCommand] private void UseIdea(string idea) => Idea = idea;

    [RelayCommand] private void BringToLife() => _context.OpenInStudio(new StudioRequest(Remix: true));

    /// <summary>Import your own: files become the wallpaper at once (the first one), and stay in the Library.</summary>
    [RelayCommand]
    private void ImportFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import your wallpapers",
            Multiselect = true,
            Filter = "Videos and pictures|*.mp4;*.m4v;*.webm;*.mov;*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif;*.avif",
        };
        if (dialog.ShowDialog() != true) return;
        UseImported(_context.Actions.AddLocalFiles(dialog.FileNames), dialog.FileNames.Length);
    }

    [RelayCommand]
    private void ImportFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Import a folder of wallpapers" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var (added, folderId) = _context.Actions.AddFolder(dialog.FolderName);
            if (added.Count == 0) { _context.Notify("Nothing to import", "That folder has no videos or pictures Wavelit can use.", NoticeLevel.Warning); return; }
            _context.Actions.Assign(added[0].Id, _context.TargetMonitorId);
            _context.Notify("Folder imported", $"{added.Count} wallpaper{(added.Count == 1 ? "" : "s")} added" + (folderId is null ? " to your Library." : $" to a Library folder called “{Path.GetFileName(Path.TrimEndingDirectorySeparator(dialog.FolderName))}”. The first is on your desktop now."), NoticeLevel.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _context.Notify("Couldn't read that folder", "Check that it still exists and you can open it.", NoticeLevel.Error);
        }
    }

    [RelayCommand]
    private void ImportWindowsWallpaper()
    {
        try
        {
            if (_context.Actions.AddWindowsWallpaper() is not { } item)
            {
                _context.Notify("No picture to import", "Windows isn't showing a picture as your background right now.", NoticeLevel.Warning);
                return;
            }
            _context.Notify("Imported", "Your Windows wallpaper is in your Library. Bring it to life in the Studio, or set it with an overlay.", NoticeLevel.Success);
            _context.OpenInStudio(new StudioRequest(Remix: true, PicturePath: item.FilePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _context.Notify("Couldn't import it", "Windows didn't let Wavelit read your current wallpaper.", NoticeLevel.Error);
        }
    }

    private void UseImported(IReadOnlyList<WallpaperItem> added, int asked)
    {
        if (added.Count == 0)
        {
            _context.Notify("Nothing imported", "Wavelit plays MP4, M4V, WebM and MOV videos and JPG, PNG, WebP, GIF and AVIF pictures.", NoticeLevel.Warning);
            return;
        }
        _context.Actions.Assign(added[0].Id, _context.TargetMonitorId);
        string rest = added.Count > 1 ? $" The other {added.Count - 1} are in your Library." : " It's saved in your Library.";
        _context.Notify("Wallpaper set", $"“{added[0].Title}” is on your desktop.{rest}" + (asked > added.Count ? " Some files weren't a format Wavelit plays." : ""), NoticeLevel.Success);
    }
    [RelayCommand] private void TogglePause() => _wallpapers.SetUserPaused(!_context.Snapshot.UserPaused);

    private void Refresh()
    {
        foreach (var n in new[] { nameof(Greeting), nameof(Current), nameof(CurrentTitle), nameof(CurrentDetail), nameof(OverlayCount),
                     nameof(WidgetCount), nameof(OverlaySummary), nameof(WidgetSummary), nameof(IsPaused) })
            OnPropertyChanged(n);
        var item = Current;
        if (item?.Id == _shownItemId) return;
        _shownItemId = item?.Id;
        _thumbCts?.Cancel();
        CurrentThumbnail = null;
        if (item is null) return;
        _thumbCts = new CancellationTokenSource();
        _ = LoadThumbAsync(item, _thumbCts.Token);
    }

    private async Task LoadThumbAsync(WallpaperItem item, CancellationToken ct)
    {
        var image = await _context.Thumbnails.LoadAsync(item, ct);
        if (!ct.IsCancellationRequested) CurrentThumbnail = image;
    }

    private void OnContextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardContext.Snapshot)) Refresh();
    }

    private void OnSettingsChanged(object? sender, Core.Storage.AppSettings e)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Refresh);

    public void Dispose()
    {
        _thumbCts?.Cancel();
        Presets.Dispose();
        _context.PropertyChanged -= OnContextChanged;
        _context.Settings.Changed -= OnSettingsChanged;
    }
}
